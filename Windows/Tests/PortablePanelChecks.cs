using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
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
        page.NativeMode.IsChecked = true;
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
        page.NativeMode.IsChecked = true;
        page.Submit();
        WaitFor(() => panel.Page.Content is PrivacyPage && history.Settings.Rules[0].PasteNowKind == null, "change back to Windows mode");
        panel.EditExclusion(new Exclusion(ExclusionField.Text, Comparison.Exact, "示例"));
        page = (ExclusionEditor)panel.Page.Content;
        Pump();
        Check(page.NativeMode.IsChecked == true && page.LocalCondition.IsVisible && page.Commit.IsEnabled &&
            AutomationProperties.GetName(page.Field) == "匹配字段 · 文本" &&
            AutomationProperties.GetName(page.Operation) == "匹配方式 · 完全等于", "announce current local field and comparison");
        KeyDown(page.NativeMode, Key.Right);
        Pump();
        Check(page.Portable.IsChecked == true && !page.LocalCondition.IsVisible && page.Condition.IsVisible && page.Dirty &&
            page.ConditionName.Text == "文本包含", "select compatibility even when native comparison has no equivalent");
        static MenuItem Option(ItemsControl owner, string label) =>
            owner.Items.OfType<MenuItem>().Single(x => Equals(x.Header, label));
        static void Pick(ItemsControl owner, string label) =>
            Option(owner, label).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(page.ConditionMenu().Items.Count == 7, "all seven portable comparisons are available directly");
        Pick(page.ConditionMenu(), "剪贴板类型");
        Pump();
        Check(page.ChooseValue.IsVisible && AutomationProperties.GetName(page.Condition) == "PasteNow 条件 · 剪贴板类型",
            "format chooser and accessible name follow selection");
        KeyDown(page.Portable, Key.Left);
        Pump();
        Check(page.OperationName.Text == "完全等于" && !page.Dirty && !page.Condition.IsVisible,
            "reverting mode preserves even an incompatible local operation");
        KeyDown(page.NativeMode, Key.End);
        foreach (MenuItem type in page.FormatMenu().Items)
            Check(PasteNowCondition.SupportedType(type.InputGestureText, true), "picker emits a supported clipboard type");
        Pick(page.FormatMenu(), "所有图片");
        Check(page.Pattern.Text == "public.image" && page.ConditionName.Text == "剪贴板类型", "restore chosen portable mode and apply type");
        page.TitleBox.Text = "不保存图片";
        page.Enabled.IsChecked = false;
        RenderExample(panel, "rule-format", screenshots);
        page.Submit();
        WaitFor(() => panel.Page.Content is PrivacyPage && history.Settings.Rules.Length == 2, "save the selected portable format");
        var stored = history.Settings.Rules[1];
        Check(stored is { PasteNowKind: "pasteboardType", Pattern: "public.image", Field: ExclusionField.Format,
            Comparison: Comparison.Exact, Enabled: false }, "write effective field without losing the disabled state");
        var privacy = (PrivacyPage)panel.Page.Content;
        var menu = privacy.PresetMenu();
        var portable = Option(menu, "兼容 PasteNow");
        Check(menu.Items.OfType<MenuItem>().Count() == 9 && portable.Items.Count == 6 &&
            AutomationProperties.GetName(privacy.Presets) == "排除规则预设", "name preset button and keep two families separate");
        Check(Option(portable, "图片").InputGestureText == "已添加", "indicate a condition already exists even if renamed");
        Pick(portable, "图片");
        page = (ExclusionEditor)panel.Page.Content;
        Check(page.TitleBox.Text == "不保存图片" && !page.Dirty && page.Enabled.IsChecked == false,
            "reopening a preset never resets the existing name or enables a disabled rule");
        KeyDown(panel, Key.Escape);
        privacy = (PrivacyPage)panel.Page.Content;
        Pick(Option(privacy.PresetMenu(), "兼容 PasteNow"), "网易 UU 远程");
        page = (ExclusionEditor)panel.Page.Content;
        RenderExample(panel, "rule-mac-folder", screenshots);
        Check(page.PortableHint.Text.Contains("Mac 目录") && page.ChooseValue.IsVisible && !page.Dirty,
            "warn before using the Mac-specific path on Windows");
        page.Pattern.Text = @"D:\文档\私有";
        Check(!page.PortableHint.Text.Contains("Mac 目录"), "warning follows edited path");
        page.Submit();
        WaitFor(() => panel.Page.Content is PrivacyPage && history.Settings.Rules.Length == 3, "add a folder preset with a local path");
        Check(history.Settings.Rules[2] is { PasteNowKind: "filePathPrefix", PresetId: null }, "editing built-in path drops preset identity");
        panel.EditExclusion();
        page = (ExclusionEditor)panel.Page.Content;
        page.Portable.IsChecked = true;
        panel.Width = 366;
        panel.Height = 418;
        page.Pattern.Text = "    ";
        RenderExample(panel, "rule-folder-small", screenshots);
        Check(page.ConditionName.Text == "文件夹及子目录" && page.ChooseValue.IsVisible &&
            page.ChooseValue.ActualWidth > 76 && page.Condition.ActualWidth > 125 && !page.Commit.IsEnabled,
            "new compatible rule opens at folder choice, trimmed empty paths cannot be saved");
        page.Pattern.Text = "";
        page.NativeMode.IsChecked = true;
        Check(!page.Dirty, "switching modes alone does not change the original draft when restored");
        panel.ShowHistory();
        panel.Hide();
        panel.Disconnect();
        panel.Close();
    }
    private static void CheckPortableSheets(string folder, SerialWorker worker, bool screenshots)
    {
        Directory.CreateDirectory(folder);
        string input = Path.Combine(folder, "Mac-history.json");
        string output = Path.Combine(folder, "history-and-rules.json");
        File.WriteAllText(input, PortableFixture());
        using var history = History.Demo(Examples.Create(DateTime.Now));
        var panel = new MainWindow(history, worker)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -22500, Top = -23000,
            ShowInTaskbar = false, ShowActivated = false, Width = 436, Height = 748
        };
        panel.Show();
        WaitFor(() => panel.List.Items.Count == 8 && panel.List.IsHitTestVisible, "load portable transfer fixtures");
        var db = OffscreenDatabase(panel);

        void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        TransferSheet Import() => new("从 PasteNow 导入", input, "Database", t => panel.PreparePortableImport(input, t));
        TransferSheet Export(ClipGroup? group = null) => new("导出为 PasteNow 格式", output, "Save",
            t => panel.PreparePortableExport(output, group, t));
        Task<string?> Show(TransferSheet sheet, Window? owner = null)
        {
            var active = panel.RunTransfer(owner ?? panel, sheet.Heading.Text, () => sheet);
            WaitFor(() => sheet.Apply.IsVisible || sheet.Cancel.Content as string == "关闭", "finish portable review");
            Pump();
            return active;
        }
        string Apply(TransferSheet sheet, Task<string?> active)
        {
            Click(sheet.Apply);
            WaitFor(() => active.IsCompleted && !db.Searching, "commit the reviewed selection");
            return active.Result ?? throw new Exception("unexpected cancellation");
        }

        var sheet = Import();
        var run = Show(sheet);
        Check(sheet.RulesCard.IsVisible && sheet.IncludeRules.IsChecked == false && sheet.Apply.IsEnabled &&
            sheet.RuleCounts.Text.Contains("可新增 5 条") && sheet.RuleCounts.Text.Contains("重复 1 条") &&
            sheet.RuleCounts.Text.Contains("不支持 5 条") && sheet.RuleList.Items.Count == 0,
            "show counts, keep sensitive details private until explicitly expanded");
        RenderExample(panel, "portable-import", screenshots);
        Click(sheet.InspectRules);
        sheet.IncludeRules.IsChecked = true;
        WaitFor(() => sheet.RuleList.IsVisible && sheet.RuleList.Items.Count == 5, "review newly imported rules");
        Theme.Apply("Dark");
        RenderExample(panel, "portable-rules", screenshots);
        Theme.Apply("Light");
        Click(sheet.InspectRules);
        Check(sheet.RuleList.Items.Count == 0, "closing review removes sensitive rows");
        KeyDown(panel, Key.Escape);
        WaitFor(() => run.IsCompleted && run.Result == null && history.Items.Length == 8 && history.Settings.Rules.Length == 0,
            "Escape cancels the reviewed history and rule batch");

        sheet = Import();
        run = Show(sheet, db);
        sheet.IncludeRules.IsChecked = true;
        var local = new Exclusion(ExclusionField.Text, Comparison.Exact, "LOCAL");
        var save = panel.SaveRules([], [local]);
        WaitFor(() => save.IsCompleted && save.Result, "change conditions while awaiting review");
        Click(sheet.Apply);
        WaitFor(() => sheet.Detail.Text.Contains("规则已变化"), "refuse stale review without writing");
        Check(history.Items.Length == 8 && history.Settings.Rules.Single() == local && !sheet.RulesCard.IsVisible,
            "other window's settings won and details cleared");
        Click(sheet.Cancel);
        WaitFor(() => run.IsCompleted && run.Result == null, "close unsuccessful import");

        sheet = Import();
        run = Show(sheet);
        Check(Apply(sheet, run).Contains("新增 6 条") && history.Items.Length == 14 && history.Settings.Rules.Single() == local,
            "default applies the history only");
        File.WriteAllText(input, PortableFixture(false));
        panel.Privacy();
        var privacy = (PrivacyPage)panel.Page.Content;
        sheet = Import();
        run = Show(sheet, db);
        Check(sheet.Summary.Text.Contains("仅导入") && !sheet.Apply.IsEnabled, "rules only requires explicit checkbox");
        Click(sheet.Apply);
        Check(!run.IsCompleted && history.Settings.Rules.Single() == local, "disabled action cannot commit");
        sheet.IncludeRules.IsChecked = true;
        Check(sheet.Apply.IsEnabled && Apply(sheet, run) == "新增 5 条排除规则", "rule-only completion count");
        Check(privacy.Rules.Items.Count == 6 && privacy.Count.Text.Contains("4 / 6") && history.Items.Length == 14,
            "update already-open settings along with stored rules");
        sheet = Import();
        run = Show(sheet, db);
        Check(!sheet.IncludeRules.IsEnabled && !sheet.Apply.IsVisible && sheet.RuleCounts.Text.Contains("重复 6 条"),
            "no empty commit after a rules-only reimport");
        Click(sheet.Cancel);
        WaitFor(() => run.IsCompleted, "close review of duplicate rules");
        panel.ShowHistory();
        sheet = Export();
        run = Show(sheet);
        Check(sheet.IncludeRules.IsChecked == false && sheet.Apply.IsEnabled && sheet.RuleCounts.Text.Contains("可导出 5 条"),
            "separate opt-in for export");
        Check(!Apply(sheet, run).Contains("规则") && ReadPortable(File.ReadAllText(output)).Exclusions == 0,
            "no rules included by default");
        panel.Width = 366;
        panel.Height = 418;
        sheet = Export();
        run = Show(sheet);
        sheet.IncludeRules.IsChecked = true;
        Pump();
        double top = sheet.Heading.TranslatePoint(new Point(), panel).Y;
        double bottom = sheet.Apply.TranslatePoint(new Point(), panel).Y;
        sheet.Review.ScrollToBottom();
        RenderExample(panel, "portable-export-small", screenshots);
        Check(sheet.Apply.IsEnabled && sheet.Review.VerticalOffset > 0 && sheet.Included.Text == "含 5 条规则" &&
            sheet.Heading.TranslatePoint(new Point(), panel).Y == top && top > 0 &&
            sheet.Apply.TranslatePoint(new Point(), panel).Y == bottom && bottom + sheet.Apply.ActualHeight < panel.ActualHeight,
            "scroll the details while keeping filename, explicit choice and commit in place");
        Check(Apply(sheet, run).Contains("5 条排除规则") && ReadPortable(File.ReadAllText(output)).Exclusions == 5,
            "explicit export contains reviewed rules");
        sheet = Export(history.Groups.Single(g => g.Key == "Pinned"));
        run = Show(sheet);
        Check(!sheet.RulesCard.IsVisible && sheet.Apply.IsEnabled, "no rule choice when exporting a list");
        Check(!Apply(sheet, run).Contains("规则") && ReadPortable(File.ReadAllText(output)).Exclusions == 0,
            "scoped export cannot leak rules");
        db.Close();
        panel.Hide();
        panel.Disconnect();
        panel.Close();
    }
}
