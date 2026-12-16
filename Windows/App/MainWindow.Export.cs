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
        int n = images.Sum(c => c.ImageCount);
        var sheet = new TransferSheet(Words.SaveMultiple, parent, "Image", _ =>
            Task.FromResult(new TransferPlan(string.Format(Words.SaveImagesTo, n, DatabaseRow.Size(images.Sum(c => (long)Exports.FileBytes(c)))),
                string.Format(Words.CreateImageFolder, name, ImageSetExport.Number(0, n, images[0]), ImageSetExport.Number(n - 1, n, images[images.Length - 1])),
                Words.SaveImagesHelp,
                Words.SaveImage, async token =>
                {
                    var folder = await Task.Run(() => ImageSetExport.Save(parent, images, ExportAttachment,
                        () => worker.Run(() => history.ImagesUnchanged(images)).GetAwaiter().GetResult(), token), token);
                    return string.Format(Words.SavedImagesTo, n, Path.GetFileName(folder));
                })));
        sheet.FileLabel.Text = parent;
        sheet.ShowImages(this, images, n);
        return sheet;
    }

    internal async void ExportPictures(Row[] rows, Window owner)
    {
        if (choosingFile || Busy || writing || exiting) return;
        pending?.Cancel();
        CancelSelection();
        var images = rows.Select(r => r.Clip).ToArray();
        int count = images.Sum(c => c.ImageCount);
        if (count > 10000) { ReportExport(owner, Words.ImageBatchLimit); return; }
        if (count < 2 || images.Any(c => c.Kind != Kind.Image))
        {
            ReportExport(owner, Words.ImagesOnly);
            return;
        }
        choosingFile = true;
        try
        {
            var parent = FolderPicker.Choose(owner, string.Format(Words.ChooseImageFolder, count));
            if (parent == null || exiting || !owner.IsVisible) return;
            var sheet = ImageExportSheet(images, parent);
            var result = owner is DatabaseWindow data
                ? await Present(data.Workspace, data.TransferHost, sheet)
                : owner is PinnedPreview pinned ? await Present(pinned.Host, pinned.TransferHost, sheet)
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
            Title = Words.SaveSnapshot, Filter = string.Format(Words.PictureFilter, image.Format, suffix, suffix),
            DefaultExt = suffix, AddExtension = true, OverwritePrompt = true,
            FileName = string.Format(Words.SnapshotFile, clip.CopiedUtc.ToLocalTime(), image.Slot.Index + 1, suffix),
            RestoreDirectory = true, ValidateNames = true
        };
        choosingFile = true;
        try
        {
            if (dialog.ShowDialog(owner) != true || !owner.IsVisible || exiting) return;
            string path = dialog.FileName;
            bool replace = File.Exists(path);
            var current = await ReadSnapshot(clip, image.Slot.Index, default);
            if (!image.Bytes.SequenceEqual(current.Bytes)) throw new InvalidOperationException(Words.SnapshotChanged);
            await Task.Run(() => Exports.SaveSnapshot(current, path, replace));
            ReportExport(owner, Words.SavedPrefix + image.Format + Words.SnapshotSuffix);
        }
        catch (UnauthorizedAccessException) { ReportExport(owner, Words.CannotWrite); }
        catch (Exception error) { ReportExport(owner, FailureMessage(error)); }
        finally { choosingFile = false; }
    }

    internal async void ExportItem(Row row, Window? owner = null, int? frame = null)
    {
        if (choosingFile || Busy || writing || exiting) return;
        if (row.Clip.IsImageGroup && !frame.HasValue) { ExportPictures([row], owner ?? this); return; }
        pending?.Cancel();
        CancelSelection();
        bool picture = row.Clip.Kind == Kind.Image;
        bool pdf = row.Clip.Kind == Kind.Pdf;
        var dialog = new SaveFileDialog
        {
            Title = Words.SaveClipboard,
            Filter = row.Clip.Vector ? Words.SvgFilter :
                picture ? Words.PngFilter : pdf ? Words.PdfFilter : Words.TextFilter,
            DefaultExt = Exports.Suffix(row.Clip),
            FileName = frame is int page ? Path.GetFileNameWithoutExtension(Exports.Name(row.Clip)) + $"-{page + 1:D3}.png" :
                Exports.Name(row.Clip), AddExtension = true, OverwritePrompt = true,
            RestoreDirectory = true, ValidateNames = true
        };
        choosingFile = true;
        try
        {
            if (dialog.ShowDialog(owner ?? this) != true) return;
            string destination = dialog.FileName;
            bool existing = File.Exists(destination);
            var entry = await worker.Run(() => history.Get(row.Clip.Id));
            if (entry.Item.Digest != row.Clip.Digest) throw new InvalidOperationException(Words.ContentChanged);
            await Task.Run(() => Exports.Save(frame.HasValue ? entry.Frame(frame.Value) : entry, destination, existing));
            ReportExport(owner, entry.Item.Vector && destination.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) ?
                Words.SvgSaved : picture ? Words.PngSaved : pdf ? Words.PdfSaved : Words.TextSavedUtf);
        }
        catch (UnauthorizedAccessException) { ReportExport(owner, Words.CannotWrite); }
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
                throw new InvalidOperationException(Words.ContentChanged);
            var sameView = detail?.TargetScope() ?? MenuValid(row);
            bool Current() => !exiting && !writing && !choosingFile && sameView() &&
                items.Any(c => c.Id == row.Clip.Id && c.Digest == row.Clip.Digest);
            await Targets.Open(owner ?? this, value, action, Current);
        }
        catch (Win32Exception) { ReportExport(owner, action is TargetAction.Locate or TargetAction.Document
            ? Words.OpenFailed : Words.NoBrowser); }
        catch (Exception error) { ReportExport(owner, FailureMessage(error)); }
    }
}
