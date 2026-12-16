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
        bool demo = e.Args.Contains("--demo");
        show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\OpenClipboard.Windows.Activate", out bool first);
        if (!first)
        {
            if (demo) MessageBox.Show("请先从托盘退出 Open Clipboard，再打开示例空间。", "Open Clipboard");
            else if (!e.Args.Contains("--background")) show.Set();
            Shutdown();
            return;
        }

        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenClipboard", "Windows");
            worker = new SerialWorker();
            var samples = demo ? Examples.Demo(DateTime.Now) : null;
            history = await worker.Run(() => samples == null ? new History(path) : History.Demo(samples));
            Theme.Apply(history.Settings.Theme);
            var panel = new MainWindow(history, worker);
            MainWindow = panel;
            panel.Connect();
            activation = ThreadPool.RegisterWaitForSingleObject(show,
                (_, _) => Dispatcher.BeginInvoke(new Action(panel.Launch)), null, Timeout.Infinite, false);
            if (demo || !e.Args.Contains("--background")) panel.Launch();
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
