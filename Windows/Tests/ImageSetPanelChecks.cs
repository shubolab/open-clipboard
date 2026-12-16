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
        host.Hide();
        host.Disconnect();
        host.Close();
    }
}
