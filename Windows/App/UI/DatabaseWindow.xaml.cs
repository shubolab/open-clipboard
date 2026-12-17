using System;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

public partial class DatabaseWindow : Window
{
    private static readonly string[] Modes = [Words.ClipId, Words.Text, Words.ContentSource];
    private static readonly string[] Hints = [Words.QueryId, Words.FindPhrase, Words.QueryAll];
    private readonly MainWindow panel;
    private readonly bool demo;
    private Core.Clip[] items;
    private ClipGroup[] groups;
    private string scope;
    private SearchBy by;
    private Column column = Column.Copied;
    private bool descending = true, loading, busy, closed;
    private CancellationTokenSource? pending, copying;
    private DatabaseRow? Selected => Table.SelectedItems.Count == 1 ? Table.SelectedItem as DatabaseRow : null;
    private readonly DispatcherTimer notes = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly DispatcherTimer undoTimer = new() { Interval = TimeSpan.FromSeconds(12) };
    private long[]? confirming;
    private Removal? removed;
    private string? notice;
    private bool Ready => !loading && !busy && !closed && TransferHost.Content == null;
    internal bool Searching => loading;
    internal bool Working => busy;
    internal bool Rolling => groups.Any(g => g.Key == scope && g.Rolling);
    private bool Previewing => Inspector.Visibility == Visibility.Visible;

    internal DatabaseWindow(MainWindow panel, Core.Clip[] items, ClipGroup[] groups, string key, bool demo)
    {
        this.panel = panel;
        this.demo = demo;
        this.items = items;
        this.groups = groups;
        scope = key;
        InitializeComponent();
        if (demo) Heading.Text = Title = Words.DemoDatabase;
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, area.Width - 20);
        Height = Math.Min(Height, area.Height - 20);
        Hint.Text = Hints[0];
        notes.Tick += (_, _) => ClearNotice();
        undoTimer.Tick += (_, _) => { removed = null; undoTimer.Stop(); RefreshActions(); };
        Closing += (_, e) =>
        {
            if (TransferHost.Content is ISheet sheet && !Dispatcher.HasShutdownStarted)
            {
                e.Cancel = true;
                sheet.RequestCancel();
            }
        };
        Closed += (_, _) => Stop();
        Loaded += (_, _) => { Update(items, groups); Search.Focus(); };
        Deactivated += (_, _) => copying?.Cancel();
    }

    internal void ActivateTransfer()
    {
        if (TransferHost.Content == null || !IsVisible) return;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    internal void DisplayTransfer(string? message)
    {
        Import.Visibility = Export.Visibility = message == null ? Visibility.Visible : Visibility.Collapsed;
        TransferProgress.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
        TransferStage.Text = message ?? "";
        System.Windows.Automation.AutomationProperties.SetName(TransferProgress, TransferStage.Text + Words.BackToProgress);
    }

    private void ReturnToTransfer(object sender, RoutedEventArgs e) => panel.ActivateFileTransfer();

    internal void Stop()
    {
        if (closed) return;
        closed = true;
        notes.Stop();
        undoTimer.Stop();
        pending?.Cancel();
        copying?.Cancel();
        (PreviewContent.Content as DetailPage)?.CancelPicture();
        if (TransferHost.Content is ISheet sheet) sheet.RequestCancel();
        removed = null;
    }

    internal void Update(Core.Clip[] current, ClipGroup[] plan)
    {
        if (closed) return;
        items = current;
        groups = plan;
        if (scope != DatabaseQuery.Hidden && !groups.Any(g => g.Key == scope && !g.Removed)) scope = Filter.All;
        Query(true);
    }

    internal void SetScope(string key)
    {
        if (!groups.Any(g => g.Key == key && !g.Removed) && key != DatabaseQuery.Hidden) key = Filter.All;
        scope = key;
        Search.Clear();
        Query(false);
    }

    internal void SetMode(SearchBy mode)
    {
        by = mode;
        ModeName.Text = Modes[(int)mode];
        Hint.Text = Hints[(int)mode];
        Query(false);
        Search.Focus();
        Search.SelectAll();
    }

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized) return;
        Hint.Visibility = Search.Text == "" ? Visibility.Visible : Visibility.Collapsed;
        Reset.Visibility = Search.Text == "" ? Visibility.Collapsed : Visibility.Visible;
        Query(false);
    }

    private void ClearClicked(object sender, RoutedEventArgs e) { Search.Clear(); Search.Focus(); }

    private async void Query(bool preserve)
    {
        if (closed) return;
        panel.Targets.Cancel(this);
        panel.CancelShare(this);
        pending?.Cancel();
        copying?.Cancel();
        confirming = null;
        if (!preserve) { HidePreview(); ClearNotice(); }
        var cancellation = pending = new CancellationTokenSource();
        var token = cancellation.Token;
        string key = scope, text = Search.Text;
        var mode = by;
        var sort = column;
        bool reverse = descending;
        var source = items;
        var plan = groups;
        var ids = preserve ? Table.SelectedItems.Cast<DatabaseRow>().Select(r => r.Id).ToArray() : [];
        var previewId = Previewing ? Selected?.Id : null;
        loading = true;
        Table.IsHitTestVisible = false;
        ScopeName.Text = scope == Filter.All ? Words.AllClips : scope == DatabaseQuery.Hidden ? Words.HiddenHome :
            groups.First(g => g.Key == scope).Label;
        Scope.ToolTip = ScopeName.Text;
        RefreshActions();
        try
        {
            if (text != "" && !preserve) await Task.Delay(65, token);
            var result = await Task.Run(() => DatabaseQuery.Find(source, plan, key, text, mode, sort, reverse, token, demo), token);
            if (token.IsCancellationRequested || closed) return;
            Table.ItemsSource = result.Length > 256 ? new IndexedRows<DatabaseRow>(result) : result;
            // DataGrid resets indicators whenever the source collection changes.
            foreach (var header in Table.Columns)
                header.SortDirection = header.SortMemberPath != sort.ToString() ? null :
                    reverse ? ListSortDirection.Descending : ListSortDirection.Ascending;
            if (ids.Length != 0)
            {
                var lookup = result.ToDictionary(r => r.Id);
                // Restoring a partial selection after a deletion can make the
                // next batch command target the wrong set. Require a fresh pick.
                if (ids.All(lookup.ContainsKey))
                {
                    Table.SelectRows(ids.Select(id => lookup[id]));
                    Table.ScrollIntoView(lookup[ids[0]]);
                    if (previewId == Selected?.Id && previewId.HasValue) ShowPreview();
                }
            }
            if (Selected == null) HidePreview();
            Totals.Text = string.Format(Words.DbStats, result.Length, source.Length, DatabaseRow.Size(source.Sum(c => (long)c.TotalBytes)));
            Empty.Visibility = result.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            EmptyText.Text = source.Length == 0 ? Words.EmptyDb : Words.NoMatches;
            EmptyHint.Text = source.Length == 0 ? Words.StartDb : Words.SearchDbHint;
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (cancellation == pending) { Table.ItemsSource = null; Failure(error); }
        }
        finally
        {
            if (cancellation == pending)
            {
                pending = null;
                Table.IsHitTestVisible = true;
                loading = false;
                RefreshActions();
            }
            cancellation.Dispose();
        }
    }

    private void Sort(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        if (!Ready || !Enum.TryParse(e.Column.SortMemberPath, out Column next)) return;
        descending = next == column ? !descending : next == Column.Copied;
        column = next;
        Query(true);
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        panel.Targets.Cancel(this);
        panel.CancelShare(this);
        confirming = null;
        copying?.Cancel();
        if (loading) return;
        if (Selected == null) HidePreview();
        else if (Previewing) ShowPreview();
        ClearNotice();
    }

    private void TitleDrag(object sender, MouseButtonEventArgs e)
    {
        if (ParentOf<Button>(e.OriginalSource) != null) return;
        if (e.ClickCount == 2) ToggleSize();
        else if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private static T? ParentOf<T>(object source) where T : DependencyObject
    {
        var node = source as DependencyObject;
        while (node != null && node is not T)
            node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        return node as T;
    }

    private void ToggleSize() => WindowState = WindowState == WindowState.Normal ? WindowState.Maximized : WindowState.Normal;
    private void MinimizeClicked(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void MaximizeClicked(object sender, RoutedEventArgs e) => ToggleSize();
    private void CloseClicked(object sender, RoutedEventArgs e) => Close();

    private static ContextMenu Menu(Button owner) => new() { PlacementTarget = owner, Placement = PlacementMode.Bottom };
    private static void Option(ContextMenu menu, string title, Action command, string hint = "", bool danger = false)
    {
        var item = new MenuItem { Header = new TextBlock { Text = title, MaxWidth = 280, TextTrimming = TextTrimming.CharacterEllipsis }, InputGestureText = hint };
        if (danger) item.SetResourceReference(ForegroundProperty, "Danger");
        item.Click += (_, _) => command();
        menu.Items.Add(item);
    }

    private void ScopeClicked(object sender, RoutedEventArgs e)
    {
        if (groups.Count(g => !g.Removed) > 20) { FindGroup(); return; }
        var menu = Menu(Scope);
        Option(menu, Words.FindGroupMenu, () => FindGroup());
        menu.Items.Add(new Separator());
        Option(menu, Words.AllClips, () => SetScope(Filter.All), scope == Filter.All ? "✓" : "");
        Option(menu, Words.HiddenHome, () => SetScope(DatabaseQuery.Hidden), scope == DatabaseQuery.Hidden ? "✓" : "");
        menu.Items.Add(new Separator());
        foreach (var group in groups.Where(g => !g.Removed && g.Key != Filter.All))
            Option(menu, group.Label, () => SetScope(group.Key), scope == group.Key ? "✓" : group.Smart ? Words.Smart : "");
        menu.IsOpen = true;
    }

    private void ModeClicked(object sender, RoutedEventArgs e)
    {
        var menu = Menu(Mode);
        foreach (SearchBy mode in Enum.GetValues(typeof(SearchBy)))
            Option(menu, Modes[(int)mode], () => SetMode(mode), by == mode ? "✓" : "");
        menu.IsOpen = true;
    }

    private void ImportClicked(object sender, RoutedEventArgs e)
    {
        var menu = Menu(Import);
        Option(menu, Words.ImportLines, Lines, "Ctrl+I");
        Option(menu, Words.ImportBackupMenu, async () => { if (await panel.ImportArchive(this) is string result) Notice(result); });
        Option(menu, Words.ImportMacMenu, async () => { if (await panel.ImportMac(this) is string result) Notice(result); }, ".ocarchive");
        Option(menu, Words.ImportPasteNow, async () => { if (await panel.ImportPortable(this) is string result) Notice(result); }, "JSON");
        menu.IsOpen = true;
    }

    private async void Lines()
    {
        var destination = groups.FirstOrDefault(g => g.Key == scope) ?? groups.First(g => g.Key == Filter.All);
        if (await panel.ImportText(this, destination) is string result) Notice(result);
    }

    private void ExportClicked(object sender, RoutedEventArgs e)
    {
        var menu = Menu(Export);
        Option(menu, Words.ExportBackupMenu, async () => { if (await panel.ExportArchive(this) is string result) Notice(result); });
        menu.Items.Add(new Separator());
        Option(menu, Words.ExportMacHistory, async () =>
            { if (await panel.ExportMac(this) is string result) Notice(result); }, ".ocarchive");
        if (groups.FirstOrDefault(g => g.Key == scope && g.CanAdd) is ClipGroup selected)
            Option(menu, string.Format(Words.ExportMacNamed, selected.Label), async () =>
                { if (await panel.ExportMac(this, selected) is string result) Notice(result); }, ".ocarchive");
        menu.Items.Add(new Separator());
        Option(menu, Words.ExportHistoryMenu, async () =>
            { if (await panel.ExportPortable(this) is string result) Notice(result); }, "JSON");
        if (groups.FirstOrDefault(g => g.Key == scope && g.CanAdd) is ClipGroup group)
            Option(menu, string.Format(Words.ExportGroupMenu, group.Label), async () =>
                { if (await panel.ExportPortable(this, group) is string result) Notice(result); }, "JSON");
        menu.IsOpen = true;
    }
}
