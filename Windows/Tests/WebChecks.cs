using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using OpenClipboard.UI;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckWebAddresses()
    {
        var doc = new Uri("https://example.org/file?name=a#overview");
        Check(WebSession.SameResource(doc, "https://example.org/file?name=a") &&
            !WebSession.SameResource(doc, "https://example.org/file?name=b") &&
            !WebSession.SameResource(doc, "https://example.org/FILE?name=a") &&
            !WebSession.SameResource(doc, "https://sub.example.org/file?name=a"), "match only the top-level document, ignoring fragment");
        Check(WebSession.Attachment("Attachment  ; filename=\"preview.txt\"") && WebSession.Attachment(" attachment ") &&
            !WebSession.Attachment("inline; filename=attachment") && !WebSession.Attachment("attachmentXYZ"),
            "require an explicit attachment disposition");
        foreach (var bad in new[] { "file:///C:/foo", "https://a:b@example.org/", "ftp://example.org", "http://",
            @"https://other\host", "https://example.org/\u202e", "data:text/html,x", "https://a b/",
            "mailto:user@example.org", "openclipboard://demo/1", "https://example.org:0/", "http://a/\n" })
            Check(WebAddress.Parse(bad) == null && (bad != bad.Trim() || TextOutput.Links(bad).Length == 0),
                "reject ambiguous or non-web address");
        foreach (var manual in new[] { "http://example.org/", "https://127.0.0.1/", "https://[::1]/", "https://localhost/",
            "https://printer/", "https://lab.local/", "https://qa.test/", "https://example.org:9443/", "https://office.internal/", "https://127.0.0.1./" })
            Check(WebAddress.Parse(manual) is Uri uri && !WebAddress.Automatic(uri), "intranet or nonstandard URL requires manual preview");
        Check(WebAddress.Parse("https://www.example.org/山海?a=1&b=2#part") is Uri site && WebAddress.Automatic(site),
            "ordinary HTTPS qualifies for opt-in loading");
    }

    private static void AwaitWeb(Func<bool> condition, string name, int ms = 20000)
    {
        var watch = Stopwatch.StartNew();
        while (!condition() && watch.ElapsedMilliseconds < ms) { Pump(); Thread.Sleep(10); }
        Check(condition(), name);
    }

    private static void AwaitWeb(Task work, string name)
    {
        AwaitWeb(() => work.IsCompleted, name);
        work.GetAwaiter().GetResult();
    }

    private static void CheckWebRuntime(string temp)
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/OpenClipboard;component/UI/HistoryList.xaml", UriKind.Relative)
        });
        Theme.Apply("Light");
        var root = Path.Combine(temp, "browser");
        using var site = new LocalPages();
        var surface = new Grid();
        var host = new Window
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Width = 480, Height = 420,
            Left = -24000, Top = -24000, ShowActivated = false, ShowInTaskbar = false, Content = surface
        };
        host.Show();
        Pump();
        bool exited = false;
        try
        {
            using var session = new WebSession(root);
            surface.Children.Add(session.View);
            string? failed = null;
            Uri? displayed = null;
            session.Progress += (address, busy) => { if (!busy) displayed = address; };
            session.Failed += message => failed = message;
            Check(site.Seen.Count == 0, "creating view does not contact site");
            Fails<InvalidOperationException>(() => session.Open(site.Page("never"), true, false).GetAwaiter().GetResult(),
                "manual-only destination refused in automatic mode");
            AwaitWeb(session.Open(site.Page("first"), false, false), "initialize WebView2");
            var browser = session.View.CoreWebView2;
            Console.WriteLine("Local WebView2 " + browser.Environment.BrowserVersionString);
            browser.Environment.BrowserProcessExited += (_, _) => exited = true;
            AwaitWeb(() => displayed != null || failed != null, "finish loading local site");
            Check(displayed == site.Page("first") && failed == null && browser.DocumentTitle == "山海 · 本机预览" &&
                site.Seen.ContainsKey("/first") && !site.Seen.ContainsKey("/never"), "render full local UTF-8 page");
            Check(browser.Profile.IsInPrivateModeEnabled && browser.Profile.ProfileName.StartsWith("Preview") &&
                browser.Environment.UserDataFolder == root, "only isolated InPrivate profile");
            var policy = browser.Settings;
            Check(!policy.IsWebMessageEnabled && !policy.AreHostObjectsAllowed && !policy.AreBrowserAcceleratorKeysEnabled &&
                !policy.IsPasswordAutosaveEnabled && !policy.IsGeneralAutofillEnabled && !policy.AreDefaultScriptDialogsEnabled &&
                !session.View.AllowExternalDrop && browser.IsMuted, "no native bridge, external drop, password manager or autoplay audio");
            session.Muted = false;
            Check(!session.Muted && !browser.IsMuted, "explicit audio control");
            session.Muted = true;
            displayed = null;
            browser.Navigate(site.Page("same").AbsoluteUri);
            AwaitWeb(() => displayed != null, "same preview navigation");
            Check(site.Seen["/same"], "test fixture established HTTP cookie inside the preview");
            var section = site.Page("same#lakeside");
            browser.Navigate(section.AbsoluteUri);
            AwaitWeb(() => displayed?.AbsoluteUri == section.AbsoluteUri, "track fragment navigation");

            // A second preview must not reuse the first view's cookies,
            // including while the first independent preview is still open.
            using (var second = new WebSession(root))
            {
                surface.Children.Add(second.View);
                Uri? next = null;
                second.Progress += (address, busy) => { if (!busy) next = address; };
                AwaitWeb(second.Open(site.Page("second"), false, true), "create independent WebView2");
                AwaitWeb(() => next != null, "second view completed");
                Check(!site.Seen["/second"] && second.View.CoreWebView2.Profile.ProfileName != browser.Profile.ProfileName,
                    "second InPrivate profile has no first-view cookies");
                second.Dispose();
                surface.Children.Remove(second.View);
            }
            displayed = null;
            bool cancelledTransfer = false;
            var timing = Stopwatch.StartNew();
            string completion = "pending", transfer = "pending";
            browser.NavigationCompleted += (_, e) => completion = $"{e.WebErrorStatus} at {timing.ElapsedMilliseconds} ms";
            browser.DownloadStarting += (_, e) =>
            {
                cancelledTransfer = e.Cancel && e.Handled;
                transfer = $"cancel={e.Cancel} handled={e.Handled} at {timing.ElapsedMilliseconds} ms";
            };
            browser.Navigate(site.Page("download").AbsoluteUri);
            AwaitWeb(() => failed != null, "cancel download with feedback");
            Console.WriteLine($"WebView2 transfer: {completion}, {transfer}, message={failed}");
            Check(cancelledTransfer && failed == Words.NoDownload && !browser.IsDefaultDownloadDialogOpen,
                "download suppressed and reported");
            using (var cancelled = new WebSession(root))
            {
                surface.Children.Add(cancelled.View);
                var loading = cancelled.Open(site.Page("cancelled"), false, false);
                cancelled.Dispose();
                AwaitWeb(loading, "cancel in-flight initialization");
                surface.Children.Remove(cancelled.View);
                Check(!site.Seen.ContainsKey("/cancelled"), "cancel before navigation");
            }
            CheckWebPanel(site, root);
            session.Dispose();
            surface.Children.Clear();
            AwaitWeb(() => exited, "release browser processes after last preview");
            Check(!Directory.EnumerateDirectories(root, "Preview*", SearchOption.AllDirectories).Any(),
                "temporary profile folders removed after browser shutdown");
        }
        finally
        {
            host.Close();
            if (!exited)
            {
                var timer = Stopwatch.StartNew();
                while (!exited && timer.ElapsedMilliseconds < 3500) { Pump(); Thread.Sleep(10); }
            }
            app.Shutdown();
        }
    }

    private static void CheckWebPanel(LocalPages site, string root)
    {
        using var io = new SerialWorker();
        string link = site.Page("display").AbsoluteUri;
        using var store = History.Demo([Text(link)]);
        Check(!store.Settings.LoadWebPages, "no automatic browsing by default");
        store.Settings.LoadWebPages = true;
        var panel = new MainWindow(store, io)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Top = -24000, Left = -24000,
            ShowActivated = false, ShowInTaskbar = false, Width = 366, Height = 416
        };
        panel.Show();
        try
        {
            AwaitWeb(() => panel.List.Items.Count == 1, "web history ready");
            panel.Detail((Row)panel.List.Items[0], false);
            Pump();
            var detail = (DetailPage)panel.Page.Content;
            detail.WebDataFolder = root;
            Check(panel.LoadWebPages && detail.Session == null && detail.Body.IsVisible && detail.WebTools.IsVisible &&
                !site.Seen.ContainsKey("/display"), "loopback needs manual consent even with automatic preview enabled");
            KeyDown(panel, Key.F4);
            AwaitWeb(() => detail.WebState.Text == "临时会话" || detail.WebError.IsVisible, "preview loaded on F4");
            Check(detail.WebCard.IsVisible && detail.WebCard.ActualHeight > 64 && !detail.Body.IsVisible &&
                detail.Session is { Muted: true } && detail.WebSound.IsVisible && !site.Seen["/display"],
                "render narrow WebView2 in a fresh session: " + detail.WebError.Text);
            foreach (var key in new[] { Key.C, Key.Enter, Key.Up, Key.Delete, Key.Space })
            {
                // Model WebView2's forwarded events while WPF still considers
                // the tool button focused. Returning true skips the window's
                // history actions; Handled must stay false for the page.
                var forwarded = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(panel), 0, key)
                {
                    RoutedEvent = Keyboard.PreviewKeyDownEvent, Source = detail.Session!.View
                };
                Check(!detail.Session.View.IsKeyboardFocusWithin && detail.HandleFindKey(forwarded) && !forwarded.Handled,
                    "native child owns forwarded " + key);
            }
            AwaitWeb(() => detail.WebTitle.IsVisible, "editable title exposed for matching loaded page");
            var opened = detail.Session;
            detail.WebTitle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Check(detail.WebInput.Text == "山海 · 本机预览" && detail.WebInput.ActualWidth > 85 &&
                !detail.WebActions.IsVisible && detail.WebCard.IsVisible, "proposed title next to the loaded page at minimum width");
            KeyDown(panel, Key.Escape);
            Check(!detail.WebNaming.IsVisible && detail.Session == opened && store.Items.Single().Title == "",
                "cancel title without closing or changing preview");
            detail.WebTitle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            detail.WebInput.Text = "湖畔手记 · 夏天";
            detail.SaveWebTitle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            AwaitWeb(() => !detail.WebNaming.IsVisible && detail.WebState.Text == "标题已保存", "commit custom page title");
            Check(store.Items.Single().Title == "湖畔手记 · 夏天" && store.Items.Single().Text == link &&
                detail.WebRow?.Clip.Title == "湖畔手记 · 夏天" && detail.Session == opened,
                "name saved without another request or replacing the address");
            detail.WebTitle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(detail.NamingNote.Text.Contains("湖畔手记"), "prior title visible before overwrite");
            detail.DiscardWebTitle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            detail.WebSound.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(detail.Session!.Muted == false && detail.AudioIcon.Kind == "Sound", "sound toggle");
            var next = site.Page("display2");
            detail.Session!.View.CoreWebView2.Navigate(next.AbsoluteUri);
            AwaitWeb(() => site.Seen.ContainsKey("/display2") && detail.WebState.Text == "临时会话" &&
                (detail.WebHost.ToolTip as TextBlock)?.Text == next.AbsoluteUri, "navigate within preview");
            Check(!detail.WebTitle.IsVisible, "never propose a title from another destination");
            Check(!site.Seen["/display2"] && detail.CurrentTarget == link && detail.Body.Text == link,
                "navigation never edits the saved URL");
            KeyDown(detail.Session.View, Key.F4);
            Pump();
            Check(detail.Session == null && !detail.WebSound.IsVisible && detail.Body.IsVisible &&
                detail.WebSurface.Content == null && detail.Body.Text == link, "return to original URL");
            detail.WebToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            AwaitWeb(() => detail.WebState.Text == "临时会话", "load again on click");
            Check(detail.Session!.Muted, "fresh previews do not inherit audio consent");
            detail.Session.View.CoreWebView2.Navigate(site.Page("download").AbsoluteUri);
            AwaitWeb(() => detail.WebError.IsVisible, "inline download refusal");
            Check(detail.Session == null && detail.Body.IsVisible && detail.WebError.Text.Contains("下载") &&
                detail.WebToggle.Content.ToString() == "重试", "preview failure preserves original and offers retry");
            KeyDown(panel, Key.F4);
            KeyDown(panel, Key.Escape);
            Pump();
            Check(panel.Page.Content == null && detail.Session == null && detail.WebSurface.Content == null,
                "cancel in-progress preview on close");
            CheckWebDatabase(panel, root, site);
        }
        finally { panel.Disconnect(); panel.Close(); }
    }

    private static void CheckWebDatabase(MainWindow panel, string root, LocalPages site)
    {
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var database = OffscreenDatabase(panel);
        database.Table.SelectedIndex = 0;
        Click(database.Eye);
        Pump();
        var detail = (DetailPage)database.PreviewContent.Content;
        detail.WebDataFolder = root;
        KeyDown(database, Key.F4);
        AwaitWeb(() => detail.WebTitle.IsVisible, "live web title in the database");
        var view = detail.Session;
        int before = site.Count("/display");
        Click(detail.WebTitle);
        detail.WebInput.Text = "数据库中保存的标题";
        Click(detail.SaveWebTitle);
        AwaitWeb(() => detail.WebState.Text == "标题已保存" && !database.Searching &&
            detail.WebRow?.Clip.Title == "数据库中保存的标题", "rebind database row after saving");
        Check(database.PreviewContent.Content == detail && detail.Session == view, "renaming keeps browser alive");
        Click(database.Pin);
        AwaitWeb(() => !database.Working && !database.Searching && detail.WebRow?.Clip.Pinned == true, "updated pin on live record");
        AwaitWeb(panel.ModifyLibrary(h => h.Add(Text("另一条内容"))), "unrelated copy");
        AwaitWeb(() => !database.Searching && database.Table.Items.Count == 2, "preserve selection on unrelated copy");
        Check(database.PreviewContent.Content == detail && detail.Session == view && site.Count("/display") == before,
            "pinning and unrelated updates do not reload the live page");
        database.Table.SelectedIndex = database.Table.SelectedIndex == 0 ? 1 : 0;
        Pump();
        Check(database.PreviewContent.Content != detail && detail.Session == null,
            "selecting another record ends the prior web session");
        database.Close();
        Pump();
    }

    // Loopback only. No external requests or browser profile are needed.
    private sealed class LocalPages : IDisposable
    {
        private readonly TcpListener server = new(IPAddress.Loopback, 0);
        private readonly Task serving;
        internal ConcurrentDictionary<string, bool> Seen { get; } = new();
        private readonly ConcurrentDictionary<string, int> requests = new();
        internal int Count(string path) => requests.TryGetValue(path, out int count) ? count : 0;
        internal Uri Page(string path) => new($"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/{path}");

        internal LocalPages()
        {
            server.Start();
            serving = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        var client = await server.AcceptTcpClientAsync();
                        _ = Task.Run(() => Serve(client));
                    }
                }
                catch (Exception e) when (e is SocketException or ObjectDisposedException or InvalidOperationException) { }
            });
        }

        private void Serve(TcpClient client)
        {
            using (client)
            try
            {
                client.ReceiveTimeout = 4000;
                using var stream = client.GetStream();
                using var input = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
                var line = input.ReadLine();
                if (line == null || !line.StartsWith("GET ")) return;
                string path = line.Split(' ')[1];
                bool cookie = false;
                for (int i = 0; i < 64 && input.ReadLine() is { Length: > 0 } field; i++)
                    if (field.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase) && field.Contains("oc_fixture=yes")) cookie = true;
                requests.AddOrUpdate(path, 1, (_, old) => old + 1);
                Seen[path] = cookie;
                var html = Encoding.UTF8.GetBytes("<!doctype html><meta charset=utf-8><title>山海 · 本机预览</title><h1>湖畔手记</h1>");
                var extra = path == "/download" ? "Content-Disposition: attachment; filename=cancel.txt\r\n" :
                    path == "/first" ? "Set-Cookie: oc_fixture=yes; Path=/; HttpOnly; SameSite=Strict\r\n" : "";
                var headers = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nConnection: close\r\nCache-Control: no-store\r\n" +
                    "Content-Type: text/html; charset=utf-8\r\n" + extra + $"Content-Length: {html.Length}\r\n\r\n");
                stream.Write(headers, 0, headers.Length);
                stream.Write(html, 0, html.Length);
            }
            catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException) { }
        }

        public void Dispose() { server.Stop(); serving.Wait(2000); }
    }
}
