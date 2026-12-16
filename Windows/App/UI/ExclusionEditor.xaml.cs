using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

public partial class ExclusionEditor : UserControl
{
    private readonly Exclusion initial;
    private readonly Exclusion[] rules;
    private readonly MainWindow panel;
    private ExclusionField field;
    private Comparison operation;
    private string portableKind;
    private static readonly (string Kind, string Title)[] Conditions =
    [
        ("filePathPrefix", "文件夹及子目录"), ("filePathContains", "路径包含"), ("fileNamePattern", "文件名或扩展名"),
        ("pasteboardType", "剪贴板类型"), ("textContains", "文本包含"), ("textPrefix", "文本开头"),
        ("textRegex", "文本正则表达式")
    ];
    private (ExclusionField Field, Comparison Op) Selection => Portable.IsChecked == true
        ? PasteNowCondition.From(portableKind) ?? throw new InvalidOperationException()
        : (field, operation);
    internal bool FromHistory { get; }
    internal bool Dirty => Selection != (initial.Field, initial.Comparison) || Pattern.Text != initial.Pattern ||
        TitleBox.Text.Trim() != initial.Name || Sensitive.IsChecked != initial.CaseSensitive || Enabled.IsChecked != initial.Enabled ||
        Portable.IsChecked != (initial.PasteNowKind != null);

    internal ExclusionEditor(MainWindow panel, Exclusion[] rules, Exclusion? value, bool fromHistory)
    {
        this.panel = panel;
        this.rules = rules;
        FromHistory = fromHistory;
        initial = value ?? new Exclusion(ExclusionField.Text, Comparison.Contains, "");
        field = initial.Field;
        operation = initial.Comparison;
        portableKind = initial.PasteNowKind ?? (initial.Pattern == "" ? "filePathPrefix" :
            PasteNowCondition.Kind(field, operation) ?? "textContains");
        InitializeComponent();
        Pattern.Text = initial.Pattern;
        TitleBox.Text = initial.Name;
        Sensitive.IsChecked = initial.CaseSensitive;
        Enabled.IsChecked = initial.Enabled;
        Portable.IsChecked = initial.PasteNowKind != null;
        Portable.Checked += (_, _) => Render();
        Portable.Unchecked += (_, _) => Render();
        Render();
        Loaded += (_, _) => { Pattern.Focus(); Pattern.SelectAll(); };
    }

    private void ModeKey(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || e.Key is not (Key.Left or Key.Right or Key.Home or Key.End)) return;
        var choice = e.Key is Key.Left or Key.Home ? NativeMode : Portable;
        choice.IsChecked = true;
        choice.Focus();
        e.Handled = true;
    }

    private void ChooseCondition(object sender, RoutedEventArgs e) => ConditionMenu().IsOpen = true;

    internal ContextMenu ConditionMenu()
    {
        var menu = new ContextMenu { PlacementTarget = Condition, Placement = PlacementMode.Bottom };
        foreach (var (kind, title) in Conditions)
        {
            var option = new MenuItem { Header = title, InputGestureText = kind == portableKind ? "✓" : "" };
            option.Click += (_, _) => { portableKind = kind; Render(); };
            menu.Items.Add(option);
        }
        return menu;
    }

    private void ChoosePattern(object sender, RoutedEventArgs e)
    {
        if (Portable.IsChecked != true) return;
        if (portableKind == "filePathPrefix")
        {
            if (panel.PickExcludedFolder(this) is { } directory) ApplyValue(directory);
        }
        else if (portableKind == "pasteboardType") FormatMenu().IsOpen = true;
    }

    internal ContextMenu FormatMenu()
    {
        var menu = new ContextMenu { PlacementTarget = ChooseValue, Placement = PlacementMode.Bottom };
        foreach (var (title, value) in new[]
        {
            ("所有图片", "public.image"), ("文件", "public.file-url"), ("PDF", PdfData.Apple),
            ("链接和文件", "public.url"), ("文本", "public.text"), ("纯文本", "public.plain-text"),
            ("网页格式", "public.html"), ("富文本", "public.rtf"), ("PNG", "public.png"), ("JPEG", "public.jpeg"),
            ("TIFF", "public.tiff"), ("ICO", Raster.IconType), ("GIF", "com.compuserve.gif"), ("BMP", "com.microsoft.bmp"), ("SVG", "public.svg-image")
        })
        {
            var option = new MenuItem { Header = title, InputGestureText = value };
            option.Click += (_, _) => ApplyValue(value);
            menu.Items.Add(option);
        }
        return menu;
    }

    private void ApplyValue(string value)
    {
        Pattern.Text = value;
        Pattern.Focus();
        Pattern.SelectAll();
    }

    private void ChooseField(object sender, RoutedEventArgs e) =>
        RuleEditor.Pick(Field, Exclusion.Fields, value =>
        {
            field = (ExclusionField)Array.IndexOf(Exclusion.Fields, value);
            if (field != ExclusionField.FileName && operation == Comparison.Glob) operation = Comparison.Contains;
            Render();
        });

    private void ChooseOperation(object sender, RoutedEventArgs e) =>
        RuleEditor.Pick(Operation, Exclusion.Comparisons.Where((_, i) =>
            field == ExclusionField.FileName || i != (int)Comparison.Glob), value =>
        {
            operation = (Comparison)Array.IndexOf(Exclusion.Comparisons, value);
            Render();
        });

    private void PatternChanged(object sender, TextChangedEventArgs e) { if (IsInitialized) Render(); }

    private void Render()
    {
        bool portable = Portable.IsChecked == true;
        var (current, op) = Selection;
        string? type = portable ? portableKind : null;
        LocalCondition.Visibility = portable ? Visibility.Collapsed : Visibility.Visible;
        PortableCondition.Visibility = portable ? Visibility.Visible : Visibility.Collapsed;
        ConditionName.Text = Conditions.First(c => c.Kind == portableKind).Title;
        ChooseValue.Visibility = type is "filePathPrefix" or "pasteboardType" ? Visibility.Visible : Visibility.Collapsed;
        ChooseValue.Content = type == "filePathPrefix" ? "选择文件夹…" : "选择格式";
        FieldName.Text = Exclusion.Fields[(int)field];
        OperationName.Text = Exclusion.Comparisons[(int)operation];
        int size = Encoding.UTF8.GetByteCount(Pattern.Text);
        Bytes.Text = $"{size:N0} / 1,024 字节";
        Bytes.SetResourceReference(ForegroundProperty, size > Exclusion.PatternLimit ? "Danger" : "Muted");
        PortableHint.Visibility = portable ? Visibility.Visible : Visibility.Collapsed;
        PortableHint.Text = type switch
        {
            "pasteboardType" when Pattern.Text == "com.xiaomi.dist_clipboard" =>
                "仅匹配同名的自定义剪贴板格式。请用「测试剪贴板」确认来源应用提供此标识。",
            "filePathPrefix" when Pattern.Text.StartsWith("~/Library/", StringComparison.Ordinal) =>
                "这是 Mac 目录。要排除 Windows 中的文件，请点「选择文件夹」改为本机目录。",
            "pasteboardType" => "填写类型标识，如 public.image、public.html、public.file-url 或 com.adobe.pdf。",
            "fileNamePattern" => "仅带点的后缀也可匹配，如 .key。也检查纯文本中的绝对路径。",
            "filePathPrefix" => "按目录边界匹配，包括纯文本中的绝对路径。~ 表示当前用户目录。",
            "filePathContains" => "同时检查纯文本中的绝对路径。比较时统一路径分隔符。",
            _ => "只检查纯文本开头的 64 KiB（按 UTF-8 计算），不额外匹配书签标题和说明。"
        };
        Commit.IsEnabled = size is > 0 and <= Exclusion.PatternLimit &&
            (!portable || current == ExclusionField.Text || !string.IsNullOrWhiteSpace(Pattern.Text));
        Hint.Text = op switch
        {
            Comparison.Glob => "* 匹配任意字符，? 匹配单个字符。",
            Comparison.Regex => "使用 .NET 正则表达式，匹配超时会跳过记录。",
            _ => current switch
            {
                ExclusionField.Format => "如 HTML Format、PNG 或 CF_HDROP。",
                ExclusionField.Application => "填进程名，如 notepad.exe。",
                ExclusionField.Path => @"完整路径或目录，如 D:\财务\。",
                ExclusionField.FileName => "文件名包含扩展名。",
                _ => "匹配复制的原文，保留空格和换行。"
            }
        };
        if (portable && type == "pasteboardType") Hint.Text = "使用支持的 Apple 类型标识。";
        Status.Text = "Ctrl + Enter 保存";
        Status.SetResourceReference(ForegroundProperty, "Muted");
    }

    private void CommitClicked(object sender, RoutedEventArgs e) => Submit();

    internal async void Submit()
    {
        if (!IsEnabled || !Commit.IsEnabled) return;
        var (current, op) = Selection;
        string? kind = Portable.IsChecked == true ? portableKind : null;
        string pattern = kind != null && current != ExclusionField.Text ? Pattern.Text.Trim() : Pattern.Text;
        string? preset = kind == initial.PasteNowKind && initial.Pattern == pattern &&
            initial.CaseSensitive == Sensitive.IsChecked ? initial.PresetId : null;
        var next = new Exclusion(current, op, pattern, TitleBox.Text,
            Sensitive.IsChecked == true, Enabled.IsChecked == true, initial.Id, kind, preset);
        try
        {
            next.Validate();
            if (rules.Any(r => r.Id != next.Id && r.SameAs(next))) throw new InvalidDataException("已有相同条件的规则。");
            var updated = rules.Any(r => r.Id == next.Id) ? rules.Select(r => r.Id == next.Id ? next : r).ToArray()
                : [.. rules, next];
            Exclusion.CheckAll(updated);
            IsEnabled = false;
            if (await panel.SaveRules(rules, updated)) panel.FinishRule(this, next.Id);
        }
        catch (InvalidDataException error)
        {
            Status.Text = error.Message;
            Status.SetResourceReference(ForegroundProperty, "Danger");
            Pattern.Focus();
        }
        finally { IsEnabled = true; }
    }
}
