using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;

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
