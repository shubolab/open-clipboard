using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckMemoryPanel(string path, SerialWorker worker, bool screenshots)
    {
        if (screenshots) Directory.CreateDirectory(".build/previews");
        var events = new List<bool?>();
        using (var actual = MemorySignals.Start(events.Add))
            Check(actual != null && events.Count == 1 && events[0].HasValue, "register Windows memory resource notifications");
        events.Clear();
        var lone = new ManualResetEvent(false);
        using (var unavailable = MemorySignals.Start(events.Add, low => low ? lone : throw new InvalidOperationException()))
            Check(unavailable == null && events.Count == 1 && events[0] == null && lone.SafeWaitHandle.IsClosed,
                "if either resource notification fails, close both and continue");
        events.Clear();
        var low = new ManualResetEvent(true);
        var high = new ManualResetEvent(false);
        var ui = Thread.CurrentThread;
        using (var signals = MemorySignals.Start(value =>
        {
            Check(Thread.CurrentThread == ui, "signal dispatched to UI");
            events.Add(value);
        }, isLow => isLow ? low : high))
        {
            Check(events.Count == 1 && events[0] == true, "already low at launch");
            for (int i = 1; i <= 4; i++)
            {
                bool conserving = i % 2 == 0;
                (conserving ? high : low).Reset();
                Pump();
                Check(events.Count == i, "no spurious transition in intermediate band");
                (conserving ? low : high).Set();
                WaitFor(() => events.Count == i + 1 && events.Last() == conserving, "one event per edge");
            }
            low.Reset();
            high.Set();
        }
        Pump();
        Check(events.Count == 5 && low.SafeWaitHandle.IsClosed && high.SafeWaitHandle.IsClosed,
            "queued signal cannot outlive the subscription");

        var sample = Examples.Create(DateTime.Now).First(e => e.Item.Kind == Kind.Image);
        const string file = @"D:\旅行手记\晨雾.png";
        var cover = new Entry(Clip.FromFiles([file], "explorer"), snapshots: [new FileSnapshot(0, file, sample.Image!)]);
        var row = new Row(cover.Item, [], DateTime.Now);
        var pending = new TaskCompletionSource<FileSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool started = false;
        var cache = new CardThumbnails((_, _, _) => { started = true; return pending.Task; });
        cache.Attach(row);
        WaitFor(() => started, "cover in flight");
        cache.Conserve(true);
        pending.SetResult(cover.Snapshots[0]);
        WaitFor(() => row.HasFileThumbnail && cache.Cached == 0, "visible cover retained without repopulating cache");
        cache.Detach(row);
        Check(!row.HasFileThumbnail, "release on recycling");
        cache.Conserve(false);
        cache.Attach(row);
        WaitFor(() => row.HasFileThumbnail && cache.Cached == 1, "resume cover caching");
        cache.Conserve(true);
        Check(cache.Active == 1 && cache.Cached == 0 && row.HasFileThumbnail, "release cache and preserve active covers");
        cache.Clear();

        low = new ManualResetEvent(false);
        high = new ManualResetEvent(false);
        using (var store = new History(path))
        {
            store.Save(new Preferences { WelcomePending = false, Paused = true });
            var styled = new StyledText.Builder();
            styled.Add("湖畔春日 🪷", new LetterStyle { Italic = true });
            var piece = store.Add(styled.Build().Encode("chrome"));
            var picture = store.Add(sample);
            var panel = new MainWindow(store, worker)
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -25000, Top = -25000,
                Width = 436, Height = 656, ShowInTaskbar = false, ShowActivated = false
            };
            panel.ObserveMemory(isLow => isLow ? low : high);
            panel.Show();
            WaitFor(() => panel.List.Items.Count == 2, "cache test history");
            var tile = panel.List.Items.Cast<Row>().Single(r => r.Clip.Id == picture.Id);
            WaitFor(() => tile.HasCardThumbnail, "decode the picture off the UI thread");
            var brush = tile.CardImage!;
            var before = panel.ReadStyles(piece);
            Check(brush != null && brush == tile.CardImage && before == panel.ReadStyles(piece) && before.Result.Styled,
                "share decoded content ordinarily");
            panel.List.SelectedItem = tile;
            low.Set();
            WaitFor(() => panel.ConservingMemory == true, "start conserving");
            Check(panel.Toast.Visibility != Visibility.Visible && ReferenceEquals(tile, panel.List.SelectedItem) &&
                brush!.ImageSource != null && brush == tile.CardImage && panel.CardThumbnails.Cached == 0,
                "default silent, no loss of on-screen picture or selection");
            var plain = panel.ReadStyles(piece);
            Check(plain.IsCompleted && !plain.Result.Styled && plain.Result.Text == piece.Text,
                "skip decoding attachments under pressure");
            panel.Search.Text = "湖畔";
            WaitFor(() => panel.List.Items.Count == 1 && panel.List.IsHitTestVisible &&
                panel.List.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem, "request new caption while low");
            Pump();
            var actualRow = (ListBoxItem)panel.List.ItemContainerGenerator.ContainerFromIndex(0);
            var caption = (CaptionBlock)actualRow.Template.FindName("Caption", actualRow);
            Check(caption.Inlines.FirstInline.FontStyle != FontStyles.Italic, "plain while conserving");
            low.Reset();
            high.Set();
            WaitFor(() => caption.Inlines.FirstInline.FontStyle == FontStyles.Italic, "reapply styles in place after recovery");
            Check(panel.Search.Text == "湖畔" && panel.List.ItemContainerGenerator.ContainerFromIndex(0) == actualRow,
                "no query reset or container replacement");
            high.Reset();
            low.Set();
            WaitFor(() => panel.ConservingMemory == true, "pressure before changing settings");
            panel.Settings();
            Pump();
            var page = (SettingsPage)panel.Page.Content;
            page.SelectSection(SettingsSection.General);
            Check(page.LowMemory.IsEnabled && page.LowMemory.IsChecked == false && page.MemoryNote.Text == Words.MemoryLimited,
                "opt in to warnings separately from automatic conservation");
            page.LowMemory.IsChecked = true;
            page.LowMemory.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(() => store.Settings.WarnLowMemory, "memory setting persists");
            void Capture(string name)
            {
                Pump();
                page.Scroll.ScrollToVerticalOffset(Math.Max(0, page.LowMemory.TranslatePoint(new Point(), page.Scroll).Y +
                    page.Scroll.VerticalOffset - 165));
                RenderExample(panel, name, screenshots);
                Check(page.Scroll.ScrollableWidth == 0 && page.MemoryNote.ActualHeight > 19, "hint wraps " + name);
            }
            Capture("memory-low");
            low.Reset();
            high.Set();
            WaitFor(() => panel.ConservingMemory == false && page.MemoryNote.Text == Words.MemoryHelp, "resume after high event");
            panel.Width = 366;
            Theme.Apply("Dark");
            Capture("memory");
            var after = panel.ReadStyles(piece);
            Check(after == panel.ReadStyles(piece) && before != after, "new cache after recovery");
            high.Reset();
            low.Set();
            WaitFor(() => page.MemoryNote.Text == Words.MemoryLimited && panel.ToastText.Text == Words.MemoryNotice &&
                panel.Toast.IsVisible, "optional reminder delivered exactly on low edge");
            low.Reset();
            high.Set();
            WaitFor(() => panel.ConservingMemory == false, "second recovery");
            panel.ToastText.Text = "测试撤销";
            high.Reset();
            low.Set();
            WaitFor(() => panel.ConservingMemory == true, "third warning");
            Check(panel.ToastText.Text == "测试撤销", "never cover an active notice or undo");
            panel.ShowHistory();
            panel.Detail(new Row(piece, [], DateTime.Now), false);
            var detail = (DetailPage)panel.Page.Content;
            WaitFor(() => detail.RichBody.IsVisible, "rich preview remains available");
            detail.RichBody.SelectAll();
            string chosen = detail.RichBody.Selection.Text;
            low.Reset();
            high.Set();
            WaitFor(() => panel.ConservingMemory == false, "resume with preview open");
            high.Reset();
            low.Set();
            WaitFor(() => panel.ConservingMemory == true, "release cache while reading");
            Check(chosen.Contains("湖畔") && chosen == detail.RichBody.Selection.Text && detail.HasManualSelection,
                "manual selection survives the transition");
            panel.ShowHistory();
            panel.Detail(null, true);
            Pump();
            var draft = (DetailPage)panel.Page.Content;
            draft.Body.SelectedText = "一段未保存的草稿 🌿";
            draft.Body.Select(1, 3);
            low.Reset();
            high.Set();
            WaitFor(() => panel.ConservingMemory == false, "enter editor");
            high.Reset();
            low.Set();
            WaitFor(() => panel.ConservingMemory == true, "editor pressure");
            Check(draft.Body.Text == "一段未保存的草稿 🌿" && draft.Body.SelectedText == "段未保" &&
                draft.Body.CanUndo && draft.Commit.IsEnabled, "preserve edit buffer, undo, selection and commit action");
            draft.Body.Clear();
            var stored = worker.Run(() => store.ReleaseCachedPages() && store.Get(picture.Id).Image!.SequenceEqual(sample.Image!) &&
                store.Get(piece.Id).Item.Digest == piece.Digest);
            WaitFor(() => stored.IsCompleted, "queued page release");
            Check(stored.Result, "SQLite release never changes stored payloads");
            panel.Hide();
            panel.Disconnect();
            panel.Close();
            Check(low.SafeWaitHandle.IsClosed && high.SafeWaitHandle.IsClosed, "panel disconnect stops both signals");
        }
        Theme.Apply("Light");
        using var check = new History(path);
        Check(check.Settings.WarnLowMemory && check.Items.Length == 2 && check.Settings.Paused,
            "warning preference and history survive a real reopen");
        CheckStyleCardLimit(worker);
    }

    private static void CheckStyleCardLimit(SerialWorker worker)
    {
        static Entry Article(string text)
        {
            var value = new StyledText.Builder();
            value.Add(text, new LetterStyle { Bold = true });
            return value.Build().Encode("writer");
        }
        using var store = History.Demo(Enumerable.Range(0, MainWindow.StyleCount + 1).Select(i => Article("湖畔 " + i)));
        var panel = new MainWindow(store, worker);
        var clips = store.Items;
        var reads = clips.Select(panel.ReadStyles).ToArray();
        WaitFor(() => reads.All(t => t.IsCompleted), "all small style reads complete");
        Check(reads.All(r => r.Result.Styled) && reads.Last() == panel.ReadStyles(clips.Last()) &&
            reads.First() != panel.ReadStyles(clips.First()), "evict oldest live key at 48 entries");
        var large = Article(new string('潮', 35000));
        Check(large.Attachment!.Length > MainWindow.StyleBytes, "large attachment fixture");
        var skip = panel.ReadStyles(large.Item);
        Check(skip.IsCompleted && skip.Result.Text == large.Item.Text && !skip.Result.Styled,
            "an oversized card never reads a missing attachment");
        Check(StyledText.Read(large).Styled, "explicit readers can still use the same full document");
        panel.Disconnect();
        panel.Close();
    }
}
