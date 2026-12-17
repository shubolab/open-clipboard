using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckLongPanel(SerialWorker worker, bool screenshots)
    {
        const string line = "沿湖记录  ·  清晨五点，白鹭越过堤岸。湖对面的旧码头刚刚亮灯，渔船正向芦苇荡转弯。\r\n";
        const string lead = "出发前 · 准备清单\r\n";
        const string tail = "\r\n抵达  ·  北岸\r\n\r\n把车停在 Café４２ 门口，过桥后左转。🌿\r\n";
        string text = lead + string.Concat(Enumerable.Repeat(line, 18000)) + tail;
        var item = Clip.FromPlainText(text, "notepad");
        using var history = History.Demo([new Entry(item)]);
        var host = new MainWindow(history, worker)
        {
            Left = -24000, Top = -24000, Width = 466, Height = 654, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false
        };
        host.AttachClipboard(false);
        host.Show();
        WaitFor(() => host.List.Items.Count == 1 && host.List.IsHitTestVisible, "long history row");
        host.Search.Text = "cafe42";
        WaitFor(() => host.List.Items.Count == 1 && host.List.IsHitTestVisible &&
            ((Row)host.List.Items[0]).Caption.Contains("Café４２"), "find final accented token");
        var row = (Row)host.List.Items[0];
        host.Detail(row, false);
        var page = (DetailPage)host.Page.Content;
        WaitFor(() => page.Body.SelectedText == "Café４２", "open at original hit in final section");
        Check(!page.LastPage.IsEnabled && page.Paged && !page.HasManualSelection, "auto hit allows full clip paste");
        if (screenshots) Directory.CreateDirectory(".build/previews");
        RenderExample(host, "long-capture", screenshots);
        KeyDown(host, Key.Left);
        string before = page.Position.Text;
        Check(page.LastPage.IsEnabled && page.Body.SelectionLength == 0, "move to previous section");
        page.Jump(false);
        page.Flip(-1);
        string manual = page.Position.Text;
        Check(manual != before, "manual navigation after request");
        page.OpenFind();
        page.FindBox.Text = "出发前";
        WaitFor(() => page.Body.SelectedText == "出发前" && !page.FirstPage.IsEnabled, "new local search wins");
        page.FindBox.Text = "北岸";
        WaitFor(() => page.Body.SelectedText == "北岸" && !page.LastPage.IsEnabled, "search across all segments");
        page.Body.Select(2, 3);
        Check(page.HasManualSelection, "manually selected part stays independent of whole record");
        host.ShowHistory();
        host.Hide();
        host.Disconnect();
        host.Close();
        Pump();
    }
}
