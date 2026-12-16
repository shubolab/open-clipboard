using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    private bool choosingFile;

    private void ReportExport(Window? owner, string text)
    {
        if (exiting) return;
        if (owner is DatabaseWindow data) data.Notice(text);
        else if (owner is InspectorWindow raw) raw.Status.Text = text;
        else if (owner is PinnedPreview preview) preview.Notice(text);
        else Notice(text);
    }

    private void ExportSelection(Row row)
    {
        if (Multiple && List.SelectedItems.Contains(row))
            ExportPictures(OrderedSelection(), this);
        else ExportItem(row);
    }

    internal TransferSheet ImageExportSheet(Core.Clip[] images, string parent)
    {
        var name = ImageSetExport.Name;
        int n = images.Length;
        var sheet = new TransferSheet("保存多张图片", parent, "Image", _ =>
            Task.FromResult(new TransferPlan($"保存 {n:N0} 张图片  ·  {DatabaseRow.Size(images.Sum(c => (long)Exports.FileBytes(c)))}",
                $"新建「{name}」文件夹。\n按显示顺序保存为 {ImageSetExport.Number(0, n, images[0])} 到 {ImageSetExport.Number(n - 1, n, images[n - 1])}。",
                "保存原尺寸图片。同名文件夹会自动加编号，已有文件保持不变。",
                "保存图片", async token =>
                {
                    var folder = await Task.Run(() => ImageSetExport.Save(parent, images, ExportAttachment,
                        () => worker.Run(() => history.ImagesUnchanged(images)).GetAwaiter().GetResult(), token), token);
                    return $"已将 {n:N0} 张图片保存到「{Path.GetFileName(folder)}」";
                })));
        sheet.FileLabel.Text = parent;
        sheet.ShowImages(images);
        return sheet;
    }

    internal async void ExportPictures(Row[] rows, Window owner)
    {
        if (choosingFile || Busy || writing || exiting) return;
        pending?.Cancel();
        CancelSelection();
        var images = rows.Select(r => r.Clip).ToArray();
        if (images.Length < 2 || images.Any(c => c.Kind != Kind.Image))
        {
            ReportExport(owner, "批量保存时请只选图片。");
            return;
        }
        choosingFile = true;
        try
        {
            var parent = FolderPicker.Choose(owner, $"为 {images.Length:N0} 张图片选择保存位置");
            if (parent == null || exiting || !owner.IsVisible) return;
            var sheet = ImageExportSheet(images, parent);
            var result = owner is DatabaseWindow data
                ? await Present(data.Workspace, data.TransferHost, sheet)
                : await Present(Workspace, TransferHost, sheet);
            if (result != null && !exiting) ReportExport(owner, result);
        }
        catch (Exception error) { ReportExport(owner, FailureMessage(error)); }
        finally { choosingFile = false; }
    }

    internal Task<FileSnapshot> ReadSnapshot(Core.Clip clip, int index, System.Threading.CancellationToken token) =>
        worker.Run(() => history.GetSnapshot(clip, index, token));

    internal async void ExportSnapshot(Window owner, Core.Clip clip, FileSnapshot image)
    {
        if (choosingFile || Busy || writing || exiting) return;
        pending?.Cancel();
        CancelSelection();
        string suffix = image.Extension;
        var dialog = new SaveFileDialog
        {
            Title = "另存图片快照", Filter = $"{image.Format} 图片 (*{suffix})|*{suffix}",
            DefaultExt = suffix, AddExtension = true, OverwritePrompt = true,
            FileName = $"快照 {clip.CopiedUtc.ToLocalTime():yyyyMMdd-HHmmss} ({image.Slot.Index + 1}){suffix}",
            RestoreDirectory = true, ValidateNames = true
        };
        choosingFile = true;
        try
        {
            if (dialog.ShowDialog(owner) != true || !owner.IsVisible || exiting) return;
            string path = dialog.FileName;
            bool replace = File.Exists(path);
            var current = await ReadSnapshot(clip, image.Slot.Index, default);
            if (!image.Bytes.SequenceEqual(current.Bytes)) throw new InvalidOperationException("快照已更新，请重新打开预览。");
            await Task.Run(() => Exports.SaveSnapshot(current, path, replace));
            ReportExport(owner, "已保存 " + image.Format + " 快照");
        }
        catch (UnauthorizedAccessException) { ReportExport(owner, "无法写入，请选择其他位置。"); }
        catch (Exception error) { ReportExport(owner, FailureMessage(error)); }
        finally { choosingFile = false; }
    }

    internal async void ExportItem(Row row, Window? owner = null)
    {
        if (choosingFile || Busy || writing || exiting) return;
        pending?.Cancel();
        CancelSelection();
        bool picture = row.Clip.Kind == Kind.Image;
        bool pdf = row.Clip.Kind == Kind.Pdf;
        var dialog = new SaveFileDialog
        {
            Title = "保存剪贴内容",
            Filter = row.Clip.Vector ? "SVG 矢量图片 (*.svg)|*.svg|PNG 图片 (*.png)|*.png" :
                picture ? "PNG 图片 (*.png)|*.png" : pdf ? "PDF 文档 (*.pdf)|*.pdf" : "UTF-8 文本 (*.txt)|*.txt",
            DefaultExt = Exports.Suffix(row.Clip),
            FileName = Exports.Name(row.Clip), AddExtension = true, OverwritePrompt = true,
            RestoreDirectory = true, ValidateNames = true
        };
        choosingFile = true;
        try
        {
            if (dialog.ShowDialog(owner ?? this) != true) return;
            string destination = dialog.FileName;
            bool existing = File.Exists(destination);
            var entry = await worker.Run(() => history.Get(row.Clip.Id));
            if (entry.Item.Digest != row.Clip.Digest) throw new InvalidOperationException("内容已变化，请重新选择。");
            await Task.Run(() => Exports.Save(entry, destination, existing));
            ReportExport(owner, entry.Item.Vector && destination.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) ?
                "已保存原始 SVG" : picture ? "已保存 PNG 图片" : pdf ? "已保存原始 PDF" : "已保存 UTF-8 文本");
        }
        catch (UnauthorizedAccessException) { ReportExport(owner, "无法写入，请选择其他位置。"); }
        catch (Exception error) { ReportExport(owner, FailureMessage(error)); }
        finally { choosingFile = false; }
    }

    internal void ChooseTarget(Row row, bool locate)
    {
        if (row.Targets is not { Count: > 0 } targets || locate && !targets.Files ||
            Busy || writing || choosingFile || exiting || Page.Content != null) return;
        if (targets.Count == 1)
        {
            _ = OpenTarget(row, targets.Values[0], DocumentOpening.ActionFor(targets.Values[0], targets.Files, locate));
            return;
        }
        Detail(row, false);
        if (Page.Content is DetailPage detail)
            detail.Loaded += ShowChoices;

        void ShowChoices(object sender, RoutedEventArgs e)
        {
            var page = (DetailPage)sender;
            page.Loaded -= ShowChoices;
            if (Page.Content == page) page.ChooseTarget(open: true, cancel: ShowHistory, locate: locate);
        }
    }

    internal async Task OpenTarget(Row row, string value, TargetAction action, Window? owner = null,
        DetailPage? detail = null)
    {
        if (Busy || writing || choosingFile || exiting) return;
        pending?.Cancel();
        CancelSelection();
        try
        {
            if (!items.Any(c => c.Id == row.Clip.Id && c.Digest == row.Clip.Digest))
                throw new InvalidOperationException("内容已变化，请重新选择。");
            var sameView = detail?.TargetScope() ?? MenuValid(row);
            bool Current() => !exiting && !writing && !choosingFile && sameView() &&
                items.Any(c => c.Id == row.Clip.Id && c.Digest == row.Clip.Digest);
            await Targets.Open(owner ?? this, value, action, Current);
        }
        catch (Win32Exception) { ReportExport(owner, action is TargetAction.Locate or TargetAction.Document
            ? "无法打开或定位文件。" : "未找到可用的浏览器。"); }
        catch (Exception error) { ReportExport(owner, FailureMessage(error)); }
    }
}
