using System;
using System.IO;
using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private sealed class RestartFixture : IRestartRegistration
    {
        internal int Calls;
        internal bool Enabled, Fail;
        public bool Set(bool value)
        {
            ++Calls;
            if (Fail) return false;
            Enabled = value;
            return true;
        }
    }

    private static void CheckRestartPanel(string path, SerialWorker worker, bool screenshots)
    {
        Theme.Apply("Light");
        if (screenshots) Directory.CreateDirectory(".build/previews");
        var fixture = new RestartFixture();
        static void Close(MainWindow panel)
        {
            panel.Disconnect();
            panel.Close();
            Pump();
        }
        MainWindow Open(History history)
        {
            var panel = new MainWindow(history, worker, restart: fixture, interrupted: true)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -22500, Top = -22500, ShowActivated = false, ShowInTaskbar = false,
                Width = 436, Height = 668
            };
            panel.Show();
            Pump();
            return panel;
        }
        static void Click(FrameworkElement button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        using (var history = new History(path))
        {
            Check(!history.Settings.OfferRestart && !history.Settings.SkipRestartSuggestions, "new profile restart opt-in");
            var prefs = history.Settings.Clone();
            prefs.Paused = true;
            prefs.WelcomePending = false;
            history.Save(prefs);
            history.AddSamples(Examples.Create(DateTime.Now));
            var panel = Open(history);
            Check(panel.TransferHost.Content == null && panel.CanSuggestRestart && fixture.Calls == 0,
                "background startup and ordinary open do not interrupt the first paste");
            panel.Launch();
            WaitFor(() => panel.TransferHost.Content is RestartSheet, "explicit launch prompts after interrupted session");
            var sheet = (RestartSheet)panel.TransferHost.Content!;
            RenderExample(panel, "restart-suggestion", screenshots);
            Check(!panel.Workspace.IsEnabled && sheet.Later.IsDefault && !sheet.Enable.IsDefault &&
                sheet.Never.IsChecked == false, "decline is the default and history shortcuts are blocked");
            KeyDown(panel, Key.Escape);
            WaitFor(() => panel.TransferHost.Content == null && panel.Workspace.IsEnabled, "escape closes suggestion");
            panel.Launch();
            Check(fixture.Calls == 0 && !panel.CanSuggestRestart && panel.TransferHost.Content == null &&
                !history.Settings.SkipRestartSuggestions, "skip for this session only");
            Close(panel);

            panel = Open(history);
            panel.Width = 324;
            panel.Height = 420;
            panel.SuggestRestart();
            Pump();
            sheet = (RestartSheet)panel.TransferHost.Content!;
            RenderExample(panel, "restart-small", screenshots);
            Check(sheet.Later.ActualWidth > 85 && sheet.Enable.ActualWidth > 85, "both actions fit a narrow panel");
            sheet.Never.IsChecked = true;
            Check(!sheet.Enable.IsEnabled, "cannot accept and suppress the same suggestion");
            Click(sheet.Later);
            WaitFor(() => history.Settings.SkipRestartSuggestions && panel.TransferHost.Content == null, "opt out of suggestions");
            Check(!history.Settings.OfferRestart && fixture.Calls == 0 && !panel.CanSuggestRestart, "no implicit registration");
            Close(panel);
        }
        using (var history = new History(path))
        {
            var panel = Open(history);
            panel.Launch();
            Check(!panel.CanSuggestRestart && panel.TransferHost.Content == null, "suppression survives restart");
            panel.Settings();
            var page = (SettingsPage)panel.Page.Content;
            Pump();
            Check(page.RestoreSuggestions.IsVisible && page.Restart.IsChecked == false && page.Restart.IsEnabled,
                "suppression reversible in settings");
            Click(page.RestoreSuggestions);
            WaitFor(() => !page.RestoreSuggestions.IsVisible && !history.Settings.SkipRestartSuggestions, "restore suggestions");
            fixture.Fail = true;
            page.Restart.IsChecked = true;
            Click(page.Restart);
            WaitFor(() => fixture.Calls == 1 && page.Restart.IsChecked == false && !history.Settings.OfferRestart &&
                panel.ToastText.Text.Contains("保留原选项"), "rejected registration rolls back switch");
            fixture.Fail = false;
            var invalid = history.Settings.Clone();
            invalid.OfferRestart = true;
            var rule = new Exclusion(ExclusionField.Text, Comparison.Exact, "OC-RESTART-TEST");
            invalid.Rules = [rule, rule];
            var result = panel.SavePreferences(invalid);
            WaitFor(() => result.IsCompleted, "failed preference transaction finished");
            Check(!result.Result && fixture.Calls == 3 && !fixture.Enabled && !history.Settings.OfferRestart &&
                page.Restart.IsChecked == false, "unregister when preference transaction fails");
            panel.ShowHistory();
            panel.SuggestRestart();
            Pump();
            Click(((RestartSheet)panel.TransferHost.Content!).Enable);
            WaitFor(() => history.Settings.OfferRestart && fixture.Enabled && panel.TransferHost.Content == null, "explicit consent");
            Check(!panel.CanSuggestRestart && history.Settings.Paused && fixture.Calls == 4, "consent leaves capture pause intact");
            Close(panel);
            Check(fixture.Calls == 4, "closing during the final UI refresh does not reverse a successful registration");
        }
        using (var history = new History(path))
        {
            fixture.Enabled = false;
            fixture.Fail = true;
            var panel = Open(history);
            panel.Settings();
            var page = (SettingsPage)panel.Page.Content;
            Pump();
            Check(history.Settings.Paused && history.Settings.OfferRestart && !fixture.Enabled && fixture.Calls == 5 &&
                page.RetryRestart.IsVisible && page.RestartNote.Text.Contains("未能注册"), "show a failed startup registration");
            fixture.Fail = false;
            Click(page.RetryRestart);
            Check(fixture.Enabled && fixture.Calls == 6 && !page.RetryRestart.IsVisible && page.RestartNote.Text.Contains("已向") &&
                AutomationProperties.GetItemStatus(page.Restart) == page.RestartNote.Text, "retry and accessible state");
            panel.ShowHistory();
            panel.Settings();
            page = (SettingsPage)panel.Page.Content;
            RenderExample(panel, "restart-enabled", screenshots);
            fixture.Fail = true;
            page.Restart.IsChecked = false;
            Click(page.Restart);
            Check(page.Restart.IsChecked == true && fixture.Enabled && history.Settings.OfferRestart, "failure to unregister");
            fixture.Fail = false;
            page.Restart.IsChecked = false;
            Click(page.Restart);
            WaitFor(() => !history.Settings.OfferRestart && !fixture.Enabled && page.Restart.IsChecked == false,
                "disable effective immediately");
            Close(panel);
        }
        // Exercise the real Settings control and Windows registration in
        // this private desktop's process, with a disposable history.
        using (var store = new History(path))
        using (var process = Process.GetCurrentProcess())
        {
            const int missing = unchecked((int)0x80070490);
            int Inspect()
            {
                uint length = 128;
                return GetApplicationRestartSettings(process.Handle, new StringBuilder(128), ref length, out _);
            }
            var system = new RestartRegistration();
            Check(Inspect() == missing, "UI test starts with no restart registration");
            var panel = new MainWindow(store, worker, restart: system)
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -22600, Top = -22600,
                ShowInTaskbar = false, ShowActivated = false
            };
            try
            {
                panel.Show();
                panel.Settings();
                Pump();
                var page = (SettingsPage)panel.Page.Content;
                page.Restart.IsChecked = true;
                Click(page.Restart);
                WaitFor(() => store.Settings.OfferRestart && Inspect() == 0 && store.Settings.Paused, "UI registers current process");
                Pump();
                page.Restart.IsChecked = false;
                Click(page.Restart);
                WaitFor(() => !store.Settings.OfferRestart && Inspect() == missing && store.Settings.Paused, "UI cancels OS restart");
            }
            finally
            {
                system.Set(false);
                Close(panel);
            }
        }
        using (var history = History.Demo([]))
        {
            int calls = fixture.Calls;
            var panel = Open(history);
            panel.Launch();
            panel.Settings();
            var page = (SettingsPage)panel.Page.Content;
            Check(!page.Restart.IsEnabled && !panel.CanSuggestRestart && fixture.Calls == calls &&
                page.RestartNote.Text.Contains("示例空间"), "no demo restart or recommendation");
            Close(panel);
        }
        Theme.Apply("Light");
    }
}
