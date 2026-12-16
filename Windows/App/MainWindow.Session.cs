using System;
using System.Linq;
using System.Windows.Controls;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    // Search text is intentionally session-only. No row, bitmap, window
    // handle or paste target is retained by the snapshot.
    private sealed class ViewState(string filter, string search, long[] ids, double offset, long revision, bool reverse)
    {
        public string Section { get; } = filter;
        public string Search { get; } = search;
        public long[] Ids { get; } = ids;
        public double Offset { get; } = offset;
        public long Revision { get; } = revision;
        public bool Reverse { get; } = reverse;
    }

    private ViewState? prior;
    private long revision;
    private bool restoring, linkedSearch;
    private WindowLayout layout;
    private bool standalone, switchingMode;
    private int anchoredRequest;
    private string StartGroup => prior == null
        ? layout.InitialGroup(visibleGroups, preferences.Resume, revision > 0) : visibleGroups[0].Key;
    private ScrollViewer? Scroller => List.Template?.FindName("ListScroll", List) as ScrollViewer;

    private async void RememberLayout(WindowLayout next)
    {
        if (exiting || next == layout) return;
        layout = next;
        try { await worker.Run(() => { history.SaveLayout(next); return true; }); }
        catch (Exception error) { ShowFailure(error); }
    }

    private void SaveWindowSize()
    {
        if (!IsVisible || switchingMode || WindowState != System.Windows.WindowState.Normal) return;
        readerAnchor = null;
        var sized = layout.Resized(PanelPlacement.Device(handle), standalone, ActualWidth, ActualHeight);
        RememberLayout(PanelPlacement.Remember(handle, sized, standalone));
    }

    private void SaveWindowOrigin()
    {
        if (!IsVisible || switchingMode || WindowState != System.Windows.WindowState.Normal) return;
        if (readerAnchor != null) readerAnchor.Moved = true;
        RememberLayout(PanelPlacement.Remember(handle, layout, standalone));
    }

    // A link is a navigation request only. Never trigger a paste, inherit a
    // caller's paste target or replace an editor with uncommitted changes.
    internal void OpenLink(ClipLink link)
    {
        if (exiting || history.IsDemo != link.Demo) return;
        if (choosingFile || inEditor || menuOpen || Page.Content is ExcludedAppsPage { Dirty: true }
            or ShortcutPage { Recording: true } || draggedRows != null || draggedTab != null)
        {
            if (IsVisible) Notice(Words.FinishBeforeLink);
            return;
        }
        pending?.Cancel();
        CancelSelection();
        if (Page.Content != null) ShowHistory();
        Open(link: link);
    }

    private void SelectLinked(ClipLink link)
    {
        RevealAll();
        prior = null;
        resumingView = null;
        restoring = true;
        try
        {
            filter = Filter.All;
            Search.Text = link.Query;
            linkedSearch = true;
        }
        finally { restoring = false; }
        Refresh(link.Id, [link.Id]);
    }

    private void RememberView(long[]? confirmed)
    {
        if (linkedSearch)
        {
            prior = new ViewState(Filter.All, "", [], 0, revision, false);
            return;
        }
        prior = suspended?.View ?? resumingView?.View ?? CurrentViewState(confirmed);
    }

    private ViewState CurrentViewState(long[]? confirmed)
    {
        var ids = confirmed ?? (loading ? [] : OrderedSelection().Select(r => r.Clip.Id).ToArray());
        return new ViewState(filter, Search.Text, ids, loading ? 0 : Scroller?.VerticalOffset ?? 0, revision, List.SelectionLead < anchor);
    }

    private ViewState? ResumableView =>
        preferences.Resume == ResumeMode.Reset ||
        preferences.Resume == ResumeMode.UnlessCopied && prior?.Revision != revision ? null : prior;

    private void Reopen()
    {
        var saved = ResumableView;
        var initial = StartGroup;
        prior = null;
        if (saved == null)
        {
            ResetView(initial);
            return;
        }
        restoring = true;
        try
        {
            filter = ResumeGroup(saved.Section);
            Search.Text = saved.Search;
        }
        finally { restoring = false; }
        Refresh(saved.Ids.Length == 0 ? null : saved.Ids[0], saved.Ids, saved.Offset, saved.Reverse);
    }

    private string ResumeGroup(string key) =>
        visibleGroups.Any(g => g.Key == key) ? key : visibleGroups[0].Key;

    private void RestoreOffset(double offset, int version)
    {
        var viewer = Scroller;
        if (viewer == null || !IsVisible || version != request || offset < 0) return;
        List.UpdateLayout();
        viewer.ScrollToVerticalOffset(Math.Min(viewer.ScrollableHeight, offset));
    }

    private void RefreshAfterCopy()
    {
        // A running search can still be showing the *previous* query. Only
        // carry its rows across if they already belong to this pinned view.
        bool current = !loading || anchoredRequest == request;
        if (!Topmost || !current || List.Items.Count == 0)
        {
            Refresh(!current || !Multiple && List.SelectedIndex <= 0 ? null : SelectedId);
            return;
        }
        var ids = OrderedSelection().Select(row => row.Clip.Id).ToArray();
        Refresh(SelectedId, ids, holdViewport: true);
    }

    // WPF scrolls the list in pixels. Derive the pitch from the old extent
    // instead of hard-coding either list's template height. A re-copied row
    // is a new Clip instance and cannot pull the rest of the viewport with it.
    private double OffsetAfterCopy(Row[] rows)
    {
        var view = Scroller;
        if (view == null || view.VerticalOffset <= 0 || List.Items.Count == 0) return 0;
        int columns = CurrentView == ViewMode.Grid ? GridColumns : 1;
        double pitch = view.ExtentHeight / Math.Ceiling(List.Items.Count / (double)columns);
        if (!(pitch > 0) || double.IsInfinity(pitch)) return view.VerticalOffset;
        int first = (int)(view.VerticalOffset / pitch) * columns;
        int end = Math.Min(List.Items.Count, (int)Math.Ceiling((view.VerticalOffset + view.ViewportHeight) / pitch) * columns);
        for (int i = first; i < end; ++i)
        {
            var item = ((Row)List.Items[i]).Clip;
            int index = Array.FindIndex(rows, row => row.Clip == item);
            if (index >= 0) return Math.Max(0, view.VerticalOffset + (index / columns - i / columns) * pitch);
        }
        return view.VerticalOffset;
    }
}
