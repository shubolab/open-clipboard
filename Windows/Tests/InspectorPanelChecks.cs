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
    private static void CheckInspectorWindow(MainWindow panel, History history, bool screenshots)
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
        KeyDown(view, Key.Escape);
        Check(!view.IsVisible && view.Picture.Source == null, "close viewer independently");
    }
}
