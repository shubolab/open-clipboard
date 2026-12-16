using System;
using System.Linq;
using System.Windows;
using OpenClipboard.Core;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    private MarkupWindow? markup;

    internal async void ChoosePicture(Row[] rows, Window owner)
    {
        if (exiting || choosingFile || Busy || writing || rows.Length == 0 ||
            rows.Length == 1 && !rows[0].Clip.IsImageGroup) return;
        if (rows.Sum(r => r.Clip.ImageCount) > 10000)
        {
            ReportExport(owner, Words.ImageBatchLimit);
            return;
        }
        if (rows.Any(r => r.Clip.Kind != Kind.Image))
        {
            ReportExport(owner, Words.SelectForEdit);
            return;
        }
        pending?.Cancel();
        CancelSelection();
        choosingFile = true;
        Row? choice = null;
        int index = 0;
        try
        {
            var view = new ImageChoicePage(rows, LoadPicture, this);
            choice = owner is DatabaseWindow data
                ? await Present(data.Workspace, data.TransferHost, view, view.Completion)
                : await Present(Workspace, TransferHost, view, view.Completion);
            index = view.PageIndex;
        }
        catch (Exception error) { ReportExport(owner, FailureMessage(error)); }
        finally { choosingFile = false; }
        if (choice != null && owner.IsVisible) EditImage(choice, owner, index);
    }

    internal MarkupWindow CreateMarkup(Row row, int index = 0)
    {
        var source = row.Clip;
        return new MarkupWindow(() => worker.Run(() => history.OpenImage(source.Id, source.Digest, index)), async png =>
        {
            var updated = await ModifyLibrary(h => h.EditImage(source.Id, source.Digest, png, index));
            if (!exiting && Page.Content is DetailPage { Editing: false } page && page.ItemId == source.Id)
                Detail(new Row(updated, Results.Terms(Search.Text), DateTime.Now), false, imageIndex: page.ImageIndex);
        }, source.Vector);
    }

    internal void EditImage(Row row, Window? origin = null, int? index = null)
    {
        if (exiting || choosingFile || writing || row.Clip.Kind != Kind.Image) return;
        if (row.Clip.IsImageGroup && !index.HasValue) { ChoosePicture([row], origin ?? this); return; }
        pending?.Cancel();
        CancelSelection();
        choosingFile = true;
        try
        {
            var view = markup = CreateMarkup(row, index ?? 0);
            // A shortcut can bring the app back to the foreground while a
            // modal editor is open. Keep it above any pinned reference images.
            view.Topmost = Topmost || (origin?.Topmost ?? false) || previews.Count > 0;
            view.ShowDialog();
            if (view.Saved && !exiting) ReportExport(origin, Words.ImageSavedHistory);
        }
        catch (Exception error) { ReportExport(origin, FailureMessage(error)); }
        finally { markup = null; choosingFile = false; }
    }

    private bool ActivateEditor()
    {
        if (markup == null) return false;
        if (markup.WindowState == WindowState.Minimized) markup.WindowState = WindowState.Normal;
        markup.Activate();
        return true;
    }
}
