using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenClipboard.Core;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    private Point dragStart;
    private string? draggedTab;
    private long[]? draggedRows;
    private Button? hoverTab;
    private DateTime lastDragScroll;
    private bool CanReorder => ActiveGroup.CanAdd && Search.Text.Trim() == "";
    private bool Moved(Point point) => Math.Abs(point.X - dragStart.X) > SystemParameters.MinimumHorizontalDragDistance ||
        Math.Abs(point.Y - dragStart.Y) > SystemParameters.MinimumVerticalDragDistance;

    private void BindTabDrag(Button tab, ClipGroup group)
    {
        Point? start = null;
        tab.PreviewMouseLeftButtonDown += (_, e) => start = e.GetPosition(this);
        tab.PreviewMouseLeftButtonUp += (_, _) => start = null;
        tab.PreviewMouseMove += (_, e) =>
        {
            if (start == null || e.LeftButton != MouseButtonState.Pressed || !tab.IsPressed) return;
            dragStart = start.Value;
            if (!Moved(e.GetPosition(this))) return;
            start = null;
            draggedTab = group.Key;
            StartDrag(tab);
        };
        tab.AllowDrop = true;
        void Hover(object sender, DragEventArgs e)
        {
            bool outside = draggedTab == null && draggedRows == null;
            var allowed = outside ? ExternalHover(e, group, false) : draggedTab != null ? group.Key != draggedTab : group.CanAdd;
            e.Handled = true;
            e.Effects = !allowed ? DragDropEffects.None : draggedTab != null ? DragDropEffects.Move : DragDropEffects.Copy;
            if (allowed && hoverTab != tab)
            {
                ResetDrop();
                hoverTab = tab;
                tab.SetResourceReference(BackgroundProperty, "AccentSoft");
                tab.SetResourceReference(ForegroundProperty, "Accent");
            }
            bool vertical = tab.Parent == SideTabs;
            var strip = vertical ? SideScroll : TabStrip;
            var point = e.GetPosition(strip);
            double offset = vertical ? point.Y : point.X;
            double end = vertical ? strip.ActualHeight : strip.ActualWidth;
            Nudge(offset < 24 ? -15 : offset > end - 24 ? 15 : 0, strip);
        }
        tab.DragEnter += Hover;
        tab.DragOver += Hover;
        tab.DragLeave += (_, _) => { ResetDrop(); EndExternal(); };
        tab.Drop += (_, e) =>
        {
            if (draggedTab != null && group.Key != draggedTab) MoveGroup(draggedTab, Array.IndexOf(groups, group));
            else if (draggedRows != null && group.CanAdd) ApplyMembership(draggedRows, group.Key, true);
            else if (draggedTab == null && draggedRows == null) ExternalDrop(e, group, false);
            e.Handled = true;
        };
    }

    private void ResetDrop()
    {
        if (hoverTab == null) return;
        if ((string)hoverTab.Tag != filter)
        {
            hoverTab.ClearValue(BackgroundProperty);
            hoverTab.SetResourceReference(ForegroundProperty, "Secondary");
        }
        hoverTab = null;
    }

    private void StartDrag(UIElement source)
    {
        pending?.Cancel();
        CancelSelection();
        mouseDownId = null;
        doubleSelection = null;
        // Keep clipboard text, paths and IDs out of the OLE payload. Only the
        // panel which started a drag has the local selection to act on it.
        try
        {
            var marker = new DataObject();
            marker.SetData("OpenClipboard.InternalMove", "1", false);
            DragDrop.DoDragDrop(source, marker, draggedRows != null ? DragDropEffects.Copy | DragDropEffects.Move : DragDropEffects.Move);
        }
        catch (System.Runtime.InteropServices.COMException) { Notice("拖放未完成，请重试。"); }
        finally
        {
            ResetDrop();
            EndExternal();
            draggedTab = null;
            draggedRows = null;
        }
    }

    private void Nudge(int delta, ScrollViewer? viewer)
    {
        if (delta == 0 || (DateTime.UtcNow - lastDragScroll).TotalMilliseconds < 42) return;
        lastDragScroll = DateTime.UtcNow;
        if (viewer == TabStrip) TabStrip.ScrollToHorizontalOffset(TabStrip.HorizontalOffset + delta);
        else viewer?.ScrollToVerticalOffset(viewer.VerticalOffset + delta);
    }

    private void RowDrag(object sender, MouseEventArgs e)
    {
        if (Busy || writing || e.LeftButton != MouseButtonState.Pressed || mouseDownId == null || !Moved(e.GetPosition(this))) return;
        var row = List.Items.Cast<Row>().FirstOrDefault(r => r.Clip.Id == mouseDownId);
        if (row == null) return;
        draggedRows = doubleSelection ?? SelectionFor(row);
        if (doubleSelection != null && !Multiple)
        {
            List.UnselectAll();
            foreach (var item in List.Items.Cast<Row>().Where(r => draggedRows.Contains(r.Clip.Id))) List.SelectedItems.Add(item);
        }
        e.Handled = true;
        // End WPF's mouse range selection before entering the OLE drag loop.
        // Otherwise the release can select the row underneath the pointer.
        if (List.IsMouseCaptureWithin) Mouse.Capture(null);
        StartDrag(List);
    }

    private void RowDragOver(object sender, DragEventArgs e)
    {
        if (draggedTab != null) { e.Handled = true; e.Effects = DragDropEffects.None; return; }
        if (draggedRows == null) { ExternalHover(e, ActiveGroup, true); return; }
        e.Handled = true;
        e.Effects = CanReorder ? DragDropEffects.Move : DragDropEffects.None;
        if (!CanReorder) return;
        DrawPosition(e);
        double y = e.GetPosition(List).Y;
        Nudge(y < 35 ? -24 : y > List.ActualHeight - 35 ? 24 : 0, Scroller);
    }

    internal static long[] Reorder(long[] source, long[] moving, long? target, bool after)
    {
        if (target != null && moving.Contains(target.Value)) return source;
        var result = source.Except(moving).ToList();
        int insert = target == null ? result.Count : result.IndexOf(target.Value) + (after ? 1 : 0);
        if (insert < 0) return source;
        result.InsertRange(insert, source.Where(moving.Contains));
        return result.ToArray();
    }

    private void RowDrop(object sender, DragEventArgs e)
    {
        if (draggedRows == null && draggedTab == null) { ExternalDrop(e, ActiveGroup, true); return; }
        if (draggedRows == null || !CanReorder || Busy) return;
        e.Handled = true;
        var (hit, after) = DropSide(e);
        var id = (hit?.DataContext as Row)?.Clip.Id;
        var original = List.Items.Cast<Row>().Select(r => r.Clip.Id).ToArray();
        var reordered = Reorder(original, draggedRows, id, after);
        if (reordered.SequenceEqual(original)) return;
        SaveOrder(reordered, draggedRows);
    }

    internal async void SaveOrder(long[] reordered, long[] moved)
    {
        string key = filter;
        // Recycled item containers retain keyboard focus by index. Detach
        // it before replacing the view and reselect by the dragged IDs.
        if (List.IsKeyboardFocusWithin) Search.Focus();
        if (await Update(() => history.SetOrder(key, reordered), moved[0], offset: Scroller?.VerticalOffset, reselect: moved))
            Notice("已更新分组内的顺序");
    }
}
