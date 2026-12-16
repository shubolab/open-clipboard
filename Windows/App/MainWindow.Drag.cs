using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    private Point dragStart;
    private string? draggedTab;
    private long[]? draggedRows;
    private int mouseGesture;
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
            if (draggedRows != null) e.Effects = group.CanAdd ? DragDropEffects.Copy : DragDropEffects.None;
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

    private async void StartDrag(UIElement source, Row? row = null)
    {
        pending?.Cancel();
        CancelSelection();
        mouseDownId = null;
        doubleSelection = null;
        try
        {
            if (row != null && draggedRows is { } ids)
            {
                var snapshot = items;
                var wanted = new System.Collections.Generic.HashSet<long>(ids);
                var selected = List.Items.Cast<Row>().Where(r => wanted.Contains(r.Clip.Id)).Select(r => r.Clip).ToArray();
                if (!selected.Select(c => c.Id).SequenceEqual(ids)) { Notice("选区已变化，请重新选择。"); return; }
                if (DragData.Supports(selected))
                {
                    int gesture = mouseGesture;
                    bool Valid()
                    {
                        if (exiting || gesture != mouseGesture || draggedRows != ids || !IsVisible || Page.Content != null) return false;
                        if (snapshot == items) return true;
                        var now = items.ToDictionary(c => c.Id);
                        if (selected.Any(clip => !now.TryGetValue(clip.Id, out var item) || clip.Digest != item.Digest)) return false;
                        snapshot = items;
                        return true;
                    }

                    bool plain = preferences.PlainText;
                    byte[] AttachmentBytes(Clip attachment, DragPart part) =>
                        worker.Run(() => DragData.ReadAttachment(history, attachment, part)).GetAwaiter().GetResult();
                    bool needsRead = selected.All(c => c.Editable) &&
                        (selected.Any(c => plain ? c.NeedsBookmarkIndex : c.HasFormatting) ||
                         selected.Sum(c => c.Text.Length + 2L) > Core.Clip.MaxText ||
                         plain && selected.Any(c => c.Bookmarks.Length > 1));
                    using var data = needsRead
                        ? await worker.Run(() => DragData.Prepare(history, selected, plain, Valid, AttachmentBytes))
                        : DragData.FromSnapshot(selected, plain, Valid, AttachmentBytes);
                    if (!Valid() || needsRead && Mouse.LeftButton != MouseButtonState.Pressed) return;
                    using var cue = new DragCue(Surface, row, ids.Length, plain);
                    NativeDrag.Copy(data, Valid, cue.Position);
                    if (data.Invalidated || !Valid()) Notice("选区已变化或无法读取，请重试。");
                    return;
                }
                Notice("此选区仅支持面板内拖动。可分批拖出同类记录。");
            }

            // Groups and mixed selections stay inside this panel. No record
            // identifiers, text or file paths are published in the marker.
            var marker = new DataObject();
            marker.SetData("OpenClipboard.InternalMove", "1", false);
            if (row != null && draggedRows != null)
            {
                using var cue = new DragCue(Surface, row, draggedRows.Length, false);
                void Feedback(object sender, GiveFeedbackEventArgs e) => cue.Position((e.Effects & DragDropEffects.Copy) != 0);
                source.GiveFeedback += Feedback;
                try { DragDrop.DoDragDrop(source, marker, DragDropEffects.Copy); }
                finally { source.GiveFeedback -= Feedback; }
            }
            else DragDrop.DoDragDrop(source, marker, DragDropEffects.Move);
        }
        catch (System.Runtime.InteropServices.COMException) { Notice("拖放未完成，请重试。"); }
        catch (Exception error) { ShowFailure(error); }
        finally
        {
            ResetDrop();
            EndExternal();
            draggedTab = null;
            draggedRows = null;
            if (transient && !Topmost && !IsActive && !exiting && IsVisible && Page.Content == null) Dismiss();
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
        if (Busy || writing || draggedRows != null || draggedTab != null || e.LeftButton != MouseButtonState.Pressed || mouseDownId == null || !Moved(e.GetPosition(this))) return;
        var row = List.Items.Cast<Row>().FirstOrDefault(r => r.Clip.Id == mouseDownId);
        if (row == null) return;
        draggedRows = doubleSelection ?? SelectionFor(row);
        if (doubleSelection != null && !Multiple)
        {
            var ids = new System.Collections.Generic.HashSet<long>(draggedRows);
            var members = List.Items.Cast<Row>().Where(r => ids.Contains(r.Clip.Id)).ToArray();
            if (members.Length != ids.Count || !List.SelectRows(members))
            {
                draggedRows = null;
                Notice("选区已变化，请重新选择。");
                return;
            }
        }
        e.Handled = true;
        // End WPF's mouse range selection before entering the OLE drag loop.
        // Otherwise the release can select the row underneath the pointer.
        if (List.IsMouseCaptureWithin) Mouse.Capture(null);
        StartDrag(List, row);
    }

    private void RowDragOver(object sender, DragEventArgs e)
    {
        if (draggedTab != null) { e.Handled = true; e.Effects = DragDropEffects.None; return; }
        if (draggedRows == null) { ExternalHover(e, ActiveGroup, true); return; }
        e.Handled = true;
        e.Effects = CanReorder ? DragDropEffects.Copy : DragDropEffects.None;
        if (!CanReorder) return;
        DrawPosition(e);
        double y = e.GetPosition(List).Y;
        Nudge(y < 35 ? -24 : y > List.ActualHeight - 35 ? 24 : 0, Scroller);
    }

    internal static long[] Reorder(long[] source, long[] moving, long? target, bool after)
    {
        var ids = new System.Collections.Generic.HashSet<long>(moving);
        if (target != null && ids.Contains(target.Value)) return source;
        var result = source.Where(id => !ids.Contains(id)).ToList();
        int insert = target == null ? result.Count : result.IndexOf(target.Value) + (after ? 1 : 0);
        if (insert < 0) return source;
        result.InsertRange(insert, source.Where(ids.Contains));
        return result.ToArray();
    }

    private void RowDrop(object sender, DragEventArgs e)
    {
        if (draggedRows == null && draggedTab == null) { ExternalDrop(e, ActiveGroup, true); return; }
        if (draggedRows == null || !CanReorder || Busy) return;
        e.Handled = true;
        e.Effects = DragDropEffects.Copy;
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
