using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    private int anchor = -1, lead = -1;
    private bool adjustingRange;
    private long[]? doubleSelection;
    private bool Multiple => List.SelectedItems.Count > 1;

    private Row[] OrderedSelection()
    {
        var chosen = new HashSet<Row>(List.SelectedItems.Cast<Row>());
        return List.Items.Cast<Row>().Where(chosen.Contains).ToArray();
    }

    internal long[] SelectionFor(Row row)
    {
        if (Page.Content != null || !Multiple || !List.SelectedItems.Contains(row)) return [row.Clip.Id];
        return OrderedSelection().Select(r => r.Clip.Id).ToArray();
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (confirmingDelete != null) ClearNotice();
        if (writing) pending?.Cancel();
        if (!adjustingRange)
        {
            anchor = lead = List.SelectedIndex;
            if (e.AddedItems.Count > 0 && Multiple)
                lead = List.Items.IndexOf(e.AddedItems[e.AddedItems.Count - 1]);
        }
        if (Count != null) UpdateCount();
    }

    private void UpdateCount()
    {
        Count.Text = Multiple ? $"已选 {List.SelectedItems.Count:N0}" : $"{List.Items.Count:N0} 条";
        Count.ToolTip = Multiple ? "按显示顺序取用，文字以换行连接" : null;
    }

    private void RestoreRows(Row[] rows, long? select, long[]? group, bool reverse)
    {
        if (rows.Length == 0) return;
        if (group is { Length: > 1 })
        {
            var ids = new HashSet<long>(group);
            var members = rows.Where(r => ids.Contains(r.Clip.Id)).ToArray();
            if (members.Length != ids.Count)
            {
                CancelSelection();
                Notice("选区内的记录已变化，请重新选择。");
                return;
            }
            foreach (var member in members) List.SelectedItems.Add(member);
            anchor = Array.IndexOf(rows, members[0]);
            lead = Array.IndexOf(rows, members[members.Length - 1]);
            if (reverse) (anchor, lead) = (lead, anchor);
        }
        else List.SelectedIndex = Math.Max(0, Array.FindIndex(rows, r => r.Clip.Id == select));
        if (List.SelectedItem != null) List.ScrollIntoView(List.SelectedItem);
    }

    internal void MoveSelection(int delta, bool extend)
    {
        if (List.Items.Count == 0) return;
        if (!List.IsKeyboardFocusWithin) List.Focus();
        int current = lead >= 0 && lead < List.Items.Count ? lead : List.SelectedIndex;
        int next = Math.Max(0, Math.Min(List.Items.Count - 1, current + delta));
        if (anchor < 0 || anchor >= List.Items.Count) anchor = Math.Max(0, current);
        adjustingRange = true;
        try
        {
            if (extend)
            {
                int start = Math.Min(anchor, next), end = Math.Max(anchor, next);
                foreach (var selected in List.SelectedItems.Cast<Row>().ToArray())
                {
                    int index = List.Items.IndexOf(selected);
                    if (index < start || index > end) List.SelectedItems.Remove(selected);
                }
                for (int i = start; i <= end; ++i)
                    if (!List.SelectedItems.Contains(List.Items[i])) List.SelectedItems.Add(List.Items[i]);
            }
            else
            {
                if (Multiple) List.UnselectAll();
                List.SelectedIndex = next;
                anchor = next;
            }
            lead = next;
            List.ScrollIntoView(List.Items[next]);
        }
        finally { adjustingRange = false; }
    }
}
