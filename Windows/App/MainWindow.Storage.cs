using System;
using System.Threading.Tasks;
using System.Windows.Controls;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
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

    internal async void ResetStore(SettingsPage settings)
    {
        if (choosingFile || Page.Content != settings || writing || exiting) return;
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
