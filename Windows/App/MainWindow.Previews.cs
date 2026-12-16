using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Interop;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    private readonly Dictionary<long, PinnedPreview> previews = [];

    private void DetachClicked(object sender, RoutedEventArgs e) => DetachDetail();

    private void DetachDetail()
    {
        if (Busy || Page.Content is not DetailPage { Editing: false, ItemId: long id } detail) return;
        var current = items.FirstOrDefault(c => c.Id == id && c.Digest == detail.Digest);
        if (current == null) { Notice("内容已变化，请重新选择。"); return; }
        PinPreview(new Row(current, Results.Terms(Search.Text), DateTime.Now), this, detail);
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

    internal void PinPreview(Row row, Window? origin = null, DetailPage? from = null)
    {
        if (choosingFile || exiting || writing) return;
        if (!items.Any(c => c.Id == row.Clip.Id && c.Digest == row.Clip.Digest))
        {
            if (origin is DatabaseWindow data) data.Notice("内容已变化，请重新选择。");
            else Notice("内容已变化，请重新选择。");
            return;
        }
        pending?.Cancel();
        CancelSelection();
        var view = GetPreview(row, from);
        if (from != null && from == Page.Content) ShowHistory();
        if (!view.IsVisible)
        {
            // Deliberately not an owned window. Hiding the floating browser
            // or closing a database view must leave this preview usable.
            var anchor = new WindowInteropHelper(origin ?? this).Handle;
            PanelPlacement.PlacePreview(new WindowInteropHelper(view).EnsureHandle(), anchor, layout, previews.Count - 1);
            view.Show();
        }
        if (view.WindowState == WindowState.Minimized) view.WindowState = WindowState.Normal;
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
