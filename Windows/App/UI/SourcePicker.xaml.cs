using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

public partial class SourcePicker : UserControl
{
    private sealed class Item(string process, bool chosen, int count, SourceBadge icon) : INotifyPropertyChanged
    {
        public string Name => SmartRule.SourceName(process);
        public SourceBadge Icon => icon;
        public string Initial => StringInfo.GetNextTextElement(Name).ToUpperInvariant();
        public string Process => process;
        public string Details => count > 0 ? string.Format(Words.SourceCount, process, count) : process + Words.AddedManually;
        public string Label => Name + (Checked ? Words.SelectedSuffix : Words.NotSelectedSuffix);
        public event PropertyChangedEventHandler? PropertyChanged;
        public bool Checked { get; private set; } = chosen;
        public void Set(bool value)
        {
            if (value == Checked) return;
            Checked = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Checked)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Label)));
        }
    }
    private string[] applications;
    private readonly bool excluding;
    private readonly string existing;
    private readonly SourceIcons icons;
    private readonly HashSet<string> excluded = new(StringComparer.OrdinalIgnoreCase);
    internal bool ComposingText => composing;
    private bool composing;
    private readonly Dictionary<string, int> counts;
    private readonly HashSet<string> selected = new(StringComparer.OrdinalIgnoreCase);
    internal event Action<string?>? Closed;

    internal SourcePicker(Clip[] items, string current, SourceIcons icons, bool excluding = false)
    {
        this.icons = icons;
        existing = current;
        this.excluding = excluding;
        InitializeComponent();
        if (excluding) { Heading.Text = Words.ChooseHistory; Commit.Content = Words.Add; }
        counts = items.GroupBy(c => c.Source, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        var known = counts.Keys.Where(ProcessNames.Valid).ToArray();
        var requested = ProcessNames.Read(current);
        if (excluding)
        {
            excluded.UnionWith(requested.Select(ProcessNames.Stem));
            known = known.Where(s => !excluded.Contains(ProcessNames.Stem(s))).ToArray();
        }
        else foreach (string value in requested)
        {
            var matches = known.Where(s => SmartRule.MatchesSource(s, value)).ToArray();
            if (matches.Length == 0) selected.Add(value);
            else selected.UnionWith(matches);
        }
        applications = known.Union(selected, StringComparer.OrdinalIgnoreCase).OrderByDescending(selected.Contains)
            .ThenBy(SmartRule.SourceName).ToArray();
        TextCompositionManager.AddPreviewTextInputStartHandler(Search, (_, _) => Composing(true));
        Search.AddHandler(TextCompositionManager.TextInputEvent, new TextCompositionEventHandler((_, _) => Composing(false)), true);
        Search.LostKeyboardFocus += (_, _) => Composing(false);
        Refresh();
        Loaded += (_, _) => Search.Focus();
    }

    internal string Value => string.Join(", ", applications.Where(selected.Contains));
    private void Refresh()
    {
        if (composing) { Summary(); return; }
        var previous = (List.SelectedItem as Item)?.Process;
        string text = Search.Text.Trim();
        var rows = applications.Where(s => Results.Index(s, text) >= 0 || Results.Index(SmartRule.SourceNames(s).Zh, text) >= 0 ||
                Results.Index(SmartRule.SourceNames(s).En, text) >= 0 ||
                text.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && Results.Index(s + ".exe", text) >= 0)
            .Select(s => new Item(s, selected.Contains(s), counts.TryGetValue(s, out int count) ? count : 0, icons.Lookup(s))).ToArray();
        List.ItemsSource = rows;
        List.SelectedIndex = rows.Length == 0 ? -1 : Math.Max(0, Array.FindIndex(rows, i => i.Process == previous));
        if (List.SelectedItem != null) List.ScrollIntoView(List.SelectedItem);
        Hint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Empty.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Summary();
    }
    internal void Composing(bool next)
    {
        if (composing == next) return;
        composing = next;
        List.IsEnabled = Browse.IsEnabled = !next;
        Refresh();
    }

    private void Summary()
    {
        int matches = List.Items.Count;
        int checkedHere = List.Items.Cast<Item>().Count(row => row.Checked);
        bool filtered = Search.Text.Trim().Length > 0;
        All.Content = filtered ? Words.SelectMatches : Words.SelectAll;
        Clear.Content = filtered ? Words.DeselectMatches : Words.DeselectAll;
        All.IsEnabled = !composing && checkedHere < matches;
        Clear.IsEnabled = !composing && checkedHere > 0;
        ResultCount.Text = composing ? Words.Composing : $"{checkedHere:N0} / {matches:N0}";
        ResultCount.ToolTip = string.Format(Words.AppMatchCount, checkedHere, matches, selected.Count);
        string? error = null;
        if (excluding && selected.Count != 0)
        {
            try { ProcessNames.Add(existing, selected.ToArray()); }
            catch (System.IO.InvalidDataException ex) { error = ex.Message; }
        }
        else if (!excluding && Value.Length > 1024) error = Words.AppNameLimit;
        Commit.IsEnabled = !composing && error == null && selected.Count != 0;
        Count.Text = error == null ? string.Format(Words.AppsSelected, selected.Count) : Words.TooManyApps;
        Count.ToolTip = error ?? Count.Text;
    }
    private void QueryChanged(object sender, TextChangedEventArgs e) => Refresh();

    private void Toggle(Item item)
    {
        if (composing) return;
        if (!selected.Add(item.Process)) selected.Remove(item.Process);
        item.Set(selected.Contains(item.Process));
        Summary();
    }

    private void SetAll(bool add)
    {
        if (composing) return;
        foreach (var item in List.Items.Cast<Item>())
        {
            if (add) selected.Add(item.Process); else selected.Remove(item.Process);
            item.Set(add);
        }
        Summary();
    }

    private void AllClicked(object sender, RoutedEventArgs e) => SetAll(true);
    private void ClearClicked(object sender, RoutedEventArgs e) => SetAll(false);

    internal void Include(string[] names)
    {
        if (excluding)
        {
            names = names.Where(name => !excluded.Contains(ProcessNames.Stem(name))).ToArray();
            if (names.Length == 0)
            {
                if (Window.GetWindow(this) is MainWindow panel) panel.AppNotice(Words.AlreadyExcluded);
                return;
            }
        }
        selected.UnionWith(names);
        applications = applications.Union(names, StringComparer.OrdinalIgnoreCase).OrderByDescending(selected.Contains)
            .ThenBy(SmartRule.SourceName).ToArray();
        Search.Clear();
        Refresh();
        if (List.Items.Count > 0) List.ScrollIntoView(List.Items[0]);
    }

    private void BrowseClicked(object sender, RoutedEventArgs e)
    {
        if (!composing && Window.GetWindow(this) is MainWindow panel && panel.PickApplications() is { Length: > 0 } names)
            Include(names);
    }

    private void Clicked(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(List, (DependencyObject)e.OriginalSource) is ListBoxItem { DataContext: Item item })
        { e.Handled = true; Toggle(item); }
    }
    private void OnKey(object sender, KeyEventArgs e)
    {
        if (HandleKey(e.Key, Keyboard.Modifiers, e.IsRepeat)) e.Handled = true;
    }

    internal bool HandleKey(Key key, ModifierKeys mods, bool repeat)
    {
        if (composing || key is Key.ImeProcessed or Key.DeadCharProcessed) return false;
        if (key == Key.F && mods == ModifierKeys.Control)
        {
            Search.Focus();
            Search.SelectAll();
        }
        else if (List.IsKeyboardFocusWithin && key == Key.A && mods is ModifierKeys.Control or (ModifierKeys.Control | ModifierKeys.Shift))
        {
            if (!repeat) SetAll(mods == ModifierKeys.Control);
        }
        else if (mods != ModifierKeys.None) return false;
        else if (key == Key.Down && Search.IsKeyboardFocusWithin && List.SelectedItem != null)
        {
            List.ScrollIntoView(List.SelectedItem);
            List.UpdateLayout();
            List.Focus();
            (List.ItemContainerGenerator.ContainerFromIndex(List.SelectedIndex) as ListBoxItem)?.Focus();
        }
        else if (key == Key.Up && List.IsKeyboardFocusWithin && List.SelectedIndex == 0) Search.Focus();
        else if (key == Key.Space && List.IsKeyboardFocusWithin && List.SelectedItem is Item item)
        {
            if (!repeat) Toggle(item);
        }
        else if (key == Key.Enter && Keyboard.FocusedElement is not Button)
        {
            if (!repeat && Commit.IsEnabled) Closed?.Invoke(Value);
        }
        else return false;
        return true;
    }
    private void Chosen(object sender, RoutedEventArgs e) { if (Commit.IsEnabled) Closed?.Invoke(Value); }
    private void Cancel(object sender, RoutedEventArgs e) => Closed?.Invoke(null);
}
