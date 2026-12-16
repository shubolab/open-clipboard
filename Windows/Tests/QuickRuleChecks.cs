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
    private static void CheckQuickRules(SerialWorker io, bool screenshots)
    {
        string longText = new string('长', 119) + "🌱" + new string('文', 500);
        var large = RuleSuggestion.For(Clip.FromText(longText, "Open Clipboard"));
        Check(large.Single().Rule.Pattern.Length == 119 && large.Single().Editable,
            "no surrogate split or full-text suggestion over the byte limit");
        Check(RuleSuggestion.Sample(" \r\n  合同草稿  \r\n第二行") == "合同草稿", "keyword from first line");
        var pathLabel = QuickRulePage.ShortLabel(@"D:\资料来源\" + new string('树', 9) + "🌱" +
            new string('中', 105) + @"\印刷部\湖畔🌱.pdf");
        Check(pathLabel.StartsWith(@"D:\资料来源\") && pathLabel.Contains("…") && pathLabel.EndsWith(@"\印刷部\湖畔🌱.pdf") &&
            new System.Text.UTF8Encoding(false, true).GetByteCount(pathLabel) > 0, "long paths retain both ends and valid pairs");
        Check(!RuleSuggestion.For(Clip.FromFiles([@"C:\data.txt"], "explorer")).Any(s => s.Id == "Folder"),
            "never offer a drive root as directory prefix");
        var images = RuleSuggestion.For(Clip.FromImage(Pixels(), "studio"));
        Check(images.All(s => !s.Preselect) && images[0].Rule.Matches(new CaptureInput("app", ["CF_DIBV5"]), []),
            "broad image or app criteria require explicit selection");
        var atLimit = Enumerable.Range(0, Exclusion.Limit - 1)
            .Select(i => new Exclusion(ExclusionField.Text, Comparison.Exact, "sample" + i)).ToArray();
        Fails<InvalidDataException>(() => RuleSuggestion.Combine(atLimit, images.Select(i => i.Rule), out _),
            "oversized batch rejected as a unit");
        var paused = images[0].Rule.Toggle();
        var combined = RuleSuggestion.Combine([paused], images.Select(i => i.Rule), out int duplicates);
        Check(combined.Length == 2 && combined[0] == paused && !combined[0].Enabled && duplicates == 1,
            "do not silently enable disabled conditions");

        const string custom = "Studio Canvas Selection";
        const string note = "内部草稿 · 第四季度画册\n请等终审后再发布。";
        string[] paths = [@"C:\设计\湖畔\封面.png", @"D:\项目归档\画册与手记\冬季版\送审\印刷样张\日落封面.pdf"];
        using var store = History.Demo([
            new CaptureInput("studio", [custom, "CF_UNICODETEXT"]) { Text = note }.Filter(new Preferences()).Entries[0],
            new Entry(Clip.FromFiles(paths, "explorer"))
        ]);
        var text = store.Items.Single(c => c.Text == note);
        store.Rename(text.Id, "对外展示的标题");
        var panel = new MainWindow(store, io)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Top = -24000, Left = -24000,
            ShowActivated = false, ShowInTaskbar = false, Width = 436, Height = 694
        };
        panel.Show();
        WaitFor(() => panel.List.Items.Count == 2, "new quick rule fixture");
        panel.Search.Text = "第四季度";
        var menu = new ContextMenu();
        panel.AddExclusions(menu, (Row)panel.List.SelectedItem, action => action());
        var command = menu.Items.OfType<MenuItem>().First();
        Check((string)command.Header == "添加排除规则…", "one-click access from the row menu");
        command.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Pump();
        var page = (QuickRulePage)panel.Page.Content;
        Check(page.Get("Text").Editor?.Text == "内部草稿 · 第四季度画册" && page.Get("Exact").Current.Pattern == note &&
            page.Get("Text").Toggle.IsChecked == true && !page.Dirty, "defaults derived from original payload, not title");
        page.Get("Text").Editor!.Text = "   ";
        Check(!page.Commit.IsEnabled && page.Dirty, "no blank keyword");
        page.Get("Text").Editor!.Text = new string('密', 342);
        Check(!page.Commit.IsEnabled && page.Status.Text.Contains("1,024"), "test UTF-8 bytes instead of character count");
        page.Get("Text").Editor!.Text = "内部草稿";
        page.Get("Format0").Toggle.IsChecked = true;
        Check(page.Commit.IsEnabled && page.Status.Text.Contains("2 项"), "actual new rule count");
        RenderExample(panel, "quick-rules", screenshots);
        page.Submit();
        page.Submit();
        WaitFor(() => panel.Page.Content == null && store.Settings.Rules.Length == 2, "save both once");
        Check(store.Items.Length == 2 && store.Get(text.Id).Item.Title == "对外展示的标题" && panel.Search.Text == "第四季度",
            "preserve historical data, title, group and search");
        var live = store.Settings.Clone();
        live.Paused = false;
        CaptureResult Copy(string value, params string[] formats) => new CaptureInput("word", formats) { Text = value }.Filter(live);
        Check(Copy("内部草稿 · 新文件").Entries.Length == 0 && Copy("普通文件", custom).Entries.Length == 0 &&
            Copy("普通文件").Entries.Length == 1, "any one chosen condition blocks, unrelated content passes");
        panel.SuggestRules((Row)panel.List.SelectedItem);
        page = (QuickRulePage)panel.Page.Content;
        page.Get("Text").Editor!.Text = "内部草稿";
        Check(!page.Get("Format0").Toggle.IsEnabled && !page.Commit.IsEnabled && page.Status.Text.Contains("跳过"),
            "reopening shows existing conditions and prevents duplicate submission");
        page.Get("Text").Editor!.Text = "内部草稿 · 第四季度画册";
        KeyDown(panel, Key.Escape);
        panel.Search.Text = "日落封面";
        panel.SuggestRules((Row)panel.List.SelectedItem);
        page = (QuickRulePage)panel.Page.Content;
        Check(page.Get("File").Current.Pattern == "日落封面.pdf" && page.Get("Extension").Current.Pattern == ".pdf" &&
            page.Get("Folder").Current.Pattern.EndsWith(@"印刷样张\") && page.Category.Text.Contains("2"),
            "file-specific choices follow the best search result");
        page.Get("Path").Editor!.Text = @"\冬季版\送审\";
        page.Get("Folder").Toggle.IsChecked = true;
        Theme.Apply("Dark");
        RenderExample(panel, "quick-rules-files", screenshots);
        panel.Width = 366;
        panel.Height = 416;
        Pump();
        page.Scroll.ScrollToEnd();
        RenderExample(panel, "quick-rules-small", screenshots);
        Check(page.Scroll.VerticalOffset > 0 && page.Commit.IsVisible, "small panel scrolls to the final input while preserving actions");
        page.Submit();
        WaitFor(() => panel.Page.Content == null && store.Settings.Rules.Length == 5, "one save for file batch");
        live = store.Settings.Clone();
        live.Paused = false;
        var report = new CaptureInput("explorer", ["CF_HDROP"]) { Paths = [.. paths,
            @"D:\冬季版\送审\new.txt", @"D:\项目归档\画册与手记\冬季版\送审\印刷样张2\文件.pdf", @"E:\普通文件.pdf"] }.Filter(live);
        Check(report.Entries.Length == 2 && report.Skipped == 3, "split files retain unrelated paths");
        Check(panel.Search.Text == "日落封面" && store.Items.Length == 2, "restore original query after file condition");
        Theme.Apply("Light");
        panel.Disconnect();
        panel.Close();
    }
}
