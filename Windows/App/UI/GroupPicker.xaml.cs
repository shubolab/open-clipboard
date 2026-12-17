using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

// Fit only realized rows. A filter matching the last part of a long name
// must stay visible next to the membership state, even on a narrow panel.
public sealed class GroupCaption : TextBlock
{
    public GroupCaption()
    {
        DataContextChanged += (_, e) => Render(e.NewValue as GroupPicker.Option);
        SizeChanged += (_, e) => { if (e.WidthChanged) Render(DataContext as GroupPicker.Option); };
    }

    private void Render(GroupPicker.Option? option)
    {
        Inlines.Clear();
        if (option == null) return;
        var terms = option.Terms;
        string text = terms.Length == 0 ? option.Label : CaptionLayout.Fit(this, StyledText.Plain(option.Label), terms).Text;
        CaptionBlock.HighlightText(this, text, terms);
    }
}

public partial class GroupPicker : UserControl
{
    internal sealed class Option(string key, string label, string state, string help, string verb, string status, string icon)
    {
        public string Key { get; } = key;
        public string Label { get; } = label;
        public string State { get; } = state;
        public string Help { get; } = help;
        public string Icon { get; } = icon;
        internal string Verb { get; } = verb;
        internal string Status { get; } = status;
        internal string[] Terms { get; private set; } = [];

        internal Option Highlight(string[] terms) => new(Key, Label, State, Help, Verb, Status, Icon) { Terms = terms };

        internal bool Matches(string term) => Results.Index(Label, term) >= 0 ||
            Key == Filter.Pinned && (term == "📌" || Results.Index(Words.PinnedDone, term) >= 0) ||
            Key == Filter.All && Results.Index(Words.HistoryShort, term) >= 0;
    }

    private readonly Option[] choices;
    private readonly string current, defaultAction;
    private string? committedQuery;
    private bool composing;
    internal bool ComposingText => composing;
    internal event Action<string>? Chosen;
    internal event Action<string>? CreateRequested;

    internal GroupPicker(ClipGroup[] groups, string current, Clip[] selection, bool allowCreate = true)
    {
        InitializeComponent();
        if (!allowCreate) Create.Visibility = Visibility.Collapsed;
        this.current = current;
        bool assigning = selection.Length != 0;
        defaultAction = assigning ? Words.JoinGroup : Words.SwitchGroup;
        var membership = new MembershipIndex(selection);
        var list = groups.Where(g => assigning ? g.CanAdd : !g.Removed).Select(group =>
        {
            string icon = group.Key switch { Filter.Pinned => "Pin", Filter.All => "Rich", _ => group.Smart ? "Smart" : "Files" };
            if (!assigning)
            {
                string state = group.Key == current ? Words.Current : group.Smart ? Words.Smart : "";
                return new Option(group.Key, group.Label, state, state == "" ? group.Label : group.Label + " · " + state,
                    Words.SwitchGroup, Words.ChooseGroupKeys, icon);
            }
            var (members, verb, help) = membership.Describe(group);
            string joined = members == selection.Length ? Words.Joined : members > 0 ? Words.PartialJoin : "";
            return new Option(group.Key, group.Label, joined, help, verb,
                string.Format(Words.JoinedStatus, members, selection.Length), icon);
        }).ToList();
        if (assigning) list.Add(new Option("", Words.None, Words.UnpinRemove, Words.NoGroupHelp,
            Words.LeaveEveryGroup, Words.KeepSelection, "Close"));
        choices = list.ToArray();
        Refresh();
        TextCompositionManager.AddPreviewTextInputStartHandler(Query, (_, _) => Composing(true));
        Query.AddHandler(TextCompositionManager.TextInputEvent, new TextCompositionEventHandler((_, _) => Composing(false)), true);
        Query.LostKeyboardFocus += (_, _) => Composing(false);
        Loaded += (_, _) => { Query.Focus(); Reveal(); };
    }

    internal void Composing(bool active)
    {
        if (composing == active) return;
        composing = active;
        Options.IsEnabled = Create.IsEnabled = Clear.IsEnabled = !active;
        Refresh();
    }

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        if (choices != null) Refresh();
    }

    private void Refresh()
    {
        Prompt.Visibility = Query.Text == "" && !composing ? Visibility.Visible : Visibility.Collapsed;
        Clear.Visibility = Query.Text == "" ? Visibility.Collapsed : Visibility.Visible;
        string text = Query.Text.Trim();
        if (!composing && text != committedQuery)
        {
            committedQuery = text;
            string retain = text == "" ? current : (Options.SelectedItem as Option)?.Key ?? current;
            string[] terms = [text];
            var filtered = text.Length == 0 ? choices :
                choices.Where(g => g.Matches(text)).Select(g => g.Highlight(terms)).ToArray();
            Options.ItemsSource = filtered;
            Empty.Visibility = filtered.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            Options.SelectedIndex = filtered.Length == 0 ? -1 : Math.Max(0, Array.FindIndex(filtered, g => g.Key == retain));
            Reveal();
        }
        // Ending composition without a different selection still changes
        // the status and may re-enable the action.
        UpdateAction();
    }

    private void Reveal()
    {
        if (Options.SelectedItem != null) Options.ScrollIntoView(Options.SelectedItem);
    }

    private void Selected(object sender, SelectionChangedEventArgs e) => UpdateAction();

    private void UpdateAction()
    {
        var option = Options.SelectedItem as Option;
        Choose.Content = option?.Verb ?? defaultAction;
        Choose.ToolTip = option == null ? null : option.Help + "  ·  Enter";
        Choose.IsEnabled = !composing && option != null;
        Status.Text = composing ? Words.Composing : option?.Status ??
            (Create.Visibility == Visibility.Visible ? Words.CreateGroupHelp : Words.AnotherName);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (composing || e.Key is Key.ImeProcessed or Key.DeadCharProcessed) return;
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F)
        {
            Query.Focus();
            Query.SelectAll();
        }
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.N && Create.IsVisible)
        {
            if (!e.IsRepeat) CreateClicked(sender, e);
        }
        else if (Keyboard.Modifiers != ModifierKeys.None) return;
        else if (e.Key is Key.Up or Key.Down or Key.PageUp or Key.PageDown && Options.Items.Count > 0)
        {
            int step = e.Key is Key.PageUp or Key.PageDown ? Math.Max(1, (int)(Options.ActualHeight / 44) - 1) : 1;
            int delta = e.Key is Key.Up or Key.PageUp ? -step : step;
            Options.SelectedIndex = Math.Min(Options.Items.Count - 1, Math.Max(0, Options.SelectedIndex + delta));
            Reveal();
        }
        else if (e.Key == Key.Enter && e.OriginalSource is not Button)
        {
            if (!e.IsRepeat) ChooseClicked(sender, e);
        }
        else return;
        e.Handled = true;
    }

    private void PickClicked(object sender, MouseButtonEventArgs e)
    {
        if (composing) return;
        if (ItemsControl.ContainerFromElement(Options, (DependencyObject)e.OriginalSource) is ListBoxItem { DataContext: Option option })
        {
            e.Handled = true;
            Chosen?.Invoke(option.Key);
        }
    }

    private void ChooseClicked(object sender, RoutedEventArgs e)
    {
        if (!composing && Options.SelectedItem is Option option) Chosen?.Invoke(option.Key);
    }

    private void ClearClicked(object sender, RoutedEventArgs e)
    {
        if (composing) return;
        Query.Clear();
        Query.Focus();
    }

    private void CreateClicked(object sender, RoutedEventArgs e)
    {
        if (!composing && Create.IsVisible) CreateRequested?.Invoke(Query.Text.Trim());
    }
}
