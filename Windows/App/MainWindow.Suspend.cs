using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    // Minimizing a window keeps the current browsing session even when
    // "reopen after a copy" normally starts over. Only remember identifiers
    // and view coordinates. Never retain rows, bitmaps or a paste target.
    private sealed class SuspendedView(ViewState view, DetailPage.ReadingPosition? reader,
        long? top, double inset, bool focusList, bool unselected)
    {
        internal ViewState View { get; } = view;
        internal DetailPage.ReadingPosition? Reader { get; } = reader;
        internal long? Top { get; } = top;
        internal double Inset { get; } = inset;
        internal bool FocusList { get; } = focusList;
        internal bool Unselected { get; } = unselected;
    }

    private SuspendedView? suspended, resumingView;
    private bool maximizedBeforeMinimize;
    internal bool HistorySuspended => suspended != null;

    private void StateChangedByUser()
    {
        if (!switchingMode && IsVisible && !exiting)
        {
            if (WindowState == WindowState.Minimized) SuspendHistory();
            else
            {
                maximizedBeforeMinimize = WindowState == WindowState.Maximized;
                ResumeHistory();
            }
        }
        UpdateFrame();
    }

    private SuspendedView CaptureView()
    {
        var view = CurrentViewState(null);
        long? top = null;
        double inset = 0;
        if (view.Offset > 0 && List.Items.Count > 0 && Scroller is { } scroll)
        {
            int columns = CurrentView == Core.ViewMode.Grid ? GridColumns : 1;
            double pitch = scroll.ExtentHeight / Math.Ceiling(List.Items.Count / (double)columns);
            if (pitch > 0 && !double.IsInfinity(pitch))
            {
                int line = (int)(view.Offset / pitch);
                if (line * columns < List.Items.Count)
                {
                    top = ((Row)List.Items[line * columns]).Clip.Id;
                    inset = view.Offset - line * pitch;
                }
            }
        }
        var reader = Page.Content is DetailPage { CanUnload: true } detail && !choosingFile
            ? new DetailPage.ReadingPosition(detail) : null;
        // WM_KILLFOCUS may run before the window state notification.
        var focus = FocusManager.GetFocusedElement(this);
        bool list = List.IsKeyboardFocusWithin || focus == List ||
            focus is ListBoxItem cell && ItemsControl.ItemsControlFromItemContainer(cell) == List;
        return new SuspendedView(view, reader, top, inset, list,
            !loading && List.Items.Count > 0 && List.SelectedItems.Count == 0);
    }

    private void SuspendHistory()
    {
        if (!standalone || HistorySuspended || exiting) return;
        returnTarget = null;
        suspended = resumingView ?? CaptureView();
        resumingView = null;
        ScheduleCalendar();
        follow.Stop();
        if (suspended.Reader != null && Page.Content is DetailPage { CanUnload: true } old)
        {
            ShowPage(null, history.IsDemo ? Words.Demo : "Open Clipboard");
            old.ReleasePreview();
        }
        ReleaseResults();
    }

    private void ReleaseResults()
    {
        FitQuickList();
        Targets.Cancel(this);
        pending?.Cancel();
        CancelSelection();
        countWork?.Cancel();
        countedItems = null;
        mouseDownId = null;
        doubleSelection = null;
        ++request;
        searchToken?.Cancel();
        loading = false;
        // WPF retains logical focus on a minimized window even after the
        // visual is removed. Do not leave it on the old reader or ListBoxItem.
        if (Page.Content == null) FocusManager.SetFocusedElement(this, null);
        CardThumbnails.Clear();
        foreach (Row row in List.Items) row.ReleaseThumbnail();
        List.ItemsSource = null;
        Empty.Visibility = Visibility.Collapsed;
        // Clip metadata remains live for capture and quick paste. Weak keys
        // alone cannot evict decoded rich text while those clips are live.
        styles = new();
        UpdateActivity();
    }

    private void ResumeHistory()
    {
        if (suspended is not { } saved || !IsVisible || exiting) return;
        suspended = null;
        ScheduleCalendar();
        filter = ResumeGroup(saved.View.Section);
        if (filter == saved.View.Section && Search.Text == saved.View.Search) resumingView = saved;
        Refresh();
    }

    private void RestoreSuspendedRows(Row[] rows, SuspendedView saved, int version)
    {
        // If a copy or another window removed selected records, retain
        // surviving IDs but never execute a queued confirmation on a subset.
        var view = saved.View;
        var ids = view.Ids.Intersect(rows.Select(r => r.Clip.Id)).ToArray();
        bool changed = ids.Length != view.Ids.Length;
        if (changed)
        {
            CancelSelection();
            Notice(Words.CheckSelection);
        }
        if (ids.Length == 0 && (changed || saved.Unselected)) List.UnselectAll();
        else RestoreRows(rows, ids.Length == 0 ? null : ids[0], ids, view.Reverse);

        double offset = view.Offset;
        List.UpdateLayout();
        if (saved.Top is long top && Scroller is { } scroll)
        {
            int index = Array.FindIndex(rows, r => r.Clip.Id == top);
            int columns = CurrentView == Core.ViewMode.Grid ? GridColumns : 1;
            if (index >= 0 && scroll.ExtentHeight > 0)
                offset = index / columns * (scroll.ExtentHeight / Math.Ceiling(rows.Length / (double)columns)) + saved.Inset;
        }
        RestoreOffset(offset, version);
        if (Page.Content != null || version != request) return;
        if (saved.Reader is { } reader)
        {
            Row? row = Array.Find(rows, r => r.Clip.Id == reader.Id && r.Clip.Digest == reader.Digest);
            if (row != null) Detail(row, false, reader);
            else
            {
                CancelSelection();
                Notice(Words.PreviewChanged);
            }
        }
        else if (IsActive || Keyboard.FocusedElement == null)
        {
            if (saved.FocusList && rows.Length > 0) List.Focus();
            else Search.Focus();
        }
    }
}
