using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static string TestEndpoint(Guid test) => @"Local\OpenClipboard.Tests." + test.ToString("N");
    private static int SendLinkFromPeer(Guid test) =>
        LinkChannel.Send(new ClipLink(45762837, false), TestEndpoint(test)) ? 0 : 1;

    private static void CheckLinkChannel()
    {
        var test = Guid.NewGuid();
        string scope = TestEndpoint(test);
        var link = new ClipLink(0x12345678abcdefL, false);
        Check(!LinkChannel.Send(link, scope), "no recipient never opens an unrelated history");
        using var received = new AutoResetEvent(false);
        ClipLink? actual = null;
        using (var channel = new LinkChannel(false, scope))
        {
            Check(LinkChannel.Send(new ClipLink(178, false), scope) && LinkChannel.Send(link, scope),
                "second instance signals the receiver during initialization");
            channel.Listen(value => { actual = value; received.Set(); });
            Check(received.WaitOne(2000) && actual?.Id == link.Id && !actual.Demo, "latest 64-bit row ID survives early activation");
            Check(!LinkChannel.Send(new ClipLink(1, true), scope), "a demo cannot signal the real instance");
            Check(LinkChannel.Send(new ClipLink(9, false), scope) && received.WaitOne(2000) && actual?.Id == 9,
                "second activation while listening");
            using var peer = Process.Start(new ProcessStartInfo(typeof(Program).Assembly.Location, "--link-peer " + test.ToString("N"))
            {
                UseShellExecute = false, CreateNoWindow = true
            });
            Check(peer != null && peer.WaitForExit(8000) && peer.ExitCode == 0 && received.WaitOne(2000) &&
                actual is { Id: 45762837, Demo: false }, "independent Windows process activates the received record");
        }
        Check(!LinkChannel.Send(link, scope), "disposal clears transient activation resources");
        using var demo = new LinkChannel(true, scope);
        demo.Listen(value => { actual = value; received.Set(); });
        Check(!LinkChannel.Send(link, scope) && LinkChannel.Send(new ClipLink(42, true), scope) && received.WaitOne(2000)
            && actual is { Id: 42, Demo: true }, "main and demo activation endpoints stay separate");
    }

    private static void CheckLinkPanel(string folder, bool screenshots)
    {
        using var store = new History(folder);
        var settings = store.Settings.Clone();
        settings.QuickFromView = true;
        store.Save(settings);
        store.AddSamples(Examples.Create(DateTime.Now));
        using var queue = new SerialWorker();
        var panel = new MainWindow(store, queue)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -24000, Top = -24000, Width = 704, Height = 542,
            ShowActivated = false, ShowInTaskbar = false
        };
        panel.Show();
        WaitFor(() => panel.List.Items.Count == 8, "link panel loaded");
        void Render(string name)
        {
            if (!screenshots) return;
            Pump();
            panel.UpdateLayout();
            var ui = panel.Surface;
            var bitmap = new RenderTargetBitmap((int)ui.ActualWidth, (int)ui.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(ui);
            File.WriteAllBytes(".build/previews/" + name + ".png", Pictures.AsPng(bitmap));
        }
        var image = store.Items.Single(c => c.Kind == Kind.Image);
        var link = new ClipLink(image.Id, false);
        panel.ChangeFilter(Filter.Link);
        panel.Search.Text = "github";
        panel.OpenLink(new ClipLink(image.Id, true));
        Check(panel.Search.Text == "github" && panel.List.Items.Count == 1, "ignore cross-space activation");
        panel.OpenLink(link);
        Check(panel.List.SelectedItem is Row row && row.Clip == image && panel.List.Items.Count == 1 &&
            panel.Search.Text == link.Query && panel.ConfirmVerb.Text == "复制", "open item in all history without paste target");
        Render("clip-link");
        panel.ChangeFilter(Filter.All);
        Check(panel.Search.Text == link.Query, "reselect current group keeps the ID");
        panel.ChangeFilter(Filter.Text);
        Check(panel.Search.Text == "" && panel.List.Items.Count > 1, "switching groups clears the link-generated query");
        panel.Search.Text = link.Query;
        panel.ChangeFilter(Filter.All);
        Check(panel.Search.Text == link.Query && panel.List.Items.Count == 1, "manual ID lookup is a persistent search");
        panel.OpenLink(new ClipLink(9999, false));
        Check(panel.Empty.IsVisible && panel.EmptyTitle.Text == "没有找到这条记录" && panel.List.SelectedItem == null,
            "unknown row never selects the first clip instead");
        Render("clip-link-missing");
        KeyDown(panel, Key.Escape);
        Check(panel.Search.Text == "" && panel.List.Items.Count == 8, "escape removes the generated filter first");
        panel.HandleAction("Title", (Row)panel.List.Items[0]);
        var page = panel.Page.Content as TitlePage ?? throw new Exception("missing title page");
        page.Input.Text = "未提交的标题";
        panel.OpenLink(link);
        Check(panel.Page.Content == page && page.Input.Text == "未提交的标题" && page.Dirty, "external activation preserves edits");
        panel.ShowHistory();
        panel.OpenLink(link);
        panel.Close();
        Check(!panel.IsVisible && panel.QuickQuery().Search == "", "hidden panel drops external navigation filters");
        panel.Disconnect();
        panel.Close();
    }
}
