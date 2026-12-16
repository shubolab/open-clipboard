using System;
using System.IO;
using System.Linq;
using OpenClipboard.Platform;
using System.Text;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckFileUi(MainWindow panel, string path, History history, SerialWorker io, Action<string> render)
    {
        var root = Directory.CreateDirectory(Path.Combine(path, "本机文件")).FullName;
        string lake = Path.Combine(root, "湖光山色.png"), notes = Path.Combine(root, "湖畔手记.md");
        var image = Examples.Create(DateTime.Now)[2].Image!;
        File.WriteAllBytes(lake, image);
        const string content = "# 湖畔手记\r\n\r\n清晨的风吹开薄雾。🍃\r\n\r\n- 08:15 湖边步道\r\n- 11:30 山下咖啡馆";
        File.WriteAllText(notes, content, Encoding.UTF8);
        var clip = Clip.FromFiles([notes, lake, @"\\server\folder\cloud.png"], "explorer");
        var row = new Row(clip, ["湖光"], DateTime.Now);
        panel.Detail(row, false);
        Pump();
        var detail = (DetailPage)panel.Page.Content;
        var pane = detail.Local!;
        Check(detail.CurrentTarget == lake && !pane.EnabledForGroup && pane.Picture.Source == null &&
            pane.Summary.Text.Contains("未读取"), "file browsing does not open documents on entry");
        KeyDown(panel, Key.F4);
        WaitFor(() => pane.Picture.Source is BitmapSource { PixelWidth: 1280 }, "file image preview");
        Check(pane.Summary.Text.Contains("1280") && detail.Body.Text == lake && detail.Length.Text == "整组复制", "show dimensions and preserve original");
        // Avoid publishing a machine-specific temp directory in the gallery.
        detail.Body.Text = @"D:\旅行笔记\湖光山色.png";
        detail.Body.Select(8, 2);
        render("local-image");
        detail.Body.Text = lake;
        var popped = new PinnedPreview(panel, row, detail) { Left = -24000, Top = -24000, ShowInTaskbar = false,
            ShowActivated = false, Width = 366, Height = 350 };
        popped.Show();
        WaitFor(() => popped.Detail.Local?.Picture.Source != null, "detached file with content mode");
        Check(popped.Detail.CurrentTarget == lake && popped.Detail.Local!.Toggle.ActualWidth > 50, "detached selected page and access to toggle");
        Pump();
        Check(popped.Detail.Local!.Picture.ActualHeight > 36 && popped.Detail.Local.Picture.IsVisible, "image remains visible at minimum size");
        KeyDown(popped, Key.Left);
        WaitFor(() => popped.Detail.Local!.Document.Text == content, "detached file order");
        Check(detail.CurrentTarget == lake, "separate file positions");
        popped.Close();
        KeyDown(panel, Key.Left);
        WaitFor(() => pane.Document.Text == content, "group navigation loads text");
        Check(pane.Picture.Source == null && detail.Body.Text == notes && pane.Document.IsReadOnly, "file text and path remain separate");
        Theme.Apply("Dark");
        detail.Body.Text = @"D:\旅行笔记\湖畔手记.md";
        render("local-text");
        detail.Body.Text = notes;
        Theme.Apply("Light");
        File.WriteAllText(notes, "新手记");
        KeyDown(panel, Key.F5);
        WaitFor(() => pane.Document.Text == "新手记", "manual refresh does not use stale data");
        KeyDown(panel, Key.Right);
        KeyDown(panel, Key.Right);
        Check(pane.Picture.Source == null && pane.Document.Text == "" && pane.Detail.Text.Contains("本机"),
            "remote path cancels previous content and cannot be loaded");
        KeyDown(panel, Key.Left);
        KeyDown(panel, Key.Left);
        WaitFor(() => pane.Document.Text == "新手记" && pane.Picture.Source == null, "late response cannot overwrite page");
        File.Delete(notes);
        KeyDown(panel, Key.F5);
        WaitFor(() => pane.Detail.Text.Contains("未找到"), "deleted file keeps path");
        Check(pane.Document.Text == "" && detail.Body.Text == notes && detail.CurrentTarget == notes,
            "manual refresh does not leak last text");
        KeyDown(panel, Key.F4);
        KeyDown(panel, Key.Right);
        Check(!pane.EnabledForGroup && pane.Picture.Source == null && pane.Summary.Text.Contains("未读取"),
            "explicit stop applies to next item in group");
        KeyDown(panel, Key.F4);
        panel.ShowHistory();
        Pump();
        Check(!detail.IsLoaded && pane.Picture.Source == null, "switching away disposes content in flight");

        string pdf = Path.Combine(root, "山海手记.pdf");
        File.WriteAllBytes(pdf, SamplePdf());
        var guide = new Row(Clip.FromFiles([pdf], "explorer"), [], DateTime.Now);
        panel.Detail(guide, false);
        Pump();
        detail = (DetailPage)panel.Page.Content;
        pane = detail.Local!;
        Check(!detail.Paged && !pane.Pdf.IsVisible && pane.Summary.Text.StartsWith("PDF"), "PDF waits for F4");
        KeyDown(panel, Key.F4);
        WaitFor(() => pane.Pdf.Current?.Page == 0, "local PDF opening");
        Check(pane.Pdf.CopyPage.IsEnabled && pane.Pdf.CopyPage.IsVisible && pane.Pdf.Next.IsEnabled &&
            detail.CurrentTarget == pdf, "page copy is distinct from original file");
        detail.Body.Text = @"D:\旅行笔记\山海手记.pdf";
        Check(detail.Length.Text == "文件引用" && Equals(detail.Open.Content, "打开原件"),
            "distinguish the original PDF from a saved document or a character count");
        render("local-pdf");
        detail.SetDestination("文件资源管理器");
        render("paste-file");
        Check(detail.Destination.Text == "粘贴至 文件资源管理器" && detail.CopyRecord.IsVisible &&
            pane.Pdf.CopyPage.IsVisible && !detail.Commit.IsVisible, "distinct PDF page and whole-file actions");
        detail.SetDestination(null);
        detail.Body.Text = pdf;
        KeyDown(panel, Key.Right);
        WaitFor(() => pane.Pdf.Current?.Page == 1, "single PDF arrows");
        var floatingPdf = new PinnedPreview(panel, guide, detail) { Left = -24000, Top = -24000, ShowInTaskbar = false,
            ShowActivated = false, Width = 390, Height = 432 };
        floatingPdf.Show();
        WaitFor(() => floatingPdf.Detail.Local?.Pdf.Current?.Page == 1, "detached PDF keeps current page");
        KeyDown(floatingPdf, Key.PageUp);
        WaitFor(() => floatingPdf.Detail.Local?.Pdf.Current?.Page == 0, "detached PDF turns independently");
        Check(pane.Pdf.Current?.Page == 1, "detached PDF page does not affect parent");
        floatingPdf.Close();
        KeyDown(panel, Key.F4);
        Check(pane.Pdf.Current == null && !pane.Pdf.IsVisible && pane.Summary.Text.Contains("未读取"),
            "stopping file preview disposes the PDF");
        panel.ShowHistory();
        Pump();
        panel.Detail(new Row(Clip.FromFiles([pdf, lake], "explorer"), [], DateTime.Now), false);
        Pump();
        detail = (DetailPage)panel.Page.Content;
        pane = detail.Local!;
        KeyDown(panel, Key.F4);
        WaitFor(() => pane.Pdf.Current?.Page == 0, "multiple file PDF");
        KeyDown(panel, Key.PageDown);
        WaitFor(() => pane.Pdf.Current?.Page == 1 && detail.CurrentTarget == pdf, "PgDn only turns the PDF page");
        KeyDown(panel, Key.Right);
        WaitFor(() => pane.Picture.Source != null && pane.Pdf.Current == null, "arrows navigate between files");
        KeyDown(panel, Key.Left);
        WaitFor(() => pane.Pdf.Current?.Page == 0 && pane.Picture.Source == null, "return to PDF after image");
        File.Delete(pdf);
        KeyDown(panel, Key.F5);
        WaitFor(() => pane.Detail.Text.Contains("未找到") && pane.Pdf.Current == null, "refresh discards stale PDF");
        panel.ShowHistory();
        Pump();

        var sample = Entry.FromPdf(SamplePdf(), "reader", PdfData.Mime);
        var native = io.Run(() => history.Add(new Entry(sample.Item.With(sample: true), sample.Pdf))).Result;
        row = new Row(native, [], DateTime.Now);
        panel.Detail(row, false);
        Pump();
        detail = (DetailPage)panel.Page.Content;
        WaitFor(() => detail.Pdf?.Current?.Page == 0, "history PDF directly shows page one");
        Check(!detail.Body.IsVisible && !detail.Edit.IsVisible && !detail.FindButton.IsVisible &&
            detail.Export.IsVisible && detail.Pdf!.CopyPage.IsVisible && detail.Local == null &&
            detail.Commit.ToolTip.ToString()!.Contains("整份 PDF"), "no spurious path, edit or text tools");
        render("native-pdf");
        KeyDown(panel, Key.Right);
        WaitFor(() => detail.Pdf?.Current?.Page == 1, "turn history PDF");
        var detachedDoc = new PinnedPreview(panel, row, detail)
            { Left = -24000, Top = -24000, ShowInTaskbar = false, ShowActivated = false, Width = 380, Height = 368 };
        detachedDoc.Show();
        WaitFor(() => detachedDoc.Detail.Pdf?.Current?.Page == 1, "detached history PDF resumes on selected page");
        KeyDown(detachedDoc, Key.Left);
        WaitFor(() => detachedDoc.Detail.Pdf?.Current?.Page == 0, "detached history PDF can turn pages");
        Check(detail.Pdf?.Current?.Page == 1 && detachedDoc.Detail.Pdf!.CopyPage.IsVisible,
            "pinned PDF has its own position and copy action");
        detachedDoc.Close();
        panel.ShowHistory();
        Pump();
        Check(detail.Pdf!.Current == null && detachedDoc.Detail.Pdf!.Current == null, "both history PDF views release frames");
        io.Run(() => history.Delete(native.Id)).Wait();

        var stored = io.Run(() => history.Add(new Entry(clip.With(sample: true), snapshots: [new FileSnapshot(1, lake, image)]))).Result;
        File.WriteAllBytes(lake, Pixels());
        row = new Row(stored, ["湖光"], DateTime.Now);
        panel.Detail(row, false);
        Pump();
        detail = (DetailPage)panel.Page.Content;
        pane = detail.Local!;
        Check(detail.CurrentTarget == lake && pane.Summary.Text.Contains("已保留快照") && pane.Picture.Source == null &&
            pane.Stored.IsVisible && row.Meta.Contains("有快照"), "show availability without opening file or attachment");
        KeyDown(panel, Key.F6);
        WaitFor(() => pane.Shown != null, "manual snapshot");
        Check(!pane.EnabledForGroup && pane.Picture.Source is BitmapSource { PixelWidth: 1280 } &&
            pane.Shown!.Bytes.SequenceEqual(image), "manual view uses saved file despite changed original");
        var recovered = Path.Combine(root, "恢复.png");
        Exports.SaveSnapshot(pane.Shown!, recovered, false);
        Check(File.ReadAllBytes(recovered).SequenceEqual(image), "lossless recovery");
        Fails<InvalidDataException>(() => Exports.SaveSnapshot(pane.Shown!, recovered + ".exe", false), "no disguised export");
        Fails<IOException>(() => Exports.SaveSnapshot(pane.Shown!, recovered, false), "do not overwrite silently");
        var detached = new PinnedPreview(panel, row, detail)
            { Left = -24000, Top = -24000, ShowInTaskbar = false, ShowActivated = false, Width = 366, Height = 350 };
        detached.Show();
        WaitFor(() => detached.Detail.Local?.Shown != null, "manual snapshot in detached preview");
        var floating = detached.Detail.Local!;
        Check(floating.Stored.ActualWidth > 50 && floating.Summary.ActualWidth > 50 &&
            floating.Picture.IsVisible && !floating.EnabledForGroup, "detached snapshot controls fit");
        KeyDown(detached, Key.Left);
        Check(!floating.Stored.IsVisible && floating.Shown == null && floating.Picture.Source == null && floating.Document.Text == "",
            "manual snapshot does not opt into reading sibling files");
        detached.Close();
        KeyDown(panel, Key.F4);
        WaitFor(() => pane.Picture.Source is BitmapSource { PixelWidth: 2 }, "explicit live preview after snapshot");
        Check(pane.Shown == null && pane.Summary.Text.StartsWith("原图"), "live preview wins while available");
        File.Delete(lake);
        KeyDown(panel, Key.F5);
        WaitFor(() => pane.Picture.Source is BitmapSource { PixelWidth: 1280 } && pane.Shown != null, "moved original falls back to active slot");
        Check(pane.Summary.Text.StartsWith("快照") && pane.Summary.Text.Contains("原图") && detail.Body.Text == lake &&
            pane.Stored.Content.ToString() == "另存快照", "fallback labeled and recoverable without changing path");
        detail.Body.Text = @"D:\旅行笔记\湖光山色.png";
        detail.Body.Select(8, 2);
        render("file-snapshot");
        detail.Body.Text = lake;
        File.WriteAllBytes(lake, Pixels());
        KeyDown(panel, Key.F5);
        WaitFor(() => pane.Picture.Source is BitmapSource { PixelWidth: 2 } && pane.Shown == null, "retry original after restore");
        KeyDown(panel, Key.F6);
        KeyDown(panel, Key.Right);
        io.Run(() => true).Wait();
        Pump();
        Check(!pane.Stored.IsVisible && pane.Picture.Source == null && pane.Shown == null, "moving away cancels snapshot lookup");
        panel.ShowHistory();
        io.Run(() => history.Delete(stored.Id)).Wait();
        Pump();
    }
}
