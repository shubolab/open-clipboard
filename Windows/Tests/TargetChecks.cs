using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckTargetOpener(string folder, SerialWorker worker)
    {
        // No contact with a real browser or network drive. Block only the
        // validation step, while the actual panel continues processing input.
        var explorer = Exports.Prepare(folder, true, false);
        Check(explorer.FileName.EndsWith(@"\explorer.exe") && !explorer.UseShellExecute &&
            explorer.Arguments == "/select,\"" + folder + "\"", "Explorer selects the exact quoted folder");
        var browser = Exports.Prepare("https://example.org/湖%20畔?x=1#view", false, false);
        Check(browser.UseShellExecute && browser.FileName == "https://example.org/%E6%B9%96%20%E7%95%94?x=1#view" &&
            browser.Arguments == "", "browser URL stays one URI");
        foreach (string other in new[] { "file:///C:/test", "javascript:confirm(0)", "ftp://example.org" })
        {
            bool refused = false;
            try { Exports.Prepare(other, false, false); }
            catch (InvalidOperationException) { refused = true; }
            Check(refused, "invalid scheme refused before handoff");
        }

        const string a = @"C:\合影 一.jpg", b = @"C:\合影 二.png", site = "https://example.org/page";
        using var history = History.Demo([new Entry(Clip.FromFiles([a], "explorer")),
            new Entry(Clip.FromFiles([a, b], "explorer")), Text(site)]);
        using var release = new ManualResetEventSlim();
        var opened = new ConcurrentQueue<string>();
        int entered = 0;
        bool missing = false;
        var opener = new TargetOpener((value, file, edge) =>
        {
            if (file)
            {
                Interlocked.Increment(ref entered);
                if (!release.Wait(6000)) throw new TimeoutException();
                if (missing) throw new InvalidOperationException("无法定位文件，可能已被移动或删除。");
            }
            return new ProcessStartInfo(value);
        }, info => opened.Enqueue(info.FileName));
        var panel = new MainWindow(history, worker, opener)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -24000, Top = -24000, ShowActivated = false, ShowInTaskbar = false
        };
        panel.Show();
        Pump();
        Row Select(int length)
        {
            var row = panel.List.Items.Cast<Row>().Single(r => r.Clip.Kind == Kind.Files && r.Targets!.Count == length);
            panel.List.SelectedItem = row;
            return row;
        }
        Task Start(bool group = false)
        {
            release.Reset();
            var row = Select(group ? 2 : 1);
            if (group) { panel.Detail(row, false); Pump(); }
            int before = Volatile.Read(ref entered);
            var pending = panel.OpenTarget(row, a, true, detail: panel.Page.Content as DetailPage);
            WaitFor(() => Volatile.Read(ref entered) > before, "file probe started off dispatcher");
            return pending;
        }
        void Cancelled(Task pending, string reason)
        {
            release.Set();
            WaitFor(() => pending.IsCompleted, "finished stale probe " + reason);
            pending.GetAwaiter().GetResult();
            Check(opened.IsEmpty && !panel.ToastText.Text.Contains("无法定位文件"), "no late launch or warning after " + reason);
        }

        var first = Start();
        Select(2);
        Select(1);
        Cancelled(first, "switching rows and back");
        var search = Start();
        panel.Search.Text = "合影";
        panel.Search.Clear();
        missing = true;
        Cancelled(search, "editing and clearing search even when the old path fails");
        missing = false;
        var group = Start(true);
        var detail = (DetailPage)panel.Page.Content;
        detail.Flip(1);
        detail.Flip(-1);
        Check(detail.CurrentTarget == a, "group target restored");
        Cancelled(group, "changing file in a group and back");
        var chooser = Start(true);
        ((DetailPage)panel.Page.Content).ChooseTarget();
        Cancelled(chooser, "another target chooser");
        panel.ShowHistory();
        Pump();
        var hidden = Start();
        panel.Hide();
        panel.Show();
        Cancelled(hidden, "hiding and restoring the same panel");
        var slow = Start();
        var link = opener.Open(panel, site, false, false, () => true);
        WaitFor(() => link.IsCompleted, "links do not wait behind slow files");
        Check(opened.TryDequeue(out string? openedLink) && openedLink == site, "replacement request launches once");
        Cancelled(slow, "replacement request");
        var success = Start();
        release.Set();
        WaitFor(() => success.IsCompleted, "current file request completes");
        Check(opened.TryDequeue(out string? path) && path == a && opened.IsEmpty, "only the requested file is revealed");
        missing = true;
        var failure = Start();
        release.Set();
        WaitFor(() => failure.IsCompleted && panel.ToastText.Text.Contains("无法定位文件"), "current error is reported");
        panel.Close();
    }
}
