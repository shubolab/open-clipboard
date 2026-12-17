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
    private static readonly string[] Fields = [Words.CreatedDate, Words.ContentType, Words.IncludesText, Words.DoesNotIncludeText, Words.SourceApp, Words.Extension,
        Words.BodyIncludes, Words.FirstExtension, Words.UniformType, Words.PastDays, Words.HistorySearch, Words.DateRange];
    private static readonly RuleField[] Local = [RuleField.Date, RuleField.PastDays, RuleField.Kind, RuleField.Source,
        RuleField.HistorySearch, RuleField.Contains, RuleField.Excludes, RuleField.Extension];
    private static readonly RuleField[] Portable = [RuleField.Body, RuleField.FileSuffix, RuleField.UniformType, RuleField.PortableDate];
    private static readonly (string Name, string Value)[] Types =
    [
        (Words.Text, "public.text"), (Words.Image, "public.image"), (Words.Link, "public.url"), (Words.File, "public.file-url"),
        ("PDF", PdfData.Apple), ("PNG", "public.png"), ("JPEG", "public.jpeg"), ("HTML", "public.html"),
        ("RTF", "public.rtf"), (Words.Color, "com.apple.cocoa.pasteboard.color")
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

    internal void Set(SmartRule rule, bool manual = false)
    {
        field = rule.Field;
        FieldName.Text = Fields[(int)field];
        string? typeName = field == RuleField.UniformType && !manual
            ? Types.FirstOrDefault(pair => pair.Value == rule.Value).Name : null;
        bool dropdown = typeName != null || field == RuleField.Kind ||
            field is RuleField.Date or RuleField.PortableDate && SmartRule.Dates.Contains(rule.Value);
        Choice.Visibility = dropdown && field != RuleField.Kind ? Visibility.Visible : Visibility.Collapsed;
        Kinds.Visibility = field == RuleField.Kind ? Visibility.Visible : Visibility.Collapsed;
        Input.Visibility = dropdown ? Visibility.Collapsed : Visibility.Visible;
        Sources.Visibility = field == RuleField.Source ? Visibility.Visible : Visibility.Collapsed;
        Suggestions.Visibility = !dropdown && field is RuleField.UniformType or RuleField.PastDays ? Visibility.Visible : Visibility.Collapsed;
        Suggestions.Content = field == RuleField.UniformType ? Words.CommonTypes : Words.CommonDays;
        Input.MaxLength = SmartRule.ValueLimit(field);
        AutomationProperties.SetName(Input, Fields[(int)field] + Words.ConditionSuffix);
        AutomationProperties.SetName(Field, Fields[(int)field] + Words.ChangeConditionSuffix);
        selectedValue = dropdown ? rule.Value : "";
        ValueName.Text = typeName ?? string.Join(" / ", selectedValue.Split(',').Select(Words.RuleValue));
        TypeId.Visibility = typeName == null ? Visibility.Collapsed : Visibility.Visible;
        TypeId.Text = typeName == null ? "" : selectedValue;
        string description = typeName == null ? ValueName.Text : typeName + " · " + selectedValue;
        Choice.ToolTip = description;
        AutomationProperties.SetName(Choice, description);
        Kinds.Children.Clear();
        if (field == RuleField.Kind)
        {
            var selected = selectedValue.Split(',');
            foreach (string kind in SmartRule.Kinds)
            {
                var box = new CheckBox
                {
                    Content = Words.RuleValue(kind), Tag = kind, Style = (Style)FindResource("KindOption"),
                    IsChecked = selected.Contains(kind)
                };
                AutomationProperties.SetName(box, Words.RuleValue(kind));
                box.Checked += KindChanged;
                box.Unchecked += KindChanged;
                Kinds.Children.Add(box);
            }
        }
        Hint.Text = field switch
        {
            RuleField.Body => Words.PreserveSpace,
            RuleField.Extension => Words.FileExample,
            RuleField.FileSuffix => Words.SuffixExample,
            RuleField.UniformType => Words.TypeExample,
            RuleField.PastDays => Words.DaysExample,
            RuleField.HistorySearch => Words.SearchExample,
            RuleField.Source => Words.SourceExample,
            RuleField.Date or RuleField.PortableDate => Words.DateExample,
            _ => Words.TextExample
        };
        Explanation.Text = field switch
        {
            RuleField.Body => Words.BodyHelp,
            RuleField.FileSuffix => Words.SuffixHelp,
            RuleField.UniformType => TypeId.Text switch
            {
                "public.text" => Words.TypeTextHelp,
                "public.image" => Words.TypeImageHelp,
                "public.url" => Words.TypeLinkHelp,
                "public.file-url" => Words.TypeFileHelp,
                _ => Words.UniformHelp
            },
            RuleField.PastDays => Words.DaysHelp,
            RuleField.HistorySearch => Words.HistorySearchHelp,
            RuleField.PortableDate => rule.Value == "今天" ? Words.SinceMidnight : Words.DateHelp,
            RuleField.Extension => Words.ExtensionHelp,
            _ => ""
        };
        Explanation.Visibility = Explanation.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetHelpText(Input, Explanation.Text.Length > 0 ? Explanation.Text : Hint.Text);
        Input.Text = dropdown && typeName == null ? "" : rule.Value;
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
        bool recognized = Choice.Visibility == Visibility.Visible && field == RuleField.UniformType;
        var menu = new ContextMenu { PlacementTarget = recognized ? Choice : Suggestions, Placement = PlacementMode.Bottom };
        var current = field;
        var rows = current == RuleField.UniformType ? Types :
            new[] { "1", "3", "7", "14", "30", "60", "90", "180", "365" }.Select(n => (Name: n == "1" ? Words.OneDay : n + Words.DaySuffix, Value: n)).ToArray();
        foreach (var (title, value) in rows)
        {
            var entry = new MenuItem { Header = title, IsChecked = Input.Text == value,
                InputGestureText = current == RuleField.UniformType ? value : "" };
            entry.Click += (_, _) =>
            {
                if (current != field) return;
                if (field == RuleField.UniformType)
                {
                    Set(new SmartRule(field, value));
                    Choice.Focus();
                    return;
                }
                Input.Text = value;
                Input.Focus();
                Input.SelectAll();
            };
            menu.Items.Add(entry);
        }
        if (recognized)
        {
            var manual = new MenuItem { Header = Words.TypeByHand };
            manual.Click += (_, _) =>
            {
                if (current != field) return;
                Set(Rule, true);
                Input.Focus();
                Input.SelectAll();
            };
            menu.Items.Add(new Separator());
            menu.Items.Add(manual);
        }
        return menu;
    }

    private void SuggestionsClicked(object sender, RoutedEventArgs e) => SuggestionMenu().IsOpen = true;

    private void KindsSizeChanged(object sender, SizeChangedEventArgs e) =>
        Kinds.Columns = e.NewSize.Width < (Words.IsChinese ? 228 : 294) ? 2 : 3;

    private void KindChanged(object sender, RoutedEventArgs e)
    {
        var selected = Kinds.Children.OfType<CheckBox>().Where(box => box.IsChecked == true).Select(box => (string)box.Tag).ToArray();
        selectedValue = string.Join(",", selected);
        ValueName.Text = string.Join(" / ", selected.Select(Words.RuleValue));
        Changed?.Invoke();
    }

    private void ValueClicked(object sender, RoutedEventArgs e)
    {
        if (field == RuleField.UniformType) { SuggestionMenu().IsOpen = true; return; }
        Pick(Choice, [.. SmartRule.Dates, Words.SpecificDate], value =>
        {
            Set(new SmartRule(field, value == Words.SpecificDate ? DateTime.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : value));
            if (Input.IsVisible) { Input.Focus(); Input.SelectAll(); }
        }, Words.RuleValue);
    }

    private void UpdateHint() => Hint.Visibility = Input.Visibility == Visibility.Visible && Input.Text.Length == 0
        ? Visibility.Visible : Visibility.Collapsed;
    private void ValueChanged(object sender, TextChangedEventArgs e) { UpdateHint(); Changed?.Invoke(); }
    private void RemoveClicked(object sender, RoutedEventArgs e) => Removed?.Invoke();
    private void SourcesClicked(object sender, RoutedEventArgs e) => ChooseSource?.Invoke();
}
