using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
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
    private static void CheckImageSetPanel(string folder, bool screenshots)
    {
        Directory.CreateDirectory(folder);
        var art = Examples.Create(DateTime.Now).Single(e => e.Image != null);
        var page = new MarkupPage(Pictures.Decode(art.Image!));
        var crops = new[] { page, page.Crop(new Point(100, 252), new Point(850, 550)),
            page.Crop(new Point(600, 490), new Point(1001, 785)) };
        using var store = History.Demo(crops.Select((c, i) =>
        {
            byte[] png = Pictures.AsPng(c.Raster());
            return new Entry(Clip.FromImage(png, "SnippingTool")
                .With(sample: true, time: DateTime.UtcNow.AddMinutes(-i)), png);
        }));
        using var queue = new SerialWorker();
        var host = new MainWindow(store, queue)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -24000, Top = -24000,
            ShowActivated = false, ShowInTaskbar = false, Height = 628
        };
        host.Show();
        WaitFor(() => host.List.Items.Count == 3, "three pictures in the batch view");
        host.SwitchView(ViewMode.Grid);
        host.MoveSelection(2, true);
        var rows = host.List.Items.Cast<Row>().ToArray();
        var images = rows.Select(r => r.Clip).ToArray();
        Check(host.SelectionFor(rows[0]).SequenceEqual(images.Select(c => c.Id)), "ordered grid export selection");

        Check(host.ImageTools.IsVisible && !host.TakeTools.IsVisible && !host.MixedTools.IsVisible,
            "image-only footer offers valid actions");
        Check(host.PastePictures.IsVisible && host.PicturesVerb.Text == "合并复制图片",
            "no external target offers a picture document");
        host.Refresh(images[0].Id, images.Select(c => c.Id).ToArray());
        WaitFor(() => host.ImageTools.IsVisible && host.List.SelectedItems.Count == 3, "image footer survives selection reload");
        host.UpdateLayout();
        Pump();
        var sheet = host.ImageExportSheet(images, folder);
        sheet.FileLabel.Text = @"D:\设计\湖畔手记";
        var run = MainWindow.Present(host.Workspace, host.TransferHost, sheet);
        WaitFor(() => sheet.Apply.IsVisible, "picture sheet ready");
        Check(sheet.Summary.Text.Contains("3 张") && sheet.Detail.Text.Contains("003.png") &&
            sheet.Filmstrip.Children.Count == 3 && !host.Workspace.IsEnabled, "review count, previews and numbered files");
        if (screenshots)
        {
            Pump();
            host.UpdateLayout();
            var surface = host.Surface;
            var bitmap = new RenderTargetBitmap((int)surface.ActualWidth, (int)surface.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(surface);
            File.WriteAllBytes(".build/previews/image-export.png", Pictures.AsPng(bitmap));
        }
        KeyDown(host, Key.Escape);
        WaitFor(() => run.IsCompleted && host.Workspace.IsEnabled, "cancel image export sheet");
        Check(!Directory.EnumerateFileSystemEntries(folder).Any() && host.List.SelectedItems.Count == 3,
            "cancel keeps selection without creating files");
        sheet = host.ImageExportSheet(images, folder);
        run = MainWindow.Present(host.Workspace, host.TransferHost, sheet);
        WaitFor(() => sheet.Apply.IsVisible, "image export sheet reopened");
        sheet.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => run.IsCompleted && host.Workspace.IsEnabled, "save set on background queue");
        var output = Directory.GetDirectories(folder).Single();
        Check(run.Result!.Contains("3 张") && images.Select((clip, index) =>
            File.ReadAllBytes(Path.Combine(output, ImageSetExport.Number(index, images.Length)))
                .SequenceEqual(store.Get(clip.Id).Image!)).All(ok => ok), "exported set contains the three originals");
        Check(host.List.SelectedItems.Count == 3 && store.Items.Length == 3, "save leaves history unchanged");
        CheckImageChoice(rows, host, screenshots);
        host.MoveSelection(1, false);
        Check(host.TakeTools.IsVisible && !host.ImageTools.IsVisible, "normal actions return on a single image");
        host.Hide();
        host.Disconnect();
        host.Close();
    }

    private static void CheckImageChoice(Row[] rows, MainWindow host, bool screenshots)
    {
        ImageChoicePage Open(Func<Clip, Task<BitmapSource>> load, Row[]? source = null)
        {
            var view = new ImageChoicePage(source ?? rows, load);
            _ = MainWindow.Present(host.Workspace, host.TransferHost, view, view.Completion);
            WaitFor(() => view.IsVisible && !host.Workspace.IsEnabled, "image picker owns input while grid is disabled");
            Pump();
            return view;
        }

        host.Width = 764;
        host.Height = 662;
        var chooser = Open(host.LoadPicture);
        WaitFor(() => chooser.Ready, "load first full-size image");
        Check(chooser.Index == 0 && !chooser.Previous.IsEnabled && chooser.Next.IsEnabled &&
            chooser.Strip.Children.Count == 3 && chooser.Preview.Source.Width > 500, "chooser uses originals in display order");
        void RenderChoice(string name)
        {
            Pump();
            host.UpdateLayout();
            if (!screenshots) return;
            var ui = host.Surface;
            var bitmap = new RenderTargetBitmap((int)ui.ActualWidth, (int)ui.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(ui);
            File.WriteAllBytes(".build/previews/" + name + ".png", Pictures.AsPng(bitmap));
        }
        RenderChoice("image-choice");
        host.Width = host.MinWidth;
        host.Height = host.MinHeight;
        RenderChoice("image-choice-compact");
        Check(chooser.Choose.IsVisible && chooser.Choose.ActualWidth >= 100 && chooser.Preview.ActualHeight > 90 &&
            chooser.Surface.ActualWidth <= host.Width - 20, "compact picker fits and keeps the selection action visible");
        KeyDown(host, Key.Right);
        WaitFor(() => chooser.Ready && chooser.Index == 1, "right moves to next image");
        KeyDown(host, Key.Enter);
        WaitFor(() => !chooser.IsVisible && chooser.Choice == rows[1], "enter selects only the displayed record");
        var pending = new TaskCompletionSource<BitmapSource>(TaskCreationOptions.RunContinuationsAsynchronously);
        int loads = 0;
        chooser = Open(c => ++loads == 1 ? pending.Task : host.LoadPicture(c));
        KeyDown(host, Key.Enter);
        KeyDown(host, Key.End);
        KeyDown(host, Key.Left);
        Check(loads == 1 && chooser.IsVisible && chooser.Index == 1, "only one read during rapid navigation");
        pending.SetResult(rows[0].Thumbnail!);
        WaitFor(() => loads == 2 && chooser.Ready, "each obsolete read replaced by latest request");
        Check(chooser.IsVisible && chooser.Choice == null, "early Enter is revoked when selection changes");
        Check(chooser.Preview.Source is BitmapSource shown && shown.PixelWidth == rows[1].Clip.Width &&
            shown.PixelHeight == rows[1].Clip.Height, "preview pixels belong to latest source, regardless of encoded DPI");
        KeyDown(host, Key.Escape);
        WaitFor(() => chooser.Choice == null && !chooser.IsVisible && host.Workspace.IsEnabled, "escape cancels image choice");
        Check(host.List.SelectedItems.Count == 3, "navigation and Escape never change the underlying selection");
        pending = new TaskCompletionSource<BitmapSource>(TaskCreationOptions.RunContinuationsAsynchronously);
        chooser = Open(_ => pending.Task);
        KeyDown(host, Key.Enter);
        KeyDown(host, Key.Escape);
        pending.SetResult(rows[0].Thumbnail!);
        WaitFor(() => !chooser.IsVisible, "picker closed before late completion");
        Check(chooser.Choice == null && !chooser.IsVisible, "late read cannot launch an editor after cancellation");
        pending = new TaskCompletionSource<BitmapSource>(TaskCreationOptions.RunContinuationsAsynchronously);
        chooser = Open(_ => pending.Task);
        KeyDown(host, Key.Enter);
        pending.SetResult(rows[0].Thumbnail!);
        WaitFor(() => !chooser.IsVisible && chooser.Choice == rows[0], "early Enter applies after matching read");
        chooser = Open(c => c == rows[0].Clip ? Task.FromException<BitmapSource>(new IOException()) : host.LoadPicture(c),
            Enumerable.Range(0, 1000).SelectMany(_ => rows).ToArray());
        Check(!chooser.Choose.IsEnabled && chooser.Strip.Children.Count == 5 && chooser.Preview.Source == null,
            "unavailable image has no action and a long strip stays bounded");
        KeyDown(host, Key.End);
        WaitFor(() => chooser.Ready && chooser.Index == 2999, "a failed image does not block other selections");
        Check(!chooser.Next.IsEnabled && chooser.Choose.IsEnabled, "end position disables forward navigation");
        KeyDown(host, Key.Home);
        KeyDown(host, Key.Escape);
        WaitFor(() => host.Workspace.IsEnabled && host.TransferHost.Content == null, "restore keyboard ownership to grid");
    }
}
