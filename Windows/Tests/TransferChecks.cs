using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckTransfer(MainWindow panel, Action<string> render)
    {
        int applied = 0;
        var plan = new TransferPlan("导入 3 条到「路线草稿」",
            "预计新增 2 条，合并已有内容 1 条。\n已忽略空行和 1 个重复行。",
            "按原文顺序导入。已有内容会更新时间并保留标题和原分组。",
            "确认导入", _ => { applied++; return Task.FromResult("已导入"); });
        TransferSheet Create() => new("逐行导入文本", "示例清单.txt", "Text", _ => Task.FromResult(plan));
        var sheet = Create();
        var operation = MainWindow.Present(panel.Workspace, panel.TransferHost, sheet);
        WaitFor(() => sheet.Apply.IsVisible, "show import preview");
        Check(!panel.Workspace.IsEnabled && sheet.Cancel.IsEnabled, "block background controls while confirming");
        render("lines");
        KeyDown(panel, Key.Escape);
        WaitFor(() => operation.IsCompleted && panel.Workspace.IsEnabled, "escape cancels only the transfer");
        Check(operation.Result == null && applied == 0 && panel.IsVisible && panel.List.Items.Count == 8, "cancel keeps original panel and data");
        sheet = Create();
        operation = MainWindow.Present(panel.Workspace, panel.TransferHost, sheet);
        WaitFor(() => sheet.Apply.IsVisible, "open transfer again");
        sheet.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        sheet.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => operation.IsCompleted && panel.Workspace.IsEnabled, "finish transfer");
        Check(operation.Result == "已导入" && applied == 1, "apply just once");
        var slow = new TaskCompletionSource<TransferPlan>();
        sheet = new TransferSheet("后台读取", "示例清单.txt", "Save", _ => slow.Task);
        operation = MainWindow.Present(panel.Workspace, panel.TransferHost, sheet);
        WaitFor(() => sheet.IsLoaded, "begin slow transfer");
        sheet.Cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        slow.SetResult(plan);
        WaitFor(() => operation.IsCompleted && panel.Workspace.IsEnabled, "ignore stale preview after cancellation");
        Check(operation.Result == null && applied == 1 && panel.TransferHost.Content == null, "no stale commit");
    }
}
