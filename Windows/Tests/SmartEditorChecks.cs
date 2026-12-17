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
    private static void CheckSmartEditor(SerialWorker worker, bool screenshots)
    {
        if (screenshots) Directory.CreateDirectory(".build/previews");
        var now = DateTime.UtcNow;
        using var history = History.Demo([
            new Entry(Clip.FromFiles([@"C:\设计\春日手册.pdf", @"C:\设计\封面.jpg"], "explorer")),
            new Entry(Clip.FromFiles([@"C:\设计\封面.jpg", @"C:\设计\春日手册.pdf"], "explorer")),
            new Entry(Clip.FromText("春日设计初稿", "notepad")),
            new Entry(Clip.FromText("设计简报", "notepad").With(time: now.AddDays(-8)))
        ]);
        var panel = new MainWindow(history, worker)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -22000, Top = -22000,
            ShowInTaskbar = false, ShowActivated = false, Width = 436, Height = 640
        };
        panel.Show();
        WaitFor(() => panel.List.Items.Count == 4, "preview rule fixtures");
        panel.EditGroup(null, true, "设计文档");
        Pump();
        var editor = (GroupEditor)panel.Page.Content;
        RuleEditor Row(int index) => (RuleEditor)editor.Rules.Children[index];
        static void Select(ContextMenu menu, string label)
        {
            menu.Items.OfType<MenuItem>().Single(item => item.Header as string == label)
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump();
        }
        var fields = Row(0).FieldMenu().Items.OfType<MenuItem>().ToArray();
        Check(fields.Length == Enum.GetValues(typeof(RuleField)).Length &&
            fields.Count(i => i.InputGestureText == "PasteNow") == 4 && fields.Single(i => i.IsChecked).Header as string == "创建日期",
            "all local and portable predicates with current selection");
        Select(Row(0).FieldMenu(), "类型标识");
        Check(!editor.Commit.IsEnabled && Row(0).Input.IsVisible && Row(0).Suggestions.IsVisible &&
            Row(0).Explanation.Text.Contains("区分大小写"), "new type needs a choice, with exact-match guidance");
        Row(0).Input.Text = "invalid type";
        Check(!editor.Commit.IsEnabled && editor.Status.Text.Contains("空白"), "no partial save on invalid UTI");
        Select(Row(0).SuggestionMenu(), "文件");
        Check(Row(0).Rule.Value == "public.file-url" && Row(0).Choice.IsVisible && Row(0).ValueName.Text == Words.File &&
            Row(0).TypeId.Text == "public.file-url" && editor.Commit.IsEnabled, "show type name and exact identifier");
        WaitFor(() => editor.Status.Text.Contains("匹配 2 条"), "portable primary matches both file batches");
        editor.Add(new SmartRule(RuleField.FileSuffix, "*.PDF"));
        Check(!Row(1).Suggestions.IsVisible && Row(1).Rule.Value == "pdf", "only one suffix input and normalized value");
        WaitFor(() => editor.Status.Text.Contains("匹配 1 条"), "file extension uses the first item");
        RenderExample(panel, "smart-types", screenshots);
        editor.GroupName.Focus();
        KeyDown(editor.GroupName, Key.Enter);
        WaitFor(() => panel.Page.Content == null && panel.List.Items.Count == 1, "commit typed filters from the keyboard");
        var initial = history.Groups.Single(g => g.Name == "设计文档");
        Check(initial.Rules.Length == 2 && ((Row)panel.List.Items[0]).Clip.Paths[0].EndsWith("pdf"), "matching record remains after save");
        panel.EditGroup(initial, true);
        Pump();
        editor = (GroupEditor)panel.Page.Content;
        Check(!editor.Dirty && Row(0).Rule.Field == RuleField.UniformType && Row(1).Rule.Field == RuleField.FileSuffix,
            "editing reopens the exact predicate types");
        Select(Row(0).FieldMenu(), "最近 N 天");
        Check(Row(0).Rule.Value == "7" && Row(0).Suggestions.IsVisible, "rolling date starts with a valid week");
        Row(0).Input.Text = "365001";
        Check(!editor.Commit.IsEnabled && editor.Status.Text.Contains("365000"), "disable invalid day count");
        Select(Row(0).SuggestionMenu(), "7 天");
        Select(Row(1).FieldMenu(), "历史搜索");
        editor.GroupName.Text = "一周内的设计笔记";
        Row(1).Input.Text = "设计 记事本";
        WaitFor(() => editor.Status.Text.Contains("匹配 1 条"), "keyword search and elapsed time agree");
        panel.Width = 360;
        Pump();
        Check(Row(0).Suggestions.ActualWidth > 30 && editor.Commit.IsVisible &&
            Row(1).Input.ActualWidth > 150, "narrow layout keeps controls reachable");
        RenderExample(panel, "smart-keywords", screenshots);
        editor.Submit();
        WaitFor(() => panel.Page.Content == null && panel.List.Items.Count == 1 &&
            ((Row)panel.List.Items[0]).Clip.Text == "春日设计初稿", "live count matches saved group");
        panel.EditGroup(null, true, "迁移筛选");
        Pump();
        editor = (GroupEditor)panel.Page.Content;
        Row(0).Set(new SmartRule(RuleField.PortableDate, "2026-01-01"));
        Check(Row(0).Input.IsVisible && Row(0).Explanation.Text.Contains("零点"), "portable date explains inclusive boundaries");
        Select(Row(0).FieldMenu(), "日期范围");
        Check(Row(0).Rule.Field == RuleField.PortableDate && Row(0).Choice.IsVisible, "switching back to a preset preserves date semantics");
        Select(Row(0).FieldMenu(), "正文包含");
        Row(0).Input.Text = " 春日 ";
        Check(Row(0).Rule.Value == " 春日 " && Row(0).Input.MaxLength == 4096, "literal is not trimmed when edited");
        Row(0).Input.Text = new string('字', 1366);
        Check(!editor.Commit.IsEnabled && editor.Status.Text.Contains("4096"), "byte limit checked independently of character count");
        panel.ShowHistory();
        panel.Hide();
        panel.Disconnect();
        panel.Close();
    }
}
