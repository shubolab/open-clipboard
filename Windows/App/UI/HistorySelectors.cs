using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OpenClipboard.UI;

// WPF's collection view probes IList.Contains and IndexOf for each member of
// a partial selection. Rows are immutable per result set with unique identity.
internal sealed class IndexedRows<T> : ReadOnlyCollection<T>, IList where T : class
{
    private readonly Dictionary<T, int> index;

    internal IndexedRows(T[] rows) : base(rows)
    {
        index = new Dictionary<T, int>(rows.Length);
        for (int i = 0; i < rows.Length; i++) index.Add(rows[i], i);
    }

    bool IList.Contains(object? item) => item is T value && index.ContainsKey(value);
    int IList.IndexOf(object? item) => item is T value && index.TryGetValue(value, out int n) ? n : -1;
}

// A reset can involve thousands of rows. Use the selection transaction
// offered by each control so WPF updates its selected-items view once.
public sealed class HistoryListBox : ListBox
{
    public static readonly DependencyProperty NarrowProperty = DependencyProperty.Register(
        nameof(Narrow), typeof(bool), typeof(HistoryListBox));
    public bool Narrow
    {
        get => (bool)GetValue(NarrowProperty);
        internal set => SetValue(NarrowProperty, value);
    }

    protected override DependencyObject GetContainerForItemOverride() => new HistoryCell();

    private sealed class HistoryCell : ListBoxItem
    {
        private Row? tracked;
        private CardThumbnails? pictures;

        internal HistoryCell()
        {
            DataContextChanged += (_, _) => Update();
            IsVisibleChanged += (_, _) => Update();
            Loaded += (_, _) => Update();
            Unloaded += (_, _) => Release();
        }

        private void Update()
        {
            var row = IsLoaded && IsVisible ? DataContext as Row : null;
            if (tracked == row) return;
            Release();
            if (row == null || row.Clip.FileImages.Length == 0 && row.Clip.Thumbnail == null ||
                Window.GetWindow(this) is not MainWindow panel) return;
            tracked = row;
            pictures = panel.CardThumbnails;
            pictures.Attach(row);
        }

        private void Release()
        {
            if (tracked != null) pictures?.Detach(tracked);
            tracked = null;
            pictures = null;
        }
    }

    // WPF SelectedIndex usually points at the first selected row. During
    // Shift navigation the other end can be many screens away from it.
    internal int SelectionLead { get; set; } = -1;

    // WPF keeps recycled/overscan containers around both ends. Count only
    // selected cells intersecting the viewport, regardless of layout. The
    // optional set is needed on a click, never during normal scrolling.
    internal int VisibleSelection(ISet<Row>? visible = null)
    {
        if (!IsVisible || ActualHeight <= 0 || SelectedItems.Count == 0 ||
            Template?.FindName("VisibleRows", this) is not ItemsPresenter presenter ||
            VisualTreeHelper.GetChildrenCount(presenter) == 0 ||
            VisualTreeHelper.GetChild(presenter, 0) is not Panel panel) return -1;
        int count = 0;
        foreach (UIElement child in panel.Children)
        {
            if (child is not ListBoxItem { IsSelected: true, IsVisible: true, DataContext: Row row } cell ||
                cell.ActualHeight <= 0) continue;
            double top = cell.TranslatePoint(new Point(), this).Y;
            if (top >= ActualHeight || top + cell.ActualHeight <= 0) continue;
            visible?.Add(row);
            ++count;
        }
        return count;
    }

    internal void Reveal(int index)
    {
        if (index < 0 || index >= Items.Count) return;
        // ListBox.ScrollIntoView can defer realizing an offscreen item. A
        // queued move must not override a newer one in the same input burst.
        if (Template?.FindName("VisibleRows", this) is ItemsPresenter presenter &&
            VisualTreeHelper.GetChildrenCount(presenter) > 0 &&
            VisualTreeHelper.GetChild(presenter, 0) is TilePanel grid && grid.CanReveal(index))
            grid.BringIndexIntoViewPublic(index);
        else ScrollIntoView(Items[index]);
    }

    internal bool SelectRows(IReadOnlyCollection<Row> rows)
    {
        if (rows.Count == Items.Count) SelectAll();
        else if (!SetSelectedItems(rows)) return false;
        return SelectedItems.Count == rows.Count;
    }
}

public sealed class HistoryTable : DataGrid
{
    internal void SelectRows(IEnumerable<DatabaseRow> rows)
    {
        BeginUpdateSelectedItems();
        try
        {
            SelectedItems.Clear();
            foreach (var row in rows) SelectedItems.Add(row);
        }
        finally { EndUpdateSelectedItems(); }
    }
}
