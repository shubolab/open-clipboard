using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    // Real isolated Win32 clipboard and normal WPF handoff. Substitute only
    // the foreground target, clock and final Ctrl+V on the test desktop.
    private sealed class PictureTarget : IPasteTarget
    {
        internal bool Ready = true;
        internal int Input, Waits, Refuse = -1;
        internal Action? Interrupted;
        internal List<byte[]> Pictures { get; } = [];
        internal List<bool> Direct { get; } = [];
        public bool CanStart(IntPtr panel) => Ready && panel != IntPtr.Zero;
        public Func<bool> TrackInput()
        {
            int previous = Input;
            return () => Ready && previous == Input;
        }
        public Task WaitBetweenChecks(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (++Waits == 11) Interrupted?.Invoke();
            return Task.CompletedTask;
        }
        public Task<PasteOutcome> Deliver(IntPtr panel, uint sequence, bool automatic, CancellationToken token,
            bool direct = false, Func<bool>? uninterrupted = null)
        {
            Direct.Add(direct);
            if (token.IsCancellationRequested) return Task.FromResult(PasteOutcome.Cancelled);
            if (Pictures.Count == Refuse) return Task.FromResult(PasteOutcome.SendFailed);
            if (!automatic || !SystemClipboard.OwnedBy(panel) || sequence != SystemClipboard.Sequence ||
                direct != (uninterrupted != null) || uninterrupted?.Invoke() == false)
                return Task.FromResult(PasteOutcome.Stale);
            var result = SystemClipboard.Read(sequence, new Preferences(), IntPtr.Zero);
            Pictures.Add(result.Entries.Single().Image!);
            ++Input;
            return Task.FromResult(PasteOutcome.Sent);
        }
    }

    private static void CheckPasteImages(SerialWorker worker)
    {
        var a = Pixels();
        var b = Pictures.AsPng(SampleBitmap());
        var c = Pictures.AsPng(new TransformedBitmap(Pictures.Decode(a), new ScaleTransform(2, 2)));
        void Run(string reason, int expected)
        {
            using var history = History.Demo([]);
            history.Save(new Preferences { Paused = true, KeepOrder = false, AutoPaste = reason != "manual" });
            Clip Store(byte[] png) => history.Add(new Entry(Clip.FromImage(png, "paint"), png));
            var first = Store(a);
            var second = Store(b);
            var third = Store(c);
            var panel = new MainWindow(history, worker);
            panel.AttachClipboard();
            try
            {
                panel.Open();
                WaitFor(() => panel.List.Items.Count == 3 && panel.List.IsHitTestVisible, "image run initial display");
                Clipboard.SetText("保留");
                uint before = SystemClipboard.Sequence;
                var target = new PictureTarget();
                Clip[] items = [second, first, third];
                switch (reason)
                {
                    case "preflight": items[2] = first.With(third.Id); break;
                    case "mixed": items[2] = Text("文字").Item; break;
                    case "no target": target.Ready = false; break;
                    case "failed first": target.Refuse = 0; break;
                    case "failed next": target.Refuse = 1; break;
                    case "switch": target.Interrupted = () => target.Ready = false; break;
                    case "input": target.Interrupted = () => ++target.Input; break;
                    case "clipboard": target.Interrupted = () => Clipboard.SetText("外部刚刚复制"); break;
                    case "reopen": target.Interrupted = () => panel.Open(); break;
                    case "edit": target.Interrupted = () => worker.Run(() => history.Delete(first.Id)).Wait(); break;
                }
                var task = panel.PasteImages(items, target);
                WaitFor(() => task.IsCompleted, "complete image run " + reason);
                int sent = task.GetAwaiter().GetResult();
                worker.Run(() => true).Wait();
                Pump();
                Check(sent == expected && target.Pictures.Count == sent &&
                    target.Pictures.Zip(new[] { b, a, c }, (actual, original) => actual.SequenceEqual(original)).All(same => same),
                    "native PNG bytes in display order " + reason);
                Check(target.Direct.Select((direct, index) => direct == (index > 0)).All(same => same),
                    "foreground requested only for first picture " + reason);
                if (expected == 0 && reason != "failed first")
                    Check(SystemClipboard.Sequence == before && target.Direct.Count == 0 && panel.IsVisible,
                        "invalid run keeps clipboard and focus " + reason);
                if (expected == 1 && reason != "failed next")
                    Check(target.Direct.Count == 1 && (reason == "clipboard" ? Clipboard.GetText() == "外部刚刚复制" :
                        SystemClipboard.Read(SystemClipboard.Sequence, new(), IntPtr.Zero).Entries.Single().Image!.SequenceEqual(b)),
                        "interruption prevents next clipboard write " + reason);
                if (reason == "reopen") Check(panel.IsVisible, "a reopened panel stays open");
                if (reason == "complete")
                    Check(target.Waits == 50 && history.Items.Select(i => i.Id).SequenceEqual(items.Select(i => i.Id)) &&
                        history.Usage.Pastes == 1 && !panel.IsVisible, "full batch keeps order, one action and two gaps");
                if (expected == 1)
                    Check(history.Items[0].Id == second.Id && history.Items[1].Id == third.Id && history.Usage.Pastes == 1,
                        "promote only the delivered prefix " + reason);
            }
            finally { panel.Disconnect(); panel.Close(); Pump(); }
        }
        Run("complete", 3);
        foreach (string reason in new[] { "manual", "mixed", "preflight", "no target", "failed first" }) Run(reason, 0);
        foreach (string reason in new[] { "switch", "input", "clipboard", "reopen", "failed next", "edit" }) Run(reason, 1);
        foreach (string mode in new[] { "single", "combined", "input", "edited" })
        {
            using var history = History.Demo([]);
            history.Save(new Preferences { Paused = true, KeepOrder = false, AutoPaste = true });
            var group = history.Add(ImageGroup.Create([b, a, b], "paint"));
            var other = history.Add(new Entry(Clip.FromImage(c, "paint"), c));
            var window = new MainWindow(history, worker);
            window.AttachClipboard();
            try
            {
                window.Open();
                WaitFor(() => window.List.Items.Count == 2 && window.List.IsHitTestVisible, "mixed image batches loaded");
                var target = new PictureTarget();
                if (mode == "input") target.Interrupted = () => ++target.Input;
                if (mode == "edited") target.Interrupted = () =>
                    worker.Run(() => history.EditImage(group.Id, group.Digest, c, 2)).Wait();
                bool combined = mode == "combined";
                var task = window.PasteImages(combined ? [group, other] : [group], target);
                WaitFor(() => task.IsCompleted, "complete group " + mode);
                int expected = combined ? 4 : mode == "single" ? 3 : 1;
                Check(task.Result == expected && target.Pictures.Count == expected &&
                    target.Pictures.Zip(new[] { b, a, b, c }, (x, y) => x.SequenceEqual(y)).All(same => same),
                    "contiguous native images preserve repetitions " + mode);
                Check(history.Items.Length == 2 && history.Items[0].Id == (expected == 1 ? other.Id : group.Id) &&
                    history.Usage.Pastes == 1 && target.Direct.Skip(1).All(d => d),
                    "promote only complete source records, keep order and count one action " + mode);
            }
            finally { window.Disconnect(); window.Close(); Pump(); }
        }
    }
}
