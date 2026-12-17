using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

public partial class GroupEditor : UserControl
{
    private readonly ClipGroup initial;
    private readonly Clip[] items;
    private readonly SourceIcons icons;
    private RuleEditor? sourceRule;
    private readonly bool smart;
    private bool any;
    private CancellationTokenSource? counting;
    internal event Action<ClipGroup>? Save;
    private RuleEditor[] Editors => Rules.Children.Cast<RuleEditor>().ToArray();
    internal bool Dirty => GroupName.Text.Trim() != initial.Label || any != initial.Any ||
        !Editors.Select(c => (c.Rule.Field, c.Rule.Value)).SequenceEqual(initial.Rules.Select(r => (r.Field, r.Value)));

    internal GroupEditor(ClipGroup? existing, bool smart, string name, Clip[] items, SourceIcons icons)
    {
        this.icons = icons;
        this.smart = smart;
        this.items = items;
        initial = existing ?? new ClipGroup(name, smart ? [new SmartRule(RuleField.Date, SmartRule.Dates[0])] : []);
        any = initial.Any;
        InitializeComponent();
        Smart.Visibility = smart ? Visibility.Visible : Visibility.Collapsed;
        Ordinary.Visibility = smart ? Visibility.Collapsed : Visibility.Visible;
        if (initial.Key == Filter.Pinned)
        {
            GroupIcon.Kind = "Pin";
            Purpose.Text = Words.PinGroup;
            Guidance.Text = Words.PinGroupHelp;
        }
        GroupName.Text = initial.Label;
        foreach (var rule in initial.Rules) Add(rule);
        Refresh();
        Loaded += (_, _) => { GroupName.Focus(); GroupName.SelectAll(); };
        Unloaded += (_, _) => counting?.Cancel();
    }

    private void NameChanged(object sender, TextChangedEventArgs e)
    {
        if (IsInitialized) Refresh();
    }

    private void CombineClicked(object sender, RoutedEventArgs e) =>
        RuleEditor.Pick(Combine, [Words.MatchAll, Words.MatchAny], label => { any = label == Words.MatchAny; Refresh(); });

    internal void Add(SmartRule rule)
    {
        var editor = new RuleEditor(rule);
        editor.Removed += () => { Rules.Children.Remove(editor); Refresh(); };
        editor.Changed += Refresh;
        editor.ChooseSource += () =>
        {
            sourceRule = editor;
            var picker = new SourcePicker(items, editor.Input.Text, icons);
            picker.Closed += value =>
            {
                CloseSources();
                if (value != null) editor.Input.Text = value;
            };
            Sources.Content = picker;
            Sources.Visibility = Visibility.Visible;
            Smart.IsEnabled = GroupName.IsEnabled = Commit.IsEnabled = false;
        };
        Rules.Children.Add(editor);
        Refresh();
    }

    internal bool CloseSources()
    {
        if (Sources.Content == null) return false;
        Sources.Visibility = Visibility.Collapsed;
        Sources.Content = null;
        Smart.IsEnabled = GroupName.IsEnabled = true;
        Refresh();
        if (sourceRule != null) sourceRule.Input.Focus();
        else GroupName.Focus();
        sourceRule = null;
        return true;
    }

    private void Append(object sender, RoutedEventArgs e)
    {
        if (Rules.Children.Count >= (any ? 32 : 5)) return;
        Add(new SmartRule(RuleField.Contains, ""));
        Scroll.ScrollToEnd();
        Editors.Last().Input.Focus();
    }

    private ClipGroup Value() => new(GroupName.Text.Trim() == initial.Label ? initial.Name : GroupName.Text,
        Editors.Select(r => r.Rule).ToArray(), any, initial.Key, initial.Order);

    private async void Refresh()
    {
        counting?.Cancel();
        Placeholder.Visibility = GroupName.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Mode.Text = any ? Words.MatchAny : Words.MatchAll;
        foreach (var rule in Editors) rule.Remove.Visibility = Rules.Children.Count == 1 ? Visibility.Collapsed : Visibility.Visible;
        AddRule.IsEnabled = Rules.Children.Count < (any ? 32 : 5);
        var group = Value();
        bool valid = !string.IsNullOrWhiteSpace(group.Name) && (!smart || group.Rules.Length > 0);
        try { foreach (var rule in group.Rules) rule.Validate(); }
        catch (InvalidDataException error) { Commit.IsEnabled = false; Status.Text = error.Message; return; }
        Commit.IsEnabled = valid && Sources.Content == null;
        if (!smart) { Status.Text = Words.SaveKeys; return; }
        Status.Text = Words.Filtering;
        using var request = counting = new CancellationTokenSource();
        var token = request.Token;
        try
        {
            await Task.Delay(120, token);
            var now = DateTime.Now;
            int count = await Task.Run(() => items.Count(c => { token.ThrowIfCancellationRequested(); return group.Matches(c, now); }), token);
            if (!token.IsCancellationRequested) Status.Text = string.Format(Words.MatchCount, count);
        }
        catch (OperationCanceledException) { }
        finally { if (counting == request) counting = null; }
    }

    private void EditorKey(object sender, KeyEventArgs e)
    {
        if (Sources.Content != null) return;
        bool command = Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.Enter or Key.S;
        // Enter on a picker button belongs to the picker. A text box can
        // regain focus while the preceding menu is still handing it back.
        if (!command && (Keyboard.Modifiers != ModifierKeys.None || e.Key != Key.Enter || e.OriginalSource is Button)) return;
        e.Handled = true;
        if (!e.IsRepeat) Submit();
    }

    internal void Submit()
    {
        if (Commit.IsEnabled && Sources.Content == null) Save?.Invoke(Value());
    }
    private void SaveClicked(object sender, RoutedEventArgs e) => Submit();
}
