using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class App : Application
{
    private EventWaitHandle? show;
    private RegisteredWaitHandle? activation;
    private SerialWorker? worker;
    private History? history;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\OpenClipboard.Windows.Activate", out bool first);
        if (!first)
        {
            show.Set();
            Shutdown();
            return;
        }

        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenClipboard", "Windows");
            worker = new SerialWorker();
            history = await worker.Run(() => new History(path));
            Theme.Apply(history.Settings.Theme);
            var panel = new MainWindow(history, worker);
            MainWindow = panel;
            panel.Connect();
            activation = ThreadPool.RegisterWaitForSingleObject(show,
                (_, _) => Dispatcher.BeginInvoke(new Action(() => panel.Open())), null, Timeout.Infinite, false);
            if (!e.Args.Contains("--background")) panel.Open();
        }
        catch (Exception error)
        {
            MessageBox.Show("启动失败。请检查本地数据目录或剪贴板是否可用。\n\n" + error.GetBaseException().Message,
                "Open Clipboard", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        activation?.Unregister(null);
        show?.Dispose();
        if (MainWindow is MainWindow panel) panel.Disconnect();
        worker?.Run(() => { history?.Dispose(); return true; });
        worker?.Dispose();
        base.OnExit(e);
    }
}
