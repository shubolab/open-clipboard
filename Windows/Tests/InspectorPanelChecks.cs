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
    private static void CheckInspectorWindow(MainWindow panel, History history, bool screenshots, string root)
    {
        var view = panel.GetInspector();
        view.ShowActivated = view.ShowInTaskbar = false;
        view.Left = view.Top = -24000;
        view.Show();
        Pump();
        void Render(string name)
        {
            Pump();
            view.UpdateLayout();
            if (!screenshots) return;
            var surface = (FrameworkElement)view.Content;
            var bitmap = new RenderTargetBitmap((int)surface.ActualWidth, (int)surface.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(surface);
            File.WriteAllBytes(".build/previews/" + name + ".png", Pictures.AsPng(bitmap));
        }
        var picture = history.Items.Single(c => c.Kind == Kind.Image);
        var text = history.Items.First(c => c.Kind == Kind.Text);
        view.HistorySource(picture);
        WaitFor(() => view.Formats.Items.Count == 1 && view.Read.IsVisible, "present image format");
        Check(view.Picture.Source == null && view.DataSize.Text == "尚未读取" && view.Info.IsVisible &&
            view.FormatName.Text == "PNG" && !view.Copy.IsEnabled, "select without decoding");
        KeyDown(view, Key.Return);
        WaitFor(() => view.Picture.Source is BitmapSource { PixelWidth: 1280 }, "on-demand inspector preview");
        Render("inspector");
        view.Raw.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(view.Body.IsVisible && view.Body.Text.StartsWith("0000  89 50 4E 47") && view.Body.Text.Split('\n').Length == 256 &&
            !view.Picture.IsVisible, "switch image to bounded hex preview");
        Render("inspector-bytes");
        view.View.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(view.Picture.Source != null && view.Export.IsVisible && view.Copy.IsEnabled, "preview returns without fetching bytes again");
        view.HistorySource(text);
        WaitFor(() => view.FormatName.Text == "CF_UNICODETEXT" && view.Read.IsVisible, "switch to stored text");
        Check(view.Body.Text == "" && view.Picture.Source == null, "release previous content immediately");
        Check(view.Caption.ToolTip as string == view.Caption.Text && !view.Caption.Text.Contains("像素"),
            "do not expose old image metadata after selecting text");
        view.Width = 645;
        view.Height = 436;
        view.InspectSelected();
        WaitFor(() => view.Body.Text == text.Text && !view.Info.IsVisible, "compact inspector text");
        Render("inspector-compact");
        view.HistorySource(picture);
        WaitFor(() => view.Read.IsVisible, "select image again");
        view.InspectSelected();
        view.HistorySource(text);
        WaitFor(() => view.FormatName.Text == "CF_UNICODETEXT" && view.Read.IsVisible, "new origin while rendering image");
        view.InspectSelected();
        WaitFor(() => view.Body.Text == text.Text && view.Picture.Source == null, "no stale delayed image");
        view.CheckHistory([]);
        Check(!view.Copy.IsEnabled && view.Formats.Items.Count == 0 && view.Body.Text == "" && !view.Export.IsVisible,
            "forget deleted record and raw export");
        view.Width = 1000;
        view.Height = 622;
        var source = new DroppedFormats();
        var note = System.Text.Encoding.Unicode.GetBytes("湖边的晚霞\0");
        var html = FormattedHtml("<strong>湖边的晚霞</strong>");
        var png = history.Get(picture.Id).Image!;
        source.Add(new ClipFormat(13, "CF_UNICODETEXT"), ((ulong)note.Length, note));
        source.Add(new ClipFormat(SystemClipboard.RegisterClipboardFormat("HTML Format"), "HTML Format"), ((ulong)html.Length, html));
        source.Add(new ClipFormat(SystemClipboard.RegisterClipboardFormat("PNG"), "PNG"), ((ulong)png.Length, png));
        view.DroppedSource(source);
        KeyDown(view, Key.Down);
        Check(view.FormatName.Text == "HTML Format" && !view.Copy.IsEnabled && !view.Export.IsVisible, "select next format by keyboard");
        view.InspectSelected();
        KeyDown(view, Key.Down);
        view.InspectSelected();
        WaitFor(() => view.Picture.IsVisible && view.Position.Text == "3 / 3", "new selection cancels old read");
        Render("inspector-drop");
        Theme.Apply("Dark");
        view.Raw.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Render("inspector-dark");
        Theme.Apply("Light");
        var swatches = new DroppedFormats();
        byte[] rgba = ColorArchive();
        swatches.Add(new ClipFormat(SystemClipboard.RegisterClipboardFormat(NativeColor.Apple), NativeColor.Apple),
            ((ulong)rgba.Length, rgba));
        view.DroppedSource(swatches);
        Check(!view.ColorSample.IsVisible && !view.Copy.IsEnabled, "inspector waits for Enter before decoding a color");
        KeyDown(view, Key.Return);
        WaitFor(() => view.ColorSample.IsVisible && view.Body.Text == "#7164E880" && view.Copy.IsEnabled, "decoded color preview");
        Check(view.Caption.Text.Contains("rgba(113, 100, 232, 0.502)"), "functional CSS and hexadecimal representations");
        Render("inspector-color");
        view.Raw.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!view.ColorSample.IsVisible && view.Body.Text.Contains("bplist00"), "raw color bytes");
        view.View.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(view.ColorSample.IsVisible && view.Body.Text == "#7164E880", "restore color preview");
        var fields = new DroppedFormats();
        byte[] binary = BinaryList();
        fields.Add(new ClipFormat(SystemClipboard.RegisterClipboardFormat(PlistName), PlistName), ((ulong)binary.Length, binary));
        fields.Add(new ClipFormat(13, "CF_UNICODETEXT"), ((ulong)note.Length, note));
        view.DroppedSource(fields);
        Check(view.FormatName.Text == PlistName && view.Body.Text.Length == 0 && !view.Copy.IsEnabled &&
            view.ColorSample.Background == null && !view.ColorSample.IsVisible, "a new source clears the swatch and stays latent");
        KeyDown(view, Key.Return);
        WaitFor(() => view.Body.IsVisible && view.Body.Text.Contains("星光 🌟") && view.Copy.IsEnabled, "render binary property list");
        Check(view.Caption.Text.Contains("属性列表") && view.Caption.Text.Contains("二进制") && !view.Picture.IsVisible, "plist metadata");
        Render("inspector-plist");
        view.Raw.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(view.Body.Text.Contains("bplist00") && view.Body.Text.StartsWith("0000  62 70 6C 69"), "binary plist byte toggle");
        view.View.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(view.Body.Text.Contains("星光 🌟") && view.Copy.IsEnabled, "restored structured preview");
        KeyDown(view, Key.Down);
        Check(view.Body.Text == "" && !view.Copy.IsEnabled, "format switch discards the decoded plist");
        var pages = new DroppedFormats();
        byte[] pdf = SamplePdf();
        var pdfType = new ClipFormat(SystemClipboard.RegisterClipboardFormat("application/pdf"), "application/pdf");
        pages.Add(pdfType, ((ulong)pdf.Length, pdf));
        pages.Add(new ClipFormat(13, "CF_UNICODETEXT"), ((ulong)note.Length, note));
        view.DroppedSource(pages);
        Check(view.Read.IsVisible && !view.Pdf.IsVisible && !view.Copy.IsEnabled, "PDF stays latent until requested");
        KeyDown(view, Key.Return);
        WaitFor(() => view.Pdf.Current?.Page == 0 && view.Copy.IsEnabled, "inspector render cover");
        Check(view.Pdf.Next.IsEnabled && !view.Pdf.Previous.IsEnabled && view.Pdf.IsVisible &&
            !view.Pdf.CopyPage.IsVisible && !view.Body.IsVisible && view.Caption.Text.Contains("像素"),
            "only one preview and one copy action");
        Render("inspector-pdf");
        KeyDown(view, Key.Right);
        Check(!view.Copy.IsEnabled && view.Pdf.Current == null, "disable copying while the next page is pending");
        WaitFor(() => view.Pdf.Current?.Page == 1 && view.Copy.IsEnabled, "turn PDF page in inspector");
        var frame = view.Pdf.Current;
        Check(frame!.Picture.PixelWidth < frame.Picture.PixelHeight && !view.Pdf.Next.IsEnabled &&
            view.Pdf.Previous.IsEnabled, "portrait and page boundaries");
        Theme.Apply("Dark");
        view.Width = 645;
        view.Height = 436;
        Render("inspector-pdf-small");
        view.Raw.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(view.Body.IsVisible && view.Body.Text.StartsWith("0000  25 50 44 46") &&
            view.Copy.IsEnabled && !view.Pdf.IsVisible, "PDF bytes remain available");
        view.View.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(view.Pdf.Current == frame && view.Copy.IsEnabled, "bytes toggle preserves page");
        view.Pdf.Previous.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        KeyDown(view, Key.Right);
        KeyDown(view, Key.Left);
        WaitFor(() => view.Pdf.Current?.Page == 0, "rapid page changes prefer last request");
        KeyDown(view, Key.Right);
        KeyDown(view, Key.Down);
        Check(!view.Pdf.IsVisible && view.Pdf.Current == null && !view.Copy.IsEnabled, "format change cancels pending page");
        view.InspectSelected();
        WaitFor(() => view.Body.Text == "湖边的晚霞" && view.Pdf.PageImage.Source == null, "new preview stays in place");
        var corrupt = new DroppedFormats();
        var damaged = System.Text.Encoding.ASCII.GetBytes("%PDF-1.4\ninvalid");
        corrupt.Add(pdfType, ((ulong)damaged.Length, damaged));
        view.DroppedSource(corrupt);
        view.InspectSelected();
        WaitFor(() => view.Pdf.Retry.IsVisible && !view.Copy.IsEnabled && view.Raw.IsEnabled, "recoverable PDF error");
        view.Raw.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(view.Copy.IsEnabled && view.Body.Text.Contains("%PDF-"), "corrupt pages still have byte fallback");
        Theme.Apply("Light");
        const string url = "https://example.org/field-notes/summer";
        var links = new DroppedFormats();
        var urlBytes = System.Text.Encoding.Unicode.GetBytes(url + "\0");
        links.Add(new ClipFormat(13, "CF_UNICODETEXT"), ((ulong)urlBytes.Length, urlBytes));
        var urlFormat = "UniformResourceLocatorW";
        links.Add(new ClipFormat(SystemClipboard.RegisterClipboardFormat(urlFormat), urlFormat), ((ulong)urlBytes.Length, urlBytes));
        view.DroppedSource(links);
        KeyDown(view, Key.Return);
        WaitFor(() => view.Body.Text == url, "plain URL contents are readable");
        Check(!view.Visit.IsVisible && !view.Actions.IsVisible, "do not promote a plain-text URL to a link");
        KeyDown(view, Key.Down);
        Check(!view.Visit.IsVisible, "no link action on mere selection");
        KeyDown(view, Key.Return);
        WaitFor(() => view.Visit.IsVisible && (string)view.Visit.ToolTip == url, "explicit URL action");
        Check(view.ActionCaption.Text == "example.org" && !view.QuickToggle.IsVisible, "show destination before opening");
        Render("inspector-url");
        view.Raw.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!view.Visit.IsVisible && !view.Actions.IsVisible, "URL action disabled in hex mode");

        string directory = Directory.CreateDirectory(Path.Combine(root, "剪贴板查看器样本-测试自动换行后选中的路径")).FullName;
        string first = Path.Combine(directory, "山海手记.pdf"), second = Path.Combine(directory, "山谷.md");
        File.WriteAllBytes(first, pdf);
        File.WriteAllText(second, "山谷 • 01\r\n\r\n清晨的小路。");
        var paths = new DroppedFormats();
        byte[] files = SystemClipboard.NativeFormats(new Entry(Clip.FromFiles([first, second], "explorer")))[15];
        paths.Add(new ClipFormat(0xcabb, "Shell IDList Array"), (4UL, new byte[4]));
        paths.Add(new ClipFormat(15, "CF_HDROP"), ((ulong)files.Length, files));
        paths.Add(new ClipFormat(13, "CF_UNICODETEXT"), ((ulong)note.Length, note));
        view.DroppedSource(paths);
        Check(view.FormatName.Text == "CF_HDROP" && view.Formats.SelectedIndex == 1 &&
            view.Position.Text == "2 / 3" && view.DataSize.Text == "尚未读取" && !view.Actions.IsVisible,
            "skip unpreviewable shell metadata without reordering or reading");
        KeyDown(view, Key.Return);
        WaitFor(() => view.QuickToggle.IsVisible && view.Body.Text.Contains(second), "quick action for native paths");
        Check(view.QuickFile == null && !view.Visit.IsVisible, "file contents not loaded with the path list");
        view.Body.Select(view.Body.Text.Length - 2, 0);
        KeyDown(view, Key.F4);
        WaitFor(() => view.QuickFile?.Document.Text.Contains("清晨") == true && view.Copy.IsEnabled,
            "F4 selects the correct wrapped path");
        Check(view.FileNumber.Text == "2 / 2" && !view.Body.IsVisible && !view.QuickFile!.Toggle.IsVisible &&
            view.PreviousFile.IsEnabled && !view.NextFile.IsEnabled, "compact quick look path controls");
        Render("inspector-local-text");
        KeyDown(view, Key.Left);
        WaitFor(() => view.QuickFile?.Pdf.Current?.Page == 0, "switch to a local PDF");
        Check(!view.QuickFile!.Pdf.CopyPage.IsVisible && view.Copy.IsEnabled, "copy through one action in inspector");
        view.Width = 1000;
        view.Height = 622;
        KeyDown(view, Key.PageDown);
        WaitFor(() => view.QuickFile?.Pdf.Current?.Page == 1 && view.Copy.IsEnabled, "second page of a local PDF");
        Render("inspector-local");
        KeyDown(view, Key.F4);
        Check(view.QuickFile == null && view.Body.IsVisible && view.Body.Text.Contains(first) && view.Copy.IsEnabled,
            "return to original file addresses without a new read");
        File.Delete(first);
        view.Body.Select(0, 0);
        view.QuickToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => view.QuickFile?.Detail.Text.Contains("未找到") == true && !view.Copy.IsEnabled, "missing file fallback");
        view.Raw.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(view.QuickFile == null && !view.QuickToggle.IsVisible && view.Body.Text.StartsWith("0000") &&
            view.Copy.IsEnabled, "hex restores native DROPFILES bytes");
        view.View.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(view.QuickFile == null && view.Body.IsVisible && view.QuickToggle.IsVisible, "return to paths, no automatic file access");
        File.WriteAllBytes(first, pdf);
        KeyDown(view, Key.F4);
        KeyDown(view, Key.Down);
        Check(view.QuickFile == null && !view.QuickToggle.IsVisible && !view.Copy.IsEnabled, "format switch clears file in flight");
        KeyDown(view, Key.Escape);
        Check(!view.IsVisible && view.Picture.Source == null, "close viewer independently");
    }
}
