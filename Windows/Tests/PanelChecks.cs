using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static void CheckUi(string path, bool screenshots)
    {
        System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/OpenClipboard;component/UI/HistoryList.xaml", UriKind.Relative)
        });
        app.DispatcherUnhandledException += (_, e) =>
        {
            Console.Error.WriteLine(e.Exception.GetType().Name);
            Console.Error.WriteLine(e.Exception.Message);
            Console.Error.WriteLine(e.Exception.StackTrace);
        };
        Theme.Apply("Light");
        using var history = new History(path);
        using var worker = new SerialWorker();
        var panel = new MainWindow(history, worker)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -24000, Top = -24000, ShowActivated = false, ShowInTaskbar = false
        };
        panel.Show();

        void Render(string name)
        {
            Console.WriteLine("Rendering " + name);
            Pump();
            panel.UpdateLayout();
            if (!screenshots) return;
            var surface = panel.Surface;
            var bitmap = new RenderTargetBitmap((int)surface.ActualWidth, (int)surface.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(surface);
            Directory.CreateDirectory(".build/previews");
            File.WriteAllBytes(".build/previews/" + name + ".png", Pictures.AsPng(bitmap));
        }

        Render("empty");
        Check(panel.Empty.IsVisible && panel.EmptyButton.IsVisible, "first launch");
        panel.AddSamples();
        worker.Run(() => true).Wait();
        Pump();
        Render("history");
        Check(panel.List.Items.Count == 8, "sample count");
        var first = (Row)panel.List.Items[0];
        Check(first.Clip.Pinned, "pinned sample");
        Check(panel.List.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem, "visible row");
        panel.Search.Text = "设计";
        Render("search");
        Check(panel.List.Items.Count == 1 && ((Row)panel.List.SelectedItem).Caption.Contains("设计"), "search");
        panel.Search.Clear();
        var image = (Row)panel.List.Items[2];
        panel.Detail(image, false);
        worker.Run(() => true).Wait();
        Render("image");
        Check(panel.Page.Content is DetailPage { Picture.Source: not null }, "preview");
        panel.ShowHistory();
        Theme.Apply("Dark");
        Render("dark");
        panel.Width = 366;
        panel.Height = 500;
        Render("narrow");
        panel.Width = 436;
        panel.Height = 736;
        Theme.Apply("Light");
        panel.Settings();
        Render("settings");
        Check(panel.Page.Content is SettingsPage, "settings");
        panel.ShowHistory();
        panel.Detail(null, true);
        Render("editor");
        Check(panel.Page.Content is DetailPage { Editing: true }, "new text");
        panel.ShowHistory();
        panel.Hide();
        panel.Disconnect();
        panel.Close();
        var longText = Text(new string('a', 200) + "Café４２");
        Check(Results.Find([longText.Item], Filter.Text, "cafe42", DateTime.Now).Single().Caption.Contains("Café"), "match snippet");
        Check(Results.Find(history.Items, Filter.Pinned, "记事本", DateTime.Now).Length == 1, "pin and app search");
        Check(Results.Find(history.Items, Filter.Link, "github Edge", DateTime.Now).Length == 1, "multi-term search");
    }
}
