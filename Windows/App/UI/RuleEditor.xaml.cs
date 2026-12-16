using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

public partial class RuleEditor : UserControl
{
    private static readonly string[] Fields = ["创建日期", "内容类型", "文字包含", "文字不包含", "来源应用", "文件扩展名",
        "正文包含", "首个文件后缀", "类型标识", "最近 N 天", "历史搜索", "日期范围"];
    private static readonly RuleField[] Local = [RuleField.Date, RuleField.PastDays, RuleField.Kind, RuleField.Source,
        RuleField.HistorySearch, RuleField.Contains, RuleField.Excludes, RuleField.Extension];
    private static readonly RuleField[] Portable = [RuleField.Body, RuleField.FileSuffix, RuleField.UniformType, RuleField.PortableDate];
    private static readonly (string Name, string Value)[] Types =
    [
        ("文本", "public.text"), ("图片", "public.image"), ("链接", "public.url"), ("文件", "public.file-url"),
        ("PDF", PdfData.Apple), ("PNG", "public.png"), ("JPEG", "public.jpeg"), ("HTML", "public.html"),
        ("RTF", "public.rtf"), ("颜色", "com.apple.cocoa.pasteboard.color")
    ];
    private RuleField field;
    private string selectedValue = "";
    internal event Action? Removed;
    internal event Action? Changed;
    internal event Action? ChooseSource;
    internal SmartRule Rule => new(field, Input.Visibility == Visibility.Visible ? Input.Text : selectedValue);

    internal RuleEditor(SmartRule rule)
    {
        InitializeComponent();
        Set(rule);
    }

    internal static void Pick(Button owner, IEnumerable<string> options, Action<string> select, Func<string, string>? label = null)
    {
        var menu = new ContextMenu { PlacementTarget = owner, Placement = PlacementMode.Bottom };
        foreach (string option in options)
        {
            var entry = new MenuItem { Header = new TextBlock { Text = label?.Invoke(option) ?? option } };
            entry.Click += (_, _) => select(option);
            menu.Items.Add(entry);
        }
        menu.IsOpen = true;
    }

    internal void Set(SmartRule rule)
    {
        field = rule.Field;
        FieldName.Text = Fields[(int)field];
        bool dropdown = field == RuleField.Kind || field is RuleField.Date or RuleField.PortableDate && SmartRule.Dates.Contains(rule.Value);
        Choice.Visibility = dropdown ? Visibility.Visible : Visibility.Collapsed;
        Input.Visibility = dropdown ? Visibility.Collapsed : Visibility.Visible;
        Sources.Visibility = field == RuleField.Source ? Visibility.Visible : Visibility.Collapsed;
        Suggestions.Visibility = field is RuleField.UniformType or RuleField.PastDays ? Visibility.Visible : Visibility.Collapsed;
        Suggestions.Content = field == RuleField.UniformType ? "常用类型…" : "常用天数…";
        Input.MaxLength = SmartRule.ValueLimit(field);
        AutomationProperties.SetName(Input, Fields[(int)field] + " · 条件内容");
        AutomationProperties.SetName(Field, Fields[(int)field] + " · 更改条件");
        selectedValue = dropdown ? rule.Value : "";
        ValueName.Text = Words.RuleValue(selectedValue);
        Hint.Text = field switch
        {
            RuleField.Body => "保留两端空格",
            RuleField.Extension => "例如 pdf, png, jpg",
            RuleField.FileSuffix => "一个后缀，例如 pdf 或 tar.gz",
            RuleField.UniformType => "例如 public.image",
            RuleField.PastDays => "天数，例如 7",
            RuleField.HistorySearch => "例如 记事本 设计",
            RuleField.Source => "例如 chrome, notepad.exe",
            RuleField.Date or RuleField.PortableDate => "指定日期，例如 2026-12-16",
            _ => "输入标题或正文中的关键词"
        };
        Explanation.Text = field switch
        {
            RuleField.Body => "按 PasteNow 正文匹配，导入的摘要可能与原文不同。",
            RuleField.FileSuffix => "只检查第一个文件，兼容 PasteNow 导入的文件路径。",
            RuleField.UniformType => "精确匹配 PasteNow 主类型或次类型，区分大小写。",
            RuleField.PastDays => "从当前时刻倒推，每天按 24 小时计。",
            RuleField.HistorySearch => "用空格分隔关键词，标题、正文和来源可分别命中。",
            RuleField.PortableDate => "沿用 PasteNow 日期边界，昨天和指定日期包括次日零点。",
            RuleField.Extension => "任一文件符合即可。多个扩展名用逗号分隔。",
            _ => ""
        };
        Explanation.Visibility = Explanation.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetHelpText(Input, Explanation.Text.Length > 0 ? Explanation.Text : Hint.Text);
        Input.Text = dropdown ? "" : rule.Value;
        UpdateHint();
        Changed?.Invoke();
    }

    private void FieldClicked(object sender, RoutedEventArgs e) => FieldMenu().IsOpen = true;

    internal ContextMenu FieldMenu()
    {
        var menu = new ContextMenu { PlacementTarget = Field, Placement = PlacementMode.Bottom };
        foreach (var next in Local.Concat(Portable))
        {
            if (next == Portable[0]) menu.Items.Add(new Separator());
            string title = Fields[(int)next];
            var entry = new MenuItem { Header = title, IsChecked = next == field,
                InputGestureText = Portable.Contains(next) ? "PasteNow" : "" };
            entry.Click += (_, _) => Choose(next);
            menu.Items.Add(entry);
        }
        return menu;
    }

    internal void Choose(RuleField next)
    {
        if (next == field && (field is not (RuleField.Date or RuleField.PortableDate) || Choice.IsVisible)) return;
        Set(new SmartRule(next, next switch
        {
            RuleField.Kind => SmartRule.Kinds[0], RuleField.Date or RuleField.PortableDate => SmartRule.Dates[0],
            RuleField.PastDays => "7", _ => ""
        }));
        if (Input.IsVisible) { Input.Focus(); Input.SelectAll(); }
    }

    internal ContextMenu SuggestionMenu()
    {
        var menu = new ContextMenu { PlacementTarget = Suggestions, Placement = PlacementMode.Bottom };
        var current = field;
        var rows = current == RuleField.UniformType ? Types :
            new[] { "1", "3", "7", "14", "30", "60", "90", "180", "365" }.Select(n => (Name: n + " 天", Value: n)).ToArray();
        foreach (var (title, value) in rows)
        {
            var entry = new MenuItem { Header = title, IsChecked = Input.Text == value,
                InputGestureText = current == RuleField.UniformType ? value : "" };
            entry.Click += (_, _) =>
            {
                if (current != field) return;
                Input.Text = value;
                Input.Focus();
                Input.SelectAll();
            };
            menu.Items.Add(entry);
        }
        return menu;
    }

    private void SuggestionsClicked(object sender, RoutedEventArgs e) => SuggestionMenu().IsOpen = true;

    private void ValueClicked(object sender, RoutedEventArgs e) =>
        Pick(Choice, field == RuleField.Kind ? SmartRule.Kinds : [.. SmartRule.Dates, "指定日期…"], value =>
        {
            Set(new SmartRule(field, value == "指定日期…" ? DateTime.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : value));
            if (Input.IsVisible) { Input.Focus(); Input.SelectAll(); }
        }, Words.RuleValue);

    private void UpdateHint() => Hint.Visibility = Input.Visibility == Visibility.Visible && Input.Text.Length == 0
        ? Visibility.Visible : Visibility.Collapsed;
    private void ValueChanged(object sender, TextChangedEventArgs e) { UpdateHint(); Changed?.Invoke(); }
    private void RemoveClicked(object sender, RoutedEventArgs e) => Removed?.Invoke();
    private void SourcesClicked(object sender, RoutedEventArgs e) => ChooseSource?.Invoke();
}
