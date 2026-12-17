using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckImageGroupPanel(string folder, SerialWorker worker, bool screenshots)
    {
        if (screenshots) Directory.CreateDirectory(".build/previews");
        Directory.CreateDirectory(folder);
        var album = ArtworkProcess.ReadTiffGroup(Seasons(), "Photos", default);
        var first = album.PictureBytes(0);
        var second = album.PictureBytes(1);
        var art = Examples.Create(DateTime.Now).Single(e => e.Image != null);
        var entry = ImageGroup.Create([first, second, art.Image!], "Photos");
        using var history = History.Demo(Examples.Create(DateTime.Now).Take(3));
        var clip = history.Add(entry);
        history.Rename(clip.Id, "湖畔 · 从清晨到日暮");
        var panel = new MainWindow(history, worker)
        {
            Left = -22000, Top = -22000, WindowStartupLocation = WindowStartupLocation.Manual,
            Width = 436, Height = 606, ShowInTaskbar = false, ShowActivated = false
        };
        void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        bool Viewing(DetailPage view, int page, int width) =>
            view.ImageIndex == page && view.Picture.Source is BitmapSource image && image.PixelWidth == width &&
            view.CopyCurrentPicture.IsEnabled && view.SaveCurrentPicture.IsEnabled;
        panel.Show();
        WaitFor(() => panel.List.Items.Count == 4 && panel.List.IsHitTestVisible, "group and normal clips loaded");
        var row = panel.List.Items.Cast<Row>().Single(r => r.Clip.Id == clip.Id);
        panel.List.SelectedItem = row;
        panel.List.Focus();
        Pump();
        Check(row.Caption.Contains("3 张") && row.Meta.Contains("图片") && row.Thumbnail != null &&
            panel.ImageTools.IsVisible && !panel.TakeTools.IsVisible && panel.PicturesVerb.Text == Words.CopyImages,
            "single group in list shows count and whole-group action");
        RenderExample(panel, "grouped-images", screenshots);
        panel.Detail(row, false);
        var detail = (DetailPage)panel.Page.Content;
        WaitFor(() => Viewing(detail, 0, 640), "load original first image");
        Check(detail.Paged && detail.Paging.IsVisible && !detail.FirstPage.IsEnabled && detail.NextPage.IsEnabled &&
            detail.PictureStrip.Children.Count == 3 && panel.List.SelectedItems.Count == 1, "paging in one group");
        KeyDown(panel, Key.Right);
        WaitFor(() => Viewing(detail, 1, 800), "full second image");
        Check(detail.Position.Text.Contains("2") && detail.Length.Text.Contains("800"), "second image dimensions");
        RenderExample(panel, "grouped-preview", screenshots);
        detail.SetDestination(Words.TextEditor, separatePictures: false);
        Check(detail.PasteRecord.IsVisible && ((string)detail.PasteRecord.ToolTip).StartsWith(Words.PasteToPrefix) &&
            !detail.Destination.Text.Contains("逐张"), "group is inserted together in the rich editor");
        detail.SetDestination("Chrome");
        Check(((string)detail.PasteRecord.ToolTip).StartsWith(Words.PasteSequenceTo),
            "external app still receives image-only series");
        detail.SetDestination(null);
        var pinned = panel.GetPreview(row, detail);
        pinned.Left = pinned.Top = -22000;
        pinned.ShowActivated = pinned.ShowInTaskbar = false;
        pinned.Show();
        WaitFor(() => Viewing(pinned.Detail, 1, 800), "detached starts on displayed image");
        Click(detail.LastPage);
        WaitFor(() => Viewing(detail, 2, 1280), "last image");
        Check(Viewing(pinned.Detail, 1, 800) && !detail.NextPage.IsEnabled && detail.PrevPage.IsEnabled,
            "independent image position in detached preview");
        KeyDown(pinned, Key.Left);
        WaitFor(() => Viewing(pinned.Detail, 0, 640), "left in pinned view");
        KeyDown(pinned, Key.Right);
        WaitFor(() => Viewing(pinned.Detail, 1, 800), "right in pinned view");
        pinned.Width = 366;
        pinned.Height = 350;
        Pump();
        Check(!pinned.Detail.GroupStrip.IsVisible && pinned.Detail.Picture.ActualHeight > 85 &&
            pinned.Detail.CopyCurrentPicture.IsVisible && !pinned.Detail.CopyFrameLabel.IsVisible, "minimum detached size preserves picture and actions");
        if (screenshots)
        {
            var bitmap = new RenderTargetBitmap((int)pinned.Surface.ActualWidth, (int)pinned.Surface.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(pinned.Surface);
            File.WriteAllBytes(".build/previews/grouped-small.png", Pictures.AsPng(bitmap));
        }
        Click(detail.FirstPage);
        detail.Flip(1);
        detail.Flip(1);
        detail.Flip(-1);
        WaitFor(() => Viewing(detail, 1, 800), "only latest frame wins");
        worker.Run(() => true).Wait();
        Pump();
        Check(detail.PictureStrip.Children.Cast<Border>().All(frame =>
            ((Border)((Button)frame.Child).Content).Background is ImageBrush), "each thumbnail in view is decoded");
        Click((Button)((Border)detail.PictureStrip.Children[2]).Child);
        WaitFor(() => Viewing(detail, 2, 1280), "click third thumbnail");
        KeyDown(panel, Key.Left);
        WaitFor(() => Viewing(detail, 1, 800), "restore second image");
        var editor = panel.CreateMarkup(row, 1);
        editor.WindowStartupLocation = WindowStartupLocation.Manual;
        editor.Left = editor.Top = -22000;
        editor.ShowActivated = editor.ShowInTaskbar = false;
        editor.Show();
        WaitFor(() => editor.Page is { Width: 800 }, "markup receives full second page");
        editor.Apply(editor.Page!.Crop(new Point(50, 60), new Point(750, 380)));
        Click(editor.Save);
        WaitFor(() => editor.Saved && !editor.IsVisible, "commit just the second image");
        WaitFor(() => Viewing(pinned.Detail, 1, 700) && panel.Page.Content is DetailPage view && Viewing(view, 1, 700),
            "quick and detached previews retain page after editing");
        var updated = history.Get(clip.Id);
        Check(updated.Item.ImageCount == 3 && updated.Item.Title == "湖畔 · 从清晨到日暮" &&
            updated.PictureBytes(0).SequenceEqual(first) && updated.PictureBytes(2).SequenceEqual(art.Image!) &&
            Pictures.Dimensions(updated.PictureBytes(1)) == (700, 320), "save changes only requested PNG");
        pinned.Refresh(art.Item.With(id: clip.Id));
        Check(!pinned.Detail.Paging.IsVisible && !pinned.Detail.ImageActions.IsVisible &&
            !pinned.Detail.GroupStrip.IsVisible && pinned.Detail.Commit.Content?.ToString() == Words.Copy,
            "a replacement single image never inherits group commands or page position");
        pinned.Refresh(updated.Item);
        WaitFor(() => Viewing(pinned.Detail, 0, 640), "replacing the group starts over at the correct cover");
        pinned.Close();
        panel.ShowHistory();
        Pump();
        var current = panel.List.Items.Cast<Row>().Single(r => r.Clip.Id == clip.Id);
        panel.EditImage(current);
        WaitFor(() => panel.TransferHost.Content is ImageChoicePage { Ready: true }, "group markup prompts for page from history");
        var chooser = (ImageChoicePage)panel.TransferHost.Content;
        KeyDown(panel, Key.Right);
        WaitFor(() => chooser.Ready && chooser.PageIndex == 1 && chooser.Preview.Source is BitmapSource { PixelWidth: 700 },
            "group chooser loads correct page");
        RenderExample(panel, "grouped-choice", screenshots);
        KeyDown(panel, Key.Escape);
        WaitFor(() => panel.Workspace.IsEnabled && panel.TransferHost.Content == null, "cancel selection");
        var sheet = panel.ImageExportSheet([current.Clip], folder);
        sheet.FileLabel.Text = @"D:\设计\湖畔";
        var operation = MainWindow.Present(panel.Workspace, panel.TransferHost, sheet);
        WaitFor(() => sheet.Apply.IsVisible && sheet.Filmstrip.Children.Cast<Border>().All(x => x.Background is ImageBrush),
            "group export sheet renders three different pictures");
        Check(sheet.Filmstrip.Children.Count == 3 && sheet.Summary.Text.Contains("3 张") && sheet.Detail.Text.Contains("003.png"),
            "real file count within a single row");
        RenderExample(panel, "grouped-export", screenshots);
        KeyDown(panel, Key.Escape);
        WaitFor(() => operation.IsCompleted, "cancel group folder review");
        var database = OffscreenDatabase(panel);
        database.Table.SelectedItem = database.Table.Items.Cast<DatabaseRow>().Single(c => c.Id == clip.Id);
        database.Table.Focus();
        Pump();
        Click(database.Eye);
        WaitFor(() => database.PreviewContent.Content is DetailPage page && Viewing(page, 0, 640), "database group preview");
        KeyDown(database, Key.Right);
        WaitFor(() => database.PreviewContent.Content is DetailPage page && Viewing(page, 1, 700), "database previews edited page");
        database.Close();
        panel.Hide();
        panel.Disconnect();
        panel.Close();
    }
}
