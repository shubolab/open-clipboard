using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

public partial class GroupPicker : UserControl
{
    private sealed class Option(ClipGroup? group, string state, int count)
    {
        public string Label => group?.Label ?? Words.None;
        public string Key => group?.Key ?? "";
        public int Members => count;
        public string State => state;
        public string Icon => Key switch { "" => "Close", "Pinned" => "Pin", "All" => "Rich", _ => group!.Smart ? "Smart" : "Files" };
    }

    private readonly Option[] choices;
    private readonly int count;
    private bool composing;
    internal bool ComposingText => composing;
    internal event Action<string>? Chosen;
    internal event Action<string>? CreateRequested;

    internal GroupPicker(ClipGroup[] groups, string current, Clip[] selection)
    {
        InitializeComponent();
        count = selection.Length;
        var membership = new MembershipIndex(selection);
        var list = groups.Where(g => count == 0 ? !g.Removed : g.CanAdd).Select(group =>
        {
            int members = membership.Members(group.Key);
            string state = count > 0 ? members == count ? Words.Joined : members > 0 ? Words.PartialJoin : ""
                : group.Key == current ? Words.Current : group.Smart ? Words.Smart : "";
            return new Option(group, state, members);
        }).ToList();
        if (count != 0) list.Add(new Option(null, Words.UnpinRemove, 0));
        choices = list.ToArray();
        Refresh(count == 0 ? current : null);
        TextCompositionManager.AddPreviewTextInputStartHandler(Query, (_, _) => Composing(true));
        Query.AddHandler(TextCompositionManager.TextInputEvent, new TextCompositionEventHandler((_, _) => Composing(false)), true);
        Query.LostKeyboardFocus += (_, _) => Composing(false);
        Loaded += (_, _) => Query.Focus();
    }

    internal void Composing(bool active)
    {
        if (composing == active) return;
        composing = active;
        Options.IsEnabled = Create.IsEnabled = !active;
        if (active) Status.Text = Words.Composing;
        else Refresh((Options.SelectedItem as Option)?.Key);
    }

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        if (!composing && choices != null) Refresh((Options.SelectedItem as Option)?.Key);
    }

    private void Refresh(string? retain)
    {
        string text = Query.Text.Trim();
        Prompt.Visibility = Query.Text == "" ? Visibility.Visible : Visibility.Collapsed;
        var filtered = choices.Where(g => Results.Index(g.Label, text) >= 0 || text == "📌" && g.Key == "Pinned").ToArray();
        Options.ItemsSource = filtered;
        Empty.Visibility = filtered.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Options.SelectedIndex = filtered.Length == 0 ? -1 : Math.Max(0, Array.FindIndex(filtered, g => g.Key == retain));
        if (Options.SelectedItem != null) Options.ScrollIntoView(Options.SelectedItem);
    }

    private void Selected(object sender, SelectionChangedEventArgs e)
    {
        if (Options.SelectedItem is not Option option)
        {
            Status.Text = Create.Visibility == Visibility.Visible ? Words.CreateGroupHelp : Words.AnotherName;
            return;
        }
        Status.Text = count == 0 ? Words.ChooseGroupKeys : option.Key == "" ? Words.KeepSelection :
            string.Format(Words.JoinedStatus, option.Members, count) + (option.Members == count ? Words.LeaveGroup : Words.JoinGroup);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (composing || e.Key is Key.ImeProcessed or Key.DeadCharProcessed || Keyboard.Modifiers != ModifierKeys.None) return;
        if (e.Key is Key.Up or Key.Down && Options.Items.Count > 0)
        {
            Options.SelectedIndex = Math.Min(Options.Items.Count - 1, Math.Max(0, Options.SelectedIndex + (e.Key == Key.Up ? -1 : 1)));
            Options.ScrollIntoView(Options.SelectedItem);
        }
        else if (e.Key == Key.Enter && !Create.IsKeyboardFocused)
        {
            if (!e.IsRepeat && Options.SelectedItem is Option current) Chosen?.Invoke(current.Key);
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

    private void CreateClicked(object sender, RoutedEventArgs e) => CreateRequested?.Invoke(Query.Text.Trim());
}
