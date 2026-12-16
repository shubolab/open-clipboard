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
        ("filePathPrefix", Words.FolderChildren), ("filePathContains", Words.PathContains), ("fileNamePattern", Words.FileOrExtension),
        ("pasteboardType", Words.PasteboardType), ("textContains", Words.TextContains), ("textPrefix", Words.TextPrefix),
        ("textRegex", Words.TextPattern)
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
            (Words.AllImages, "public.image"), (Words.File, "public.file-url"), ("PDF", PdfData.Apple),
            (Words.LinksAndFiles, "public.url"), (Words.Text, "public.text"), (Words.PlainTextLabel, "public.plain-text"),
            (Words.HtmlType, "public.html"), (Words.RichText, "public.rtf"), ("PNG", "public.png"), ("JPEG", "public.jpeg"),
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
        ChooseValue.Content = type == "filePathPrefix" ? Words.SelectFolderMenu : Words.SelectType;
        FieldName.Text = Exclusion.Fields[(int)field];
        OperationName.Text = Exclusion.Comparisons[(int)operation];
        int size = Encoding.UTF8.GetByteCount(Pattern.Text);
        Bytes.Text = string.Format(Words.PatternBytes, size);
        Bytes.SetResourceReference(ForegroundProperty, size > Exclusion.PatternLimit ? "Danger" : "Muted");
        PortableHint.Visibility = portable ? Visibility.Visible : Visibility.Collapsed;
        PortableHint.Text = type switch
        {
            "pasteboardType" when Pattern.Text == "com.xiaomi.dist_clipboard" =>
                Words.SameTypeHint,
            "filePathPrefix" when Pattern.Text.StartsWith("~/Library/", StringComparison.Ordinal) =>
                Words.MacPathHint,
            "pasteboardType" => Words.TypeHint,
            "fileNamePattern" => Words.SuffixHint,
            "filePathPrefix" => Words.FolderHint,
            "filePathContains" => Words.PathHint,
            _ => Words.TextBudgetHint
        };
        Commit.IsEnabled = size is > 0 and <= Exclusion.PatternLimit &&
            (!portable || current == ExclusionField.Text || !string.IsNullOrWhiteSpace(Pattern.Text));
        Hint.Text = op switch
        {
            Comparison.Glob => Words.WildcardHint,
            Comparison.Regex => Words.RegexHint,
            _ => current switch
            {
                ExclusionField.Format => Words.FormatHint,
                ExclusionField.Application => Words.ProcessHint,
                ExclusionField.Path => Words.PathExample,
                ExclusionField.FileName => Words.FileNameHint,
                _ => Words.OriginalTextHint
            }
        };
        if (portable && type == "pasteboardType") Hint.Text = Words.AppleTypeHint;
        Status.Text = Words.SaveChord;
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
            if (rules.Any(r => r.Id != next.Id && r.SameAs(next))) throw new InvalidDataException(Words.DuplicateRule);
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
