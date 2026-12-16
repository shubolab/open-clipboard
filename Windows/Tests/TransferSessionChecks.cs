using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckCoordinatedTransfers(string folder, SerialWorker io, bool screenshots)
    {
        Directory.CreateDirectory(folder);
        if (screenshots) Directory.CreateDirectory(".build/previews");
        using var store = History.Demo(Examples.Create(DateTime.Now));
        var panel = new MainWindow(store, io)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -22200, Top = -22200,
            ShowActivated = false, ShowInTaskbar = false, Width = 386, Height = 548
        };
        panel.Show();
        WaitFor(() => panel.List.Items.Count == 8, "coordinated transfer fixture");
        var db = OffscreenDatabase(panel);
        int picked = 0, applied = 0;
        const string title = "逐行导入文本";
        string path = Path.Combine(folder, "secret-filename.txt");
        File.WriteAllText(path, "海风\n新月\n海风\n", new UTF8Encoding(false));
        void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        bool Restored() => panel.Workspace.IsEnabled && db.Workspace.IsEnabled &&
            !panel.TransferProgress.IsVisible && !db.TransferProgress.IsVisible && db.Import.IsVisible && db.Export.IsVisible &&
            panel.TransferHost.Content == null && db.TransferHost.Content == null;
        TransferSheet TextImport() => new(title, path, "Text", token => panel.PrepareTextImport(path, store.Groups[0], token));
        void Submit(TransferSheet sheet)
        {
            WaitFor(() => sheet.Apply.IsVisible, "import reviewed");
            Click(sheet.Apply);
            Click(sheet.Apply);
        }

        var cancel = panel.RunTransfer(panel, title, () =>
        {
            Check(db.TransferStage.Text.Contains("选择文件") && !panel.StopFileTransfer().Result, "do not exit in a native picker");
            return null;
        });
        Pump();
        Check(cancel.IsCompleted && cancel.Result == null && Restored(), "canceling a file picker clears state");

        var prepare = new TaskCompletionSource<TransferPlan>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sheet = new TransferSheet(title, path, "Text", _ => prepare.Task);
        var active = panel.RunTransfer(panel, title, () => { ++picked; return sheet; });
        WaitFor(() => sheet.IsLoaded && db.TransferProgress.IsVisible, "database reflects pending operation");
        Check(!panel.Workspace.IsEnabled && !db.Import.IsVisible && !db.Export.IsVisible && db.TransferStage.Text.Contains("正在检查") &&
            !db.TransferStage.Text.Contains("secret"), "report progress without revealing paths");
        var duplicate = panel.RunTransfer(db, "其他操作", () => { ++picked; return null; });
        Check(duplicate.IsCompleted && duplicate.Result == null && picked == 1, "second command never opens its picker");
        db.Search.Text = "#" + store.Items[0].Id;
        WaitFor(() => !db.Searching && db.Table.Items.Count == 1, "database can search during a read in another window");
        Check(db.TransferStage.Text.Contains("正在检查") && db.Totals.Text.Contains("匹配 1 条"), "query callbacks preserve progress");
        db.Close();
        db = OffscreenDatabase(panel);
        db.Width = db.MinWidth;
        Pump();
        Check(db.TransferStage.Text.Contains("正在检查") && !db.Import.IsVisible, "rebuilt observer knows the ongoing operation");
        var committing = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken live = default;
        prepare.SetResult(new TransferPlan("导入 2 条", "等待确认", "选择导入或取消", "确认导入",
            token => { ++applied; live = token; return committing.Task; }));
        WaitFor(() => db.TransferStage.Text.Contains("等待确认"), "distinguish checking from awaiting approval");
        Submit(sheet);
        Pump();
        Check(db.TransferStage.Text.Contains("正在处理") && !active.IsCompleted && applied == 1, "single commit while processing");
        if (screenshots)
        {
            var ui = db.Surface;
            var bitmap = new RenderTargetBitmap((int)ui.ActualWidth, (int)ui.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(ui);
            File.WriteAllBytes(".build/previews/transfer-database.png", Pictures.AsPng(bitmap));
        }
        var stop = panel.StopFileTransfer();
        Check(live.IsCancellationRequested && db.TransferStage.Text.Contains("正在取消") && !stop.IsCompleted,
            "exit requests cancellation and waits for the writer");
        committing.SetCanceled();
        WaitFor(() => stop.IsCompleted && stop.Result && active.IsCompleted && Restored(), "cleanup before shutdown can proceed");
        Check(active.Result == null && store.Items.Length == 8, "cancelled worker left history unchanged");

        var faulty = new TransferSheet("读取归档", path, "Shield", _ => throw new InvalidDataException("归档不完整"));
        active = panel.RunTransfer(db, "读取归档", () => faulty);
        WaitFor(() => panel.TransferStage.Text.Contains("操作未完成"), "failed transfer belongs to original database window");
        Check(faulty.Detail.Text == "归档不完整" && !faulty.Apply.IsVisible && panel.Workspace.IsEnabled && !db.Workspace.IsEnabled,
            "show a recoverable error in the right parent");
        db.Close();
        WaitFor(() => active.IsCompleted && Restored(), "closing the owner cancels its sheet first");
        Check(db.IsVisible && panel.IsVisible, "neither window is lost after canceling the failure");

        sheet = TextImport();
        active = panel.RunTransfer(db, title, () => sheet);
        WaitFor(() => panel.TransferStage.Text.Contains("等待确认"), "first real text import");
        panel.Search.Text = "湖畔";
        RenderExample(panel, "transfer-history", screenshots);
        Check(panel.TransferProgress.IsVisible && !panel.TransferStage.Text.Contains("secret") &&
            panel.Search.Text == "湖畔" && panel.List.Items.Count == 1, "progress remains independent of the history query");
        db.WindowState = WindowState.Minimized;
        Pump();
        Click(panel.TransferProgress);
        WaitFor(() => db.WindowState == WindowState.Normal && db.TransferHost.Content == sheet, "restore minimized transfer owner");
        Submit(sheet);
        WaitFor(() => active.IsCompleted && Restored() && store.Items.Length == 10, "import committed once");
        Check(active.Result == new ImportCounts(2, 0).ToString() && panel.Search.Text == "湖畔", "actual new and merged counts");
        sheet = TextImport();
        active = panel.RunTransfer(panel, title, () => sheet);
        Submit(sheet);
        WaitFor(() => active.IsCompleted && Restored(), "same data imported again");
        Check(active.Result == "已导入 2 条 · 新增 0 条，合并 2 条" && store.Items.Length == 10, "merge count excludes duplicate input lines");
        db.Close();
        panel.Hide();
        panel.Disconnect();
        panel.Close();
    }
}
