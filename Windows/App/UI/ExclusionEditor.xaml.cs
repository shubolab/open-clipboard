using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

public partial class ExclusionEditor : UserControl
{
    private readonly Exclusion initial;
    private readonly Exclusion[] rules;
    private readonly MainWindow panel;
    private ExclusionField field;
    private Comparison operation;
    internal bool FromHistory { get; }
    internal bool Dirty => field != initial.Field || operation != initial.Comparison || Pattern.Text != initial.Pattern ||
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
        FieldName.Text = Exclusion.Fields[(int)field];
        OperationName.Text = Exclusion.Comparisons[(int)operation];
        int size = Encoding.UTF8.GetByteCount(Pattern.Text);
        Bytes.Text = $"{size:N0} / 1,024 字节";
        Bytes.SetResourceReference(ForegroundProperty, size > Exclusion.PatternLimit ? "Danger" : "Muted");
        bool portable = Portable.IsChecked == true;
        string? type = PasteNowCondition.Kind(field, operation);
        Portable.Visibility = portable || type != null ? Visibility.Visible : Visibility.Collapsed;
        PortableHint.Visibility = portable ? Visibility.Visible : Visibility.Collapsed;
        PortableHint.Text = type switch
        {
            null => "这个条件不支持 PasteNow。请修改匹配方式或关闭兼容模式。",
            "pasteboardType" => "填写类型标识，如 public.image、public.html、public.file-url 或 com.adobe.pdf。",
            "fileNamePattern" => "仅带点的后缀也可匹配，如 .key。也检查纯文本中的绝对路径。",
            "filePathPrefix" => "按目录边界匹配，包括纯文本中的绝对路径。~ 表示当前用户目录。",
            "filePathContains" => "同时检查纯文本中的绝对路径。比较时统一路径分隔符。",
            _ => "只检查纯文本开头的 64 KiB（按 UTF-8 计算），不额外匹配书签标题和说明。"
        };
        Commit.IsEnabled = size is > 0 and <= Exclusion.PatternLimit && (!portable || type != null);
        Hint.Text = operation switch
        {
            Comparison.Glob => "* 匹配任意字符，? 匹配单个字符。",
            Comparison.Regex => "使用 .NET 正则表达式，匹配超时会跳过记录。",
            _ => field switch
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
        string? kind = Portable.IsChecked == true ? PasteNowCondition.Kind(field, operation) : null;
        string? preset = kind == initial.PasteNowKind && initial.Pattern == Pattern.Text &&
            initial.CaseSensitive == Sensitive.IsChecked ? initial.PresetId : null;
        var next = new Exclusion(field, operation, Pattern.Text, TitleBox.Text,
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
