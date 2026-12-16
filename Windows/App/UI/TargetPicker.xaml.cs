using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenClipboard.Platform;

namespace OpenClipboard.UI;

// A local, non-destructive choice. Neither filtering nor paging changes the
// underlying preview, reads a file, or launches anything. Results keep the
// indices of the original list, including duplicates and filtered pages.
public partial class TargetPicker : UserControl
{
    private const int PerPage = 50;
    private readonly TargetList targets;
    private readonly bool open, locate;
    private readonly int initial;
    private readonly Action<int?> finish;
    internal readonly TargetPane List;
    private int[] matches;
    private string[] terms = [];
    private int start;
    private bool composing, finished;
    private CancellationTokenSource? pending;
    internal int Index => pending == null && List.Links.SelectedIndex >= 0 && start + List.Links.SelectedIndex < matches.Length
        ? matches[start + List.Links.SelectedIndex] : -1;
    internal bool Filtering => pending != null;

    internal TargetPicker(TargetList targets, int current, bool open, bool locate, Action<int?> finish)
    {
        this.targets = targets;
        this.open = open;
        this.locate = locate;
        this.finish = finish;
        initial = current;
        matches = Enumerable.Range(0, targets.Count).ToArray();
        InitializeComponent();
        Caption.Text = targets.Files ? Words.SelectFile : Words.ChooseLink;
        Hint.Text = targets.Files ? Words.FilterByPath : Words.FilterByUrl;
        List = new TargetPane(targets, _ => RefreshCommand(), true);
        Rows.Content = List;
        List.Links.MouseDoubleClick += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject hit ||
                ItemsControl.ContainerFromElement(List.Links, hit) is not ListBoxItem { IsSelected: true }) return;
            e.Handled = true;
            Commit();
        };
        TextCompositionManager.AddPreviewTextInputStartHandler(Query, (_, _) => composing = true);
        Query.AddHandler(TextCompositionManager.TextInputEvent, new TextCompositionEventHandler((_, _) => composing = false), true);
        Query.LostKeyboardFocus += (_, _) => composing = false;
        Loaded += (_, _) => { Show(current, true); Query.Focus(); };
        Unloaded += (_, _) => pending?.Cancel();
    }

    private void RefreshCommand()
    {
        int index = Index;
        Choose.Content = !open ? Words.View : !targets.Files ? Words.OpenLink : index < 0 ? Words.SelectFile :
            TargetCommands.Label(DocumentOpening.ActionFor(targets.Values[index], true, locate));
        Choose.ToolTip = Choose.Content + "  Enter";
    }

    private void Show(int position, bool reload = false)
    {
        int length = matches.Length;
        position = Math.Max(0, Math.Min(position, length - 1));
        int page = position / PerPage;
        if (reload || page != start / PerPage)
        {
            start = page * PerPage;
            List.Populate(targets, matches.Skip(start).Take(PerPage).ToArray(), terms);
        }
        List.Highlight(length == 0 ? -1 : position - start);
        RefreshCommand();
        Rows.IsEnabled = Choose.IsEnabled = length > 0;
        Empty.Visibility = length > 0 ? Visibility.Collapsed : Visibility.Visible;
        First.IsEnabled = Previous.IsEnabled = start > 0;
        Last.IsEnabled = Next.IsEnabled = start + PerPage < length;
        Position.Text = length == 0 ? "—" : $"{page + 1} / {(length + PerPage - 1) / PerPage}";
        Count.Text = terms.Length == 0 ? string.Format(Words.TotalTargets, length) : string.Format(Words.FilteredTargets, length, targets.Count);
    }

    private async void QueryChanged(object sender, TextChangedEventArgs e)
    {
        string query = Query.Text;
        Clear.Visibility = query.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Hint.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        pending?.Cancel();
        var words = Results.Terms(query);
        using var next = pending = new CancellationTokenSource();
        try
        {
            int[] result;
            if (words.Length == 0) result = Enumerable.Range(0, targets.Count).ToArray();
            else if (targets.Count <= 200 && targets.Values.Sum(s => s.Length) < 32768)
                result = targets.Filter(words, next.Token);
            else
            {
                Rows.IsEnabled = Choose.IsEnabled = First.IsEnabled = Previous.IsEnabled = Next.IsEnabled = Last.IsEnabled = false;
                Count.Text = Words.FilteringItems;
                await Task.Delay(75, next.Token);
                result = await Task.Run(() => targets.Filter(words, next.Token), next.Token);
            }
            if (next.IsCancellationRequested || finished || !IsLoaded) return;
            matches = result;
            terms = words;
            pending = null;
            Show(words.Length == 0 ? initial : 0, true);
        }
        catch (OperationCanceledException) { }
        finally { if (pending == next) pending = null; }
    }

    private void Move(int step)
    {
        if (pending == null && matches.Length != 0)
            Show(start + List.Links.SelectedIndex + step);
    }

    private void End(int? selected)
    {
        if (finished || !IsVisible) return;
        finished = true;
        pending?.Cancel();
        finish(selected);
    }

    private void Commit() { if (Index >= 0 && !composing) End(Index); }
    internal void Dismiss() => End(null);
    private void CancelClicked(object sender, RoutedEventArgs e) => Dismiss();
    private void ClearClicked(object sender, RoutedEventArgs e) { Query.Clear(); Query.Focus(); }
    private void ChooseClicked(object sender, RoutedEventArgs e) => Commit();
    private void FirstClicked(object sender, RoutedEventArgs e) => Show(0);
    private void LastClicked(object sender, RoutedEventArgs e) => Show(matches.Length - 1);
    private void PrevClicked(object sender, RoutedEventArgs e) => Show(start - PerPage);
    private void NextClicked(object sender, RoutedEventArgs e) => Show(start + PerPage);

    internal void HandleKey(KeyEventArgs e)
    {
        if (composing || e.Key is Key.ImeProcessed or Key.DeadCharProcessed) return;
        var mods = Keyboard.Modifiers;
        var key = e.Key;
        bool bare = mods == ModifierKeys.None, ctrl = mods == ModifierKeys.Control;
        if (bare && key == Key.Escape) { if (!e.IsRepeat) End(null); }
        else if (bare && key == Key.Enter && Keyboard.FocusedElement is not Button) { if (!e.IsRepeat) Commit(); }
        else if (ctrl && key == Key.F) { Query.Focus(); Query.SelectAll(); }
        else if (pending != null) return;
        else if (bare && key == Key.Up) Move(-1);
        else if (bare && key == Key.Down) Move(1);
        else if (bare && key == Key.PageUp) Move(-PerPage);
        else if (bare && key == Key.PageDown) Move(PerPage);
        else if ((ctrl || bare && !Query.IsKeyboardFocusWithin) && key == Key.Home) Show(0);
        else if ((ctrl || bare && !Query.IsKeyboardFocusWithin) && key == Key.End) Show(matches.Length - 1);
        else return;
        e.Handled = true;
    }
}
