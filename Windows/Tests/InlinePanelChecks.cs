using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckInlinePanel(SerialWorker worker, bool screenshots)
    {
        var album = ArtworkProcess.ReadTiffGroup(Seasons(), "photos", default);
        var a = album.PictureBytes(0);
        var b = album.PictureBytes(1);
        string first = ImgTag(a).Replace("晨昏", "日出");
        string second = ImgTag(b).Replace("晨昏", "远山");
        string html = "<span style='color:#5448DA;font-size:16pt'><b>湖畔手记</b></span>" +
            "<br>清晨 · <i>第一缕阳光落在湖面。</i><br>" + first + "<br>" +
            "<b>傍晚</b> · 远山映在水里。<br>" + second + "<br>明天沿着湖岸往北走。";
        const string source = "湖畔手记\r\n清晨 · 第一缕阳光落在湖面。\r\n日出\r\n傍晚 · 远山映在水里。\r\n远山\r\n明天沿着湖岸往北走。";
        var example = InlineEntry(source, html);
        var compact = InlineEntry("开始中间结束", "开始" + first + "中间" + second + "结束");
        using var history = History.Demo([example, compact]);
        var host = new MainWindow(history, worker)
        {
            Left = -24000, Top = -24000, Width = 436, Height = 656, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false
        };
        host.AttachClipboard(false);
        host.Show();
        WaitFor(() => host.List.Items.Count == 2 && host.List.IsHitTestVisible, "mixed HTML history");
        var rows = host.List.Items.Cast<Row>().ToArray();
        var row = rows.Single(r => r.Clip.Text == source);
        var adjacent = rows.Single(r => r.Clip.Text == compact.Item.Text);
        host.Detail(row, false);
        var page = (DetailPage)host.Page.Content;
        WaitFor(() => page.RichBody.IsVisible && page.InlineContent?.Figures.Count == 2, "two pictures in rich reader");
        var box = page.RichBody;
        var preview = page.InlineContent!;
        var layout = new RichFlow.Layout(box);
        var figures = preview.Figures;
        Check(figures.Select(f => f.Child).Cast<Image>().All(p => p.ActualWidth > 150 &&
            p.ActualHeight > 70 && p.Source is BitmapSource { IsFrozen: true }), "full-size picture previews are scaled and frozen");
        Check(box.ExtentWidth <= box.ViewportWidth + 2, "no sideways scrolling in a narrow full-page preview");
        RenderExample(host, "inline-preview", screenshots);
        InlineDocument Selected() => preview.Selected(box, layout);
        layout.Select(box, source.IndexOf("日出", StringComparison.Ordinal) + 1, 1);
        Check(Selected() is { Count: 1, OnlyPictures: true } label && label.Value.Text == "日出",
            "select part of the plain label highlights its whole picture");
        int dusk = source.IndexOf("傍晚", StringComparison.Ordinal);
        layout.Select(box, dusk, 2);
        Check(box.Selection.Text == "傍晚" && Selected().Count == 0 && Selected().Value.Text == "傍晚" &&
            Selected().Value.Styled && layout.Selection(box) == (dusk, 2), "select styled text after a picture");
        page.ViewChoice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(page.Body.IsVisible && page.Body.SelectedText == "傍晚", "alt-aware plain-text selection");
        page.ViewChoice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(box.IsVisible && box.Selection.Text == "傍晚", "restore formatted selection after picture");
        var pinned = host.GetPreview(row, page);
        pinned.Left = pinned.Top = -22000;
        pinned.ShowActivated = pinned.ShowInTaskbar = false;
        pinned.Show();
        WaitFor(() => pinned.Detail.RichBody.IsVisible && pinned.Detail.InlineContent?.Figures.Count == 2 &&
            pinned.Detail.RichBody.Selection.Text == "傍晚", "detach retains selection and images");
        pinned.Close();

        void Copy()
        {
            uint stamp = SystemClipboard.Sequence;
            Check(ApplicationCommands.Copy.CanExecute(null, box) && !box.Selection.IsEmpty,
                "selected preview handles the copy command");
            string prior = page.Length.Text;
            ApplicationCommands.Copy.Execute(null, box);
            WaitFor(() => SystemClipboard.Sequence != stamp || page.Length.Text != prior, "complete copy command");
            worker.Run(() => true).Wait();
            Pump();
            Check(SystemClipboard.Sequence != stamp, "copy to private station: " + page.Length.Text);
        }
        Copy();
        Check(Clipboard.GetText() == "傍晚" && Clipboard.ContainsData(DataFormats.Html) &&
            !Clipboard.GetText(TextDataFormat.Html).Contains("data:image"), "text-only selection excludes both pictures");
        box.Selection.Select(figures[1].ElementStart, figures[1].ElementEnd);
        var single = Selected();
        Check(single.Count == 1 && single.OnlyPictures && single.Images[0].Png.SequenceEqual(b) && single.Value.Text == "远山",
            "single image maps to exactly its own alt text");
        Copy();
        Check(SystemClipboard.Read(SystemClipboard.Sequence, new(), IntPtr.Zero).Entries.Single().Image!.SequenceEqual(b),
            "single figure copy uses original bytes");
        box.Selection.Select(figures[0].ElementStart, layout.Range(dusk, 2).End);
        var partial = Selected();
        Check(partial.Count == 1 && partial.Images.Single().Png.SequenceEqual(a) && partial.Value.Text == "日出\r\n傍晚",
            "partial selection retains only first figure");
        RenderExample(host, "inline-selected", screenshots);
        Copy();
        Check(Clipboard.GetText() == "[图片 640 × 373]\r\n傍晚" && !Clipboard.GetText(TextDataFormat.Html).Contains(Convert.ToBase64String(b)),
            "mixed copy keeps exact line boundary and no unrelated image");
        box.SelectAll();
        Check(Selected().Value.Text == source && Selected().Count == 2, "select all includes both pictures");
        Theme.Apply("Dark");
        Pump();
        Check(Selected().Count == 2 && Selected().Value.Text == source, "theme update preserves selection");
        box.Selection.Select(box.Document.ContentStart, box.Document.ContentStart);
        RenderExample(host, "inline-dark", screenshots);
        Theme.Apply("Light");

        host.Detail(adjacent, false);
        var small = (DetailPage)host.Page.Content;
        WaitFor(() => small.InlineContent?.Figures.Count == 2 && small.RichBody.IsVisible, "pictures without separate caption");
        var shape = new RichFlow.Layout(small.RichBody);
        shape.Select(small.RichBody, 2, 2);
        Check(small.RichBody.Selection.Text == "中间" && small.InlineContent!.Selected(small.RichBody, shape).Count == 0,
            "text exactly between two unlabelled pictures");
        var target = small.InlineContent!.Figures[0];
        small.RichBody.Selection.Select(target.ElementStart, target.ElementEnd);
        var only = small.InlineContent.Selected(small.RichBody, shape);
        Check(only.Count == 1 && only.OnlyPictures && only.Value.Text.Length == 0 &&
            only.Images.Single().Png.SequenceEqual(a), "image selection can have zero plain length");
        small.ViewChoice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(small.Body.IsVisible && small.Body.SelectionLength == 0, "no invented text in plain view");
        small.ViewChoice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
        Check(small.InlineContent.Selected(small.RichBody, shape) is { Count: 1, OnlyPictures: true } restored &&
            restored.Images[0].Png.SequenceEqual(a), "restore selected zero-length image");
        var photoPin = host.GetPreview(adjacent, small);
        photoPin.Left = photoPin.Top = -22000;
        photoPin.ShowActivated = photoPin.ShowInTaskbar = false;
        photoPin.Show();
        WaitFor(() => photoPin.Detail.RichBody.IsVisible &&
            photoPin.Detail.InlineContent?.Endpoints(photoPin.Detail.RichBody.Selection) is (0, 0),
            "detaching retains just the selected image");
        photoPin.Close();
        small.ReleasePreview();
        Check(small.InlineContent == null && small.RichBody.Document.Blocks.Count == 0, "release embedded buffers on suspension");
        host.ShowHistory();
        CheckInlineEditor(host, history, row, screenshots);
        host.Hide();
        host.Disconnect();
        host.Close();
    }
}
