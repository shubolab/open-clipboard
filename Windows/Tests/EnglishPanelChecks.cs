using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    // Use only the English samples here. User-created groups and clips must
    // remain in their original language, even with an English display.
    private static void CheckEnglishLabels(FrameworkElement surface, string page)
    {
        var mixed = new HashSet<string>();
        void Read(string? value)
        {
            if (value != null && value != "简体中文" && Regex.IsMatch(value, @"[\u3400-\u9fff]"))
                mixed.Add(value);
        }
        void Visit(DependencyObject node)
        {
            if (node is FrameworkElement control)
            {
                if (!control.IsVisible) return;
                if (control is TextBlock label) Read(label.Text);
                Read(AutomationProperties.GetName(control));
                Read(AutomationProperties.GetHelpText(control));
                Read(control.ToolTip as string);
            }
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); ++i) Visit(VisualTreeHelper.GetChild(node, i));
        }
        Visit(surface);
        Check(mixed.Count == 0, "English visible labels and accessibility in " + page + " " + string.Join(", ", mixed));
    }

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
        void Review(string name)
        {
            RenderExample(panel, name, screenshots);
            CheckEnglishLabels(panel.Surface, name);
        }
        WaitFor(() => panel.List.Items.Count == 9, "English sample history");
        Review("history-en");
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
        Review("history-en-small");
        panel.Width = 806;
        panel.Height = 653;
        panel.Detail(note, false);
        Pump();
        Review("quick-en");
        Check(panel.Page.Content is DetailPage detail && (string)detail.Commit.Content == "Copy",
            "English quick preview action");
        panel.ShowHistory();
        panel.Settings();
        Review("settings-en");
        panel.Width = 366;
        Review("settings-en-small");
        var page = (SettingsPage)panel.Page.Content;
        Check(page.LanguageLabel.Text == "English" && !page.LanguageButton.IsEnabled,
            "sample session shows the active language without a nonfunctional restart switch");
        var saved = new Preferences();
        var local = new SettingsPage(panel, saved, p =>
        {
            saved = p;
            return System.Threading.Tasks.Task.FromResult(true);
        }, new SettingsPosition(), false);
        Check(local.LanguageButton.IsEnabled && local.LanguageLabel.Text == "System", "show follow-system option");
        var languages = local.LanguageMenu().Items.Cast<MenuItem>().ToArray();
        Check(languages.Select(i => i.Header as string).SequenceEqual(["System", "简体中文", "English"]),
            "manual language options use their own names");
        languages[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(saved.Language == UiLanguage.Chinese && local.LanguageLabel.Text == "简体中文" && !Words.IsChinese,
            "language change persists for next launch without a partially translated session");
        page.SelectSection(SettingsSection.Privacy);
        Review("privacy-en-small");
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
        Review("data-en-small");
        page.SelectSection(SettingsSection.About);
        Review("about-en-small");
        panel.Guide(GuideSection.Welcome);
        Review("welcome-en");
        var guide = (GuidePage)panel.Page.Content;
        guide.Select(GuideSection.Keys);
        Review("keys-en");
        guide.Select(GuideSection.Changes);
        Review("changes-en");
        panel.ShowHistory();
        panel.Shortcuts();
        Review("shortcuts-en");
        panel.ShowHistory();
        panel.ManageExcludedApps();
        Review("apps-en");
        panel.ShowHistory();
        panel.Privacy();
        Review("rules-en");
        panel.EditExclusion();
        Review("exclusion-en");
        panel.ShowHistory();
        panel.EditGroup(null, true);
        Review("smart-en");
        panel.ShowHistory();
        var database = OffscreenDatabase(panel);
        database.Table.SelectedItem = database.Table.Items.Cast<DatabaseRow>().First(r => r.Clip.HasFormatting);
        Check(database.CreateRowMenu(false).Items.OfType<MenuItem>().Any(m => m.Header is TextBlock { Text: "Copy as plain text" }),
            "English rich text copy command contains spaces");
        database.UpdateLayout();
        CheckEnglishLabels(database.Surface, "database");
        if (screenshots)
        {
            var ui = database.Surface;
            var bitmap = new RenderTargetBitmap((int)ui.ActualWidth, (int)ui.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(ui);
            File.WriteAllBytes(".build/previews/database-en.png", Pictures.AsPng(bitmap));
        }
        database.Close();
        panel.Width = 366;
        panel.Height = 418;
        panel.MoveSelection(7, true);
        Pump();
        Check(panel.LocateSelection.IsVisible && panel.OutsideLabel.Text.Contains("offscreen") &&
            AutomationProperties.GetName(panel.LocateSelection).Contains("selected"), "compact offscreen count in English");
        Review("selection-en");
        var draft = panel.CreateTextEditor(null, StyledText.Plain("Lakeside"), true);
        draft.Left = draft.Top = -22500;
        draft.Width = draft.MinWidth;
        draft.ShowActivated = draft.ShowInTaskbar = false;
        draft.Show();
        Pump();
        draft.Customize();
        draft.Palette.Move(8, 0);
        Pump();
        CheckEnglishLabels(draft.Surface, "editor toolbar palette");
        CheckToolBounds(draft);
        Check(draft.Palette.Items[0].Caption == "Save" && draft.Commit.Parent == draft.Strip &&
            draft.Palette.Items.Last().Caption == "Find", "English toolbar includes movable save and find");
        if (screenshots)
        {
            var ui = draft.Surface;
            var bitmap = new RenderTargetBitmap((int)ui.ActualWidth, (int)ui.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(ui);
            File.WriteAllBytes(".build/previews/editor-toolbar-en.png", Pictures.AsPng(bitmap));
        }
        draft.Palette.Finish(true);
        draft.Close();
        panel.Hide();
        panel.Disconnect();
        panel.Close();
    }
}
