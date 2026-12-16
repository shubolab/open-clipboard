using System;
using System.Windows;
using OpenClipboard.Core;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    private MarkupWindow? markup;

    internal MarkupWindow CreateMarkup(Row row)
    {
        var source = row.Clip;
        return new MarkupWindow(() => worker.Run(() => history.OpenImage(source.Id, source.Digest)), async png =>
        {
            var updated = await ModifyLibrary(h => h.EditImage(source.Id, source.Digest, png));
            if (!exiting && Page.Content is DetailPage { Editing: false } page && page.ItemId == source.Id)
                Detail(new Row(updated, Results.Terms(Search.Text), DateTime.Now), false);
        });
    }

    internal void EditImage(Row row, Window? origin = null)
    {
        if (exiting || choosingFile || writing || row.Clip.Kind != Kind.Image) return;
        pending?.Cancel();
        CancelSelection();
        choosingFile = true;
        try
        {
            var view = markup = CreateMarkup(row);
            // A shortcut can bring the app back to the foreground while a
            // modal editor is open. Keep it above any pinned reference images.
            view.Topmost = Topmost || (origin?.Topmost ?? false) || previews.Count > 0;
            view.ShowDialog();
            if (view.Saved && !exiting) ReportExport(origin, "图片已保存到历史，剪贴板保持不变");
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
