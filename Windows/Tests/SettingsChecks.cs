using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static SettingsPage CheckSections(MainWindow panel, Action<string> render)
    {
        panel.Settings();
        Pump();
        var page = (SettingsPage)panel.Page.Content;
        page.SelectSection(SettingsSection.General);
        render("settings");
        Check(page.Sections.Columns == 4 && page.Shortcut.IsVisible && !page.ManageApps.IsVisible, "compact settings navigation");
        Check(page.HandleKey(Key.Tab, ModifierKeys.Control), "settings next section");
        render("settings-privacy");
        Check(page.ManageApps.IsVisible && page.Record.IsVisible && !page.Limit.IsVisible, "together on privacy page");
        page.HandleKey(Key.D3, ModifierKeys.Control);
        render("storage");
        Check(page.Limit.IsVisible && page.Backup.IsVisible && page.ResetData.IsVisible && page.Scroll.VerticalOffset == 0,
            "all retention, backup, migration and reset actions on the data page");
        panel.Width = 366;
        panel.Height = 418;
        Pump();
        page.Scroll.ScrollToEnd();
        Pump();
        double offset = page.Scroll.VerticalOffset;
        Check(offset > 40, "data section scrolls at minimum size");
        Check(page.HandleKey(Key.Tab, ModifierKeys.Control | ModifierKeys.Shift), "settings previous section");
        Pump();
        Check(page.Privacy.IsVisible && page.Scroll.VerticalOffset == 0, "scroll positions are per section");
        page.SelectSection(SettingsSection.Data);
        Pump();
        Check(Math.Abs(offset - page.Scroll.VerticalOffset) < 2, "restore scrolled position");
        render("settings-narrow");
        panel.ShowHistory();
        Pump();
        panel.Settings();
        page = (SettingsPage)panel.Page.Content;
        Pump();
        Check(page.Data.IsVisible && Math.Abs(page.Scroll.VerticalOffset - offset) < 2,
            "closing and reopening settings restores last section without keeping the old controls");
        page.SelectSection(SettingsSection.About);
        panel.Width = 806;
        panel.Height = 654;
        Pump();
        WaitFor(() => page.Added.Text != "—", "about usage loaded");
        Check(page.About.IsVisible && page.Sections.Columns == 1 && page.QuitWide.IsVisible &&
            !page.Quit.IsVisible && page.Version.Text.Contains(ReleaseNumber()), "sidebar navigation at large size");
        render("settings-about");
        Theme.Apply("Dark");
        page.SelectSection(SettingsSection.Privacy);
        render("settings-wide");
        Check(page.ManageApps.IsVisible && page.Record.IsVisible && page.Navigation.ActualWidth > 150, "wide privacy page");
        Theme.Apply("Light");
        panel.Width = 436;
        panel.Height = 736;
        Pump();
        Check(page.Sections.Columns == 4 && page.Privacy.IsVisible, "narrow layout retains the section");
        page.SelectSection(SettingsSection.General);
        Pump();
        return page;

        static string ReleaseNumber() => typeof(App).Assembly.GetName().Version.ToString(3);
    }
}
