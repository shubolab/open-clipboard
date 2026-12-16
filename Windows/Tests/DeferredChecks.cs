using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    // Only run in the isolated desktop. Verify the result with a different
    // Win32 clipboard reader, not just a change to WPF's SelectedIndex.
    private static void CheckDeferredCommands(SerialWorker io)
    {
        using var history = History.Demo(Enumerable.Range(0, 153).Select(i => Text($"异步窗口 {i:D3}")));
        var settings = history.Settings.Clone();
        settings.KeepOrder = false;
        history.Save(settings);
        var panel = new MainWindow(history, io);
        panel.AttachClipboard();
        panel.Open();
        WaitFor(() => panel.List.IsHitTestVisible && panel.List.Items.Count == 153, "async command fixture");
        var original = SystemClipboard.Sequence;
        panel.Search.Text = "异步窗口 0";
        panel.MoveOrDefer(1);
        panel.SelectOrDefer(MainWindow.Pick.Take);
        panel.SelectOrDefer(MainWindow.Pick.Save);
        panel.SelectOrDefer(MainWindow.Pick.Title);
        WaitFor(() => panel.Page.Content is TitlePage, "last explicit action replaces pending paste and save");
        Check(((TitlePage)panel.Page.Content).Excerpt.Text == ((Row)panel.List.Items[1]).Clip.Text &&
            SystemClipboard.Sequence == original, "queued editing uses the new query and never pastes");
        KeyDown(panel, Key.Escape);

        panel.Search.Text = "异步窗口 1";
        panel.MoveOrDefer(1);
        panel.SelectOrDefer(MainWindow.Pick.Preview);
        KeyDown(panel, Key.Escape);
        WaitFor(() => panel.List.IsHitTestVisible, "finish query after Escape");
        Check(panel.Page.Content == null && panel.Search.Text == "异步窗口 1" && panel.List.Items.Count == history.Items.Count(c => c.Text.Contains("1")),
            "Escape cancels a pending preview without clearing the query");
        panel.Search.Text = "异步窗口";
        panel.SelectOrDefer(MainWindow.Pick.Save);
        panel.ChangeFilter("Text");
        WaitFor(() => panel.List.IsHitTestVisible && panel.List.Items.Count == 153, "switching groups cancels pending save");
        panel.ChangeFilter("All");
        WaitFor(() => panel.List.IsHitTestVisible && panel.List.Items.Count == 153, "restore all results");

        foreach (var view in new[] { ViewMode.Rich, ViewMode.Compact, ViewMode.Grid })
        {
            panel.SwitchView(view);
            WaitFor(() => panel.List.IsHitTestVisible && panel.CurrentView == view, "number lookup in " + view);
            panel.List.Focus();
            KeyDown(panel, Key.End);
            Pump();
            panel.NumberVisibleRows();
            var slot = panel.List.Items.Cast<Row>().Single(r => r.Position == "2");
            Check(panel.List.Items.IndexOf(slot) > 100 && panel.List.SelectedIndex == 0, "scrolled away from selection " + view);
            panel.Close();
            panel.Open();
            Check(!panel.List.IsHitTestVisible, "reopen waits for refreshed query " + view);
            long expectedCopies = history.Usage.Copies + 1;
            panel.SelectOrDefer(MainWindow.Pick.Take, 1);
            WaitFor(() => history.Usage.Copies == expectedCopies, "completion of deferred digit " + view);
            Check(Clipboard.GetText() == slot.Clip.Text, "deferred digit respects restored viewport " + view);
            WaitFor(() => panel.List.IsHitTestVisible && ((Row)panel.List.Items[0]).Clip.Id == slot.Clip.Id,
                "only the chosen visible slot was delivered " + view);
        }
        panel.Search.Text = "异步窗口 152";
        var before = SystemClipboard.Sequence;
        panel.SelectOrDefer(MainWindow.Pick.Take, 1);
        WaitFor(() => panel.List.IsHitTestVisible, "deferred out-of-bounds number");
        Check(panel.ToastText.Text.Contains("编号") && before == SystemClipboard.Sequence, "no fallback to an unrelated row");
        panel.Search.Text = "异步窗口";
        panel.SelectOrDefer(MainWindow.Pick.Copy, 0);
        Clipboard.SetText("intervening external copy");
        WaitFor(() => panel.List.IsHitTestVisible, "newer clipboard while resuming a digit");
        io.Run(() => true).Wait();
        Pump();
        Check(Clipboard.GetText() == "intervening external copy", "new clipboard revokes deferred digit");
        var subset = history.Items.Where(c => c.Text.Contains("05")).ToArray();
        panel.Search.Text = "异步窗口 05";
        panel.MoveOrDefer(1);
        panel.SelectAllOrDefer();
        var nextCopy = history.Usage.Copies + 1;
        panel.SelectOrDefer(MainWindow.Pick.Copy);
        WaitFor(() => history.Usage.Copies == nextCopy, "completion of queued select-all");
        Check(Clipboard.GetText() == string.Join("\r\n", subset.Select(c => c.Text)),
            "queued select-all and copy use the new results in display order");
        WaitFor(() => panel.List.IsHitTestVisible && panel.List.SelectedItems.Count == subset.Length,
            "queued selection remains intact after copy");
        panel.MoveSelection(-1, true);
        Check(panel.List.SelectedItems.Count == subset.Length - 1, "contract all after deferred copy");
        CheckPinnedRefresh(panel, history, io);
        panel.Disconnect();
        panel.Close();
    }

    private static void CheckReusePreference(SerialWorker io)
    {
        using var history = History.Demo([Text("如意"), Text("海棠"), Text("锦绣")]);
        var panel = new MainWindow(history, io);
        panel.AttachClipboard();
        panel.Open();
        WaitFor(() => panel.List.IsHitTestVisible && panel.List.Items.Count == 3, "reuse order fixture");
        var before = history.Items;
        var last = before.Last();
        var dbCopy = panel.CopyLibrary([last], false, null, default);
        WaitFor(() => dbCopy.IsCompleted, "database keep order");
        dbCopy.GetAwaiter().GetResult();
        Check(history.Items.SequenceEqual(before) && Clipboard.GetText() == last.Text, "database keeps time on use");
        void Set(bool enabled)
        {
            panel.Settings();
            Pump();
            var settings = (SettingsPage)panel.Page.Content;
            settings.SelectSection(SettingsSection.General);
            Check(settings.Promote.IsChecked == !enabled, "reuse switch reflects previous value");
            settings.Promote.IsChecked = enabled;
            settings.Promote.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(() => history.Settings.KeepOrder != enabled, "persist reuse option");
            io.Run(() => true).Wait();
            Pump();
            panel.ShowHistory();
            WaitFor(() => panel.List.IsHitTestVisible, "reuse preference applied");
        }
        Set(true);
        panel.List.SelectedIndex = 2;
        panel.SelectOrDefer(MainWindow.Pick.Copy);
        WaitFor(() => ((Row)panel.List.Items[0]).Clip.Id == last.Id && panel.List.IsHitTestVisible, "promotion enabled");
        Check(history.Items[0].CopiedUtc > last.CopiedUtc && Clipboard.GetText() == last.Text, "promote successful panel copy");
        Set(false);
        before = history.Items;
        panel.List.SelectedIndex = 1;
        panel.MoveSelection(1, true);
        panel.SelectOrDefer(MainWindow.Pick.Copy);
        WaitFor(() => history.Usage.Copies == 3, "wait for the writer to release the clipboard");
        Check(Clipboard.GetText() == before[1].Text + "\r\n" + before[2].Text && panel.List.IsHitTestVisible,
            "two rows copied in display order");
        Check(history.Items.SequenceEqual(before) && panel.List.SelectedItems.Count == 2, "keep multi-selection and time");
        panel.Disconnect();
        panel.Close();
    }

    private static void CheckNativeFileModes(SerialWorker io)
    {
        using var history = History.Demo([]);
        history.Save(new Preferences { PlainText = true, Paused = true });
        string[] paths = [@"C:\临时目录\湖光山色.png", @"C:\临时目录\记录.txt"];
        foreach (string path in paths.Reverse()) history.Add(new Entry(Clip.FromFiles([path], "explorer")));
        var panel = new MainWindow(history, io);
        panel.AttachClipboard();
        panel.Open();
        WaitFor(() => panel.List.IsHitTestVisible && panel.List.Items.Count == 2, "file mode fixture");
        panel.MoveSelection(1, true);
        panel.SelectOrDefer(MainWindow.Pick.Copy);
        WaitFor(() => panel.Toast.IsVisible && Clipboard.ContainsFileDropList() && panel.List.IsHitTestVisible,
            "multiple files remain pasteable with default plain text");
        Check(Clipboard.GetFileDropList().Cast<string>().SequenceEqual(paths), "panel copy preserves ordered native paths");
        var first = history.Items[0];
        foreach (bool plain in new[] { false, true })
        {
            var task = panel.CopyLibrary([first], plain, null, default);
            WaitFor(() => task.IsCompleted && panel.List.IsHitTestVisible, "copy file from database or detached preview");
            task.GetAwaiter().GetResult();
            Check(Clipboard.GetFileDropList().Cast<string>().SequenceEqual(first.Paths), "file stays native even with text modifier");
        }
        panel.SelectAllOrDefer();
        panel.TakeFormat((Row)panel.List.SelectedItem, true, OutputFormat.Paths);
        WaitFor(() => history.Usage.Copies == 4, "completion of explicit path copy");
        Check(Clipboard.GetText() == string.Join("\r\n", paths), "explicit full paths still copy text");
        Check(!Clipboard.ContainsFileDropList(), "explicit paths do not paste a file");
        panel.Disconnect();
        panel.Close();
    }

    private static void CheckPanelFileDocument(SerialWorker io)
    {
        using var history = History.Demo([]);
        history.Save(new Preferences { Paused = true, KeepOrder = true });
        const string first = @"C:\Test\demo-one.png", second = @"C:\Test\demo-two.png";
        var title = history.Add(Entry.FromText("图文 🌿", "Edge", FormattedHtml("<b>图文 🌿</b>"), null));
        var files = history.Add(new Entry(Clip.FromFiles([first, second], "explorer"),
            snapshots: [new FileSnapshot(0, first, AlphaSample()), new FileSnapshot(1, second, Pixels())]));
        var panel = new MainWindow(history, io);
        panel.AttachClipboard();
        panel.Open();
        WaitFor(() => panel.List.IsHitTestVisible && panel.List.Items.Count == 2, "file document fixture");
        panel.MoveSelection(1, true);
        panel.TakeFormat((Row)panel.List.SelectedItem, true, OutputFormat.SnapshotPictures);
        WaitFor(() => history.Usage.Copies == 1 && panel.List.IsHitTestVisible, "snapshot copy from panel");
        const string images = "[图片 3 × 2]\r\n[图片 2 × 1]";
        Check(Clipboard.GetText() == images + "\r\n图文 🌿" && Clipboard.GetText(TextDataFormat.Html).Contains("font-weight:bold"),
            "panel expands files in order without losing title style");
        var copy = panel.CopyLibrary([title, files], true, OutputFormat.SnapshotPictures, default);
        WaitFor(() => copy.IsCompleted && panel.List.IsHitTestVisible, "snapshot copy from database");
        copy.GetAwaiter().GetResult();
        Check(Clipboard.GetText() == "图文 🌿\r\n" + images && !Clipboard.GetText(TextDataFormat.Html).Contains("font-weight:bold"),
            "database order and style override");
        uint seq = SystemClipboard.Sequence;
        var stale = panel.CopyLibrary([files.WithImages([])], false, OutputFormat.SnapshotPictures, default);
        WaitFor(() => stale.IsCompleted, "database stale snapshot finished");
        Fails<InvalidOperationException>(() => stale.GetAwaiter().GetResult(), "reject stale file metadata");
        Check(seq == SystemClipboard.Sequence && history.Usage.Copies == 2, "rejected action changes neither stats nor clipboard");
        panel.Disconnect();
        panel.Close();
    }

    private static void CheckPinnedRefresh(MainWindow panel, History history, SerialWorker io)
    {
        panel.Search.Clear();
        var prefs = history.Settings.Clone();
        prefs.Paused = false;
        var save = panel.SavePreferences(prefs);
        WaitFor(() => save.IsCompleted && panel.List.IsHitTestVisible, "enable isolated capture");
        panel.Topmost = true;
        panel.SwitchView(ViewMode.Rich);
        WaitFor(() => panel.List.IsHitTestVisible, "layout before a pinned refresh");
        var first = (Row)panel.List.SelectedItem;
        using var gate = new ManualResetEventSlim();
        var pause = io.Run(() => gate.Wait(6000));
        try
        {
            Clipboard.SetText("new while pinned at top");
            WaitFor(() => panel.Activity.IsVisible && panel.Activity.Text.Contains("剪贴板"), "delayed clipboard feedback");
            panel.SelectOrDefer(MainWindow.Pick.Preview);
        }
        finally { gate.Set(); }
        WaitFor(() => panel.Page.Content is DetailPage && panel.List.IsHitTestVisible, "pinned preview after capture");
        Check(pause.Result && !panel.Activity.IsVisible && ((DetailPage)panel.Page.Content).Body.Text == first.Clip.Text &&
            panel.List.SelectedIndex == 1, "pinned first selection tracks its ID, not the inserted item");
        panel.ShowHistory();
        Pump();
        panel.NumberVisibleRows();
        Check(((Row)panel.List.Items[0]).Position == "1", "first numeric slot still points at the latest capture");
        foreach (var view in new[] { ViewMode.Rich, ViewMode.Compact, ViewMode.Grid })
        {
            panel.SwitchView(view);
            WaitFor(() => panel.List.IsHitTestVisible, "pin scroll " + view);
            panel.MoveSelection(75, false);
            panel.MoveSelection(1, true);
            Pump();
            var selection = panel.SelectionFor((Row)panel.List.SelectedItem);
            panel.NumberVisibleRows();
            var anchor = panel.List.Items.Cast<Row>().Single(r => r.Position == "1");
            double Y(Row row) => ((ListBoxItem)panel.List.ItemContainerGenerator.ContainerFromItem(row))
                .TranslatePoint(new Point(), panel.List).Y;
            double position = Y(anchor);
            int previous = panel.List.Items.Count;
            Clipboard.SetText("new while browsing " + view);
            WaitFor(() => panel.List.IsHitTestVisible && panel.List.Items.Count == previous + 1, "refresh into " + view);
            Pump();
            var same = panel.List.Items.Cast<Row>().Single(r => r.Clip.Id == anchor.Clip.Id);
            Check(Math.Abs(Y(same) - position) < 1 && selection.SequenceEqual(panel.SelectionFor((Row)panel.List.SelectedItem)),
                "pinned viewport and multi-selection survive new capture " + view);
        }
    }
}
