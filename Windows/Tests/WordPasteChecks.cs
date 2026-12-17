using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    // The real panel writes to the private desktop's Win32 clipboard.
    // The simulated recipient only substitutes for Word focus and input.
    private sealed class DocumentTarget : IWordPasteTarget
    {
        public bool WordDocument { get; set; } = true;
        internal int Input, Waits;
        internal Action? Between, BeforeParagraph;
        internal readonly List<Entry> Received = [];
        internal readonly List<int> Paragraphs = [];
        internal readonly List<bool> Direct = [];
        public bool CanStart(IntPtr panel) => panel != IntPtr.Zero;
        public Func<bool> TrackInput()
        {
            int initial = Input;
            return () => initial == Input && WordDocument;
        }

        public Task WaitBetweenChecks(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (++Waits == 11) Between?.Invoke();
            return Task.CompletedTask;
        }

        public Task<PasteOutcome> Deliver(IntPtr panel, uint sequence, bool automatic, CancellationToken token,
            bool direct = false, Func<bool>? uninterrupted = null)
        {
            token.ThrowIfCancellationRequested();
            if (!automatic || !WordDocument || uninterrupted?.Invoke() == false ||
                direct != (uninterrupted != null)) return Task.FromResult(PasteOutcome.FocusChanged);
            if (!SystemClipboard.OwnedBy(panel) || SystemClipboard.Sequence != sequence)
                return Task.FromResult(PasteOutcome.Stale);
            Direct.Add(direct);
            Received.Add(SystemClipboard.Read(sequence, new Preferences { SplitFiles = false }, IntPtr.Zero).Entries.Single());
            ++Input;
            return Task.FromResult(PasteOutcome.Sent);
        }

        public Task<PasteOutcome> Paragraph(IntPtr panel, uint sequence, CancellationToken token, Func<bool> uninterrupted)
        {
            BeforeParagraph?.Invoke();
            token.ThrowIfCancellationRequested();
            if (!WordDocument || !uninterrupted()) return Task.FromResult(PasteOutcome.FocusChanged);
            if (!SystemClipboard.OwnedBy(panel) || SystemClipboard.Sequence != sequence)
                return Task.FromResult(PasteOutcome.Stale);
            Paragraphs.Add(Received.Count);
            ++Input;
            return Task.FromResult(PasteOutcome.Sent);
        }
    }

    private static void CheckWordPaste(SerialWorker worker)
    {
        byte[] first = Pixels(), second = Pictures.AsPng(SampleBitmap());
        void Run(string reason, int expected, int breaks)
        {
            using var history = History.Demo([]);
            history.Save(new Preferences { Paused = true, KeepOrder = false, AutoPaste = reason != "manual" });
            var start = history.Add(InlineEntry("湖光", "<b>湖光</b>"));
            var group = history.Add(ImageGroup.Create([first, second], "paint"));
            var end = history.Add(Text("尾注 🌿"));
            Clip[] selection = [start, group, end];
            var target = new DocumentTarget();
            OutputFormat? format = null;
            if (reason == "links")
            {
                selection = [history.Add(Text("https://example.org/one")), history.Add(Text("https://example.org/two"))];
                format = OutputFormat.Markdown;
            }
            if (reason is "files" or "paths")
            {
                selection = [history.Add(new Entry(Clip.FromFiles([@"C:\a.txt", @"C:\b.txt"], "explorer"))),
                    history.Add(new Entry(Clip.FromFiles([@"D:\图.png"], "explorer")))];
                if (reason == "paths") format = OutputFormat.Paths;
            }
            var window = new MainWindow(history, worker);
            window.AttachClipboard();
            try
            {
                window.Open();
                WaitFor(() => window.List.Items.Count == history.Items.Length && window.List.IsHitTestVisible,
                    "document paste loaded " + reason);
                Clipboard.SetText("保留原件");
                uint before = SystemClipboard.Sequence;
                switch (reason)
                {
                    case "other": target.WordDocument = false; break;
                    case "single": selection = [start]; break;
                    case "pictures": selection = [group, group]; break;
                    case "stale": selection[2] = start.With(end.Id); break;
                    case "wrong pane": target.BeforeParagraph = () => target.WordDocument = false; break;
                    case "typing": target.BeforeParagraph = () => ++target.Input; break;
                    case "copy before break": target.BeforeParagraph = () => Clipboard.SetText("新复制"); break;
                    case "copy": target.Between = () => Clipboard.SetText("新复制"); break;
                    case "edit": target.Between = () => worker.Run(() => history.Delete(group.Id)).Wait(); break;
                    case "reopen": target.Between = () => window.Open(); break;
                    case "switch": target.Between = () => target.WordDocument = false; break;
                    case "mouse": target.Between = () => ++target.Input; break;
                    case "text": selection = [end, start]; break;
                }
                var task = window.PasteWord(selection, target, reason == "plain", format);
                WaitFor(() => task.IsCompleted, "document paste finished " + reason);
                int sent = task.GetAwaiter().GetResult();
                worker.Run(() => true).Wait();
                Pump();
                Check(sent == expected && target.Received.Count == expected && target.Paragraphs.Count == breaks &&
                    target.Direct.Select((direct, index) => direct == (index > 0)).All(same => same),
                    $"document order and paragraphs {reason}, sent {sent}, breaks {target.Paragraphs.Count}");
                if (sent == 0)
                    Check(window.IsVisible && SystemClipboard.Sequence == before && Clipboard.GetText() == "保留原件",
                        "unsupported batch leaves clipboard and panel alone " + reason);
                else Check(history.Usage.Pastes == 1 && history.Items[0].Id == selection[0].Id,
                    "only delivered prefix promoted and counted once " + reason);
                if (reason.StartsWith("copy")) Check(Clipboard.GetText() == "新复制", "new external copy wins " + reason);
                if (reason == "reopen") Check(window.IsVisible, "reopening history cancels subsequent input");
                if (reason == "links") Check(target.Received.Select(e => e.Item.Text).SequenceEqual(
                    selection.Select(c => TextOutput.Format([c], OutputFormat.Markdown))), "Markdown generated per link");
                if (reason == "files") Check(target.Received[0].Item.Paths.SequenceEqual(selection[0].Paths) &&
                    target.Received[1].Item.Paths.SequenceEqual(selection[1].Paths), "original CF_HDROP boundaries");
                if (reason == "text") Check(target.Received[0].Item.Text == end.Text &&
                    target.Received[1].Item.HasFormatting && target.Waits == 25, "separate text records in display order");
                if (reason is "complete" or "plain")
                {
                    Check(target.Received[0].Item.Text == "湖光" &&
                        target.Received[0].Item.HasFormatting == (reason != "plain") &&
                        target.Received[1].Image!.SequenceEqual(first) && target.Received[2].Image!.SequenceEqual(second) &&
                        target.Received[3].Item.Text == end.Text, "native images and rich/plain text order " + reason);
                    Check(target.Paragraphs.SequenceEqual([1, 3, 4]) && target.Waits == 75 &&
                        history.Items.Select(i => i.Id).SequenceEqual(selection.Select(i => i.Id)),
                        "one break per record, never inside a group " + reason);
                }
            }
            finally { window.Disconnect(); window.Close(); Pump(); }
        }

        Run("complete", 4, 3);
        Run("plain", 4, 3);
        foreach (var mode in new[] { "text", "links", "files" }) Run(mode, 2, 2);
        foreach (var mode in new[] { "manual", "single", "paths", "pictures", "other", "stale" }) Run(mode, 0, 0);
        foreach (var mode in new[] { "wrong pane", "typing", "copy before break" }) Run(mode, 1, 0);
        foreach (var mode in new[] { "copy", "switch", "edit", "reopen", "mouse" }) Run(mode, 1, 1);
    }
}
