using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckSelectionStatus(SerialWorker worker, bool screenshots)
    {
        if (screenshots) Directory.CreateDirectory(".build/previews");
        const int count = 150;
        var notes = new[] { "湖畔设计 · 配色提案", "整理本周发布说明", "春日工作坊 · 现场记录", "确认演示文稿和素材" };
        using var history = History.Demo(Enumerable.Range(0, count).Select(n => Text($"{notes[n % notes.Length]}  /  {n + 1:D3}")));
        var panel = new MainWindow(history, worker)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -23000, Top = -23000,
            ShowInTaskbar = false, ShowActivated = false, Width = 436, Height = 550
        };
        var list = panel.List;
        bool Seen(int i)
        {
            if (list.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem cell || !cell.IsVisible) return false;
            double y = cell.TranslatePoint(new Point(), list).Y;
            return y + cell.ActualHeight > 0 && y < list.ActualHeight;
        }
        long[] Selection() => panel.SelectionFor((Row)list.SelectedItem);
        void Locate(int index)
        {
            var ids = Selection();
            int lead = list.SelectionLead;
            panel.LocateSelection.Focus();
            panel.LocateSelection.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(() => Seen(index), "reveal selected item " + index);
            Pump();
            Check(list.IsKeyboardFocusWithin && list.SelectionLead == lead && Selection().SequenceEqual(ids),
                "return to list preserves order, keyboard lead and selection");
        }
        void Exact(string reason)
        {
            Pump();
            int outside = list.SelectedItems.Cast<Row>().Count(r => !Seen(list.Items.IndexOf(r)));
            Check(outside > 0 && panel.OutsideCount == outside && !panel.Count.IsVisible &&
                panel.LocateSelection.IsVisible && panel.LocateSelection.ActualWidth > 60, reason);
            Check(AutomationProperties.GetName(panel.LocateSelection).Contains(
                string.Format(Words.OutsideCount, list.SelectedItems.Count, outside)) &&
                AutomationProperties.GetHelpText(panel.LocateSelection) == Words.LocateOutside, "complete accessible selection status");
        }
        panel.Show();
        WaitFor(() => list.Items.Count == count && Seen(0), "show selection status history");
        Check(panel.Count.IsVisible && panel.OutsideCount == 0 && !panel.LocateSelection.IsVisible, "ordinary count on first paint");
        list.Focus();
        KeyDown(panel, Key.End);
        Exact("end leaves one selected row above");
        Check(panel.OutsideLabel.Text == Words.LocateCurrent && panel.OutsideCount == 1, "single selection shortcut");
        RenderExample(panel, "selection-single", screenshots);
        Locate(0);
        Check(panel.Count.IsVisible && !panel.LocateSelection.IsVisible && panel.OutsideCount == 0 &&
            panel.LocateSelection.ToolTip == null, "clear stale selection hint after reveal");
        panel.MoveSelection(20, true);
        Exact("range overlaps the viewport");
        Check(Seen(20) && !Seen(0), "range lead visible");
        RenderExample(panel, "selection-outside", screenshots);
        Locate(0);
        Locate(20);
        panel.MoveSelection(-1, true);
        Check(list.SelectedItems.Count == 20 && list.SelectionLead == 19, "contract after reveal uses original anchor");
        panel.MoveSelection(40, false);
        panel.MoveSelection(-24, true);
        Exact("backwards range");
        Locate(59);
        Locate(35);
        panel.MoveSelection(1, true);
        Check(list.SelectedItems.Count == 24 && list.SelectionLead == 36, "backwards contraction remains anchored");
        panel.Width = 806;
        Pump();
        Exact("recompute after resizing");
        RenderExample(panel, "selection-expanded", screenshots);
        foreach (var mode in new[] { ViewMode.Grid, ViewMode.Compact, ViewMode.Rich })
        {
            panel.SwitchView(mode);
            WaitFor(() => list.IsHitTestVisible && panel.CurrentView == mode, "apply selection layout " + mode);
            Pump();
            var chosen = new[] { 0, 76, 135 }.Select(i => (Row)list.Items[i]).ToArray();
            Check(list.SelectRows(chosen), "select non-contiguous rows " + mode);
            list.Focus();
            KeyDown(panel, Key.End);
            Exact("non-contiguous selection beyond last visible row " + mode);
            Check(panel.OutsideCount == 3, "ignore realized but offscreen cells " + mode);
            Locate(135);
            Exact("one returned " + mode);
            Check(panel.OutsideCount == 2, "two outside " + mode);
            if (mode == ViewMode.Grid) RenderExample(panel, "selection-grid", screenshots);
            Locate(0);
            panel.Width = 366;
            panel.Height = 418;
            Pump();
            Exact("narrow status " + mode);
            if (mode == ViewMode.Compact) RenderExample(panel, "selection-small", screenshots);
            Locate(135);
            panel.Width = 806;
            panel.Height = 550;
            Pump();
        }
        panel.Search.Text = "no-match";
        WaitFor(() => list.Items.Count == 0 && panel.OutsideCount == 0, "search clears old status");
        Check(!panel.LocateSelection.IsVisible && panel.OutsideLabel.Text == "", "no stale locator on empty results");
        panel.Search.Clear();
        WaitFor(() => list.Items.Count == count && Seen(0), "reset search");
        list.Focus();
        KeyDown(panel, Key.End);
        Exact("single outside before navigating");
        var original = ((Row)list.SelectedItem).Clip;
        panel.HandleAction("Title", (Row)list.SelectedItem);
        Pump();
        Check(!panel.LocateSelection.IsVisible && ((TitlePage)panel.Page.Content).Excerpt.Text == ((Row)list.Items[0]).Original,
            "rename the original selection from the end of the list");
        ((TitlePage)panel.Page.Content).Input.Text = "临时标题";
        KeyDown(panel, Key.Escape);
        Pump();
        Check(Seen(count - 1) && panel.OutsideCount == 1 && history.Get(original.Id).Item.Title == original.Title,
            "discard title preserves offscreen selection and position");
        panel.HandleAction("Title", (Row)list.SelectedItem);
        ((TitlePage)panel.Page.Content).Input.Text = "发布计划";
        KeyDown(panel, Key.Enter);
        WaitFor(() => panel.Page.Content == null && list.IsHitTestVisible && panel.OutsideCount == 1 &&
            Seen(count - 1), "save title preserves offscreen position");
        Check(((Row)list.SelectedItem).Clip.Id == original.Id && history.Get(original.Id).Item.Title == "发布计划",
            "title change did not move the selection");
        panel.Settings();
        Pump();
        Check(!panel.LocateSelection.IsVisible && panel.OutsideCount == 0, "hidden list clears status");
        panel.ShowHistory();
        Pump();
        panel.Hide();
        panel.Disconnect();
        panel.Close();
    }
}
