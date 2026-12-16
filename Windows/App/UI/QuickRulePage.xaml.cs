using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

public partial class QuickRulePage : UserControl
{
    private readonly MainWindow panel;
    private readonly Exclusion[] existing;
    private readonly List<Choice> choices = [];
    internal bool Dirty => choices.Any(c => c.Editor != null && c.Editor.Text != c.Option.Rule.Pattern);
    internal bool Saving { get; private set; }

    internal sealed class Choice(RuleSuggestion option, CheckBox toggle, TextBox? editor, TextBlock state)
    {
        internal RuleSuggestion Option { get; } = option;
        internal CheckBox Toggle { get; } = toggle;
        internal TextBox? Editor { get; } = editor;
        internal TextBlock State { get; } = state;
        internal Exclusion Current => Editor == null ? Option.Rule : new Exclusion(Option.Rule.Field,
            Option.Rule.Comparison, Editor.Text, id: Option.Rule.Id);
    }

    internal Choice Get(string id) => choices.Single(c => c.Option.Id == id);

    internal QuickRulePage(MainWindow panel, Exclusion[] existing, RuleSuggestion[] options, Row row)
    {
        InitializeComponent();
        this.panel = panel;
        this.existing = existing;
        Category.Text = row.Targets is { Files: true, Count: > 1 } files
            ? string.Format(Words.SuggestedFile, files.Best + 1) : Words.SuggestedClip;
        foreach (var option in options) Add(option);
        Loaded += (_, _) =>
        {
            var first = choices.FirstOrDefault(c => c.Toggle.IsChecked == true) ?? choices.FirstOrDefault(c => c.Toggle.IsEnabled);
            if (first == null) Scroll.Focus();
            else first.Toggle.Focus();
            Scroll.ScrollToTop();
        };
        Review();
    }

    internal static string ShortLabel(string text)
    {
        if (text.Length <= 54) return text;
        int head = char.IsHighSurrogate(text[17]) ? 17 : 18;
        return text.Substring(0, head) + FileLabel.Trim(text.Substring(head), [], 34, true);
    }

    private static string Explanation(RuleSuggestion option)
    {
        var pattern = option.Rule.Pattern;
        return option.Id switch
        {
            "Images" => Words.SkipMixed,
            "App" => pattern + Words.ExcludeUnknown,
            "Exact" => pattern.Replace("\r\n", " ↵ ").Replace('\r', '↵').Replace('\n', '↵'),
            "Extension" => string.Format(Words.FileNameEndsIn, pattern),
            _ => pattern
        };
    }

    private void Add(RuleSuggestion option)
    {
        var label = new StackPanel();
        label.Children.Add(new TextBlock { Text = option.Label, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold });
        var toggle = new CheckBox { Style = (Style)FindResource("Choice"), Content = label };
        AutomationProperties.SetName(toggle, option.Label);
        AutomationProperties.SetAutomationId(toggle, "Include" + option.Id);
        var state = new TextBlock { Style = (Style)FindResource("Small"), Margin = new Thickness(0, 3, 0, 0) };
        state.SetResourceReference(ForegroundProperty, "Accent");
        var group = new StackPanel();
        group.Children.Add(toggle);
        TextBox? editor = null;
        if (option.Editable)
        {
            editor = new TextBox
            {
                Text = option.Rule.Pattern, Padding = new Thickness(9, 7, 9, 7), MaxLength = Exclusion.PatternLimit + 1,
                Margin = new Thickness(39, 0, 11, 9), TextWrapping = TextWrapping.Wrap, MaxHeight = 90,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            AutomationProperties.SetName(editor, option.Label + Words.RuleValueSuffix);
            AutomationProperties.SetAutomationId(editor, "Pattern" + option.Id);
            editor.TextChanged += (_, _) => { toggle.IsChecked = true; Review(); };
            editor.GotKeyboardFocus += (_, _) => editor.BringIntoView();
            if (option.Id == "Path" && option.Rule.Pattern.Length > 54)
            {
                var summary = new TextBlock { Style = (Style)FindResource("Small"), Text = ShortLabel(option.Rule.Pattern),
                    Margin = new Thickness(0, 3, 0, 0), ToolTip = FileLabel.Tip(option.Rule.Pattern) };
                label.Children.Add(summary);
                AutomationProperties.SetHelpText(toggle, option.Rule.Pattern);
            }
            group.Children.Add(editor);
        }
        else
        {
            var text = Explanation(option);
            var info = new TextBlock
            {
                Text = ShortLabel(text), Style = (Style)FindResource("Small"), MaxHeight = 57, TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = FileLabel.Tip(text), Margin = new Thickness(0, 3, 0, 0)
            };
            label.Children.Add(info);
            AutomationProperties.SetHelpText(toggle, text);
        }
        label.Children.Add(state);
        var known = existing.FirstOrDefault(r => r.SameAs(option.Rule));
        toggle.IsChecked = option.Preselect && known == null;
        if (known != null && editor == null) toggle.IsEnabled = false;
        var choice = new Choice(option, toggle, editor, state);
        choices.Add(choice);
        toggle.Checked += (_, _) => Review();
        toggle.Unchecked += (_, _) => Review();
        if (Choices.Children.Count != 0)
            Choices.Children.Add(new Border { Style = (Style)FindResource("SeparatorLine"), Margin = new Thickness(10, 3, 10, 3) });
        Choices.Children.Add(group);
    }

    private Exclusion[]? Review()
    {
        var selected = new List<Exclusion>();
        foreach (var choice in choices)
        {
            var rule = choice.Current;
            var known = existing.FirstOrDefault(r => r.SameAs(rule));
            choice.State.Text = known == null ? "" : known.Enabled ? Words.Active : Words.DisabledMatch;
            choice.State.Visibility = known == null ? Visibility.Collapsed : Visibility.Visible;
            if (choice.Toggle.IsChecked == true) selected.Add(rule);
        }
        try
        {
            if (selected.Any(s => string.IsNullOrWhiteSpace(s.Pattern))) throw new InvalidDataException(Words.EnterConditions);
            var updated = RuleSuggestion.Combine(existing, selected, out int duplicates);
            int count = updated.Length - existing.Length;
            Commit.IsEnabled = count > 0;
            Commit.Content = count > 0 ? string.Format(Words.SaveRules, count) : Words.SaveRule;
            Status.Text = duplicates != 0 ? string.Format(Words.SkipExisting, duplicates) :
                count == 0 ? Words.ChooseConditions : string.Format(Words.CheckedKeys, count);
            Status.SetResourceReference(ForegroundProperty, "Muted");
            return count > 0 ? updated : null;
        }
        catch (InvalidDataException error)
        {
            Commit.IsEnabled = false;
            Commit.Content = Words.SaveRule;
            Status.SetResourceReference(ForegroundProperty, "Danger");
            Status.Text = error.Message;
            return null;
        }
    }

    private void SubmitClicked(object sender, RoutedEventArgs e) => Submit();

    internal async void Submit()
    {
        if (Saving || Review() is not { } update) return;
        Saving = true;
        IsEnabled = false;
        try
        {
            if (await panel.SaveRules(existing, update) && panel.Page.Content == this)
            {
                panel.ShowHistory();
                panel.AppNotice(string.Format(Words.AddedExclusions, update.Length - existing.Length));
            }
        }
        finally
        {
            Saving = false;
            IsEnabled = true;
        }
    }
}
