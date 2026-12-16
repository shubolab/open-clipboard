using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

public partial class RuleEditor : UserControl
{
    private static readonly string[] Fields = ["创建日期", "内容类型", "文字包含", "文字不包含", "来源应用", "文件扩展名", "正文包含"];
    private RuleField field;
    internal event Action? Removed;
    internal event Action? Changed;
    internal event Action? ChooseSource;
    internal SmartRule Rule => new(field, Input.Visibility == Visibility.Visible ? Input.Text : ValueName.Text);

    internal RuleEditor(SmartRule rule)
    {
        InitializeComponent();
        Set(rule);
    }

    internal static void Pick(Button owner, IEnumerable<string> options, Action<string> select)
    {
        var menu = new ContextMenu { PlacementTarget = owner, Placement = PlacementMode.Bottom };
        foreach (string option in options)
        {
            var entry = new MenuItem { Header = new TextBlock { Text = option } };
            entry.Click += (_, _) => select(option);
            menu.Items.Add(entry);
        }
        menu.IsOpen = true;
    }

    internal void Set(SmartRule rule)
    {
        field = rule.Field;
        FieldName.Text = Fields[(int)field];
        bool dropdown = field == RuleField.Kind || field == RuleField.Date && SmartRule.Dates.Contains(rule.Value);
        Choice.Visibility = dropdown ? Visibility.Visible : Visibility.Collapsed;
        Input.Visibility = dropdown ? Visibility.Collapsed : Visibility.Visible;
        Sources.Visibility = field == RuleField.Source ? Visibility.Visible : Visibility.Collapsed;
        ValueName.Text = dropdown ? rule.Value : "";
        Hint.Text = field switch
        {
            RuleField.Body => "只匹配正文，不搜索标题",
            RuleField.Extension => "例如 pdf, png, jpg",
            RuleField.Source => "例如 chrome, notepad.exe",
            RuleField.Date => "指定日期，例如 2026-12-16",
            _ => "输入标题或正文中的关键词"
        };
        Input.Text = dropdown ? "" : rule.Value;
        UpdateHint();
        Changed?.Invoke();
    }

    private void FieldClicked(object sender, RoutedEventArgs e) => Pick(Field, Fields, name =>
    {
        var next = (RuleField)Array.IndexOf(Fields, name);
        if (next == field && field != RuleField.Date) return;
        Set(new SmartRule(next, next switch { RuleField.Kind => "文本", RuleField.Date => "今天", _ => "" }));
        if (Input.IsVisible) Input.Focus();
    });

    private void ValueClicked(object sender, RoutedEventArgs e) =>
        Pick(Choice, field == RuleField.Kind ? SmartRule.Kinds : [.. SmartRule.Dates, "指定日期…"], value =>
        {
            Set(new SmartRule(field, value == "指定日期…" ? DateTime.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : value));
            if (Input.IsVisible) { Input.Focus(); Input.SelectAll(); }
        });

    private void UpdateHint() => Hint.Visibility = Input.Visibility == Visibility.Visible && Input.Text.Length == 0
        ? Visibility.Visible : Visibility.Collapsed;
    private void ValueChanged(object sender, TextChangedEventArgs e) { UpdateHint(); Changed?.Invoke(); }
    private void RemoveClicked(object sender, RoutedEventArgs e) => Removed?.Invoke();
    private void SourcesClicked(object sender, RoutedEventArgs e) => ChooseSource?.Invoke();
}
