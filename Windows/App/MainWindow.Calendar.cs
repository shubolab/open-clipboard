using System;
using System.Linq;
using System.Windows.Threading;
using OpenClipboard.Core;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    private readonly Func<DateTime> localNow;
    private readonly DispatcherTimer clock = new();
    private DateTime calendarDay;
    private bool timeChanged;
    private long nextExpiry = long.MaxValue;

    // History snapshots are sorted by UTC capture time, newest first. Find
    // the last member still inside each rolling interval without rescanning
    // or loading any payloads. The lower boundary itself is included.
    internal static long NextExpiry(Clip[] snapshot, ClipGroup[] plan, DateTime utc)
    {
        if (snapshot.Length == 0) return long.MaxValue;
        long next = long.MaxValue;
        foreach (var group in plan)
        foreach (var rule in group.Rules)
        {
            if (rule.Field != RuleField.PastDays || !rule.Days(out int days)) continue;
            long age = days * TimeSpan.TicksPerDay;
            long cutoff = utc.Ticks - age;
            int lo = 0, hi = snapshot.Length;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (snapshot[mid].CopiedUtc.Ticks >= cutoff) lo = mid + 1;
                else hi = mid;
            }
            if (lo != 0) next = Math.Min(next, snapshot[lo - 1].CopiedUtc.Ticks + age + 1);
        }
        return next;
    }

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
        if (!clock.IsEnabled)
        {
            calendarDay = now.Date;
            countedItems = null;
        }
        var utc = now.ToUniversalTime();
        nextExpiry = NextExpiry(items, groups, utc);
        double untilExpiry = (nextExpiry - utc.Ticks) / (double)TimeSpan.TicksPerMillisecond;
        double untilMidnight = (now.Date.AddDays(1) - now).TotalMilliseconds;
        clock.Interval = TimeSpan.FromMilliseconds(Math.Max(100, Math.Min(60000, Math.Min(untilExpiry, untilMidnight) + 50)));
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
        var now = localNow();
        var day = now.Date;
        bool changed = timeChanged || calendarDay != day;
        bool expired = now.ToUniversalTime().Ticks >= nextExpiry;
        calendarDay = day;
        ScheduleCalendar();
        if (!changed && !expired) return;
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
        if (database?.IsVisible == true && (changed || database.Rolling)) database.Update(items, groups);
        if (changed)
        {
            foreach (var preview in previews.Values) preview.Detail.RefreshTime();
            if (Page.Content is DetailPage detail) detail.RefreshTime();
        }
        if (!IsVisible || HistorySuspended) return;
        if (!changed && !ActiveGroup.Rolling) { CountSidebar(); return; }
        // Relative filters can remove the currently selected items. Never
        // carry a pending Enter or digit over to a different result set.
        CancelSelection();
        if (loading || List.Items.Count == 0 || resumingView != null) Refresh();
        else Refresh(SelectedId, OrderedSelection().Select(row => row.Clip.Id).ToArray(), holdViewport: true);
    }
}
