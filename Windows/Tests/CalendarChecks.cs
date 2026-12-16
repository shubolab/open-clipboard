using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckCalendar(SerialWorker worker)
    {
        var date = new DateTime(2026, 5, 11, 16, 30, 0, DateTimeKind.Local);
        var now = date;
        using var store = History.Demo(Enumerable.Range(0, 40).Select(i =>
            new Entry(Text($"日历 {i}").Item.With(time: date.AddMinutes(-i).ToUniversalTime()))));
        var rolling = new ClipGroup("过去一天", [new(RuleField.PastDays, "1")]);
        store.SaveGroup(rolling);
        var until = date.AddMinutes(-39).ToUniversalTime().AddDays(1);
        Check(MainWindow.NextExpiry(store.Items, store.Groups, date.ToUniversalTime()) == until.Ticks + 1 &&
            MainWindow.NextExpiry(store.Items, store.Groups, until) == until.Ticks + 1 &&
            MainWindow.NextExpiry(store.Items, store.Groups, until.AddTicks(1)) == until.AddMinutes(1).Ticks + 1 &&
            MainWindow.NextExpiry(store.Items, store.Groups, until.AddHours(1)) == long.MaxValue,
            "first elapsed interval is inclusive, then moves forward to the next clip");
        var panel = new MainWindow(store, worker, localNow: () => now)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -21800, Top = -21700,
            ShowActivated = false, ShowInTaskbar = false, Width = 785, Height = 518
        };
        panel.AttachClipboard(false);
        var handle = new WindowInteropHelper(panel).Handle;
        void Signal() => SendMessage(handle, 0x001E, IntPtr.Zero, IntPtr.Zero);
        Signal();
        Pump();
        Check(panel.List.ItemsSource == null, "clock broadcast leaves the hidden panel idle");
        panel.Show();
        Pump();
        panel.SidebarButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        string Count(string key = "Today")
        {
            var tab = panel.SideTabs.Children.Cast<Button>().Single(b => (string)b.Tag == key);
            return ((TextBlock)((DockPanel)tab.Content).Children[1]).Text;
        }
        WaitFor(() => panel.Sidebar.IsVisible && Count() == "40", "initial day totals");
        panel.Search.Text = "日历";
        panel.MoveSelection(25, false);
        panel.MoveSelection(-1, true);
        Pump();
        var scroll = (ScrollViewer)panel.List.Template.FindName("ListScroll", panel.List);
        Row First() => (Row)panel.List.Items[0];
        var first = First();
        var offset = scroll.VerticalOffset;
        var ids = panel.SelectionFor((Row)panel.List.SelectedItem);
        Check(first.When == "16:30" && offset > 0 && ids.Length == 2, "initial time and range");
        panel.CheckCalendar();
        Check(First() == first, "no polling query on a normal minute");
        now = date.AddDays(1);
        panel.CheckCalendar();
        WaitFor(() => Count() == "0" && First().When == "昨天 16:30", "midnight invalidates both dates and counts");
        Check(panel.Search.Text == "日历" && Math.Abs(scroll.VerticalOffset - offset) < 1 &&
            ids.SequenceEqual(panel.SelectionFor((Row)panel.List.SelectedItem)), "day rollover preserves viewport and selection");
        panel.MoveSelection(-1, true);
        Check(panel.List.SelectedItems.Count == 3, "preserve reverse anchor at midnight");
        var keep = First();
        WaitFor(() => Count(rolling.Key) == "1", "rolling sidebar uses the time, not the start of the day");
        now = now.AddSeconds(1);
        panel.CheckCalendar();
        WaitFor(() => Count(rolling.Key) == "0", "rolling count expires on a visible nonrolling group");
        Check(First() == keep && panel.List.SelectedItems.Count == 3, "an unrelated expiry keeps visible rows and selection");
        now = until.AddMinutes(37).ToLocalTime();
        Signal();
        WaitFor(() => Count(rolling.Key) == "3", "rolling group after clock correction");
        panel.ChangeFilter(rolling.Key);
        Check(panel.List.Items.Count == 3, "rolling group at the inclusive edge");
        now = now.AddSeconds(2);
        panel.CheckCalendar();
        WaitFor(() => panel.List.Items.Count == 2 && Count(rolling.Key) == "2", "rolling results and sidebar expire together");
        panel.ChangeFilter("All");

        // An offset can change while the local date does not.
        first = First();
        var zone = TimeZoneInfo.Local;
        Signal();
        Signal();
        WaitFor(() => First() != first && Count() == "0", "same-date WM_TIMECHANGE invalidates cached rows");
        Check(!ReferenceEquals(zone, TimeZoneInfo.Local), "invalidate cached local time zone in this process");
        panel.ChangeFilter("Today");
        Check(panel.List.Items.Count == 0, "empty relative group");
        now = date;
        Signal();
        WaitFor(() => panel.List.Items.Count == 40 && Count() == "40", "clock correction re-evaluates current filter");
        panel.Detail(First(), false);
        var preview = (DetailPage)panel.Page.Content;
        preview.When.Text = "old time";
        Signal();
        WaitFor(() => preview.When.Text.EndsWith("16:30:00"), "update preview timestamp in place");
        Check(panel.Page.Content == preview, "clock does not replace the reader");
        panel.ShowHistory();
        panel.ChangeFilter("All");
        panel.WindowMode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        panel.WindowState = WindowState.Minimized;
        Pump();
        now = date.AddDays(2);
        Signal();
        Pump();
        Check(panel.HistorySuspended && panel.List.ItemsSource == null, "do not wake minimized history on zone change");
        panel.WindowState = WindowState.Normal;
        WaitFor(() => panel.List.Items.Count == 40 && First().When == "5 月 11 日", "restore using current date");
        panel.Hide();
        panel.Disconnect();
        panel.Close();
    }
}
