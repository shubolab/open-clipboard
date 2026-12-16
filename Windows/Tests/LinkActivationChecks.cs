using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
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
        bool Visible(string key) => panel.SideTabs.Children.Cast<Button>().Any(b => (string)b.Tag == key) &&
            panel.Tabs.Children.Cast<Button>().Any(b => (string)b.Tag == key);
        panel.HideAll();
        Pump();
        Check(!Visible(Filter.All) && panel.QuickQuery().Key == Filter.Pinned && panel.List.Items.Count == 1 &&
            store.Groups.Any(g => g.Key == Filter.All), "temporary hide jumps to next visible tab without modifying storage");
        panel.DispatchPanelKey(ModifierKeys.Control | ModifierKeys.Shift, Key.Tab, false);
        Check(panel.QuickQuery().Key == Filter.Link && store.Groups.Last().ExtraFilter, "previous skips all hidden tabs");
        panel.DispatchPanelKey(ModifierKeys.Control, Key.R, false);
        Check(panel.QuickQuery().Key == Filter.Pinned, "reset honors first visible tab");
        panel.ChangeFilter(Filter.Link);
        panel.Search.Text = "github";
        panel.OpenLink(new ClipLink(image.Id, true));
        Check(panel.Search.Text == "github" && panel.List.Items.Count == 1 && !Visible(Filter.All),
            "ignore cross-space activation without showing a temporarily hidden tab");
        panel.OpenLink(link);
        Check(Visible(Filter.All) && panel.List.SelectedItem is Row row && row.Clip == image && panel.List.Items.Count == 1 &&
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
        panel.Open();
        panel.HideAll();
        var pins = store.Groups.Single(g => g.Key == Filter.Pinned);
        panel.EditGroup(pins, false);
        Pump();
        Check(panel.Page.Content is GroupEditor editor && editor.GroupIcon.Kind == "Pin" &&
            editor.Guidance.Text.Contains("Ctrl + P") && !editor.Dirty, "rename pin group explains what is retained");
        panel.ShowHistory();
        panel.RemovePinTab(pins);
        Pump();
        var sheet = (TransferSheet)panel.TransferHost.Content;
        Check(sheet.Apply.IsVisible && sheet.Detail.Text.Contains("取消 1 条记录") && !panel.Workspace.IsEnabled,
            "unpin review shows impact and locks the underlying panel");
        Render("remove-pins");
        sheet.RequestCancel();
        WaitFor(() => panel.TransferHost.Content == null && panel.Workspace.IsEnabled, "cancel unpin review");
        Check(Visible(Filter.Pinned) && store.Items.Count(c => c.Pinned) == 1, "cancel leaves pin and tab intact");
        panel.RemovePinTab(pins);
        Pump();
        ((TransferSheet)panel.TransferHost.Content).Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => panel.TransferHost.Content == null && !Visible(Filter.Pinned), "remove pinned tab in both layouts");
        Check(!Visible(Filter.All) && panel.QuickQuery().Key == "Today" && store.Items.Length == 8 &&
            store.Items.All(c => !c.Pinned), "select first remaining visible tab without deleting clips");
        panel.ChangeFilter(Filter.All);
        Check(Visible(Filter.All) && panel.List.Items.Count == 8, "explicit all action restores home without restart");
        var change = panel.ModifyLibrary(h => h.SetMembership([image.Id], Filter.Pinned));
        WaitFor(() => change.IsCompleted && change.Result && Visible(Filter.Pinned), "new pin restores tab in both layouts");
        panel.HideAll();
        var cleared = panel.ModifyLibrary(h =>
        {
            h.RemovePins(h.Groups.Single(g => g.Key == Filter.Pinned), h.Items);
            foreach (var g in h.Groups.Where(g => !g.SystemGroup)) h.DeleteGroup(g.Key);
            return true;
        });
        WaitFor(() => cleared.IsCompleted && cleared.Result && Visible(Filter.All), "last remaining tab restores home");
        panel.HideAll();
        Check(panel.Tabs.Children.Count == 1 && Visible(Filter.All) && panel.QuickQuery().Key == Filter.All,
            "last tab cannot be hidden");
        panel.Disconnect();
        panel.Close();
    }
}
