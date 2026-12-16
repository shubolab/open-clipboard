using System;
using System.Linq;
using System.Windows;
using OpenClipboard.Core;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    private MarkupWindow? markup;
    private ImageChoiceWindow? imageChoice;

    internal void ChoosePicture(Row[] rows, Window owner)
    {
        if (exiting || choosingFile || Busy || writing || rows.Length < 2) return;
        if (rows.Any(r => r.Clip.Kind != Kind.Image))
        {
            ReportExport(owner, "请选择多张图片，或单独选中要编辑的记录。");
            return;
        }
        pending?.Cancel();
        CancelSelection();
        choosingFile = true;
        Row? choice = null;
        try
        {
            var view = imageChoice = new ImageChoiceWindow(rows, LoadPicture)
            {
                Owner = owner, Topmost = Topmost || owner.Topmost || previews.Count > 0
            };
            view.ShowDialog();
            choice = view.Choice;
        }
        catch (Exception error) { ReportExport(owner, FailureMessage(error)); }
        finally { imageChoice = null; choosingFile = false; }
        if (choice != null && owner.IsVisible) EditImage(choice, owner);
    }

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
        Window? active = (Window?)imageChoice ?? markup;
        if (active == null) return false;
        if (active.WindowState == WindowState.Minimized) active.WindowState = WindowState.Normal;
        active.Activate();
        return true;
    }
}
