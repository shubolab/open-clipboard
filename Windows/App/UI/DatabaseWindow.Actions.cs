using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.UI;

public partial class DatabaseWindow
{
    private DatabaseRow[] Chosen()
    {
        var ids = new HashSet<long>(Table.SelectedItems.Cast<DatabaseRow>().Select(r => r.Id));
        return Table.Items.Cast<DatabaseRow>().Where(r => ids.Contains(r.Id)).ToArray();
    }

    internal void Notice(string text)
    {
        if (closed) return;
        notes.Stop();
        notice = text;
        notes.Start();
        RefreshActions();
    }

    private void ClearNotice()
    {
        notes.Stop();
        notice = null;
        RefreshActions();
    }

    private void Failure(Exception error)
    {
        if (error is OperationCanceledException) return;
        Notice(error is InvalidOperationException or IOException or InvalidDataException ? error.Message : "操作未完成，请稍后重试。");
    }

    private void RefreshActions()
    {
        int count = Table.SelectedItems.Count;
        Eye.IsEnabled = Ready && count == 1;
        Pin.IsEnabled = Membership.IsEnabled = Delete.IsEnabled = Ready && count > 0;
        Import.IsEnabled = Export.IsEnabled = !busy;
        Pin.ToolTip = count > 0 && Table.SelectedItems.Cast<DatabaseRow>().All(r => r.Clip.Pinned) ?
            "取消置顶  Ctrl+P" : "置顶  Ctrl+P";
        bool confirm = confirming != null;
        Status.Text = confirm ? $"从数据库和所有分组中删除 {confirming!.Length:N0} 条记录？" :
            notice ?? (busy ? "正在保存…" : loading ? "正在检索…" : count == 0 ?
            "按 Ctrl 或 Shift 多选    ·    空格预览    ·    Ctrl + F 搜索" :
            $"已选 {count:N0} 条    ·    {DatabaseRow.Size(Table.SelectedItems.Cast<DatabaseRow>().Sum(r => (long)r.Clip.TotalBytes))}");
        Status.ToolTip = Status.Text;
        Dismiss.Visibility = confirm ? Visibility.Visible : Visibility.Collapsed;
        Action.Visibility = confirm || removed != null ? Visibility.Visible : Visibility.Collapsed;
        Action.Content = confirm ? "确认删除" : "撤销删除";
        Action.SetResourceReference(Control.BackgroundProperty, confirm ? "DangerBg" : "AccentSoft");
        Action.SetResourceReference(Control.ForegroundProperty, confirm ? "Danger" : "Accent");
        Action.IsEnabled = Ready;
        FooterHint.Visibility = Action.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task Change(Func<History, string> action)
    {
        if (!Ready) return;
        busy = true;
        confirming = null;
        ClearNotice();
        try { Notice(await panel.ModifyLibrary(action)); }
        catch (Exception error) { Failure(error); }
        finally { busy = false; RefreshActions(); }
    }

    private void RequestDelete()
    {
        if (!Ready || Table.SelectedItems.Count == 0) return;
        if (Table.SelectedItems.Count > 10000) { Notice("一次最多删除 10,000 条。"); return; }
        confirming = Chosen().Select(r => r.Id).ToArray();
        RefreshActions();
    }

    private async void ActionClicked(object sender, RoutedEventArgs e)
    {
        if (!Ready) return;
        if (confirming != null)
        {
            var ids = confirming;
            confirming = null;
            if (!ids.SequenceEqual(Chosen().Select(r => r.Id))) { RefreshActions(); return; }
            Removal? batch = null;
            await Change(h =>
            {
                batch = h.Remove(ids, false);
                return $"已从数据库删除 {ids.Length:N0} 条记录";
            });
            if (batch == null || closed) return;
            removed = batch;
            undoTimer.Stop();
            undoTimer.Start();
            RefreshActions();
        }
        else if (removed != null)
        {
            var batch = removed;
            await Change(h => $"已恢复 {h.Undo(batch):N0} 条记录");
            removed = null;
            undoTimer.Stop();
            RefreshActions();
        }
    }

    private void CancelDelete(object sender, RoutedEventArgs e)
    {
        confirming = null;
        RefreshActions();
        Table.Focus();
    }

    private async void SetMembership(string? key, bool? include = null)
    {
        if (!Ready || Table.SelectedItems.Count == 0) return;
        var ids = Chosen().Select(r => r.Id).ToArray();
        await Change(h =>
        {
            bool added = h.SetMembership(ids, key, include);
            if (key == null) return $"已清除 {ids.Length:N0} 条记录的分组和置顶";
            return $"已{(key == Filter.Pinned ? added ? "置顶" : "取消置顶" : added ? "加入分组" : "移出分组")} {ids.Length:N0} 条";
        });
    }

    private async void RestoreHome()
    {
        var ids = Chosen().Where(r => r.Clip.Hidden).Select(r => r.Id).ToArray();
        if (ids.Length == 0) return;
        await Change(h => { h.Reveal(ids); return $"已在首页显示 {ids.Length:N0} 条"; });
    }

    private void PinClicked(object sender, RoutedEventArgs e) => SetMembership(Filter.Pinned);
    private void DeleteClicked(object sender, RoutedEventArgs e) => RequestDelete();
    private void MembersClicked(object sender, RoutedEventArgs e)
    {
        if (!Ready || Table.SelectedItems.Count == 0) return;
        var selected = Chosen();
        if (!MembershipIndex.Compact(groups)) { FindGroup(selected); return; }
        var menu = Menu(Membership);
        MembershipOptions(menu, selected);
        menu.IsOpen = true;
    }

    private void MembershipOptions(ItemsControl menu, DatabaseRow[] selected)
    {
        void Checked(Action action)
        {
            if (Ready && selected.SequenceEqual(Chosen())) action();
            else Notice("选区已变化，请重新打开菜单。");
        }
        var membership = new MembershipIndex(selected.Select(r => r.Clip).ToArray());
        membership.Populate(menu, groups,
            (key, add) => Checked(() => SetMembership(key, add)),
            () => Checked(() => FindGroup(selected)));
    }

    internal async void FindGroup(DatabaseRow[]? selected = null)
    {
        if (!Ready || selected is { Length: 0 }) return;
        var plan = groups;
        var sheet = new GroupChoiceSheet(plan, scope, selected?.Select(r => r.Clip).ToArray() ?? []);
        string? key = await MainWindow.Present(Workspace, TransferHost, sheet, sheet.Completion);
        if (closed || key == null) return;
        if (plan != groups || selected != null && (!Ready || !selected.SequenceEqual(Chosen())))
        {
            Notice("记录或分组已变化，请重新选择。");
            return;
        }
        if (selected == null) SetScope(key);
        else SetMembership(key == "" ? null : key);
    }

    private void PrepareMenu(object sender, MouseButtonEventArgs e)
    {
        if (!Ready || ParentOf<DataGridRow>(e.OriginalSource)?.Item is not DatabaseRow row) return;
        if (!Table.SelectedItems.Contains(row)) Table.SelectedItem = row;
        e.Handled = true;
    }

    private void RightClick(object sender, MouseButtonEventArgs e)
    {
        if (ParentOf<DataGridRow>(e.OriginalSource) == null) return;
        e.Handled = true;
        OpenRowMenu((Keyboard.Modifiers & ModifierKeys.Alt) != 0);
    }

    private void ShareRecords(bool link = false)
    {
        if (!Ready || Table.SelectedItems.Count == 0) return;
        var selected = Chosen();
        panel.ShareItems(this, selected.Select(r => r.Clip).ToArray(), () => Ready && selected.SequenceEqual(Chosen()), link);
    }

    private void OpenRowMenu(bool extended, bool keyboard = false)
    {
        if (!Ready || Table.SelectedItems.Count == 0) return;
        var menu = CreateRowMenu(extended);
        if (keyboard && Table.SelectedItem != null)
        {
            Table.ScrollIntoView(Table.SelectedItem);
            Table.UpdateLayout();
            menu.PlacementTarget = Table.ItemContainerGenerator.ContainerFromItem(Table.SelectedItem) as UIElement ?? Table;
            menu.Placement = PlacementMode.Bottom;
        }
        menu.IsOpen = true;
    }

    internal ContextMenu CreateRowMenu(bool extended)
    {
        var selected = Chosen();
        var menu = new ContextMenu { PlacementTarget = Table };
        void Add(string label, Action run, string key = "", bool danger = false) => Option(menu, label, () =>
        {
            if (Ready && selected.SequenceEqual(Chosen())) run();
            else Notice("选区已变化，请重新打开菜单。");
        }, key, danger);
        if (selected.Length == 1)
        {
            Add("预览记录", ShowPreview, "Space");
            Add("检查数据格式…", () => panel.ShowInspector(selected[0].Clip));
            if (selected[0].Row.Targets is { Count: > 0 } targets)
                TargetCommands.Add(menu, targets, locate =>
                {
                    if (Ready && selected.SequenceEqual(Chosen())) OpenSelectedTarget(locate);
                    else Notice("选区已变化，请重新打开菜单。");
                });
            Add("复制条目链接", () => Copy(true, OutputFormat.RecordLink));
            Add("共享条目链接…", () => ShareRecords(true));
            Add("在独立窗口预览", () => DetachClicked(this, new RoutedEventArgs()), "Ctrl+Shift+P");
            if (selected[0].Clip.Editable) Add("编辑文本", () => panel.EditText(selected[0].Row, this), "Ctrl+E");
            if (selected[0].Clip.Kind == Kind.Image) Add("标记图片", () => panel.EditImage(selected[0].Row, this), "Ctrl+E");
            Add(Exports.Label(selected[0].Clip), () => panel.ExportItem(selected[0].Row, this), "Ctrl+S");
        }
        else if (selected.All(r => r.Clip.Kind == Kind.Image))
        {
            Add("选择图片标记…", () => panel.ChoosePicture(selected.Select(r => r.Row).ToArray(), this), "Ctrl+E");
            Add($"保存 {selected.Length:N0} 张图片…", () => panel.ExportPictures(selected.Select(r => r.Row).ToArray(), this), "Ctrl+S");
        }
        var content = selected.Select(r => r.Clip).ToArray();
        if (FilePictures.Supports(content, false)) Add("复制为图片内容（当前文件）", () => Copy(null, OutputFormat.FilePictures));
        if (FilePictures.Supports(content, true)) Add("复制为图片内容（已存快照）", () => Copy(null, OutputFormat.SnapshotPictures));
        if (extended && selected.Length == 1)
            Add("导出原始数据…", async () =>
            {
                if (await panel.ExportNative(this, selected[0].Clip) is string result) Notice(result);
            }, "JSON");
        else if (SharePackage.Supports(content))
            Add("共享…", () => ShareRecords(), "Alt+K");
        if (selected.Length == 1 || selected.All(r => r.Clip.Editable) || selected.All(r => r.Clip.Kind == Kind.Files))
            Add("复制", () => Copy(null), "Ctrl+C");
        else if (PictureDocument.Supports(content))
            Add(selected.All(r => r.Clip.Kind == Kind.Image) ? "合并复制图片" : "合并复制图文", () => Copy(null), "Ctrl+C");
        if (PictureDocument.Supports(content) && content.Any(c => c.HasFormatting))
        {
            var keys = panel.PasteKeys;
            Add(keys.Plain ? "复制图文并保留文字格式" : "复制图文并清除文字格式", () => Copy(!keys.Plain), keys.CopyHint);
        }
        else if (selected.All(r => r.Clip.Editable) && selected.Any(r => r.Clip.HasFormatting))
        {
            var keys = panel.PasteKeys;
            Add("复制" + keys.Alternate, () => Copy(!keys.Plain), keys.CopyHint);
        }
        Add(selected.All(r => r.Clip.Pinned) ? "取消置顶" : "置顶", () => SetMembership(Filter.Pinned), "Ctrl+P");
        var addTo = new MenuItem { Header = "添加到分组" };
        MembershipOptions(addTo, selected);
        menu.Items.Add(addTo);
        if (selected.Any(r => r.Clip.Hidden)) Add("在首页显示", RestoreHome);
        menu.Items.Add(new Separator());
        Add($"从数据库删除 {selected.Length:N0} 条…", RequestDelete, "Del", true);
        return menu;
    }

    private async void Copy(bool? plain, OutputFormat? format = null)
    {
        if (!Ready || Table.SelectedItems.Count == 0 || copying != null) return;
        var selected = Chosen().Select(r => r.Clip).ToArray();
        using var source = copying = new CancellationTokenSource();
        try
        {
            await panel.CopyLibrary(selected, plain, format, source.Token);
            Notice(format == OutputFormat.RecordLink ? "已复制条目链接 · 仅本机有效" : $"已复制 {selected.Length:N0} 条记录");
        }
        catch (Exception error) { Failure(error); }
        finally { copying = null; }
    }

    private void DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (!Ready || ParentOf<DataGridRow>(e.OriginalSource) == null || e.ChangedButton != MouseButton.Left) return;
        e.Handled = true;
        ShowPreview();
    }
    private void PreviewClicked(object sender, RoutedEventArgs e) => ShowPreview();

    internal async void OpenSelectedTarget(bool locate)
    {
        if (!Ready || Selected is not DatabaseRow row || row.Row.Targets is not { Count: > 0 } targets ||
            locate && !targets.Files) return;
        if (PreviewContent.Content is DetailPage existing && existing.Represents(row.Clip))
        {
            existing.ChooseTarget(open: true, locate: locate);
            return;
        }
        if (targets.Count > 1)
        {
            ShowPreview();
            if (PreviewContent.Content is DetailPage detail && detail.Represents(row.Clip))
            {
                void Choose()
                {
                    if (Ready && Selected == row && PreviewContent.Content == detail)
                        detail.ChooseTarget(open: true, cancel: HidePreview, locate: locate);
                }
                if (detail.IsLoaded) Choose();
                else await detail.Dispatcher.InvokeAsync(Choose, System.Windows.Threading.DispatcherPriority.Loaded);
            }
            return;
        }
        var address = targets.Values[0];
        var action = DocumentOpening.ActionFor(address, targets.Files, locate);
        try { await panel.Targets.Open(this, address, action, () => Ready && Selected == row && !Previewing); }
        catch (Exception error) { Failure(error); }
    }

    private void DismissPreview(object sender, RoutedEventArgs e) => HidePreview();
    private void DetachClicked(object sender, RoutedEventArgs e)
    {
        if (Ready && Selected != null)
            panel.PinPreview(Selected.Row, this, PreviewContent.Content as DetailPage);
    }

    private void HidePreview()
    {
        panel.Targets.Cancel(this);
        (PreviewContent.Content as DetailPage)?.CancelPicture();
        Inspector.Visibility = Visibility.Collapsed;
        PreviewContent.Content = null;
    }

    private async void ShowPreview()
    {
        if (Selected is not DatabaseRow current) return;
        InspectorTitle.Text = "记录 #" + current.Id;
        // Rebuilding table rows must preserve text selections, page and file
        // positions, decoded pictures and active web forms for unchanged data.
        if (PreviewContent.Content is DetailPage existing && existing.Represents(current.Clip))
        {
            existing.UpdateInfo(current.Row);
            return;
        }
        var detail = new DetailPage(current.Row, false);
        bool Current() => PreviewContent.Content == detail && Selected is { } actual &&
            actual.Id == current.Id && actual.Clip.Digest == current.Clip.Digest;
        detail.BindContent(panel, current.Row);
        if (current.Clip.Kind == Kind.Image)
            detail.EditRequested += () => { if (Ready && Current()) panel.EditImage(Selected!.Row, this); };
        else if (current.Clip.Editable)
            detail.EditRequested += () => { if (Ready && Current()) panel.EditText(Selected!.Row, this); };
        else detail.Edit.Visibility = Visibility.Collapsed;
        detail.TakeRequested += (plain, _) => { if (Current()) Copy(plain); };
        detail.ConvertRequested += format => { if (Current()) Copy(true, format); };
        detail.ExportRequested += () => { if (Current()) panel.ExportItem(Selected!.Row, this); };
        detail.ShareRequested += () =>
        {
            if (Current()) panel.ShareItems(this, [Selected!.Clip], () => Ready && Current());
        };
        detail.OpenRequested += async (address, action) =>
        {
            if (!Current() || !Ready) return;
            var sameTarget = detail.TargetScope();
            try { await panel.Targets.Open(this, address, action, () => Ready && Current() && sameTarget()); }
            catch (Exception error) { Failure(error); }
        };
        (PreviewContent.Content as DetailPage)?.CancelPicture();
        PreviewContent.Content = detail;
        Inspector.Visibility = Visibility.Visible;
        if (current.Clip.Kind != Kind.Image) return;
        try { await detail.ReadPicture(panel, current.Clip); }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (PreviewContent.Content == detail) Failure(error); }
    }
}
