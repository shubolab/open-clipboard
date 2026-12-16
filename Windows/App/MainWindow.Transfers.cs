using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using OpenClipboard.Core;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    private async Task<string> ApplyImport(Func<ImportCounts> action)
    {
        var result = await worker.Run(() =>
        {
            var counts = action();
            return (counts, history.Items, history.Groups);
        });
        if (!exiting)
        {
            ApplySnapshot(result.Items, result.Groups);
            Refresh(SelectedId);
        }
        return result.counts.ToString();
    }

    internal static async Task<string?> Present(FrameworkElement workspace, ContentControl host, TransferSheet sheet)
    {
        if (host.Content != null) throw new InvalidOperationException("请先完成当前操作。");
        var focus = Keyboard.FocusedElement;
        workspace.IsEnabled = false;
        host.Content = sheet;
        host.Visibility = Visibility.Visible;
        try { return await sheet.Completion; }
        finally
        {
            host.Visibility = Visibility.Collapsed;
            host.Content = null;
            workspace.IsEnabled = true;
            if (focus is UIElement { IsVisible: true, IsEnabled: true } element) element.Focus();
        }
    }

    private async Task<string?> Transfer(Window owner, FileDialog dialog, string icon,
        Func<string, CancellationToken, Task<TransferPlan>> prepare)
    {
        if (choosingFile || writing || exiting) return null;
        pending?.Cancel();
        CancelSelection();
        choosingFile = true;
        try
        {
            dialog.RestoreDirectory = true;
            dialog.ValidateNames = true;
            if (dialog.ShowDialog(owner) != true || exiting) return null;
            var sheet = new TransferSheet(dialog.Title, dialog.FileName, icon,
                token => prepare(dialog.FileName, token));
            return await Present(Workspace, TransferHost, sheet);
        }
        catch (Exception error) { ShowFailure(error); return null; }
        finally { choosingFile = false; }
    }

    internal async Task<string?> ImportText(Window owner, ClipGroup group)
    {
        var dialog = new OpenFileDialog
        {
            Title = "逐行导入文本", Filter = "UTF-8 文本 (*.txt)|*.txt|所有文件 (*.*)|*.*",
            CheckFileExists = true, Multiselect = false
        };
        var result = await Transfer(owner, dialog, "Text", async (path, token) =>
        {
            var batch = await Task.Run(() => TextLines.Read(path, token), token);
            var known = new System.Collections.Generic.HashSet<string>(items.Select(c => c.Digest));
            int existing = batch.Items.Count(c => known.Contains(c.Digest));
            string destination = group.CanAdd ? "「" + group.Name + "」" : "全部历史";
            return new TransferPlan($"导入 {batch.Items.Length:N0} 条到{destination}",
                $"预计新增 {batch.Items.Length - existing:N0} 条，合并已有内容 {existing:N0} 条。\n已忽略空行和 {batch.DuplicateCount:N0} 个重复行。",
                "按原文顺序导入。已有内容会更新时间并保留标题和原分组。" +
                (group.Smart ? "智能分组只显示符合条件的记录。" : ""),
                "确认导入", cancel => ApplyImport(() => history.ImportLines(batch, group.Key, cancel)));
        });
        if (result != null && owner == this && !exiting && Page.Content == null)
        {
            Search.Clear();
            ChangeFilter(group.Key, reset: true);
            Notice(result);
        }
        return result;
    }
}
