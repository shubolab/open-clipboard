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
    private static void CheckExcludedAppsUi(MainWindow panel, History history, Action<string> render)
    {
        var existing = history.Settings.Exclusions;
        var original = history.Items;
        int count = ProcessNames.Read(existing).Length;
        var sequence = SystemClipboard.Sequence;
        void Click(Button target) => target.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        panel.Settings();
        var settings = (SettingsPage)panel.Page.Content;
        settings.SelectSection(SettingsSection.Privacy);
        Pump();
        Check(settings.AppCount.Text.Contains($"{count} 个"), "show count in privacy preferences");
        Click(settings.ManageApps);
        var apps = (ExcludedAppsPage)panel.Page.Content;
        render("apps");
        Check(apps.List.Items.Count == count && !apps.Remove.IsEnabled && !apps.Undo.IsEnabled, "read prior exclusions");
        Click(apps.Manual);
        apps.Names.Text = "My.App.exe\r\nC:\\tools\\notepad.exe";
        Check(apps.Dirty && !apps.Save.IsEnabled && history.Settings.Exclusions == existing, "invalid path disables entire batch");
        apps.Names.Text = "My.App.exe\r\nmy.app，notepad ; 1password";
        Check(apps.Save.IsEnabled && apps.Check.Text.Contains("2 个"), "preview unique additions");
        render("apps-add");
        Click(apps.Save);
        WaitFor(() => apps.IsEnabled && apps.Home.IsVisible && apps.List.Items.Count == count + 2, "save a batch of process names");
        Check(history.Settings.IsExcluded("MY.APP") && history.Settings.IsExcluded("notepad") && history.Settings.IsExcluded(""),
            "new source protections active at once");
        apps.Search.Text = "记事本";
        Check(apps.List.Items.Count == 1, "filter by localized app name");
        apps.Search.Text = "NOTEpad.exe";
        Check(apps.List.Items.Count == 1, "filter by executable");
        apps.Search.Clear();
        apps.List.SelectedItems.Add(apps.List.Items[1]);
        apps.List.SelectedItems.Add(apps.List.Items[3]);
        string added = history.Settings.Exclusions;
        Check(apps.Remove.Content.ToString().Contains("2"), "remove selection count");
        Theme.Apply("Dark");
        render("apps-multiple");
        Theme.Apply("Light");
        Click(apps.Remove);
        WaitFor(() => apps.IsEnabled && apps.List.Items.Count == count && apps.Undo.IsEnabled, "remove selected processes");
        Click(apps.Undo);
        WaitFor(() => apps.IsEnabled && !apps.Undo.IsEnabled && history.Settings.Exclusions == added, "restore exact previous list");
        Click(apps.FromHistory);
        var picker = (SourcePicker)apps.Picker.Content;
        picker.Search.Text = "notepad.exe";
        Check(picker.List.Items.Count == 0, "exclude app already added manually from history picker");
        picker.Search.Text = "msedge";
        Click(picker.All);
        render("apps-history");
        Check(picker.Value == "msedge", "history picker uses actual process, never the localized label");
        Click(picker.Commit);
        WaitFor(() => apps.IsEnabled && apps.Picker.Content == null && apps.List.Items.Count == count + 3 && history.Settings.IsExcluded("msedge"),
            "add source from history");
        Click(apps.Undo);
        WaitFor(() => apps.IsEnabled && history.Settings.Exclusions == added, "undo history additions");
        Click(apps.FromHistory);
        KeyDown(panel, Key.Escape);
        Check(panel.Page.Content == apps && apps.Home.IsVisible, "dismiss picker without leaving settings");
        KeyDown(panel, Key.Escape);
        Check(panel.Page.Content is SettingsPage next && next.AppCount.Text.Contains($"{count + 2} 个"), "refresh settings count on return");
        var restore = history.Settings.Clone();
        restore.Exclusions = existing;
        var saving = panel.SavePreferences(restore);
        WaitFor(() => saving.IsCompleted && saving.Result, "restore privacy test settings");
        Check(history.Items.SequenceEqual(original) && sequence == SystemClipboard.Sequence, "never mutate prior history or clipboard");
        panel.ShowHistory();
    }
}
