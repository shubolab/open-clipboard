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

    internal async void ExportItem(Row row, Window? owner = null)
    {
        if (choosingFile || Busy || writing || exiting) return;
        pending?.Cancel();
        CancelSelection();
        bool picture = row.Clip.Kind == Kind.Image;
        var dialog = new SaveFileDialog
        {
            Title = "保存剪贴内容",
            Filter = picture ? "PNG 图片 (*.png)|*.png" : "UTF-8 文本 (*.txt)|*.txt",
            DefaultExt = picture ? ".png" : ".txt",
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
            if (!exiting)
            {
                var text = picture ? "已保存 PNG 图片" : "已保存 UTF-8 文本";
                if (owner is DatabaseWindow data) data.Notice(text);
                else Notice(text);
            }
        }
        catch (UnauthorizedAccessException) { Notice("无法写入，请选择其他位置。"); }
        catch (Exception error) { ShowFailure(error); }
        finally { choosingFile = false; }
    }

    private void ChooseTarget(Row row)
    {
        if (row.Targets is not { Count: > 0 } targets || Busy || writing) return;
        if (targets.Count == 1) { OpenTarget(row, targets.Values[0], targets.Files); return; }
        Detail(row, false);
        if (Page.Content is DetailPage detail)
            detail.Loaded += (_, _) => { if (Page.Content == detail) detail.ChooseTarget(open: true); };
    }

    private async void OpenTarget(Row row, string value, bool file)
    {
        if (Busy || writing || choosingFile || exiting) return;
        pending?.Cancel();
        CancelSelection();
        try
        {
            if (!items.Any(c => c.Id == row.Clip.Id && c.Digest == row.Clip.Digest))
                throw new InvalidOperationException("内容已变化，请重新选择。");
            await Task.Run(() => Exports.Reveal(value, file));
        }
        catch (Win32Exception) { Notice(file ? "无法定位文件。" : "未找到可用的浏览器。"); }
        catch (Exception error) { ShowFailure(error); }
    }
}
