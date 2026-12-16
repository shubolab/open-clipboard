using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    internal Capacity CurrentUsage => new(items);

    private async Task<bool> ReviewCapacity(Clip[] snapshot, Preferences next)
    {
        var usage = new Capacity(snapshot);
        var affected = usage.Evictions(snapshot, next);
        if (affected.Length == 0) return true;
        if (choosingFile || writing || exiting) return false;
        choosingFile = true;
        try
        {
            long freed = affected.Sum(c => (long)c.HistoryBytes);
            var proposal = new TransferPlan($"清理 {affected.Length:N0} 条普通记录？",
                $"历史内容将减少 {DatabaseRow.Size(freed)}，剩余 {DatabaseRow.Size(usage.Total - freed)}。" +
                $"置顶和普通分组中的 {snapshot.Length - usage.Ordinary:N0} 条记录都会保留。",
                "清理无法撤销。若确认期间历史有变化，将取消本次调整。",
                "应用并清理", _ => Task.FromResult("confirmed"));
            var sheet = new TransferSheet("调整历史上限", $"普通记录 {next.Limit:N0} 条 · 容量 {DatabaseRow.Size(next.HistoryBytes)}",
                "Database", _ => Task.FromResult(proposal));
            sheet.Apply.SetResourceReference(Control.BackgroundProperty, "DangerBg");
            sheet.Apply.SetResourceReference(Control.ForegroundProperty, "Danger");
            return await Present(Workspace, TransferHost, sheet) != null;
        }
        finally { choosingFile = false; }
    }

    private async void RecordUse(bool pasted)
    {
        if (exiting) return;
        try
        {
            await worker.Run(() => { history.RecordUse(pasted); return true; });
            if (Page.Content is SettingsPage settings) InspectStorage(settings);
        }
        catch (Exception) { /* A completed clipboard operation must not be retried for statistics. */ }
    }

    internal async void InspectStorage(SettingsPage page)
    {
        if (exiting) return;
        try
        {
            var (counts, bytes, path) = await worker.Run(history.Inspect);
            if (Page.Content != page || exiting) return;
            page.Store.Text = path == null ? "内存示例空间" : "数据库  " + DatabaseRow.Size(bytes);
            page.Store.ToolTip = path ?? "退出应用后清空";
            page.Locate.IsEnabled = path != null;
            page.Added.Text = counts.Added.ToString("N0");
            page.Copies.Text = counts.Copies.ToString("N0");
            page.Pastes.Text = counts.Pastes.ToString("N0");
        }
        catch (Exception error) { ShowFailure(error); }
    }

    internal async void LocateStore()
    {
        try
        {
            string? path = (await worker.Run(history.Inspect)).Path;
            if (path != null && !exiting) await Task.Run(() => Exports.Reveal(path, true));
        }
        catch (Exception error) { ShowFailure(error); }
    }

    internal void SaveCurrent()
    {
        if (!writing && !exiting && !choosingFile) Capture(SystemClipboard.Sequence, true);
    }

    internal async void ConfirmClear(bool clipboard)
    {
        if (choosingFile || inEditor || writing || exiting) return;
        uint sequence = SystemClipboard.Sequence;
        var snapshot = items;
        int count = snapshot.Count(c => !c.Protected);
        int hide = snapshot.Count(c => !c.Pinned && !c.Hidden && c.Groups.Length > 0);
        if (!clipboard && count + hide == 0) { Notice("没有可清理的普通记录"); return; }
        bool reopen = !IsVisible;
        if (reopen || !IsActive) Open();
        pending?.Cancel();
        CancelSelection();
        choosingFile = true;
        try
        {
            var clear = clipboard ? new TransferPlan("清空当前系统剪贴板？",
                "只移除现在可粘贴的内容，应用内历史记录和分组都将保留。",
                "无法撤销。如果确认前又复制了新内容，本次清空会取消。", "清空剪贴板", async token =>
                {
                    await worker.Run(() => { SystemClipboard.Clear(handle, sequence, token); return true; });
                    return "已清空当前剪贴板";
                }) : new TransferPlan($"删除 {count:N0} 条普通历史？", $"另有 {hide:N0} 条已分组记录只从首页隐藏。置顶内容保留。",
                    "无法撤销。系统剪贴板保持原样。", "清空普通历史", async token =>
                    {
                        await ModifyLibrary(h =>
                        {
                            token.ThrowIfCancellationRequested();
                            if (!snapshot.SequenceEqual(h.Items)) throw new InvalidOperationException("历史已变化，请重新核对后再清理。");
                            h.Clear();
                            return true;
                        });
                        ForgetSampleUndo();
                        ForgetUndo();
                        return "已清空普通历史";
                    });
            var sheet = new TransferSheet(clipboard ? "清空当前剪贴板" : "清空普通历史", "Open Clipboard", "Trash",
                _ => Task.FromResult(clear));
            sheet.Apply.SetResourceReference(Control.BackgroundProperty, "DangerBg");
            sheet.Apply.SetResourceReference(Control.ForegroundProperty, "Danger");
            var message = await Present(Workspace, TransferHost, sheet);
            if (exiting) return;
            if (reopen) Dismiss();
            if (message != null) Notice(message);
        }
        catch (Exception error) { ShowFailure(error); }
        finally { choosingFile = false; }
    }

    internal async void RemovePinTab(ClipGroup group)
    {
        if (choosingFile || writing || exiting || group.Key != Filter.Pinned || !visibleGroups.Contains(group)) return;
        var snapshot = items;
        int pinned = snapshot.Count(c => c.Pinned);
        int grouped = snapshot.Count(c => c.Pinned && c.Groups.Length > 0);
        string retention = grouped == 0 ? "这些记录将按普通历史规则清理。" :
            grouped == pinned ? "这些记录都在普通分组中，仍受保护。" :
            $"其中 {grouped:N0} 条仍受普通分组保护，其余 {pinned - grouped:N0} 条将按普通历史规则清理。";
        pending?.Cancel();
        CancelSelection();
        ClearNotice();
        choosingFile = true;
        try
        {
            var plan = new TransferPlan($"移除「{group.Label}」分组？",
                pinned > 0 ? $"取消 {pinned:N0} 条记录的置顶并清除手动排序。原记录保留。{retention}" :
                "这个分组中没有置顶记录。其他分组和剪贴板内容都会保留。",
                "再次置顶或恢复默认分组可找回标签，原有名称和置顶关系会丢失。",
                pinned == 0 ? "移除分组" : "取消置顶并移除", async token =>
                {
                    await ModifyLibrary(h =>
                    {
                        token.ThrowIfCancellationRequested();
                        h.RemovePins(group, snapshot);
                        return true;
                    });
                    return pinned == 0 ? "已移除置顶分组" : $"已取消 {pinned:N0} 条置顶，原记录已保留";
                });
            var sheet = new TransferSheet("移除置顶分组", "Open Clipboard", "Pin", _ => Task.FromResult(plan));
            sheet.Apply.SetResourceReference(Control.BackgroundProperty, "DangerBg");
            sheet.Apply.SetResourceReference(Control.ForegroundProperty, "Danger");
            if (await Present(Workspace, TransferHost, sheet) is string message && !exiting)
            {
                FocusBrowser();
                Notice(message);
            }
        }
        catch (Exception error) { ShowFailure(error); }
        finally { choosingFile = false; }
    }

    internal async void ResetStore(SettingsPage settings)
    {
        if (exiting || ActivateFileTransfer() || choosingFile || Page.Content != settings || writing) return;
        choosingFile = true;
        try
        {
            var sheet = new TransferSheet("重置数据库", "Open Clipboard", "Trash", _ =>
            {
                var snapshot = items;
                var plan = groups;
                return Task.FromResult(new TransferPlan($"永久删除全部 {snapshot.Length:N0} 条记录？",
                    "包括置顶和首页隐藏的记录。自建分组和使用统计也会清空，默认分组将恢复。",
                    "无法撤销，建议先导出归档。偏好设置、排除规则和当前系统剪贴板会保留。",
                    "永久删除", async token =>
                    {
                        await ModifyLibrary(h =>
                        {
                            token.ThrowIfCancellationRequested();
                            if (!System.Linq.Enumerable.SequenceEqual(snapshot, h.Items) || plan != h.Groups)
                                throw new InvalidOperationException("历史已变化，请重新核对后再重置。");
                            h.Reset();
                            return true;
                        });
                        return "已重置数据库";
                    }));
            });
            sheet.Apply.SetResourceReference(Control.BackgroundProperty, "DangerBg");
            sheet.Apply.SetResourceReference(Control.ForegroundProperty, "Danger");
            if (await Present(Workspace, TransferHost, sheet) is not string message || exiting) return;
            prior = null;
            sourceIcons.Clear();
            ForgetSampleUndo();
            ForgetUndo();
            database?.Close();
            Search.Clear();
            ChangeFilter("All", reset: true);
            InspectStorage(settings);
            Notice(message);
        }
        catch (Exception error) { ShowFailure(error); }
        finally { choosingFile = false; }
    }
}
