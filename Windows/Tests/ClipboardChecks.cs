using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using System.Windows;
using System.Windows.Interop;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void RunIsolated(string mode, int seconds)
    {
        using var current = Process.GetCurrentProcess();
        using var child = Process.Start(new ProcessStartInfo(current.MainModule.FileName, mode)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        });
        var output = child.StandardOutput.ReadToEndAsync();
        var errors = child.StandardError.ReadToEndAsync();
        if (!child.WaitForExit(seconds * 1000))
        {
            child.Kill();
            throw new TimeoutException($"{mode} exceeded {seconds}s.");
        }
        Console.Write(output.GetAwaiter().GetResult());
        Console.Error.Write(errors.GetAwaiter().GetResult());
        Check(child.ExitCode == 0, "isolated process " + mode);
    }

    private static void OnTestDesktop(Action<SerialWorker, Guid> test)
    {
        // A separate window station has its own clipboard. Its desktop also
        // keeps UI key routing independent of physical modifiers pressed in
        // other applications. Never fall back to the interactive station.
        var stationId = Guid.NewGuid();
        var station = CreateWindowStation(TestStation(stationId), 0, 0x37f, IntPtr.Zero);
        if (station == IntPtr.Zero || !SetProcessWindowStation(station) || GetProcessWindowStation() != station)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Private station unavailable");
        var desktop = CreateDesktop("Test", IntPtr.Zero, IntPtr.Zero, 0, 0x1ff, IntPtr.Zero);
        if (desktop == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        // The STA can create a message window as soon as it waits on its queue.
        // Bind to this desktop before that first wait.
        using var io = new SerialWorker(() => SetThreadDesktop(desktop));
        Check(io.Run(() => GetThreadDesktop(GetCurrentThreadId()) == desktop).Result, "isolate background I/O");
        Exception? error = null;
        var worker = new System.Threading.Thread(() =>
        {
            try
            {
                if (!SetThreadDesktop(desktop)) throw new Win32Exception(Marshal.GetLastWin32Error());
                Check(GetThreadDesktop(GetCurrentThreadId()) == desktop && GetProcessWindowStation() == station,
                    "isolated WPF desktop and station");
                test(io, stationId);
            }
            catch (Exception e) { error = e; }
        });
        worker.SetApartmentState(System.Threading.ApartmentState.STA);
        worker.Start();
        worker.Join();
        if (error != null) throw new Exception("Private desktop test failed", error);
    }

    private static void CheckPrivateDesktop(SerialWorker io, Guid stationId)
    {
        var owner = CreateWindowEx(0, "STATIC", "Owner", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        Check(owner != IntPtr.Zero, "test owner");
        Preferences prefs = new() { SplitFiles = false };
        Entry? Read() => SystemClipboard.Read(SystemClipboard.Sequence, prefs, IntPtr.Zero).Entries.SingleOrDefault();
        void Write(Entry item, bool text = false)
        {
            var sequence = SystemClipboard.Write(owner, item, SystemClipboard.Sequence, text);
            Check(sequence == SystemClipboard.Sequence, "sequence after close");
        }

        var item = Text("hello\r\n🎈第二行  ");
        Write(item);
        Check(Read()?.Item.Text == item.Item.Text, "native Unicode");
        Check(Clipboard.GetText() == item.Item.Text, "WPF accepts Win32 text");
        Check(SystemClipboard.Read(SystemClipboard.Sequence, prefs, owner).Entries.Length == 0, "ignore own changes");
        prefs.Paused = true;
        Check(Read() == null, "paused");
        prefs.Paused = false;
        prefs.Exclusions = Process.GetCurrentProcess().ProcessName + ".EXE";
        Check(Read() == null, "source privacy");
        prefs.Exclusions = "";
        uint stale = SystemClipboard.Sequence;
        Write(Text("new"));
        Fails<ClipboardChangedException>(() => SystemClipboard.Write(owner, item, stale), "stale write");
        Fails<OperationCanceledException>(() => SystemClipboard.Write(owner, item, SystemClipboard.Sequence, false, () => true), "cancelled write");
        Check(Read()?.Item.Text == "new", "preserve newer data");
        var paths = new[] { @"E:\路径\file.txt", @"C:\folder with space\2.png" };
        var files = new Entry(Clip.FromFiles(paths, "explorer"));
        Write(files);
        Check(Read()?.Item.Text == files.Item.Text && Read()?.Item.Kind == Kind.Files, "native files");
        Check(Clipboard.GetFileDropList().Cast<string>().SequenceEqual(paths), "WPF accepts Win32 file list");
        prefs.Files = false;
        Check(Read() == null, "files disabled");
        prefs.Files = true;
        Write(files, true);
        Check(Read()?.Item.Kind == Kind.Files && Clipboard.GetFileDropList().Cast<string>().SequenceEqual(paths),
            "plain text preference keeps the native file list");
        SystemClipboard.WriteText(owner, TextOutput.Format([files.Item], OutputFormat.Paths), SystemClipboard.Sequence, () => false);
        Check(Read()?.Item.Kind == Kind.Text && Read()?.Item.Text == files.Item.Text, "explicit paths as text");
        var png = Pixels();
        Write(new Entry(Clip.FromImage(png, "app"), png));
        Check(Read()?.Item.Width == 2, "native PNG");
        Check(Clipboard.GetImage()?.PixelWidth == 2, "WPF accepts Win32 image");
        prefs.Images = false;
        Check(Read() == null, "images disabled");
        prefs.Images = true;
        SystemClipboard.WriteFormats(owner, new Dictionary<uint, byte[]> { [8] = Pictures.AsDib(png) }, SystemClipboard.Sequence);
        Check(Read()?.Item.Width == 2, "native DIB");
        CheckRasterClipboard(owner);
        CheckRichClipboard(owner, Read, Write);
        CheckNativeTextRecovery(owner);
        CheckNativeLinks(owner);
        CheckClipboardColors(owner);
        const string browserUrl = "https://example.org/two?q=spring";
        uint web = SystemClipboard.RegisterClipboardFormat("UniformResourceLocatorW");
        SystemClipboard.WriteFormats(owner, new Dictionary<uint, byte[]>
            { [web] = Encoding.Unicode.GetBytes(browserUrl + "\0") }, SystemClipboard.Sequence);
        Check(Read()?.Item is { Kind: Kind.Link, Text: browserUrl }, "URL-only browser clipboard");
        SystemClipboard.WriteFormats(owner, new Dictionary<uint, byte[]>
            { [web] = Encoding.Unicode.GetBytes("file:///folder\0") }, SystemClipboard.Sequence);
        Check(Read() == null, "never convert non-web resources to browser links");
        var browserLinks = LinkFixture();
        Write(browserLinks);
        var capturedLinks = Read()!;
        Check(capturedLinks.Item.Bookmarks.Length == 2 && capturedLinks.Item.Kind == Kind.Link &&
            capturedLinks.Attachment!.SequenceEqual(browserLinks.Attachment!), "copied bookmark group retains native bytes");
        Write(LinkFixture(GroupLabels, DescribedAnchors), true);
        var plainLinks = Read()!;
        Check(plainLinks.Item.Text == DescribedGroup && !plainLinks.Item.HasFormatting &&
            Clipboard.GetText() == DescribedGroup, "native plain clipboard includes all group fields, no HTML");
        CheckInspectorClipboard(owner);

        foreach (string flag in new[] { "ExcludeClipboardContentFromMonitorProcessing", "CanIncludeInClipboardHistory", "Clipboard Viewer Ignore" })
        {
            SystemClipboard.WriteFormats(owner, new Dictionary<uint, byte[]>
            {
                [13] = Encoding.Unicode.GetBytes("ignore this\0"),
                [SystemClipboard.RegisterClipboardFormat(flag)] = new byte[4]
            }, SystemClipboard.Sequence);
            Check(Read() == null, "respect " + flag);
            Fails<InvalidOperationException>(() =>
            {
                var index = SystemClipboard.Inspect(prefs);
                SystemClipboard.InspectFormat(prefs, index, index.Formats.First(f => f.Id == 13));
            }, "inspector respects " + flag);
        }
        Clipboard.SetText("WPF 双向测试\r\n123");
        Check(Read()?.Item.Text == "WPF 双向测试\r\n123", "capture WPF Unicode text");
        var list = new System.Collections.Specialized.StringCollection();
        list.AddRange(paths);
        Clipboard.SetFileDropList(list);
        Check(Read()?.Item.Paths.SequenceEqual(paths) == true, "capture WPF file drop");
        uint beforeProbe = SystemClipboard.Sequence;
        var split = SystemClipboard.Read(beforeProbe, new(), IntPtr.Zero);
        Check(split.Entries.Select(e => e.Item.Text).SequenceEqual(paths) && split.Formats.Contains("CF_HDROP") &&
            beforeProbe == SystemClipboard.Sequence, "native split file list, read-only inspection");
        var onlyTxt = new Preferences { Rules = [new(ExclusionField.FileName, Comparison.EndsWith, ".png")] };
        var filtered = SystemClipboard.Read(beforeProbe, onlyTxt, IntPtr.Zero);
        Check(filtered.Entries.Single().Item.Text == paths[0] && filtered.Skipped == 1 &&
            Clipboard.GetFileDropList().Cast<string>().SequenceEqual(paths), "filter a single file without changing original clipboard");
        var formatRule = new Exclusion(ExclusionField.Format, Comparison.Exact, "CF_HDROP");
        var excluded = SystemClipboard.Read(beforeProbe, new Preferences { Rules = [formatRule] }, IntPtr.Zero);
        Check(excluded.Entries.Length == 0 && excluded.Match == formatRule.Id, "match native format by name");
        var bulk = FileSeries(10000, 2097152);
        Write(new Entry(Clip.FromFiles(bulk, "explorer")), true);
        Check(Read()?.Item.Paths.SequenceEqual(bulk) == true, "real CF_HDROP at 10,000 paths and 4 MiB");
        uint unchanged = SystemClipboard.Sequence;
        Fails<InvalidDataException>(() => SystemClipboard.ReadDraft(unchanged, false), "draft keeps the smaller text limit");
        Check(unchanged == SystemClipboard.Sequence, "rejecting large draft leaves original group intact");
        Clipboard.SetImage(Pictures.Decode(png));
        Check(Read()?.Item.Width == 2, "capture WPF image");
        using (var source = new HwndSource(new HwndSourceParameters("Clipboard integration") { WindowStyle = 0 }))
        using (var desktop = new Desktop(source.Handle))
        {
            uint changed = 0;
            desktop.Changed += sequence => changed = sequence;
            Write(Text("new event"));
            Pump();
            Check(changed != 0 && changed == SystemClipboard.Sequence, "clipboard change notification");
        }
        CheckDragTransport(stationId);
        CheckLargeClipboardText(owner);
        CheckPictureDocument(owner);
        CheckFilePictures(owner);
        CheckPanelCapture(io);
        DestroyWindow(owner);
        Console.WriteLine($"PASS isolated Win32 clipboard ({checks} assertions)");
    }

    private static void CheckPanelCapture(SerialWorker io)
    {
        System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/OpenClipboard;component/UI/HistoryList.xaml", UriKind.Relative)
        });
        UI.Theme.Apply("Light");
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "OpenClipboard.Private-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var history = new History(path);
            var panel = new MainWindow(history, io);
            var listener = panel.AttachClipboard();
            int notifications = 0;
            listener.Changed += _ => ++notifications;
            panel.Show();
            Pump();
            Check(panel.List.Items.Count == 0, "first launch ignores existing clipboard");
            Clipboard.SetText("text from outside");
            WaitFor(() => panel.List.Items.Count == 1, "clipboard notification reaches panel");
            Clipboard.SetText("second note");
            WaitFor(() => panel.List.Items.Count == 2, "second copy");
            int beforeDuplicate = notifications;
            var hwnd = new WindowInteropHelper(panel).Handle;
            for (int i = 0; i < 5; ++i) SendMessage(hwnd, 0x031D, IntPtr.Zero, IntPtr.Zero);
            Check(notifications == beforeDuplicate && beforeDuplicate >= 2, "one update per clipboard sequence");
            var first = (UI.Row)panel.List.Items[1];
            panel.HandleAction("Copy", first);
            WaitFor(() => panel.Toast.IsVisible, "confirmation notice");
            Check(Clipboard.GetText() == "text from outside", "round trip from history to another reader");
            Check(panel.List.Items.Count == 2 && ((UI.Row)panel.List.Items[1]).Clip == first.Clip &&
                ((UI.Row)panel.List.SelectedItem).Clip.Id == first.Clip.Id, "default reuse preserves timestamp, order and selection");
            WaitFor(() => history.Usage.Added == 2 && history.Usage.Copies == 1 && history.Usage.Pastes == 0,
                "two captures and one completed clipboard copy");
            KeyDown(panel, System.Windows.Input.Key.Escape);
            Check(!panel.IsVisible, "hide before copying");
            Clipboard.SetText("while hidden");
            Pump();
            io.Run(() => true).Wait();
            Pump();
            panel.Open();
            WaitFor(() => panel.List.Items.Count == 3, "capture while hidden");
            Check(((UI.Row)panel.List.SelectedItem).Clip.Text == "while hidden", "reopen on latest clipboard");
            panel.HandleAction("Delete", (UI.Row)panel.List.SelectedItem);
            WaitFor(() => panel.List.Items.Count == 2 && panel.UndoButton.IsVisible, "delete from panel");
            panel.UndoButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            WaitFor(() => panel.List.Items.Count == 3, "restore from panel");
            panel.Detail(null, true);
            Pump();
            var editor = (UI.DetailPage)panel.Page.Content;
            editor.Body.Text = "a manually created note";
            editor.Submit();
            WaitFor(() => panel.Page.Content == null && panel.List.Items.Count == 4, "save a note");
            Check(Clipboard.GetText() == "while hidden", "editing history preserves clipboard");
            CheckFormatActions(panel, history, io);
            CheckTrayModes(panel, history, io);
            CheckPanelBatch(panel, history, io);
            CheckSession(panel, history, io);
            CheckLongPreview(panel, history, io);
            CheckNativeRules(panel, history, io);
            Check(Desktop.Destination.Capture(IntPtr.Zero, IntPtr.Zero) == null, "never paste without a valid target");
            panel.RecordButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            WaitFor(() => history.Settings.Paused, "pause saved");
            Clipboard.SetText("ignore this string");
            Pump();
            io.Run(() => true).Wait();
            Pump();
            Check(history.Items.Length == 4, "pause prevents background capture");
            CheckClearing(panel, history, io);
            panel.Disconnect();
            panel.Close();
            CheckDeferredCommands(io);
            CheckQuickReaderClipboard(io);
            CheckNativeFileModes(io);
            CheckPanelFileDocument(io);
            CheckReusePreference(io);
            CheckNativeTitleCapture(io);
            CheckFallbackWatch(io);
            CheckLiveSounds(io);
            CheckPasteImages(io);
            CheckWordPaste(io);
        }
        finally { if (System.IO.Directory.Exists(path)) System.IO.Directory.Delete(path, true); }
    }

    private static void CheckClearing(MainWindow panel, History history, SerialWorker io)
    {
        panel.Settings();
        var settings = (UI.SettingsPage)panel.Page.Content;
        UI.TransferSheet Ask(bool board)
        {
            settings.SelectSection(board ? UI.SettingsSection.Privacy : UI.SettingsSection.Data);
            Pump();
            (board ? settings.ClearCurrent : settings.Clear).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            WaitFor(() => panel.TransferHost.Content is UI.TransferSheet { Apply.IsVisible: true }, "clear confirmation");
            return (UI.TransferSheet)panel.TransferHost.Content;
        }
        void Confirm(UI.TransferSheet sheet) => sheet.Apply.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        void Cancel()
        {
            KeyDown(panel, System.Windows.Input.Key.Escape);
            WaitFor(() => panel.TransferHost.Content == null, "close clear dialog");
        }
        uint sequence = SystemClipboard.Sequence;
        Ask(true);
        Cancel();
        Check(sequence == SystemClipboard.Sequence && history.Items.Length == 4, "cancel leaves clipboard and history");
        var stale = Ask(true);
        Clipboard.SetText("newer content");
        Pump();
        Confirm(stale);
        WaitFor(() => stale.Detail.Text.Contains("已更新"), "stale clear rejected");
        Cancel();
        Check(Clipboard.GetText() == "newer content", "new content protected");
        Confirm(Ask(true));
        WaitFor(() => panel.TransferHost.Content == null, "clear current clipboard only");
        Check(!Clipboard.ContainsText() && history.Items.Length == 4, "no history loss from clear clipboard");
        Clipboard.SetText("unchanged clipboard");
        sequence = SystemClipboard.Sequence;
        stale = Ask(false);
        io.Run(() => history.Add(Text("meanwhile"))).Wait();
        Confirm(stale);
        WaitFor(() => stale.Detail.Text.Contains("历史已变化"), "new history protected");
        Cancel();
        Check(sequence == SystemClipboard.Sequence && history.Items.Length == 5, "clear mismatch protects both");
        var update = panel.SavePreferences(history.Settings.Clone());
        WaitFor(() => update.IsCompleted, "refresh before clear history");
        Confirm(Ask(false));
        WaitFor(() => panel.TransferHost.Content == null, "clear history only");
        Check(history.Items.Length == 0 && sequence == SystemClipboard.Sequence && Clipboard.GetText() == "unchanged clipboard",
            "clear ordinary history preserves clipboard");
    }

    private static void CheckNativeRules(MainWindow panel, History history, SerialWorker io)
    {
        var prefs = history.Settings.Clone();
        prefs.Rules = [new Exclusion(ExclusionField.Text, Comparison.Contains, "内部草稿", "草稿")];
        var change = panel.SavePreferences(prefs);
        WaitFor(() => change.IsCompleted && change.Result, "enable privacy rule");
        panel.Settings();
        panel.Privacy();
        var page = (UI.PrivacyPage)panel.Page.Content;
        Clipboard.SetText("内部草稿 A");
        uint current = SystemClipboard.Sequence;
        WaitFor(() => history.Usage.Hits.Length == 1 &&
            page.Rules.Items.Cast<UI.PrivacyRow>().First().HitLabel.Contains("命中 1 次"), "live rule hit in open privacy page");
        Check(history.Items.All(c => !c.Text.Contains("内部草稿")) && history.Items.Length == 4, "no sensitive history");
        page.Test.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        WaitFor(() => page.Outcome.Text.Contains("草稿") && page.Formats.Text.Contains("CF_UNICODETEXT"), "inspect first hit and formats");
        Check(SystemClipboard.Sequence == current && Clipboard.GetText() == "内部草稿 A" && history.Usage.Hits[0].Count == 1,
            "read-only probe changes neither clipboard nor counts");
        panel.ShowHistory();
        var quick = panel.QuickPaste();
        WaitFor(() => quick.IsCompleted, "quick paste after ignored content");
        Check(current == SystemClipboard.Sequence, "no implicit overwrite of rejected clipboard");
        io.Run(() => true).Wait();
        Pump();
    }

    private static void CheckLongPreview(MainWindow panel, History history, SerialWorker io)
    {
        string text = new string('文', 35000) + "原文结尾";
        Clipboard.SetText(text);
        WaitFor(() => panel.List.Items.Count == 5 && panel.List.IsHitTestVisible, "long clipboard arrives");
        var row = (UI.Row)panel.List.Items[0];
        panel.Detail(row, false);
        Pump();
        KeyDown(panel, System.Windows.Input.Key.Right);
        var page = (UI.DetailPage)panel.Page.Content;
        Check(page.Paged && page.Body.Text.Length < text.Length, "preview is only a segment");
        var sequence = SystemClipboard.Sequence;
        page.Take(false, copy: true);
        WaitFor(() => SystemClipboard.Sequence != sequence && panel.List.IsHitTestVisible, "copy whole item from middle");
        io.Run(() => true).Wait();
        Pump();
        Check(Clipboard.GetText() == text && history.Items.Length == 5, "copied original, not a preview segment");
        WaitFor(() => panel.List.IsHitTestVisible, "long record action finishes");
        page.Body.Select(44, 8);
        panel.Detach.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Pump();
        var preview = panel.GetPreview(row);
        Check(preview.IsVisible && preview.Topmost && panel.Page.Content == null &&
            preview.Detail.Position.Text == "第 2 / 3 段" && preview.Detail.Body.SelectionStart == 44 &&
            preview.Detail.Body.SelectionLength == 8 && preview.Detail.HasManualSelection, "detach keeps manual selection and page");
        panel.PinPreview(row);
        Pump();
        Check(panel.GetPreview(row) == preview && preview.Detail.Position.Text == "第 2 / 3 段",
            "opening the same entry again reuses its existing preview");
        panel.Close();
        Pump();
        Check(!panel.IsVisible && preview.IsVisible, "independent preview outlives its browser");
        sequence = SystemClipboard.Sequence;
        preview.Detail.Take(false, copy: true);
        WaitFor(() => SystemClipboard.Sequence != sequence && preview.Toast.IsVisible, "copy from detached page");
        Check(Clipboard.GetText() == text && history.Items.Length == 5 && !panel.IsVisible,
            "detached copy preserves complete contents without showing history");
        panel.Open();
        WaitFor(() => panel.List.IsHitTestVisible, "reopen before removing independent preview");
        panel.HandleAction("Delete", row);
        WaitFor(() => panel.List.Items.Count == 4 && !preview.IsVisible, "deletion closes orphaned previews");
    }

    private static void CheckSession(MainWindow panel, History history, SerialWorker io)
    {
        panel.Search.Text = "note";
        Check(panel.List.Items.Count == 2, "two results before hiding");
        panel.MoveSelection(1, true);
        var ids = panel.SelectionFor((UI.Row)panel.List.SelectedItem);
        panel.Close();
        Pump();
        Check(!panel.IsVisible && panel.List.Items.Count == 0, "hidden window releases item views");
        panel.Open();
        Pump();
        Check(panel.Search.Text == "note" && panel.List.Items.Count == 2 && panel.List.SelectedItems.Count == 2 &&
            panel.SelectionFor((UI.Row)panel.List.SelectedItem).SequenceEqual(ids), "reopen restores search and selection");
        panel.MoveSelection(0, false);
        panel.MoveSelection(-1, true);
        Check(panel.List.SelectedItems.Count == 2, "bottom-up range before hiding");
        panel.Close();
        Pump();
        panel.Open();
        Pump();
        panel.MoveSelection(1, true);
        Check(panel.List.SelectedItems.Count == 1 && panel.List.SelectedIndex == 1, "reverse selection contracts after reopening");
        panel.Close();
        Clipboard.SetText("while hidden");
        Pump();
        io.Run(() => true).Wait();
        Pump();
        panel.Open();
        Pump();
        Check(panel.Search.Text == "" && ((UI.Row)panel.List.SelectedItem).Clip.Text == "while hidden",
            "re-copy of older item resets search and group");
        Check(history.Settings.Resume == ResumeMode.UnlessCopied, "resume default");
        panel.Search.Text = "note";
        panel.MoveSelection(1, true);
        var chosen = panel.SelectionFor((UI.Row)panel.List.SelectedItem);
        panel.WindowState = WindowState.Minimized;
        WaitFor(() => panel.HistorySuspended && panel.List.ItemsSource == null, "minimize independent history");
        const string inserted = "new note received while minimized";
        Clipboard.SetText(inserted);
        WaitFor(() => history.Items.Length == 5 && history.Items[0].Text == inserted, "native capture while minimized");
        io.Run(() => true).Wait();
        Pump();
        Check(panel.List.ItemsSource == null && panel.HistorySuspended && !panel.Activity.IsVisible,
            "native clipboard updates do not reload a minimized list");
        var added = history.Items[0].Id;
        panel.Open();
        WaitFor(() => !panel.HistorySuspended && panel.List.Items.Count == 3 && panel.List.SelectedItems.Count == 2,
            "restored matches include the new capture and original selection");
        Check(panel.Search.Text == "note" && ((UI.Row)panel.List.Items[0]).Clip.Id == added &&
            chosen.SequenceEqual(panel.SelectionFor((UI.Row)panel.List.SelectedItem)) && Clipboard.GetText() == inserted,
            "minimization preserves IDs, does not invoke paste or change the clipboard");
        var original = history.Settings.Clone();
        var recall = original.Clone();
        recall.RecallStandalone = recall.QuickFromView = true;
        var change = panel.SavePreferences(recall);
        WaitFor(() => change.IsCompleted && change.Result, "turn on tray recall");
        panel.Toggle(false);
        Pump();
        Check(panel.HistorySuspended && !panel.IsVisible && panel.QuickQuery() == ("All", "note"),
            "tray hide preserves quick-paste query without any rows");
        uint start = SystemClipboard.Sequence;
        var quick = panel.QuickPaste();
        WaitFor(() => quick.IsCompleted && !quick.IsFaulted && SystemClipboard.Sequence != start,
            "hidden standalone still supports copy-only quick key");
        Check(Clipboard.GetText() == inserted && !panel.IsVisible && panel.List.ItemsSource == null,
            "standalone quick copy does not open or render hidden history");
        panel.Toggle(true);
        Pump();
        Check(panel.ShowInTaskbar && panel.IsVisible && panel.List.SelectedItems.Count == 2 &&
            panel.Search.Text == "note" && panel.ConfirmVerb.Text == "复制", "restore tray view via history shortcut");
        change = panel.SavePreferences(original);
        WaitFor(() => change.IsCompleted && change.Result, "switch back to prompt paste");
        var removal = panel.ModifyLibrary(h => h.Delete(added));
        WaitFor(() => removal.IsCompleted && panel.List.Items.Count == 2, "remove minimize test fixture");
        panel.Search.Clear();
    }

    private static void CheckPanelBatch(MainWindow panel, History history, SerialWorker io)
    {
        panel.Refresh();
        var expected = string.Join("\r\n", panel.List.Items.Cast<UI.Row>().Take(3).Select(r => r.Clip.Text));
        var before = SystemClipboard.Sequence;
        panel.MoveSelection(2, false);
        panel.MoveSelection(-1, true);
        panel.MoveSelection(-1, true);
        Check(panel.List.SelectedItems.Count == 3, "three clipboard rows selected in reverse");
        panel.HandleAction("Copy", (UI.Row)panel.List.SelectedItem);
        io.Run(() => true).Wait();
        Pump();
        Check(SystemClipboard.Sequence != before && Clipboard.GetText() == expected, "one ordered clipboard batch");
        Check(history.Items.Length == 4 && panel.List.SelectedItems.Count == 3, "keep selection on copy without self-capture");
        var output = TextOutput.Format(panel.List.Items.Cast<UI.Row>().Take(3).Select(r => r.Clip).ToArray(), OutputFormat.Numbered);
        panel.TakeFormat((UI.Row)panel.List.SelectedItem, true, OutputFormat.Numbered);
        io.Run(() => true).Wait();
        Pump();
        Check(Clipboard.GetText() == output && panel.List.SelectedItems.Count == 3, "ordered, numbered Win32 clipboard");
        Check(history.Items.All(c => c.Text != output), "one-shot conversion is not captured");
        before = SystemClipboard.Sequence;
        panel.HandleAction("Delete", (UI.Row)panel.List.SelectedItem);
        Pump();
        Check(history.Items.Length == 4 && SystemClipboard.Sequence == before, "never delete arbitrary member of a batch");
        Check((string)panel.UndoButton.Content == "确认删除" && panel.UndoButton.IsVisible, "batch deletion asks first");
        panel.MoveSelection(0, false);
        Check(!panel.UndoButton.IsVisible, "change selection cancels destructive confirmation");
        panel.Refresh();
        panel.MoveSelection(2, true);
        panel.HandleAction("Pin", (UI.Row)panel.List.SelectedItem);
        WaitFor(() => panel.List.SelectedItems.Count == 3 && panel.List.SelectedItems.Cast<UI.Row>().All(r => r.Clip.Pinned),
            "batch pin from visible selection");
        panel.HandleAction("Pin", (UI.Row)panel.List.SelectedItem);
        WaitFor(() => panel.List.SelectedItems.Count == 3 && panel.List.SelectedItems.Cast<UI.Row>().All(r => !r.Clip.Pinned),
            "batch unpin");
        panel.HandleAction("Delete", (UI.Row)panel.List.SelectedItem);
        panel.UndoButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        WaitFor(() => panel.List.Items.Count == 1 && (string)panel.UndoButton.Content == "撤销", "batch deletion committed");
        panel.UndoButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        WaitFor(() => panel.List.Items.Count == 4, "batch deletion undone");
        Check(string.Join("\r\n", panel.List.Items.Cast<UI.Row>().Take(3).Select(r => r.Clip.Text)) == expected &&
            SystemClipboard.Sequence == before, "undo restores order without changing clipboard");
    }

    private static void CheckTrayModes(MainWindow panel, History history, SerialWorker io)
    {
        panel.Open();
        Pump();
        var hwnd = new WindowInteropHelper(panel).Handle;
        var screen = PanelPlacement.Device(hwnd);
        var current = history.Layout;
        var oldSize = current.Desired(screen, false, 900);
        panel.Width = 667;
        panel.Height = 532;
        Pump();
        SendMessage(hwnd, 0x0232, IntPtr.Zero, IntPtr.Zero);
        io.Run(() => true).Wait();
        Check(history.Layout == current, "an unmatched end of move does not override saved sizes");
        SendMessage(hwnd, 0x0214, IntPtr.Zero, IntPtr.Zero);
        SendMessage(hwnd, 0x0232, IntPtr.Zero, IntPtr.Zero);
        io.Run(() => true).Wait();
        Pump();
        var saved = history.Layout.Desired(screen, true, 900);
        Check(saved == (panel.ActualWidth, panel.ActualHeight) && saved != current.Desired(screen, true, 900) &&
            history.Layout.Desired(screen, false, 900) == oldSize, "interactive resizing affects one mode only");
        var origin = history.Layout.Position(screen, true);
        panel.Left += 15;
        Pump();
        SendMessage(hwnd, 0x0216, IntPtr.Zero, IntPtr.Zero);
        SendMessage(hwnd, 0x0232, IntPtr.Zero, IntPtr.Zero);
        io.Run(() => true).Wait();
        Pump();
        Check(origin != null && history.Layout.Position(screen, true) != origin &&
            history.Layout.Desired(screen, true, 900) == saved, "manual move updates origin independently of dimensions");
        var before = SystemClipboard.Sequence;
        KeyDown(panel, System.Windows.Input.Key.Enter);
        WaitFor(() => SystemClipboard.Sequence != before, "standalone Enter writes to the clipboard");
        io.Run(() => true).Wait();
        Pump();
        Check(panel.IsVisible && panel.ShowInTaskbar, "standalone Enter keeps the window available");
        for (int run = 0; run < 2; run++)
        {
            bool show = run != 0;
            KeyDown(panel, System.Windows.Input.Key.Escape);
            Check(!panel.IsVisible, "panel is hidden before invocation");
            panel.Open(rememberTarget: true);
            Pump();
            Check(panel.IsVisible && panel.ShowInTaskbar == show && panel.List.Items.Count == 4,
                "reopen hidden history with taskbar option " + show);
            Check(panel.ConfirmVerb.Text == "复制", "no stale paste target on isolated desktop");
            panel.Settings();
            var settings = (UI.SettingsPage)panel.Page.Content;
            settings.FloatInTaskbar.IsChecked = !show;
            settings.FloatInTaskbar.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            io.Run(() => true).Wait();
            Pump();
            Check(history.Settings.FloatInTaskbar == !show, "save taskbar option");
            panel.ShowHistory();
        }
    }

    private static void CheckQuickPaste(MainWindow panel, History history, SerialWorker io, IntPtr source, Entry formatted)
    {
        void Wait(System.Threading.Tasks.Task task) =>
            WaitFor(() => task.IsCompleted && !task.IsFaulted, "quick paste finished");
        void Follow(bool on)
        {
            var settings = history.Settings.Clone();
            settings.QuickFromView = on;
            Wait(panel.SavePreferences(settings));
        }
        panel.Search.Text = "second note";
        Pump();
        uint before = SystemClipboard.Sequence;
        Wait(panel.QuickPaste());
        Check(SystemClipboard.Sequence != before && Clipboard.GetText() == formatted.Item.Text &&
            !Clipboard.ContainsData(DataFormats.Html) && panel.IsVisible && panel.Search.Text == "second note",
            "latest rich text wins even with different results, without dismissing standalone");
        Follow(true);
        Wait(panel.QuickPaste());
        Check(Clipboard.GetText() == "second note", "first item in search view");
        panel.Search.Text = "unmatched__";
        before = SystemClipboard.Sequence;
        Wait(panel.QuickPaste());
        Check(before == SystemClipboard.Sequence, "empty view leaves clipboard alone");
        panel.Search.Text = "text from Chrome";
        var scan = panel.QuickPaste();
        panel.Search.Text = "manual";
        Wait(scan);
        Check(before == SystemClipboard.Sequence, "edit cancelled pending quick paste");
        scan = panel.QuickPaste();
        SystemClipboard.Write(source, formatted, SystemClipboard.Sequence);
        Wait(scan);
        Check(Clipboard.ContainsData(DataFormats.Html), "external copy cancelled pending quick paste");
        WaitFor(() => history.Items[0].HasFormatting, "queued external write complete");
        panel.Search.Text = "second note";
        panel.Close();
        Check(!panel.IsVisible && panel.QuickQuery() == ("All", "second note"), "hidden view remembers search for quick paste");
        SystemClipboard.Write(source, Text("second note"), SystemClipboard.Sequence);
        WaitFor(() => panel.QuickQuery() == ("All", ""), "new external copy resets view before quick paste");
        panel.Open();
        Pump();
        Follow(false);
        SystemClipboard.Write(source, formatted, SystemClipboard.Sequence);
        Wait(panel.QuickPaste());
        io.Run(() => true).Wait();
        Pump();
        Check(Clipboard.GetText() == formatted.Item.Text && !Clipboard.ContainsData(DataFormats.Html),
            "immediate shortcut waits for capture notification and selects fresh text");
    }

    private static void CheckFormatActions(MainWindow panel, History history, SerialWorker io)
    {
        var formatted = Entry.FromText("text from Chrome", "chrome", FormattedHtml("<b>text from Chrome</b>"), null);
        var source = CreateWindowEx(0, "STATIC", "Source", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        try
        {
            SystemClipboard.Write(source, formatted, SystemClipboard.Sequence);
            WaitFor(() => panel.List.Items.Count == 5, "capture format while panel is open");
            var row = (UI.Row)panel.List.Items[0];
            Check(row.Clip.HasFormatting, "show format in search results");
            void Pick(string command, bool rich)
            {
                uint before = SystemClipboard.Sequence;
                panel.HandleAction(command, row);
                io.Run(() => true).Wait();
                Pump();
                Check(before != SystemClipboard.Sequence && Clipboard.GetText() == formatted.Item.Text &&
                    Clipboard.ContainsData(DataFormats.Html) == rich, "selected " + command + ", formatted=" + rich);
            }
            CheckQuickPaste(panel, history, io, source, formatted);
            Pick("CopyPlain", false);
            Pick("Copy", true);
            panel.Settings();
            var settings = (UI.SettingsPage)panel.Page.Content;
            Check(settings.Plain.IsChecked == false, "original formatting is default");
            void Switch(bool plain)
            {
                settings.Plain.IsChecked = plain;
                settings.Plain.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                io.Run(() => true).Wait();
                Pump();
                Check(history.Settings.PlainText == plain, "persist format preference");
            }
            Switch(true);
            Pick("Copy", false);
            Pick("CopyOriginal", true);
            Check(settings.FormatNote.Text.Contains("原格式"), "switching default updates the format key hint");
            var preview = panel.GetPreview(row);
            preview.ShowActivated = preview.ShowInTaskbar = false;
            preview.Left = preview.Top = -24000;
            preview.Show();
            Pump();
            void TakePreview(bool? plain, bool rich)
            {
                var before = io.Run(() => history.Usage.Copies).Result;
                var sequence = SystemClipboard.Sequence;
                if (plain == null) KeyDown(preview, System.Windows.Input.Key.Enter);
                else if (plain == false)
                    preview.Detail.Commit.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                else preview.Detail.Take(true, copy: true);
                WaitFor(() => preview.Toast.IsVisible && (history.Usage.Copies > before || !preview.Feedback.Text.StartsWith("已复制")),
                    "detached preview response");
                Check(history.Usage.Copies == before + 1 && sequence != SystemClipboard.Sequence, "detached formatted copy " + preview.Feedback.Text);
                io.Run(() => true).Wait();
                Pump();
                Check(Clipboard.ContainsData(DataFormats.Html) == rich && Clipboard.GetText() == row.Clip.Text,
                    "independent preview uses requested format");
            }
            TakePreview(null, false);
            TakePreview(false, true);
            Switch(false);
            TakePreview(null, true);
            TakePreview(true, false);
            preview.Close();
            Pump();
            panel.ShowHistory();
            var edit = panel.CreateTextEditor(row.Clip, StyledText.Read(history.Get(row.Clip.Id)));
            edit.Left = edit.Top = -24000;
            edit.ShowActivated = edit.ShowInTaskbar = false;
            edit.Show();
            Pump();
            edit.Layout.Select(edit.Editor, 10, 6);
            var copied = edit.Copy(false);
            WaitFor(() => copied.IsCompleted && Clipboard.GetText() == "Chrome", "copy a rich selection");
            Check(Clipboard.ContainsData(DataFormats.Html) && Clipboard.ContainsData(DataFormats.Rtf), "inline copy renders HTML and RTF");
            var partial = io.Run(() => SystemClipboard.ReadDraft(SystemClipboard.Sequence, true)).Result;
            Check(partial.Text == "Chrome" && partial.Pieces.Single().Style.Bold, "bounded draft reader preserves styles");
            var simple = io.Run(() => SystemClipboard.ReadDraft(SystemClipboard.Sequence, false)).Result;
            Check(simple.Text == "Chrome" && !simple.Styled, "plain draft reader ignores styles");
            edit.Layout.Select(edit.Editor, 0, 4);
            var paste = edit.Paste(false);
            WaitFor(() => paste.IsCompleted && edit.ContentValue.Text == "Chrome from Chrome", "native paste replaces draft selection");
            edit.Editor.Undo();
            Check(!edit.Dirty, "unchanged after native paste undo");
            var submitted = edit.Save();
            WaitFor(() => submitted.IsCompleted && submitted.Result && !edit.IsVisible, "unchanged editor closes");
            Check(panel.Page.Content == null && history.Get(row.Clip.Id).Attachment!.SequenceEqual(formatted.Attachment!),
                "unchanged edit retains exact original formatting");
            panel.HandleAction("Delete", row);
            WaitFor(() => panel.List.Items.Count == 4, "clean up test record");
        }
        finally { DestroyWindow(source); }
    }

    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateWindowStation(string name, uint flags, uint access, IntPtr security);
    [DllImport("user32", SetLastError = true)] private static extern bool SetProcessWindowStation(IntPtr station);
    [DllImport("user32")] private static extern IntPtr GetProcessWindowStation();
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, uint flags, uint access, IntPtr security);
    [DllImport("user32", SetLastError = true)] private static extern bool SetThreadDesktop(IntPtr desktop);
    [DllImport("kernel32")] private static extern uint GetCurrentThreadId();
    [DllImport("user32")] private static extern IntPtr GetThreadDesktop(uint threadId);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowEx(int exStyle, string cls, string title, int style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr data);
    [DllImport("user32")] private static extern bool DestroyWindow(IntPtr handle);
    [DllImport("user32")] private static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
