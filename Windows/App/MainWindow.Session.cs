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
    private bool restoring;
    private WindowLayout layout;
    private bool standalone, switchingMode;
    private string StartGroup => prior == null
        ? layout.InitialGroup(groups, preferences.Resume, revision > 0) : groups[0].Key;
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
        RememberLayout(layout.Resized(PanelPlacement.Device(handle), standalone, ActualWidth, ActualHeight));
    }

    private void RememberView(long[]? confirmed)
    {
        var ids = confirmed ?? (loading ? [] : OrderedSelection().Select(r => r.Clip.Id).ToArray());
        prior = new ViewState(filter, Search.Text, ids, loading ? 0 : Scroller?.VerticalOffset ?? 0, revision, lead < anchor);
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
            filter = groups.Any(g => g.Key == saved.Section) ? saved.Section : groups[0].Key;
            Search.Text = saved.Search;
        }
        finally { restoring = false; }
        Refresh(saved.Ids.Length == 0 ? null : saved.Ids[0], saved.Ids, saved.Offset, saved.Reverse);
    }

    private void RestoreOffset(double offset, int version)
    {
        var viewer = Scroller;
        if (viewer == null || !IsVisible || version != request || offset < 0) return;
        List.UpdateLayout();
        viewer.ScrollToVerticalOffset(Math.Min(viewer.ScrollableHeight, offset));
    }
}
