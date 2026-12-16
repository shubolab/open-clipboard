using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    private readonly Dictionary<long, PinnedPreview> previews = [];
    private Thumb? draggingPreview;
    private DragCue? previewCue;

    private void BindDetach(DetailPage page)
    {
        var thumb = page.DetachHandle;
        thumb.Visibility = Visibility.Visible;
        thumb.DragStarted += StartDetaching;
        thumb.DragDelta += PositionDetachedCard;
        thumb.DragCompleted += DropDetachedCard;
    }

    private bool MayDetach(object handle) =>
        !Busy && !writing && !choosingFile && !exiting && IsVisible && !HistorySuspended &&
        Page.Content is DetailPage { Editing: false, ItemId: not null, Picker: null } page && page.DetachHandle == handle;

    private void StartDetaching(object sender, DragStartedEventArgs e)
    {
        var thumb = (Thumb)sender;
        if (!MayDetach(sender)) { thumb.CancelDrag(); return; }
        draggingPreview = thumb;
    }

    private static bool DraggedEnough(double x, double y) =>
        Math.Abs(x) >= Math.Max(8, SystemParameters.MinimumHorizontalDragDistance) ||
        Math.Abs(y) >= Math.Max(8, SystemParameters.MinimumVerticalDragDistance);

    private void PositionDetachedCard(object sender, DragDeltaEventArgs e)
    {
        if (sender != draggingPreview) return;
        if (!MayDetach(sender) || Page.Content is not DetailPage detail) { CancelPreviewDrag(); return; }
        bool moved = DraggedEnough(e.HorizontalChange, e.VerticalChange);
        if (!moved) { previewCue?.Dispose(); previewCue = null; return; }
        if (previewCue == null)
        {
            var current = items.FirstOrDefault(c => c.Id == detail.ItemId && c.Digest == detail.Digest);
            if (current == null) { CancelPreviewDrag(); return; }
            var row = new Row(current, Results.Terms(Search.Text), DateTime.Now);
            previewCue = new DragCue(Surface, row, 1, false);
            previewCue.Card.Amount.Text = Words.DetachedPreview;
            previewCue.Card.Pill.Visibility = Visibility.Visible;
        }
        previewCue.Position(true);
    }

    private void DropDetachedCard(object sender, DragCompletedEventArgs e)
    {
        if (sender != draggingPreview) return;
        bool drop = !e.Canceled && previewCue != null && MayDetach(sender) &&
            DraggedEnough(e.HorizontalChange, e.VerticalChange);
        draggingPreview = null;
        previewCue?.Dispose();
        previewCue = null;
        if (drop) DetachDetail(System.Windows.Forms.Cursor.Position);
    }

    private void CancelPreviewDrag()
    {
        var drag = draggingPreview;
        draggingPreview = null;
        previewCue?.Dispose();
        previewCue = null;
        if (drag?.IsDragging == true) drag.CancelDrag();
    }

    private void DetachClicked(object sender, RoutedEventArgs e) => DetachDetail();

    private void DetachDetail(System.Drawing.Point? drop = null)
    {
        if (Busy || Page.Content is not DetailPage { Editing: false, ItemId: long id } detail) return;
        var current = items.FirstOrDefault(c => c.Id == id && c.Digest == detail.Digest);
        if (current == null) { Notice(Words.ContentChanged); return; }
        PinPreview(new Row(current, Results.Terms(Search.Text), DateTime.Now), this, detail, drop);
    }

    internal PinnedPreview GetPreview(Row row, DetailPage? from = null)
    {
        var id = row.Clip.Id;
        if (previews.TryGetValue(id, out var existing)) return existing;
        var view = new PinnedPreview(this, row, from);
        view.Closed += (_, _) => previews.Remove(id);
        view.SizeSaved += (width, height) => RememberLayout(layout.WithPreview(width, height));
        previews.Add(id, view);
        return view;
    }

    internal void PinPreview(Row row, Window? origin = null, DetailPage? from = null, System.Drawing.Point? drop = null)
    {
        if (choosingFile || exiting || writing) return;
        if (!items.Any(c => c.Id == row.Clip.Id && c.Digest == row.Clip.Digest))
        {
            if (origin is DatabaseWindow data) data.Notice(Words.ContentChanged);
            else Notice(Words.ContentChanged);
            return;
        }
        pending?.Cancel();
        CancelSelection();
        var view = GetPreview(row, from);
        if (from != null && from == Page.Content) ShowHistory();
        if (view.WindowState == WindowState.Minimized) view.WindowState = WindowState.Normal;
        if (drop is { } point)
            PanelPlacement.PlaceDroppedPreview(new WindowInteropHelper(view).EnsureHandle(), point, layout);
        else if (!view.IsVisible)
        {
            // Deliberately not an owned window. Hiding the floating browser
            // or closing a database view must leave this preview usable.
            var anchor = new WindowInteropHelper(origin ?? this).Handle;
            PanelPlacement.PlacePreview(new WindowInteropHelper(view).EnsureHandle(), anchor, layout, previews.Count - 1);
        }
        if (!view.IsVisible) view.Show();
        view.Activate();
        if (transient && IsVisible && !Topmost && Page.Content == null) Dismiss();
    }

    private void RefreshPreviews()
    {
        if (previews.Count == 0) return;
        var present = items.Where(c => previews.ContainsKey(c.Id)).ToDictionary(c => c.Id);
        foreach (var pair in previews.ToArray())
        {
            present.TryGetValue(pair.Key, out var item);
            pair.Value.Refresh(item);
        }
    }
}
