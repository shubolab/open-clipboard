using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using OpenClipboard.Core;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    private int anchor = -1;
    private bool adjustingRange, contiguous;
    private int selectedImages, selectedFiles, selectedDocuments;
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
        Targets.Cancel(this);
        CancelShare(this);
        if (confirmingDelete != null) ClearNotice();
        if (writing) pending?.Cancel();
        if (!adjustingRange)
        {
            anchor = List.SelectionLead = List.SelectedIndex;
            contiguous = !Multiple || List.SelectedItems.Count == List.Items.Count;
            if (contiguous && Multiple) { anchor = 0; List.SelectionLead = List.Items.Count - 1; }
            else if (e.AddedItems.Count > 0 && Multiple)
                List.SelectionLead = List.Items.IndexOf(e.AddedItems[e.AddedItems.Count - 1]);
        }
        // Update the footer in O(changed rows), including batched range changes.
        foreach (Row row in e.RemovedItems)
        {
            if (row.Clip.Kind == Kind.Image) --selectedImages;
            if (row.Clip.Kind == Kind.Files) --selectedFiles;
            if (row.Clip.Kind == Kind.Pdf) --selectedDocuments;
        }
        foreach (Row row in e.AddedItems)
        {
            if (row.Clip.Kind == Kind.Image) ++selectedImages;
            if (row.Clip.Kind == Kind.Files) ++selectedFiles;
            if (row.Clip.Kind == Kind.Pdf) ++selectedDocuments;
        }
        if (List.SelectedItems.Count == 0) selectedImages = selectedFiles = selectedDocuments = 0;
        if (Count != null) UpdateCount();
    }

    private void UpdateCount()
    {
        Count.Text = Multiple ? $"已选 {List.SelectedItems.Count:N0}" : $"{List.Items.Count:N0} 条";
        bool images = Multiple && selectedImages == List.SelectedItems.Count;
        bool mixed = Multiple && !images && (selectedImages + selectedDocuments > 0 || selectedFiles > 0 && selectedFiles != List.SelectedItems.Count);
        bool illustrated = mixed && selectedImages > 0 && selectedFiles + selectedDocuments == 0;
        Count.ToolTip = images && CanPastePictures ? "按显示顺序逐张粘贴，间隔约一秒。Ctrl+C 合并复制。" :
            images ? "按显示顺序合并复制、保存或拖出" :
            illustrated ? "文字和图片按显示顺序合并，每条之间换行" :
            mixed && selectedImages + selectedDocuments == List.SelectedItems.Count ? "图片和 PDF 可按显示顺序一起拖出" :
            mixed && selectedFiles > 0 && selectedDocuments == 0 ?
                "右键可将本机图片文件与文字合并，其他类型可以一起整理" :
            mixed ? "多种类型的记录可以一起整理" :
            Multiple && selectedFiles > 0 ? "按显示顺序取用文件。可在右键菜单选择完整路径。" :
            Multiple ? "按显示顺序取用，文字以换行连接" : null;
        ImageTools.Visibility = images || illustrated ? Visibility.Visible : Visibility.Collapsed;
        MixedTools.Visibility = mixed && !illustrated ? Visibility.Visible : Visibility.Collapsed;
        TakeTools.Visibility = images || mixed ? Visibility.Collapsed : Visibility.Visible;
        FitFooter();
    }

    private void ChooseImageClicked(object sender, RoutedEventArgs e)
    {
        if (Multiple) ChoosePicture(OrderedSelection(), this);
    }

    private void SavePicturesClicked(object sender, RoutedEventArgs e)
    {
        if (Multiple) ExportPictures(OrderedSelection(), this);
    }

    private void OrganizeClicked(object sender, RoutedEventArgs e)
    {
        if (Multiple && Selected != null) HandleAction("Groups", Selected);
    }

    private void RestoreRows(Row[] rows, long? select, long[]? group, bool reverse)
    {
        if (rows.Length == 0) return;
        if (group is { Length: > 1 })
        {
            var ids = new HashSet<long>(group);
            var members = rows.Where(r => ids.Contains(r.Clip.Id)).ToArray();
            if (members.Length != ids.Count || !List.SelectRows(members))
            {
                List.UnselectAll();
                CancelSelection();
                Notice("选区内的记录已变化，请重新选择。");
                return;
            }
            anchor = Array.IndexOf(rows, members[0]);
            List.SelectionLead = Array.IndexOf(rows, members[members.Length - 1]);
            contiguous = List.SelectionLead - anchor + 1 == members.Length;
            if (reverse) (anchor, List.SelectionLead) = (List.SelectionLead, anchor);
        }
        else List.SelectedIndex = Math.Max(0, Array.FindIndex(rows, r => r.Clip.Id == select));
        if (List.SelectedItem != null) List.Reveal(List.SelectionLead);
    }

    internal void MoveSelection(int delta, bool extend)
    {
        if (List.Items.Count == 0) return;
        if (!List.IsKeyboardFocusWithin) List.Focus();
        int current = List.SelectionLead >= 0 && List.SelectionLead < List.Items.Count ? List.SelectionLead : List.SelectedIndex;
        int next = Math.Max(0, Math.Min(List.Items.Count - 1, current + delta));
        if (anchor < 0 || anchor >= List.Items.Count) anchor = Math.Max(0, current);
        adjustingRange = true;
        try
        {
            if (extend)
            {
                int start = Math.Min(anchor, next), end = Math.Max(anchor, next);
                if (end - start >= MaxSelection)
                {
                    Notice("一次最多选择 10,000 条，请缩小范围。");
                    return;
                }
                if (contiguous && current >= 0 && Math.Abs(current - next) <= 6)
                {
                    int left = Math.Min(anchor, current), right = Math.Max(anchor, current);
                    for (int i = left; i < start; ++i) List.SelectedItems.Remove(List.Items[i]);
                    for (int i = right; i > end; --i) List.SelectedItems.Remove(List.Items[i]);
                    for (int i = start; i < left; ++i) List.SelectedItems.Add(List.Items[i]);
                    for (int i = right + 1; i <= end; ++i) List.SelectedItems.Add(List.Items[i]);
                }
                else if (!List.SelectRows(Enumerable.Range(start, end - start + 1).Select(i => (Row)List.Items[i]).ToArray()))
                {
                    List.UnselectAll();
                    anchor = List.SelectionLead = -1;
                    Notice("选区已变化，请重新选择。");
                    return;
                }
            }
            else
            {
                if (Multiple) List.UnselectAll();
                List.SelectedIndex = next;
                anchor = next;
            }
            contiguous = true;
            List.SelectionLead = next;
            List.Reveal(next);
        }
        finally { adjustingRange = false; }
    }

    private const int MaxSelection = 10000;

    private bool SelectAllRows()
    {
        if (List.Items.Count > MaxSelection)
        {
            Notice("一次最多选择 10,000 条，请先搜索或切换分组。");
            return false;
        }
        if (!List.IsKeyboardFocusWithin) List.Focus();
        List.SelectAll();
        return true;
    }
}
