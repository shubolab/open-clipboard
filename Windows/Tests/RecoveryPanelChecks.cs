using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    // Optional manual check on the interactive desktop. Use the production
    // startup and dialog against a temporary folder, without a tray, hotkeys,
    // clipboard listener, protocol registration or access to the real store.
    private static int ReviewRecovery(string temp)
    {
        string file = Path.Combine(temp, "history.sqlite");
        File.WriteAllText(file, "test-only");
        File.WriteAllText(file + "-wal", "test-wal");
        using var worker = new SerialWorker();
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/OpenClipboard;component/UI/HistoryList.xaml", UriKind.Relative)
        });
        Exception? error = null;
        app.Startup += async (_, _) =>
        {
            try
            {
                Theme.Apply("System");
                using var result = await App.OpenHistory(temp, worker, true, problem =>
                {
                    var dialog = new RecoveryWindow(problem) { Title = "Open Clipboard · 仅测试临时历史库" };
                    dialog.Folder.Text = @"%TEMP%\OpenClipboard.Tests";
                    return dialog.ShowDialog() == true;
                });
                Check(File.ReadAllText(file) == "test-only" && File.ReadAllText(file + "-wal") == "test-wal", "original files unchanged");
                if (result == null)
                    Check(Directory.GetFiles(temp).Length == 2, "declining created no files");
                else
                {
                    Check(result.CreatedReplacement && result.Settings.Paused, "created paused replacement");
                    using var reopened = new History(temp);
                    Check(reopened.Inspect().Path == result.Inspect().Path && reopened.Settings.Paused, "pointer retained on reopen");
                }
                Console.WriteLine(result == null ? "PASS declined / unchanged" : "PASS created / paused / reopened / original intact");
            }
            catch (Exception ex) { error = ex; }
            finally { app.Shutdown(); }
        };
        app.Run();
        if (error != null) throw error;
        return 0;
    }

    private static void CheckRecoveryPanel(string path, SerialWorker worker, bool screenshots)
    {
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        long id;
        using (var seed = new History(path))
        {
            seed.Save(new Preferences { Paused = true });
            id = seed.Add(Text("hidden fixture")).Id;
            seed.Add(Text("沿着西岸栈道，慢慢走到旧码头。"));
        }
        using (var db = new Database(Path.Combine(path, "history.sqlite")))
            db.Execute("UPDATE history SET info=? WHERE id=?", new byte[] { 0x7f }, id);
        using var history = new History(path);
        var host = new MainWindow(history, worker)
        {
            Left = -22000, Top = -22000, Width = 436, Height = 618, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false
        };
        host.AttachClipboard(false);
        host.Show();
        WaitFor(() => host.List.Items.Count == 1 && host.List.IsHitTestVisible, "recovery still loads searchable list");
        Check(host.ShowRecoveryNotice() && host.RecoveryDetails.IsVisible && host.ToastText.Text.Contains("1") &&
            !host.UndoButton.IsVisible, "one-time recovery notice separate from undo");
        if (screenshots) Directory.CreateDirectory(".build/previews");
        RenderExample(host, "recovery-notice", screenshots);
        Click(host.RecoveryDetails);
        WaitFor(() => host.Page.Content is SettingsPage { RecoveryCard.IsVisible: true, Locate.IsEnabled: true },
            "jump from notice straight to data section");
        var settings = (SettingsPage)host.Page.Content;
        Check(settings.RecoveryCount.Text == string.Format(Words.UnavailableClips, 1) &&
            settings.Scroll.VerticalOffset == 0 && !host.RecoveryDetails.IsVisible && !host.Toast.IsVisible,
            "card at top of settings with exact count");
        RenderExample(host, "recovery", screenshots);
        host.Width = 366;
        host.Height = 496;
        Theme.Apply("Dark");
        RenderExample(host, "recovery-dark", screenshots);
        Check(settings.RecoveryCount.ActualWidth > 80 && settings.RecoveryCard.ActualHeight < settings.Scroll.ViewportHeight &&
            settings.Scroll.ScrollableWidth == 0, "narrow data page fits");
        Check(settings.TextUsage.ActualHeight == settings.MediaUsage.ActualHeight &&
            settings.MediaUsage.ActualWidth < settings.UsageHint.ActualWidth, "wrap capacity labels as units");
        string omitted = string.Format(Words.ExcludedFromExport, 1);
        var archive = host.PrepareArchiveExport(Path.Combine(path, "review.ocwin"));
        Check(archive.Detail.StartsWith(omitted) && archive.Hint == Words.BackupSecurity, "native archive discloses missing rows");
        var json = host.PreparePortableExport(Path.Combine(path, "review.json"), null, default);
        WaitFor(() => json.IsCompleted, "JSON preview with inactive rows");
        Check(json.Result.Detail.StartsWith(omitted) && !json.Result.Detail.Contains(Words.AllHistoryScope) &&
            json.Result.Hint == Words.PlainJsonWarning, "portable export cannot claim full coverage");
        host.ShowHistory();
        Check(!host.ShowRecoveryNotice(), "notice does not repeat");
        host.Settings();
        WaitFor(() => host.Page.Content is SettingsPage { RecoveryCard.IsVisible: true }, "warning persists");
        settings = (SettingsPage)host.Page.Content;
        TransferSheet Review()
        {
            Click(settings.ResetData);
            WaitFor(() => host.TransferHost.Content is TransferSheet { Apply.IsVisible: true }, "reset review");
            return (TransferSheet)host.TransferHost.Content;
        }
        var sheet = Review();
        Check(sheet.Summary.Text == string.Format(Words.DeleteEverything, 2) &&
            sheet.Detail.Text.StartsWith(string.Format(Words.ResetUnavailable, 1)), "review includes unreadable clips in permanent deletion count");
        RenderExample(host, "recovery-reset", screenshots);
        Click(sheet.Cancel);
        WaitFor(() => host.TransferHost.Content == null && host.Workspace.IsEnabled, "cancel reset");
        Check(history.Unavailable == 1 && history.Items.Length == 1 && settings.RecoveryCard.IsVisible, "cancel preserves all rows");
        Pump();
        Click(Review().Apply);
        WaitFor(() => host.TransferHost.Content == null && !settings.RecoveryCard.IsVisible &&
            history.Items.Length == 0 && history.Unavailable == 0, "reset on explicit apply");
        Check(!host.PrepareArchiveExport(Path.Combine(path, "review.ocwin")).Detail.Contains(omitted), "no stale count after reset");
        host.Hide();
        host.Disconnect();
        host.Close();
        Theme.Apply("Light");
        CheckRecoveryDialog(Path.Combine(path, "unavailable"), worker, screenshots);
    }

    private static void CheckRecoveryDialog(string folder, SerialWorker worker, bool screenshots)
    {
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "history.sqlite");
        File.WriteAllText(path, "damaged");
        int prompts = 0;
        bool consent = false;
        bool Ask(DamagedHistory failure)
        {
            ++prompts;
            var dialog = new RecoveryWindow(failure)
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -22000, Top = -22000,
                ShowInTaskbar = false
            };
            dialog.ContentRendered += (_, _) =>
            {
                try
                {
                    var ui = dialog.Surface;
                    Check(dialog.FileName.Text == "history.sqlite" && dialog.Quit.IsDefault && dialog.Quit.IsCancel &&
                        !dialog.Create.IsDefault && dialog.Reveal.IsVisible, "quit is safe default, file can be located");
                    Check(dialog.Body.ScrollableHeight < 1 && dialog.Create.ActualWidth > 100 && ui.ActualHeight > 250,
                        "recovery dialog fits including consent");
                    if (screenshots)
                    {
                        var bitmap = new RenderTargetBitmap((int)ui.ActualWidth, (int)ui.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                        bitmap.Render(ui);
                        string name = consent ? "new-history-dark" : "new-history";
                        File.WriteAllBytes(".build/previews/" + name + ".png", Pictures.AsPng(bitmap));
                    }
                    (consent ? dialog.Create : dialog.Quit).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                finally { if (dialog.IsVisible) dialog.Close(); }
            };
            return dialog.ShowDialog() == true;
        }
        History? Open(bool interactive)
        {
            var task = App.OpenHistory(folder, worker, interactive, Ask);
            WaitFor(() => task.IsCompleted, "startup recovery finishes");
            return task.GetAwaiter().GetResult();
        }
        Check(Open(false) == null && prompts == 0 && Directory.GetFiles(folder).Length == 1,
            "background startup and links cannot request a switch");
        Check(Open(true) == null && prompts == 1 && File.ReadAllText(path) == "damaged" &&
            Directory.GetFiles(folder).Length == 1, "declining recovery writes nothing");
        consent = true;
        Theme.Apply("Dark");
        using (var store = Open(true)!)
        {
            Check(prompts == 2 && store.CreatedReplacement && store.Settings.Paused && File.ReadAllText(path) == "damaged",
                "new history only on explicit confirmation");
            var panel = new MainWindow(store, worker)
            {
                Left = -22000, Top = -22000, Width = 436, Height = 644, ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false
            };
            panel.Show();
            Pump();
            panel.Launch();
            WaitFor(() => panel.Page.Content is SettingsPage { FreshCard.IsVisible: true, FreshStatus.IsVisible: true },
                "show paused state and next steps after switch");
            var settings = (SettingsPage)panel.Page.Content;
            Check(settings.FreshBackup.IsEnabled && settings.FreshPrivacy.IsEnabled && !settings.RecoveryCard.IsVisible,
                "archive and privacy controls available");
            RenderExample(panel, "new-history-settings", screenshots);
            panel.Width = 366;
            panel.Height = 478;
            RenderExample(panel, "new-history-small", screenshots);
            Check(settings.Scroll.ScrollableWidth == 0 && settings.FreshCard.ActualHeight < settings.Scroll.ViewportHeight,
                "new history warning fits narrow panels");
            settings.FreshPrivacy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(settings.Privacy.IsVisible && store.Settings.Paused, "review does not enable recording");
            panel.ShowHistory();
            panel.Launch();
            Check(panel.Page.Content == null, "do not keep forcing the new database page");
            panel.Hide();
            panel.Disconnect();
            panel.Close();
        }
        using var reopened = Open(true)!;
        Check(prompts == 2 && reopened.RecoveredDatabase && !reopened.CreatedReplacement && reopened.Settings.Paused,
            "subsequent launches use the confirmed database and remain paused");
        Theme.Apply("Light");
    }
}
