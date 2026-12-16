using System;
using System.Linq;
using System.Windows.Threading;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    private readonly Func<DateTime> localNow;
    private readonly DispatcherTimer clock = new();
    private DateTime calendarDay;
    private bool timeChanged;

    // There is no need to wake a tray-only process at midnight. A separate
    // database window can still be showing "Today" while history is asleep.
    private void ScheduleCalendar()
    {
        if (exiting || (!IsVisible || HistorySuspended) && database?.IsVisible != true)
        {
            clock.Stop();
            return;
        }
        var now = localNow();
        if (!clock.IsEnabled) calendarDay = now.Date;
        clock.Interval = TimeSpan.FromMilliseconds(Math.Max(100, Math.Min(60000,
            (now.Date.AddDays(1) - now).TotalMilliseconds + 50)));
        clock.Start();
    }

    private void SystemTimeChanged()
    {
        // Clear .NET Framework's local time zone even when no view is open.
        // Rebuild views outside the native message, coalescing notifications.
        TimeZoneInfo.ClearCachedData();
        if (timeChanged || exiting) return;
        timeChanged = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(CheckCalendar));
    }

    internal void CheckCalendar()
    {
        if (exiting) return;
        var day = localNow().Date;
        bool changed = timeChanged || calendarDay != day;
        calendarDay = day;
        ScheduleCalendar();
        if (!changed) return;
        // Rebinding a list in the middle of an OLE drag or a batch paste
        // cancels it. Refresh immediately after that transaction instead.
        if (clock.IsEnabled && (writing || draggedRows != null || draggedTab != null))
        {
            timeChanged = true;
            clock.Interval = TimeSpan.FromSeconds(1);
            return;
        }
        timeChanged = false;
        countWork?.Cancel();
        countedItems = null;
        if (database?.IsVisible == true) database.Update(items, groups);
        foreach (var preview in previews.Values) preview.Detail.RefreshTime();
        if (Page.Content is DetailPage detail) detail.RefreshTime();
        if (!IsVisible || HistorySuspended) return;
        // Relative filters can remove the currently selected items. Never
        // carry a pending Enter or digit over to a different result set.
        CancelSelection();
        if (loading || List.Items.Count == 0 || resumingView != null) Refresh();
        else Refresh(SelectedId, OrderedSelection().Select(row => row.Clip.Id).ToArray(), holdViewport: true);
    }
}
