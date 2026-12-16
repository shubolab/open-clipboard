using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

public partial class SourcePicker : UserControl
{
    private sealed class Item(string process, bool chosen, int count) : INotifyPropertyChanged
    {
        public string Name => SmartRule.SourceName(process);
        public string Process => process;
        public string Details => count > 0 ? $"{process}  ·  {count:N0} 条记录" : process + "  ·  手动添加";
        public event PropertyChangedEventHandler? PropertyChanged;
        public bool Checked { get; private set; } = chosen;
        public void Set(bool value)
        {
            if (value == Checked) return;
            Checked = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Checked)));
        }
    }
    private string[] applications;
    private readonly bool excluding;
    private bool composing;
    private readonly Dictionary<string, int> counts;
    private readonly HashSet<string> selected = new(StringComparer.OrdinalIgnoreCase);
    internal event Action<string?>? Closed;

    internal SourcePicker(Clip[] items, string current, bool excluding = false)
    {
        this.excluding = excluding;
        InitializeComponent();
        if (excluding) { Heading.Text = "从历史中选择"; Commit.Content = "添加"; }
        counts = items.GroupBy(c => c.Source, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        var known = counts.Keys.Where(ProcessNames.Valid).ToArray();
        var requested = ProcessNames.Read(current);
        if (excluding)
        {
            var excluded = new HashSet<string>(requested.Select(ProcessNames.Stem), StringComparer.OrdinalIgnoreCase);
            known = known.Where(s => !excluded.Contains(ProcessNames.Stem(s))).ToArray();
        }
        else foreach (string value in requested)
        {
            var matches = known.Where(s => string.Equals(s, value, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(s + ".exe", value, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(SmartRule.SourceName(s), value, StringComparison.OrdinalIgnoreCase)).ToArray();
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
        var rows = applications.Where(s => Results.Index(s, text) >= 0 || Results.Index(SmartRule.SourceName(s), text) >= 0 ||
                text.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && Results.Index(s + ".exe", text) >= 0)
            .Select(s => new Item(s, selected.Contains(s), counts.TryGetValue(s, out int count) ? count : 0)).ToArray();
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
        All.Content = filtered ? "全选结果" : "全选";
        Clear.Content = filtered ? "取消选择结果" : "取消全选";
        All.IsEnabled = !composing && checkedHere < matches;
        Clear.IsEnabled = !composing && checkedHere > 0;
        ResultCount.Text = composing ? "输入中…" : $"{checkedHere:N0} / {matches:N0}";
        ResultCount.ToolTip = "当前结果中已选的应用数";
        bool fits = Value.Length <= (excluding ? ProcessNames.MaxText : 1024);
        Commit.IsEnabled = !composing && fits && (!excluding || selected.Count != 0);
        Count.Text = fits ? $"已选 {selected.Count:N0} 个应用" : "应用名总长超限，请减少选择";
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
        if (composing || e.Key is Key.ImeProcessed or Key.DeadCharProcessed) return;
        if (List.IsKeyboardFocusWithin && e.Key == Key.A && Keyboard.Modifiers is ModifierKeys.Control or (ModifierKeys.Control | ModifierKeys.Shift))
        {
            if (!e.IsRepeat) SetAll(Keyboard.Modifiers == ModifierKeys.Control);
        }
        else if (e.Key == Key.Down && Search.IsKeyboardFocusWithin && List.SelectedItem != null)
        {
            List.Focus();
            (List.ItemContainerGenerator.ContainerFromIndex(List.SelectedIndex) as ListBoxItem)?.Focus();
        }
        else if (e.Key == Key.Space && List.IsKeyboardFocusWithin && List.SelectedItem is Item item)
        {
            if (!e.IsRepeat) Toggle(item);
        }
        else if (e.Key == Key.Enter && Keyboard.FocusedElement is not Button && Commit.IsEnabled) Chosen(sender, e);
        else return;
        e.Handled = true;
    }
    private void Chosen(object sender, RoutedEventArgs e) { if (Commit.IsEnabled) Closed?.Invoke(Value); }
    private void Cancel(object sender, RoutedEventArgs e) => Closed?.Invoke(null);
}
