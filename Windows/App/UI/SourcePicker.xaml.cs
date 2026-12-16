using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

public partial class SourcePicker : UserControl
{
    private sealed class Item(string process, bool chosen, int count)
    {
        public string Name => SmartRule.SourceName(process);
        public string Process => process;
        public string Details => string.Equals(Name, process, StringComparison.OrdinalIgnoreCase) ?
            count > 0 ? $"{count:N0} 条记录" : "已保存的条件" : process;
        public bool Checked => chosen;
    }
    private readonly string[] applications;
    private readonly Dictionary<string, int> counts;
    private readonly HashSet<string> selected = new(StringComparer.OrdinalIgnoreCase);
    internal event Action<string?>? Closed;

    internal SourcePicker(Clip[] items, string current)
    {
        InitializeComponent();
        counts = items.GroupBy(c => c.Source, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        var known = items.Select(c => c.Source).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (string value in current.Split([',', '，', ';', '；', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()))
        {
            if (value.Length == 0) continue;
            var matches = known.Where(s => string.Equals(s, value, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(s + ".exe", value, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(SmartRule.SourceName(s), value, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length == 0) selected.Add(value);
            else selected.UnionWith(matches);
        }
        applications = known.Union(selected, StringComparer.OrdinalIgnoreCase).OrderByDescending(selected.Contains)
            .ThenBy(SmartRule.SourceName).ToArray();
        Refresh();
        Loaded += (_, _) => Search.Focus();
    }

    private string Value => string.Join(", ", applications.Where(selected.Contains));
    private void Refresh()
    {
        var previous = (List.SelectedItem as Item)?.Process;
        string text = Search.Text.Trim();
        var rows = applications.Where(s => Results.Index(s, text) >= 0 || Results.Index(SmartRule.SourceName(s), text) >= 0)
            .Select(s => new Item(s, selected.Contains(s), counts.TryGetValue(s, out int count) ? count : 0)).ToArray();
        List.ItemsSource = rows;
        List.SelectedIndex = rows.Length == 0 ? -1 : Math.Max(0, Array.FindIndex(rows, i => i.Process == previous));
        if (List.SelectedItem != null) List.ScrollIntoView(List.SelectedItem);
        Hint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Empty.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Commit.IsEnabled = Value.Length <= 1024;
        Count.Text = Commit.IsEnabled ? $"已选 {selected.Count} 个应用" : "应用名总长超限，请减少选择";
    }
    private void QueryChanged(object sender, TextChangedEventArgs e) => Refresh();
    private void Toggle(Item item)
    {
        if (!selected.Add(item.Process)) selected.Remove(item.Process);
        Refresh();
    }
    private void Clicked(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(List, (DependencyObject)e.OriginalSource) is ListBoxItem { DataContext: Item item })
        { e.Handled = true; Toggle(item); }
    }
    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down && Search.IsKeyboardFocusWithin && List.SelectedItem != null)
        {
            List.Focus();
            (List.ItemContainerGenerator.ContainerFromIndex(List.SelectedIndex) as ListBoxItem)?.Focus();
        }
        else if (e.Key == Key.Space && List.IsKeyboardFocusWithin && List.SelectedItem is Item item)
        {
            if (!e.IsRepeat) { Toggle(item); List.Focus(); }
        }
        else if (e.Key == Key.Enter && Keyboard.FocusedElement is not Button && Commit.IsEnabled) Chosen(sender, e);
        else return;
        e.Handled = true;
    }
    private void Chosen(object sender, RoutedEventArgs e) => Closed?.Invoke(Value);
    private void Cancel(object sender, RoutedEventArgs e) => Closed?.Invoke(null);
}
