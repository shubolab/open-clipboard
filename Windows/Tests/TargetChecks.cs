using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckTargetOpener(string folder, SerialWorker worker)
    {
        Directory.CreateDirectory(folder);
        foreach (string name in new[] { @"C:\目录\文本.TXT", @"D:\a b.pdf", @"D:\资料.xlsx", @"D:\图.jpg", @"C:\曲目.mp3" })
            Check(DocumentOpening.ActionFor(name, true) == TargetAction.Document &&
                DocumentOpening.ActionFor(name, true, locate: true) == TargetAction.Locate,
                "separate original and location for " + name);
        foreach (string name in new[] { @"\\share\docs\name.txt", @"\\?\C:\name.txt", @"file:///C:/example.txt",
            @"C:\docs\..\x.txt", @"C:\CON.txt", @"C:\example.txt:stream.txt", @"C:\image.png.", @"C:\document",
            @"C:\doc.pdf.lnk", @"C:\file.url", @"C:\file.scr", @"C:\file.cmd", @"C:\file.exe", @"C:\item.msi",
            @"C:\file.bat", @"C:\file.htm", @"C:\file.js", @"C:\file.ps1", @"C:\file.docm", @"C:\file.svg" })
        {
            Check(DocumentOpening.ActionFor(name, true) == TargetAction.Locate, "location only for " + name);
            Fails<InvalidOperationException>(() => DocumentOpening.Prepare(name, default).GetAwaiter().GetResult(),
                "even direct requests reject unsupported documents");
        }
        string local = Path.Combine(folder, "带 空格 & 逗号, .txt");
        File.WriteAllText(local, "sample");
        var prepared = Task.Run(() => DocumentOpening.Prepare(local, default));
        WaitFor(() => prepared.IsCompleted, "broker reads a temporary file with a Unicode path");
        Check(prepared.GetAwaiter().GetResult() != null, "prepare storage file without launching it");
        Fails<OperationCanceledException>(() => DocumentOpening.Prepare(local, new CancellationToken(true)).GetAwaiter().GetResult(),
            "cancelled requests never access the original");
        Fails<InvalidOperationException>(() => Task.Run(() => DocumentOpening.Prepare(local + ".txt", default))
            .GetAwaiter().GetResult(), "report a missing file before launch");
        Check(DocumentOpening.Association(@"C:\file.lnk", true) == null &&
            DocumentOpening.Association("file:///C:/file.txt", false) == null, "only known extensions and protocols get application hints");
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

        const string a = @"C:\合影 一.jpg", b = @"C:\合影 二.png", source = @"C:\资料\脚本.js", site = "https://example.org/page";
        using var history = History.Demo([new Entry(Clip.FromFiles([a], "explorer")),
            new Entry(Clip.FromFiles([a, b], "explorer")), new Entry(Clip.FromFiles([a, source, b], "explorer")), Text(site)]);
        using var release = new ManualResetEventSlim();
        var opened = new ConcurrentQueue<string>();
        int entered = 0;
        bool missing = false;
        int dispatcherThread = Environment.CurrentManagedThreadId;
        var actions = new ConcurrentQueue<TargetAction>();
        var opener = new TargetOpener((value, action, token) =>
        {
            if (Environment.CurrentManagedThreadId == dispatcherThread) throw new Exception("probe on UI thread");
            if (action is TargetAction.Document or TargetAction.Locate)
            {
                Interlocked.Increment(ref entered);
                if (!release.Wait(6000)) throw new TimeoutException();
                if (missing) throw new InvalidOperationException("无法定位文件，可能已被移动或删除。");
            }
            return Task.FromResult<Func<Task>>(() =>
            {
                Check(Environment.CurrentManagedThreadId == dispatcherThread, "dispatch broker call on UI thread");
                actions.Enqueue(action);
                opened.Enqueue(value);
                return Task.CompletedTask;
            });
        });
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
            var pending = panel.OpenTarget(row, a, TargetAction.Document, detail: panel.Page.Content as DetailPage);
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
        var link = opener.Open(panel, site, TargetAction.Browser, () => true);
        WaitFor(() => link.IsCompleted, "links do not wait behind slow files");
        Check(opened.TryDequeue(out string? openedLink) && openedLink == site, "replacement request launches once");
        Cancelled(slow, "replacement request");
        var success = Start();
        release.Set();
        WaitFor(() => success.IsCompleted, "current file request completes");
        Check(opened.TryDequeue(out string? path) && path == a && opened.IsEmpty &&
            actions.SequenceEqual([TargetAction.Browser, TargetAction.Document]), "only the requested file is opened");
        missing = true;
        var failure = Start();
        release.Set();
        WaitFor(() => failure.IsCompleted && panel.ToastText.Text.Contains("无法定位文件"), "current error is reported");
        missing = false;
        void Verify(string expected, TargetAction action, string label)
        {
            WaitFor(() => !opened.IsEmpty, "command dispatched " + label);
            Check(opened.TryDequeue(out var address) && address == expected && actions.Last() == action && opened.IsEmpty, label);
        }
        var single = Select(1);
        var menu = new ContextMenu();
        TargetCommands.Add(menu, single.Targets!, locate => panel.ChooseTarget(single, locate));
        Check(menu.Items.Count == 2 && ((MenuItem)menu.Items[0]).InputGestureText == "Ctrl+O" &&
            ((MenuItem)menu.Items[1]).InputGestureText == "Ctrl+Shift+O", "two distinct menu commands");
        ((MenuItem)menu.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Verify(a, TargetAction.Document, "open from history menu");
        ((MenuItem)menu.Items[1]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Verify(a, TargetAction.Locate, "reveal from history menu");
        var mixed = Select(3);
        panel.ChooseTarget(mixed, false);
        WaitFor(() => panel.Page.Content is DetailPage { Picker.IsLoaded: true }, "history group opens at picker");
        detail = (DetailPage)panel.Page.Content;
        var picker = detail.Picker!;
        Check(Equals(picker.Choose.Content, "打开文件"), "first file can be opened");
        KeyDown(panel, Key.Down);
        Check(picker.Index == 1 && Equals(picker.Choose.Content, "定位文件"), "renumbered preview command for script");
        picker.List.Links.SelectedIndex = 2;
        Check(Equals(picker.Choose.Content, "打开文件"), "mouse selection also updates command");
        picker.Query.Text = "脚本";
        Check(picker.Index == 1 && Equals(picker.Choose.Content, "定位文件"), "filter retains source action for script");
        KeyDown(panel, Key.Enter);
        Verify(source, TargetAction.Locate, "never start a script from a mixed group");
        Check(!detail.LocateOriginal.IsVisible && Equals(detail.Open.Content, "定位文件"), "only one action for unsupported type");
        detail.Flip(1);
        Pump();
        Check(detail.LocateOriginal.IsVisible && Equals(detail.Open.Content, "打开原件"), "toolbar follows current target");
        detail.LocateOriginal.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Verify(b, TargetAction.Locate, "toolbar explicitly reveals the current file");
        detail.Open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Verify(b, TargetAction.Document, "toolbar opens the current file");
        detail.ChooseTarget(open: true, locate: true);
        Pump();
        Check(detail.Picker?.Index == 2 && Equals(detail.Picker.Choose.Content, "定位文件"), "reveal chooser starts at preview file");
        // Focus starts in the filter, where Home moves the insertion point.
        KeyDown(panel, Key.Up);
        KeyDown(panel, Key.Up);
        KeyDown(panel, Key.Enter);
        Verify(a, TargetAction.Locate, "forced reveal across rows");
        var pinned = new PinnedPreview(panel, mixed, detail) { Left = -23000, Top = -24000,
            ShowActivated = false, ShowInTaskbar = false, Width = 366, Height = 380 };
        pinned.Show();
        Pump();
        pinned.Detail.Open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Verify(a, TargetAction.Document, "open current original from a detached preview");
        pinned.Close();
        panel.ShowHistory();
        Pump();
        var db = OffscreenDatabase(panel);
        db.Table.SelectedItem = db.Table.Items.Cast<DatabaseRow>().Single(r => r.Clip.Id == single.Clip.Id);
        db.OpenSelectedTarget(false);
        Verify(a, TargetAction.Document, "database opens a file directly without requiring a preview");
        db.Table.SelectedItem = db.Table.Items.Cast<DatabaseRow>().Single(r => r.Clip.Id == mixed.Clip.Id);
        db.OpenSelectedTarget(true);
        WaitFor(() => db.PreviewContent.Content is DetailPage { Picker.IsLoaded: true }, "database reveal picker");
        KeyDown(db, Key.Escape);
        Check(db.PreviewContent.Content == null && opened.IsEmpty, "cancel chooser returns to table");
        db.OpenSelectedTarget(false);
        WaitFor(() => db.PreviewContent.Content is DetailPage { Picker.IsLoaded: true }, "database open picker");
        KeyDown(db, Key.Enter);
        Verify(a, TargetAction.Document, "database opens only the chosen file");
        db.Close();
        panel.Close();
    }
}
