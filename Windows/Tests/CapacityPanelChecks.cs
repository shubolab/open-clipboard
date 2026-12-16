using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckCapacityPanel(SerialWorker io, bool screenshots)
    {
        const string title = "山林随笔";
        using var store = History.Demo([Text(title), Text(new string('保', 163840)), Text(new string('大', 395000))]);
        store.Pin(store.Items.Single(c => c.Text.StartsWith("保")).Id);
        var snapshot = store.Items;
        store.Save(new Preferences { Paused = true, HistoryMiB = 2, Limit = 2000 });
        var panel = new MainWindow(store, io)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Top = -24000, Left = -24000,
            ShowActivated = false, ShowInTaskbar = false, Width = 436, Height = 692
        };
        panel.Show();
        WaitFor(() => panel.List.Items.Count == 3, "initial capacity rows");
        panel.Settings();
        var settings = (SettingsPage)panel.Page.Content;
        settings.SelectSection(SettingsSection.Data);
        Pump();
        Check(settings.UsageTotal.Text.Contains("1.07 MiB") && settings.UsageRatio.Text == "53%" &&
            settings.UsageProtected.Text.Contains("320 KiB") && settings.BudgetLabel.Text == "2 MiB", "live capacity summary");
        RenderExample(panel, "capacity", screenshots);
        void Apply(string amount)
        {
            settings.CustomValue.Text = amount;
            settings.ApplyLimit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
        }
        settings.ShowCustom(true);
        Apply("153");
        Check(settings.CustomLimit.IsVisible && settings.CustomHint.Text.Contains("152") && store.Settings.HistoryMiB == 2,
            "do not accept impossible storage quotas");
        Theme.Apply("Dark");
        panel.Width = 366;
        panel.Height = 416;
        Pump();
        settings.ShowCustom(true);
        settings.CustomValue.Text = "1";
        settings.Scroll.ScrollToTop();
        RenderExample(panel, "capacity-small", screenshots);
        Apply("1");
        WaitFor(() => panel.TransferHost.Content is TransferSheet { Apply.IsVisible: true }, "preview reductions");
        var confirm = (TransferSheet)panel.TransferHost.Content;
        Check(confirm.Summary.Text.Contains("1 条") && confirm.Detail.Text.Contains("771.5 KiB") &&
            !panel.Workspace.IsEnabled && store.Items.SequenceEqual(snapshot), "exact payload savings before commit");
        RenderExample(panel, "capacity-confirm", screenshots);
        KeyDown(panel, Key.Escape);
        WaitFor(() => panel.TransferHost.Content == null && panel.Workspace.IsEnabled, "cancel capacity confirmation");
        Pump();
        Check(store.Items.SequenceEqual(snapshot) && store.Settings.HistoryMiB == 2 && settings.BudgetLabel.Text == "2 MiB",
            "cancel keeps preference and rows");
        settings.ShowCustom(true);
        Apply("1");
        WaitFor(() => panel.TransferHost.Content is TransferSheet { Apply.IsVisible: true }, "retry capacity reduction");
        ((TransferSheet)panel.TransferHost.Content).Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => store.Items.Length == 2 && settings.BudgetLabel.Text == "1 MiB" &&
            settings.UsageTotal.Text.Contains("320 KiB") && panel.List.Items.Count == 2, "confirmed plan refreshes history and meter");
        Check(store.Items.Single(c => !c.Protected).Text == title, "smaller older row survives");
        settings.ShowCustom(false);
        Apply("0");
        Check(settings.CustomLimit.IsVisible && settings.CustomHint.Text.Contains("10,000"), "reject invalid row count");
        Apply("57");
        WaitFor(() => store.Settings.Limit == 57 && settings.LimitLabel.Text == "57 条", "no alert when nothing to remove");
        settings.ShowCustom(true);
        Apply("0");
        WaitFor(() => store.Settings.HistoryMiB == 0 && settings.BudgetLabel.Text.Contains("按类型"), "disable aggregate ceiling");
        Theme.Apply("Light");
        panel.Disconnect();
        panel.Close();
    }
}
