using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static DatabaseWindow OffscreenDatabase(MainWindow panel)
    {
        var window = panel.GetDatabase("All");
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = window.Top = -24000;
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.Show();
        WaitFor(() => !window.Searching && window.Table.Items.Count > 0, "database loaded offscreen");
        return window;
    }

    private static void CheckDatabaseUi(MainWindow panel, History history, bool screenshots)
    {
        var window = OffscreenDatabase(panel);
        void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Render(string name)
        {
            Pump();
            window.UpdateLayout();
            if (!screenshots) return;
            var surface = window.Surface;
            var bitmap = new RenderTargetBitmap((int)surface.ActualWidth, (int)surface.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(surface);
            Directory.CreateDirectory(".build/previews");
            File.WriteAllBytes(".build/previews/" + name + ".png", Pictures.AsPng(bitmap));
        }
        int count = history.Items.Length;
        Check(window.Table.Items.Count == count && window.Totals.Text.Contains($"匹配 {count} 条") &&
            !window.Eye.IsEnabled && !window.Delete.IsEnabled, "database counts and initial toolbar");
        Render("database");
        Check(window.Table.Columns[2].SortDirection == System.ComponentModel.ListSortDirection.Descending, "default chronological header");
        var color = window.Table.Items.Cast<DatabaseRow>().Single(r => r.Clip.Kind == Kind.Color);
        window.Table.ScrollIntoView(color);
        Pump();
        var cell = window.Table.Columns[1].GetCellContent(color);
        Check(ChildBorder(cell)?.Background is SolidColorBrush { Color.R: 0x71, Color.G: 0x64, Color.B: 0xe8 },
            "database uses the actual color swatch");
        window.SetMode(SearchBy.Content);
        window.Search.Text = "无结果";
        window.Search.Text = "github edge";
        WaitFor(() => !window.Searching && window.Table.Items.Count == 1, "most recent search wins in database");
        window.Table.SelectedIndex = 0;
        long id = ((DatabaseRow)window.Table.SelectedItem).Id;
        Click(window.Eye);
        Render("database-preview");
        Check(window.PreviewContent.Content is DetailPage { CurrentTarget: "https://github.com/vibecodingworks/open-clipboard" },
            "preview inside database without changing main window");
        Check(window.Table.Columns[2].SortDirection == System.ComponentModel.ListSortDirection.Descending,
            "database sort indicator survives replacement search results");
        KeyDown(window, Key.Escape);
        Check(!window.Inspector.IsVisible && window.Search.Text == "github edge" && window.Table.SelectedIndex == 0, "close preview keeps focus context");
        window.SetMode(SearchBy.Number);
        window.Search.Text = "#" + id;
        WaitFor(() => !window.Searching && window.Table.Items.Count == 1, "exact database ID");
        window.SetScope("Image");
        WaitFor(() => !window.Searching && window.Table.Items.Count == 1, "scope clears previous ID query");
        window.Table.SelectedIndex = 0;
        Click(window.Eye);
        WaitFor(() => window.PreviewContent.Content is DetailPage { Picture.Source: BitmapSource { PixelWidth: 1280 } },
            "load original image only in preview");
        window.SetScope("All");
        WaitFor(() => !window.Searching && window.Table.Items.Count == count, "all database rows");
        window.Table.SelectedItems.Add(window.Table.Items[0]);
        window.Table.SelectedItems.Add(window.Table.Items[2]);
        Check(!window.Eye.IsEnabled && window.Delete.IsEnabled, "batch toolbar");
        Click(window.Delete);
        Check(window.Action.IsVisible && window.Dismiss.IsVisible && history.Items.Length == count, "database delete is guarded");
        window.Table.SelectedItems.Add(window.Table.Items[3]);
        Check(!window.Dismiss.IsVisible, "changing selection cancels database confirmation");
        Click(window.Delete);
        Theme.Apply("Dark");
        Render("database-dark");
        Click(window.Action);
        WaitFor(() => !window.Working && !window.Searching && window.Table.Items.Count == count - 3 &&
            history.Items.Length == count - 3 && panel.List.Items.Count == count - 3, "database deletion synchronizes main panel");
        Click(window.Action);
        WaitFor(() => !window.Working && !window.Searching && window.Table.Items.Count == count &&
            history.Items.Length == count && panel.List.Items.Count == count, "database undo synchronizes main panel");
        window.Width = 724;
        window.Height = 420;
        window.SetMode(SearchBy.Content);
        window.Search.Text = "missing item here";
        WaitFor(() => !window.Searching && window.Empty.IsVisible && window.Table.Items.Count == 0, "empty result state");
        Render("database-empty");
        Check(window.Search.ActualWidth > 130, "search fits minimum width");
        window.Close();
        Theme.Apply("Light");
    }

    private static Border? ChildBorder(DependencyObject node)
    {
        if (node is Border { Name: "Tile" } tile) return tile;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); ++i)
            if (ChildBorder(VisualTreeHelper.GetChild(node, i)) is Border border) return border;
        return null;
    }

    private static void CheckLargeDatabase(MainWindow panel, History history)
    {
        var data = OffscreenDatabase(panel);
        Pump();
        Check(data.Table.Items.Count == history.Items.Length && data.Table.ItemContainerGenerator.ContainerFromIndex(230) == null,
            "database virtualizes offscreen rows");
        data.Table.SelectedIndex = 1;
        data.Table.ScrollIntoView(data.Table.Items[230]);
        WaitFor(() => data.Table.ItemContainerGenerator.ContainerFromIndex(230) != null, "database scrolls across screens");
        data.Table.SelectedItems.Add(data.Table.Items[230]);
        Check(data.Table.SelectedItems.Count == 2, "database supports non-contiguous selection");
        data.Delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(data.Status.Text.Contains("删除 2 条"), "database shows whole offscreen selection");
        KeyDown(data, Key.Escape);
        Check(!data.Dismiss.IsVisible && data.Table.SelectedItems.Count == 2, "escape cancels only database delete");
        data.Close();
    }
}
