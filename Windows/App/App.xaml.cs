using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class App : Application
{
    private EventWaitHandle? show;
    private LinkChannel? links;
    private CaptureControl? controls;
    private RegisteredWaitHandle? activation;
    private SerialWorker? worker;
    private History? history;
    private RunMarker? run;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (CaptureControl.TryParse(e.Args, out var request, out bool sample))
        {
            // A control request never reserves the app slot or opens a history.
            Shutdown((int)await CaptureControl.Send(request, sample));
            return;
        }
        if (e.Args.Length == 1 && e.Args[0] == "--pdf-page") { Shutdown(PdfWorker.Run()); return; }
        if (e.Args.Length == 1 && e.Args[0] == "--tiff-page") { Shutdown(TiffWorker.Run()); return; }
        if (e.Args.Length == 1 && e.Args[0] == "--tiff-images") { Shutdown(TiffWorker.Run(all: true)); return; }
        if (e.Args.Length == 1 && e.Args[0] == "--svg-image") { Shutdown(SvgWorker.Run()); return; }
        var link = ClipLink.FromArguments(e.Args);
        if (e.Args.Contains("--open-link") && link == null) { Shutdown(2); return; }
        bool demo = e.Args.Contains("--demo");
        show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\OpenClipboard.Windows.Activate", out bool first);
        if (link != null && (!first || link.Demo))
        {
            if (first || !LinkChannel.Send(link))
                MessageBox.Show(link.Demo ? Words.DemoNotOpen : Words.LinkDeliveryFailed,
                    "Open Clipboard", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }
        if (!first)
        {
            if (demo) MessageBox.Show(Words.ExitBeforeDemo, "Open Clipboard");
            else if (!e.Args.Contains("--background")) show.Set();
            Shutdown();
            return;
        }

        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenClipboard", "Windows");
            // Reserve the activation slot before opening the store so a
            // second launch during startup never selects an unrelated item.
            try { links = new LinkChannel(demo); }
            catch (Exception fault) when (fault is IOException or UnauthorizedAccessException)
            { /* Local search remains usable if IPC is unavailable. */ }
            worker = new SerialWorker();
            if (demo) Words.Configure(e.Args.Contains("--lang=en") ? UiLanguage.English :
                e.Args.Contains("--lang=zh") ? UiLanguage.Chinese : UiLanguage.System);
            var samples = demo ? Examples.Demo(DateTime.Now) : null;
            history = samples == null
                ? await OpenHistory(path, worker, link == null && !e.Args.Contains("--background"), ConfirmRecovery)
                : await worker.Run(() => History.Demo(samples));
            if (history == null) { Shutdown(1); return; }
            if (!demo) Words.Configure(history.Settings.Language);
            Theme.Apply(history.Settings.Theme);
            if (!demo && link == null && !history.Settings.OfferRestart && !history.Settings.SkipRestartSuggestions)
                run = await worker.Run(() => RunMarker.Begin(path));
            var panel = new MainWindow(history, worker, login: demo ? null : LoginStartup.Installed(),
                restart: demo ? null : new RestartRegistration(), interrupted: run?.Interrupted == true);
            MainWindow = panel;
            panel.Connect();
            try
            {
                controls = new CaptureControl(demo, command =>
                {
                    var timer = System.Diagnostics.Stopwatch.StartNew();
                    return Dispatcher.InvokeAsync(async () => timer.ElapsedMilliseconds > 4000
                        ? CaptureReply.Failed : await panel.CaptureRequest(command)).Task.Unwrap();
                });
            }
            catch (Exception fault) when (fault is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            { /* Tray controls remain available without the local command channel. */ }
            activation = ThreadPool.RegisterWaitForSingleObject(show,
                (_, _) => Dispatcher.BeginInvoke(new Action(panel.Launch)), null, Timeout.Infinite, false);
            if (link != null) panel.OpenLink(link);
            else if (demo || !e.Args.Contains("--background")) panel.Launch();
            links?.Listen(next => Dispatcher.BeginInvoke(new Action(() => panel.OpenLink(next))));
        }
        catch (Exception error)
        {
            MessageBox.Show(Words.StartupFailed + error.GetBaseException().Message,
                "Open Clipboard", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static bool ConfirmRecovery(DamagedHistory failure)
    {
        Theme.Apply("System");
        return new RecoveryWindow(failure).ShowDialog() == true;
    }

    internal static async Task<History?> OpenHistory(string path, SerialWorker worker, bool interactive,
        Func<DamagedHistory, bool> confirm)
    {
        try { return await worker.Run(() => new History(path)); }
        catch (DamagedHistory failure)
        {
            if (!interactive || !confirm(failure)) return null;
            return await worker.Run(failure.StartFresh);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        activation?.Unregister(null);
        controls?.Dispose();
        links?.Dispose();
        if (MainWindow is MainWindow panel) panel.Disconnect();
        worker?.Run(() => { history?.Dispose(); return true; });
        worker?.Dispose();
        using (run) run?.Complete();
        show?.Dispose();
        base.OnExit(e);
    }
}
