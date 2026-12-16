using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

public partial class ExcludedAppsPage : UserControl
{
    private sealed class AppRow(string key)
    {
        public string Key { get; } = key;
        public string Name { get; } = SmartRule.SourceName(ProcessNames.Stem(key));
        public string FileName { get; } = ProcessNames.Stem(key) + ".exe";
        public string Initial => Name.Length == 0 ? "?" : StringInfo.GetNextTextElement(Name).ToUpperInvariant();
        public string Details => Name + "  " + FileName;
    }

    private readonly MainWindow panel;
    private string value;
    private AppRow[] all = [];
    private string? previous;
    private bool busy;
    internal bool Dirty => Editor.IsVisible && !string.IsNullOrWhiteSpace(Names.Text);

    internal ExcludedAppsPage(MainWindow panel, string value)
    {
        this.panel = panel;
        this.value = value;
        InitializeComponent();
        Refresh();
        Loaded += (_, _) => Search.Focus();
    }

    private void Refresh()
    {
        all = ProcessNames.Read(value).Select(s => new AppRow(s)).OrderBy(a => a.Name).ToArray();
        Description.Text = all.Length > 0
            ? Words.SkipAppHelp
            : Words.EmptyExclusionHelp;
        Undo.IsEnabled = previous != null;
        Filter();
    }

    private void Filter()
    {
        string query = Search.Text.Trim();
        var filtered = all.Where(a => Results.Index(a.Details, query) >= 0).ToArray();
        List.ItemsSource = filtered;
        Hint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ResetFilter.Visibility = Search.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Empty.Visibility = filtered.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Empty.Text = all.Length == 0 ? Words.NoExcludedApps : Words.NoMatchingApps;
        Summary();
    }

    private void Summary()
    {
        int n = List.SelectedItems.Count;
        Remove.IsEnabled = n > 0;
        Remove.Content = n > 0 ? string.Format(Words.RemoveApps, n) : Words.Remove;
        Status.Text = List.Items.Count == all.Length ? string.Format(Words.ExcludedTotal, all.Length) : string.Format(Words.AppResultCount, List.Items.Count, all.Length);
    }

    private void SearchChanged(object sender, TextChangedEventArgs e) => Filter();
    private void SelectionChanged(object sender, SelectionChangedEventArgs e) => Summary();
    private void ResetFilterClicked(object sender, RoutedEventArgs e) { Search.Clear(); Search.Focus(); }

    private void ManualClicked(object sender, RoutedEventArgs e)
    {
        Home.Visibility = Visibility.Collapsed;
        Editor.Visibility = Visibility.Visible;
        Names.Clear();
        Validate();
        Names.Focus();
    }

    private void Validate()
    {
        Save.IsEnabled = false;
        try
        {
            if (Names.Text.Length > ProcessNames.MaxText)
                throw new InvalidDataException(Words.MaxProcessLength);
            var input = ProcessNames.Read(Names.Text);
            if (input.Length == 0) { Check.Text = Words.AddKeys; return; }
            int count = ProcessNames.Read(ProcessNames.Add(value, input)).Length - all.Length;
            Check.Text = count == 0 ? Words.DuplicateApps : string.Format(Words.PendingApps, count);
            Save.IsEnabled = count > 0;
        }
        catch (InvalidDataException error) { Check.Text = error.Message; }
    }

    private void NamesChanged(object sender, TextChangedEventArgs e) => Validate();
    private void SaveClicked(object sender, RoutedEventArgs e) { if (Save.IsEnabled) Include(ProcessNames.Read(Names.Text)); }
    private void CancelClicked(object sender, RoutedEventArgs e) => CloseOverlay();

    internal bool CloseOverlay()
    {
        if (Picker.Content == null && Editor.Visibility != Visibility.Visible) return false;
        Picker.Visibility = Editor.Visibility = Visibility.Collapsed;
        Picker.Content = null;
        Names.Clear();
        Home.Visibility = Visibility.Visible;
        Search.Focus();
        return true;
    }

    private void FromHistoryClicked(object sender, RoutedEventArgs e)
    {
        var picker = new SourcePicker(panel.SourcesForPrivacy, value, panel.ApplicationIcons, excluding: true);
        picker.Closed += result =>
        {
            if (result == null) CloseOverlay();
            else Include(ProcessNames.Read(result));
        };
        Home.Visibility = Visibility.Collapsed;
        Picker.Content = picker;
        Picker.Visibility = Visibility.Visible;
    }

    private void FromFilesClicked(object sender, RoutedEventArgs e)
    {
        if (panel.PickApplications() is { Length: > 0 } names) Include(names);
    }

    internal void Include(string[] additions)
    {
        try
        {
            string next = ProcessNames.Add(value, additions);
            int count = ProcessNames.Read(next).Length - all.Length;
            if (count == 0) { CloseOverlay(); Status.Text = Words.ExistingApps; return; }
            _ = Apply(next, string.Format(Words.AppsAdded, count));
        }
        catch (InvalidDataException error) { panel.AppNotice(error.Message); }
    }

    private void RemoveClicked(object sender, RoutedEventArgs e)
    {
        var selected = List.SelectedItems.Cast<AppRow>().Select(row => row.Key).ToArray();
        if (selected.Length == 0 || busy) return;
        if (selected.Length == all.Length && !panel.Ask(Words.RemoveExclusions)) return;
        _ = Apply(ProcessNames.Remove(value, selected), string.Format(Words.AppsRemoved, selected.Length));
    }

    private void UndoClicked(object sender, RoutedEventArgs e)
    {
        if (previous != null) _ = Apply(previous, Words.UndidLast, undo: true);
    }

    private async Task Apply(string next, string status, bool undo = false)
    {
        if (busy) return;
        busy = true;
        IsEnabled = false;
        try
        {
            if (!await panel.SaveExcludedApps(this, value, next)) return;
            previous = undo ? null : value;
            value = next;
            CloseOverlay();
            Search.Clear();
            Refresh();
            Status.Text = status;
        }
        finally
        {
            IsEnabled = true;
            busy = false;
            if (Home.IsVisible) Search.Focus();
        }
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (busy || Picker.Content != null || e.Key is Key.ImeProcessed or Key.DeadCharProcessed) return;
        bool ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        if (Editor.IsVisible)
        {
            if (ctrl && e.Key is Key.Enter or Key.S) { if (!e.IsRepeat) SaveClicked(sender, e); e.Handled = true; }
            return;
        }
        if (ctrl && e.Key == Key.F) { Search.Focus(); Search.SelectAll(); }
        else if (ctrl && e.Key == Key.Z && (!Search.IsKeyboardFocusWithin || Search.Text.Length == 0 && !Search.CanUndo))
        { if (!e.IsRepeat) UndoClicked(sender, e); }
        else if (ctrl && e.Key == Key.A && List.IsKeyboardFocusWithin) List.SelectAll();
        else if (e.Key == Key.Delete && List.IsKeyboardFocusWithin) { if (!e.IsRepeat) RemoveClicked(sender, e); }
        else if (e.Key == Key.Down && Search.IsKeyboardFocusWithin && List.Items.Count > 0)
        {
            List.SelectedIndex = 0;
            List.ScrollIntoView(List.Items[0]);
            List.Focus();
            (List.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem)?.Focus();
        }
        else return;
        e.Handled = true;
    }
}
