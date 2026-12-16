using System;
using System.IO;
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
    private static void CheckPortableEditor(SerialWorker worker, bool screenshots)
    {
        if (screenshots) Directory.CreateDirectory(".build/previews");
        using var history = History.Demo(Examples.Demo(DateTime.Now));
        var panel = new MainWindow(history, worker)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -22500, Top = -23000,
            ShowInTaskbar = false, ShowActivated = false, Width = 436, Height = 672
        };
        panel.Show();
        WaitFor(() => panel.List.Items.Count == 9, "editor test homepage");
        var source = PortableRule("textContains", "仅供内部使用");
        panel.EditExclusion(source);
        Pump();
        var page = (ExclusionEditor)panel.Page.Content;
        Check(page.Portable.IsChecked == true && page.PortableHint.Text.Contains("64 KiB") && !page.Dirty, "show portable meaning");
        page.Portable.IsChecked = false;
        Check(page.Dirty && !page.PortableHint.IsVisible, "changing matching mode marks unsaved changes");
        page.Portable.IsChecked = true;
        page.TitleBox.Text = "内部资料";
        RenderExample(panel, "rule-portable", screenshots);
        page.Submit();
        WaitFor(() => panel.Page.Content is PrivacyPage && history.Settings.Rules.Length == 1, "save a compatible condition");
        var now = history.Settings.Rules[0];
        Check(now.SameAs(source) && now.PresetId == "example" && now.Name == "内部资料" && now.Summary.Contains("PasteNow"),
            "rename without losing the preset or mode");
        panel.EditExclusion(now);
        page = (ExclusionEditor)panel.Page.Content;
        page.Pattern.Text = "更新";
        page.Submit();
        WaitFor(() => panel.Page.Content is PrivacyPage && history.Settings.Rules[0].Pattern == "更新", "update portable pattern");
        Check(history.Settings.Rules[0].PresetId == null && history.Settings.Rules[0].PasteNowKind == "textContains",
            "editing the pattern removes stale preset metadata");
        panel.EditExclusion(history.Settings.Rules[0]);
        page = (ExclusionEditor)panel.Page.Content;
        page.Portable.IsChecked = false;
        page.Submit();
        WaitFor(() => panel.Page.Content is PrivacyPage && history.Settings.Rules[0].PasteNowKind == null, "change back to Windows mode");
        panel.EditExclusion(new Exclusion(ExclusionField.Text, Comparison.Exact, "示例"));
        page = (ExclusionEditor)panel.Page.Content;
        Pump();
        Check(!page.Portable.IsVisible && page.Commit.IsEnabled, "ordinary exact match has no portable equivalent");
        panel.ShowHistory();
        panel.Hide();
        panel.Disconnect();
        panel.Close();
    }
}
