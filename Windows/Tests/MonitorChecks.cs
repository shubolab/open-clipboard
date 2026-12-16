using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Interop;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckWatch(string folder)
    {
        var watch = new ClipboardWatch(true, uint.MaxValue);
        Check(watch.Milliseconds == 0 && !watch.Observe(uint.MaxValue), "no timer or startup capture");
        Check(watch.Observe(0) && !watch.Observe(0, true), "sequence wrap and duplicate timer");
        watch.Configure(WatchMode.Adaptive, false, 1);
        Check(watch.Milliseconds == 200 && watch.Observe(1), "changing speed preserves pending notification");
        for (int i = 0; i < 24; ++i)
        {
            watch.Observe(1);
            watch.Configure(WatchMode.Adaptive, false, 1);
            watch.Observe(1, true);
        }
        Check(watch.Milliseconds == 200, "duplicate Windows messages do not advance idle timer");
        Check(!watch.Observe(1, true) && watch.Milliseconds == 400, "idle after 25 timer ticks");
        Check(watch.Observe(2) && watch.Milliseconds == 200, "notification restores fast rate");
        watch.Configure(WatchMode.Adaptive, true, 2);
        Check(watch.Milliseconds == 0 && !watch.Observe(3), "pause stops timer and ignores messages");
        watch.Configure(WatchMode.Adaptive, false, 4);
        Check(!watch.Observe(4) && watch.Observe(5, true) && !watch.Observe(5), "resume skips stale copy");
        foreach (var (mode, interval) in new[] { (WatchMode.TenthSecond, 100), (WatchMode.HalfSecond, 500),
            (WatchMode.Second, 1000), (WatchMode.Notifications, 0) })
        {
            watch.Configure(mode, false, 5);
            Check(watch.Milliseconds == interval, "fixed interval " + mode);
        }
        using (var store = new History(folder))
        {
            Check(store.Settings.Watch == WatchMode.Notifications, "default uses only notifications");
            store.Save(new Preferences { Watch = WatchMode.Adaptive });
        }
        using var reopened = new History(folder);
        Check(reopened.Settings.Watch == WatchMode.Adaptive, "encrypted watch option survives relaunch");
        var invalid = new Preferences { Watch = (WatchMode)(-1) };
        invalid.Validate();
        Check(invalid.Watch == WatchMode.Notifications, "unknown watch mode fails back to native");
    }

    private static void CheckFallbackWatch(SerialWorker worker)
    {
        Clipboard.SetText("startup content");
        using var store = History.Demo([]);
        store.Save(new Preferences());
        var panel = new MainWindow(store, worker);
        var desktop = panel.AttachClipboard(listen: false);
        int changes = 0;
        desktop.Changed += _ => ++changes;
        void Save(WatchMode mode, bool paused = false)
        {
            var next = store.Settings.Clone();
            next.Watch = mode;
            next.Paused = paused;
            var saved = panel.SavePreferences(next);
            WaitFor(() => saved.IsCompleted && saved.Result, "apply watch option");
        }
        void Drain()
        {
            Pump();
            worker.Run(() => true).Wait();
            Pump();
        }
        try
        {
            panel.Open();
            Pump();
            Check(!desktop.Watch.Registered && desktop.Watch.Milliseconds == 500 && store.Items.Length == 0,
                "listener registration failure falls back with no startup import");
            panel.Settings();
            var settings = (SettingsPage)panel.Page.Content;
            settings.SelectSection(SettingsSection.Privacy);
            Check(settings.IntervalNote.Text.Contains("0.5 秒") && settings.IntervalNote.Text.Contains("不可用"),
                "settings explain fallback");
            panel.ShowHistory();
            Clipboard.SetText("first timer capture");
            WaitFor(() => panel.List.Items.Count == 1 && changes == 1, "timer captures with no WM_CLIPBOARDUPDATE");
            Save(WatchMode.TenthSecond);
            Check(desktop.Watch.Milliseconds == 100, "apply timer immediately");
            var hwnd = new WindowInteropHelper(panel).Handle;
            Clipboard.SetText("WM before timer");
            SendMessage(hwnd, 0x031D, IntPtr.Zero, IntPtr.Zero);
            panel.SaveCurrent();
            desktop.CheckNow(true);
            Drain();
            Check(store.Items.Length == 2 && store.Usage.Added == 2 && changes == 2,
                "manual save joins capture already dispatched by notification");
            Clipboard.SetText("manual first");
            panel.SaveCurrent();
            panel.SaveCurrent();
            SendMessage(hwnd, 0x031D, IntPtr.Zero, IntPtr.Zero);
            Drain();
            Check(store.Items.Length == 3 && changes == 2 && store.Usage.Added == 3, "manual save acknowledges same update");
            Save(WatchMode.TenthSecond, true);
            Clipboard.SetText("private during pause");
            SendMessage(hwnd, 0x031D, IntPtr.Zero, IntPtr.Zero);
            Clipboard.SetText("also private");
            Save(WatchMode.Second);
            desktop.CheckNow(true);
            SendMessage(hwnd, 0x031D, IntPtr.Zero, IntPtr.Zero);
            Drain();
            Check(store.Items.Length == 3 && changes == 2 && desktop.Watch.Milliseconds == 1000, "no replay on resume");
            Clipboard.SetText("fast copy before next tick");
            var shortcut = panel.QuickPaste();
            WaitFor(() => shortcut.IsCompleted && !shortcut.IsFaulted, "immediate shortcut under timer fallback");
            Drain();
            Check(Clipboard.GetText() == "fast copy before next tick" && store.Items[0].Text == Clipboard.GetText() &&
                store.Usage.Copies == 1, "quick paste joins the pending capture before writing");
            desktop.CheckNow(true);
            Drain();
            Check(store.Items.Length == 4 && store.Items.All(c => !c.Text.Contains("private")), "no recapture of own write");
        }
        finally { panel.Disconnect(); panel.Close(); Pump(); }
    }
}
