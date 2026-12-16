using System;
using System.Linq;
using System.Windows;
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
            panel.SelectOrDefer(MainWindow.Pick.Take, 1);
            WaitFor(() => Clipboard.GetText() == slot.Clip.Text, "deferred digit respects restored viewport " + view);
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
        panel.Disconnect();
        panel.Close();
    }
}
