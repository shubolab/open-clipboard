using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckGridResize(SerialWorker worker)
    {
        using var store = History.Demo(Enumerable.Range(0, 240).Select(i => Text("缩放图片卡片 " + i)));
        var panel = new MainWindow(store, worker)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -21700, Top = -21500,
            ShowActivated = false, ShowInTaskbar = false, Width = 1140, Height = 758
        };
        panel.Show();
        WaitFor(() => panel.List.Items.Count == 240, "initial tile results");
        panel.SwitchView(ViewMode.Grid);
        WaitFor(() => panel.List.IsHitTestVisible && panel.List.Items.Count == 240, "grid results");
        Pump();
        var scroll = (ScrollViewer)panel.List.Template.FindName("ListScroll", panel.List);
        double Y(int i) => panel.List.ItemContainerGenerator.ContainerFromIndex(i) is ListBoxItem cell
            ? cell.TranslatePoint(new Point(), panel.List).Y : double.NegativeInfinity;
        bool Visible(int i) => Y(i) >= -1 && Y(i) + TilePanel.RowHeight <= panel.List.ActualHeight + 1;
        void Size(double w, double h)
        {
            panel.Width = w;
            panel.Height = h;
            Pump();
        }
        void Range(int start, int end)
        {
            panel.List.SelectedIndex = start;
            panel.MoveSelection(0, false);
            panel.MoveSelection(end - start, true);
            Pump();
            Check(Visible(end) && panel.List.SelectedItems.Count == Math.Abs(end - start) + 1,
                $"grid lead {end} initially visible at {Y(end)}, actual lead {panel.List.SelectionLead}, count {panel.List.SelectedItems.Count}, scroll {scroll.VerticalOffset} / {scroll.ExtentHeight}, first {panel.List.SelectedIndex}, start Y {Y(start)}");
        }
        Range(73, 104);
        double y = Y(104);
        Size(410, 758);
        Check(Visible(104) && Math.Abs(Y(104) - y) <= 1, $"retain forward lead when narrowing, {y} to {Y(104)}");
        Size(410, 435);
        Check(Visible(104), $"retain forward lead after height shrink, got {Y(104)}");
        panel.MoveSelection(-1, true);
        Check(panel.List.SelectedItems.Count == 31, "selection continues from forward end");
        Size(1140, 758);
        Range(145, 114);
        Size(436, 528);
        Check(Visible(114), "reverse lead across width and height change");
        panel.MoveSelection(1, true);
        Check(panel.List.SelectedItems.Count == 31, "selection continues from reverse end");

        panel.List.SelectedIndex = 87;
        scroll.ScrollToVerticalOffset(43 * TilePanel.RowHeight + 57);
        Pump();
        y = Y(87);
        Check(y < 0 && y > -TilePanel.RowHeight, "selected row clipped at top");
        Size(805, 528);
        Check(Math.Abs(Y(87) - y) <= 1, "retain partially visible card at same vertical position");
        scroll.ScrollToVerticalOffset(11 * TilePanel.RowHeight + 24);
        Pump();
        y = Y(44);
        Size(436, 528);
        Check(Math.Abs(Y(44) - y) <= 1 && !Visible(87), "offscreen selection cannot pull viewport away");
        Check(panel.List.ItemContainerGenerator.ContainerFromIndex(210) == null, "resizing remains virtualized");
        long far = ((Row)panel.List.Items[209]).Clip.Id;
        panel.Search.Text = "缩放图片卡片 239";
        WaitFor(() => panel.List.Items.Count == 1 && panel.List.IsHitTestVisible, "one-row extent");
        panel.Search.Clear();
        panel.Refresh(far);
        WaitFor(() => panel.List.SelectedIndex == 209 && Visible(209), "restore past a newly expanded extent");
        panel.Hide();
        panel.Disconnect();
        panel.Close();
    }
}
