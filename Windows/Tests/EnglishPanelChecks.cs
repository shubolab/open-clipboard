using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckEnglishUi(SerialWorker worker, bool screenshots)
    {
        if (screenshots) Directory.CreateDirectory(".build/previews");
        using var store = History.Demo(Examples.Demo(DateTime.Now));
        var panel = new MainWindow(store, worker)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -21800, Top = -21700,
            ShowActivated = false, ShowInTaskbar = false, Width = 436, Height = 736
        };
        panel.Show();
        WaitFor(() => panel.List.Items.Count == 9, "English sample history");
        RenderExample(panel, "history-en", screenshots);
        Check(panel.Title == "Open Clipboard · Sample workspace" && panel.ConfirmVerb.Text == "Copy" &&
            AutomationProperties.GetName(panel.Search) == "Search clipboard history", "localized title, keyboard action and accessible search");
        Check(panel.Tabs.Children.Cast<Button>().Select(AutomationProperties.GetName)
            .SequenceEqual(["All", "Pinned", "Today", "Text", "Images", "Links"]), "English default groups");
        var note = (Row)panel.List.Items[0];
        Check(note.Meta.Contains("Notepad") && note.Meta.Contains("Text") && note.Caption.Contains("Lakeside"),
            "English source, kind and sample");
        var choice = new RuleEditor(new SmartRule(RuleField.Kind, "图片"));
        Check(choice.ValueName.Text == "Image" && choice.Rule.Value == "图片", "localized kind keeps stored token");
        choice.Set(new SmartRule(RuleField.Date, "本月"));
        Check(choice.ValueName.Text == "This month" && choice.Rule.Value == "本月", "localized date keeps stored token");
        var custom = new GroupEditor(new ClipGroup("图片"), false, "", [], new SourceIcons());
        Check(custom.GroupName.Text == "图片" && !custom.Dirty, "custom group name unaffected");
        panel.Width = 366;
        RenderExample(panel, "history-en-small", screenshots);
        panel.Width = 806;
        panel.Height = 653;
        panel.Detail(note, false);
        Pump();
        RenderExample(panel, "quick-en", screenshots);
        Check(panel.Page.Content is DetailPage detail && (string)detail.Commit.Content == "Copy",
            "English quick preview action");
        panel.ShowHistory();
        panel.Settings();
        RenderExample(panel, "settings-en", screenshots);
        panel.Width = 366;
        RenderExample(panel, "settings-en-small", screenshots);
        var page = (SettingsPage)panel.Page.Content;
        Check(page.LanguageLabel.Text == "System", "show follow-system option");
        page.SelectSection(SettingsSection.Privacy);
        RenderExample(panel, "privacy-en-small", screenshots);
        void SetLimit(string label, int expected)
        {
            var item = page.ItemLimits().Items.Cast<MenuItem>().Single(m => (string)m.Header == label);
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            WaitFor(() => store.Settings.ItemMiB == expected && page.ItemLimitLabel.Text == label, "numeric setting from " + label);
        }
        SetLimit("By format", 0);
        SetLimit("8 MiB", 8);
        SetLimit("16 MiB", 16);
        page.SelectSection(SettingsSection.Data);
        RenderExample(panel, "data-en-small", screenshots);
        page.SelectSection(SettingsSection.About);
        RenderExample(panel, "about-en-small", screenshots);
        panel.ShowHistory();
        panel.Hide();
        panel.Disconnect();
        panel.Close();
    }
}
