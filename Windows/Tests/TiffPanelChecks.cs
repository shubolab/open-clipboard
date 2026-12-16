using System;
using System.IO;
using System.Linq;
using System.Text;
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
    private static byte[] Seasons()
    {
        var encoder = new TiffBitmapEncoder { Compression = TiffCompressOption.Zip };
        var early = Encoding.UTF8.GetString(VectorLake)
            .Replace("#5255AD", "#2C6FA5").Replace("#E8A4BC", "#99DCD2").Replace("#FFCF8F", "#FFF2BC")
            .Replace("#BC7EA5", "#66AC99").Replace("#795CA1", "#458585").Replace("#514583", "#24526A")
            .Replace("#BC8FBC", "#B0E3D9").Replace("#434695", "#31729C").Replace("#2D3064", "#12565D")
            .Replace("#191F49", "#123845").Replace("#FFD9A4", "#FFFBCE").Replace("470", "370");
        int edge = 640;
        foreach (var art in new[] { VectorLake, Encoding.UTF8.GetBytes(early) })
        {
            var drawing = new SvgDrawing(SvgDocument.Parse(art)).Render(edge);
            encoder.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(drawing, PixelFormats.Bgra32, null, 0)));
            edge += 160;
        }
        using var buffer = new MemoryStream();
        encoder.Save(buffer);
        return buffer.ToArray();
    }

    private static void CheckTiffPanel(string root, SerialWorker worker, bool screenshots)
    {
        Directory.CreateDirectory(root);
        string name = Path.Combine(root, "湖畔 · 晨昏.tiff");
        byte[] tiff = Seasons();
        File.WriteAllBytes(name, tiff);
        if (screenshots) File.WriteAllBytes(".build/previews/tiff-pages.tiff", tiff);
        using var store = History.Demo([new Entry(Clip.FromFiles([name], "explorer"),
            snapshots: [new FileSnapshot(0, name, tiff)])]);
        var panel = new MainWindow(store, worker)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -22200, Top = -22200,
            ShowActivated = false, ShowInTaskbar = false, Width = 500, Height = 590
        };
        panel.Show();
        WaitFor(() => panel.List.Items.Count == 1, "TIFF in history");
        var row = (Row)panel.List.Items[0];
        panel.Detail(row, false);
        Pump();
        var detail = (DetailPage)panel.Page.Content;
        var pane = detail.Local!;
        var pages = pane.Pdf;
        Check(!pages.IsVisible && pane.Picture.Source == null, "do not read without explicit request");
        KeyDown(panel, Key.F4);
        WaitFor(() => pages.Current?.Page == 0, "read TIFF cover");
        Check(pages.FormatName.Text == "TIFF" && pages.Current!.Picture.PixelWidth == 640 &&
            pages.Next.IsEnabled && pages.CopyPage.IsEnabled, "TIFF label, first frame and controls");
        KeyDown(panel, Key.PageDown);
        Check(!pages.CopyPage.IsEnabled && pages.Current == null, "no stale copy during page change");
        WaitFor(() => pages.Current?.Page == 1, "TIFF page two");
        Check(!pages.Next.IsEnabled && pages.Previous.IsEnabled && pages.Current!.Picture.PixelWidth == 800,
            "second TIFF page uses own dimensions");
        detail.Body.Text = @"D:\旅行手记\湖畔 · 晨昏.tiff";
        RenderExample(panel, "tiff-pages", screenshots);
        detail.Body.Text = name;
        var pinned = new PinnedPreview(panel, row, detail)
        {
            Left = -24000, Top = -24000, ShowInTaskbar = false, ShowActivated = false, Width = 420, Height = 530
        };
        pinned.Show();
        WaitFor(() => pinned.Detail.Local?.Pdf.Current?.Page == 1, "detached TIFF keeps page");
        KeyDown(pinned, Key.Left);
        WaitFor(() => pinned.Detail.Local?.Pdf.Current?.Page == 0, "detached TIFF left arrow");
        Check(pages.Current?.Page == 1, "parents remain on their own page");
        pinned.Close();
        KeyDown(panel, Key.F6);
        WaitFor(() => pages.Current?.Page == 1 && pane.Shown != null && pane.SnapshotOnly, "retain page switching to saved TIFF");
        KeyDown(panel, Key.F5);
        WaitFor(() => pages.Current?.Page == 1 && pane.Shown == null && !pane.SnapshotOnly, "retain page returning to original");
        File.Delete(name);
        KeyDown(panel, Key.F5);
        WaitFor(() => pages.Current?.Page == 1 && pane.Shown != null, "missing TIFF restored on same snapshot page");
        KeyDown(panel, Key.Left);
        WaitFor(() => pages.Current?.Page == 0, "switch back to cover on retained copy");
        KeyDown(panel, Key.Right);
        WaitFor(() => pages.Current?.Page == 1, "switch pages on retained copy");
        Check(pane.Shown!.Bytes.SequenceEqual(tiff) && pane.Summary.Text.Contains("原图缺失"), "all saved pages present");
        KeyDown(panel, Key.PageUp);
        KeyDown(panel, Key.F4);
        Check(!pages.IsVisible && pages.Current == null, "close while rendering");
        var view = panel.GetInspector();
        view.ShowActivated = view.ShowInTaskbar = false;
        view.Left = view.Top = -24000;
        view.Show();
        var formats = new DroppedFormats();
        formats.Add(new ClipFormat(6, "CF_TIFF"), ((ulong)tiff.Length, tiff));
        formats.Add(new ClipFormat(13, "CF_UNICODETEXT"), (4UL, new byte[] { 65,0,0,0 }));
        view.DroppedSource(formats);
        view.InspectSelected();
        WaitFor(() => view.Pdf.Current?.Page == 0 && view.Copy.IsEnabled, "inspector TIFF cover");
        KeyDown(view, Key.Right);
        WaitFor(() => view.Pdf.Current?.Page == 1 && view.Copy.IsEnabled, "inspector TIFF second page");
        Check(view.Caption.Text.Contains("TIFF") && view.Caption.Text.Contains("800"), "inspector identifies TIFF frame");
        view.Raw.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(view.Body.IsVisible && !view.Pdf.IsVisible && view.Body.Text.StartsWith("0000  49 49"), "TIFF raw bytes");
        view.View.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(view.Pdf.IsVisible && view.Pdf.Current?.Page == 1 && view.Copy.IsEnabled, "raw toggle preserves TIFF page");
        KeyDown(view, Key.Left);
        KeyDown(view, Key.Down);
        Check(view.Picture.Source == null && view.Pdf.Current == null && !view.Copy.IsEnabled, "format switch cancels renderer");
        view.Hide();
        panel.Hide();
        panel.Disconnect();
        panel.Close();
    }
}
