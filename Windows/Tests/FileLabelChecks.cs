using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void RenderExample(MainWindow panel, string name, bool screenshots)
    {
        Pump();
        panel.UpdateLayout();
        if (!screenshots) return;
        var ui = panel.Surface;
        var bitmap = new RenderTargetBitmap((int)ui.ActualWidth, (int)ui.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(ui);
        File.WriteAllBytes(".build/previews/" + name + ".png", Pictures.AsPng(bitmap));
    }

    private static void CheckFileLabels(SerialWorker io, bool screenshots)
    {
        const string folder = @"E:\归档\内容策划与选题\自然地理\环湖旅行拍摄计划\十二月专题\第二周\湖畔旅拍\精修\冬日午后";
        string file = folder + @"\千岛湖 · 湖畔日落.jpg";
        const string second = @"D:\旅途\山间相册\湖畔\千岛湖 · 湖畔日落.jpg";
        string[] list = [@"D:\选片\冬日午后\相片.png", file, second];
        var targets = new TargetList(Clip.FromFiles(list, "explorer"), ["湖畔", "冬日午后"]);
        Check(targets.Best == 1 && targets.Folder == folder && targets.Path == file, "count path matches before name hits");
        Check(TargetList.Parent(@"C:\计划.docx", "计划.docx") == @"C:\" &&
            TargetList.Parent("/summer", "summer") == "/" && TargetList.Parent(@"C:\相册\", "相册") == @"C:\",
            "parent paths retain their root separator");
        Check(FileLabel.Trim(folder, [], 15, true).EndsWith(@"湖畔旅拍\精修\冬日午后") &&
            FileLabel.Trim(folder, ["内容策划"], 15, true).Contains("内容策划"),
            "prefer folder tail unless a search term is earlier");
        Check(FileLabel.Trim("一二三四五六七八九十.png", [], 8, false) == "一二三四….png", "extension survives clipping");
        Check(FileLabel.Trim("假期日程（适用于活跃用户）.pdf", [], 9, false) == "假期日程….pdf",
            "avoid dangling punctuation");
        Check(FileLabel.Trim(folder, [], 14, true).StartsWith(@"…\"), "prefer a path component boundary");
        Check(new Row(Clip.FromFiles(list, "explorer").With(title: "一份自定义标题"), [], DateTime.Now)
            .CardInfo.StartsWith("3 个文件"), "keep count ahead of custom title");
        var emoji = string.Concat(Enumerable.Repeat("🌱🎯", 50));
        for (int i = 1; i <= 20; i++)
        {
            string sample = FileLabel.Trim(emoji, [], i, i % 3 == 0);
            Check(System.Text.Encoding.Unicode.GetString(System.Text.Encoding.Unicode.GetBytes(sample)) == sample,
                "avoid isolated surrogates at either edge");
        }
        Entry Files(params string[] paths) => new(Clip.FromFiles(paths, "explorer"));
        using var store = History.Demo([
            Files(file), Files(second), Files(@"D:\项目\湖畔\活动策划\湖畔露营与户外活动日程表和行前注意事项（含地点、时间与交通）.xlsx"),
            Files(list), Files(@"C:\湖畔手记.md")
        ]);
        store.Rename(store.Items.Single(c => c.Text == file).Id, "冬季摄影选片");
        var panel = new MainWindow(store, io)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -24000, Top = -24000,
            Width = 446, Height = 650, ShowActivated = false, ShowInTaskbar = false
        };
        panel.Show();
        WaitFor(() => panel.List.Items.Count == 5, "file label examples");
        CaptionBlock Caption(string path)
        {
            var item = panel.List.Items.Cast<Row>().Single(r => r.Clip.Text == path);
            var card = (ListBoxItem)panel.List.ItemContainerGenerator.ContainerFromItem(item);
            return (CaptionBlock)card.Template.FindName("Caption", card);
        }
        panel.Search.Text = "湖畔";
        RenderExample(panel, "file-cards", screenshots);
        var label = Caption(file);
        Check(label.Text.Contains("湖畔日落.jpg") && label.Text.EndsWith("冬日午后") &&
            label.Inlines.OfType<LineBreak>().Count() == 1 && (label.ToolTip as TextBlock)?.Text == file,
            "filename and parent occupy separate lines with a full tooltip");
        Check(label.Inlines.OfType<Run>().Count(run => run.Background != null) == 2,
            "highlight matches in both lines");
        panel.Width = 366;
        panel.Search.Text = "内容策划";
        RenderExample(panel, "file-cards-narrow", screenshots);
        Check(Caption(file).Text.Contains("内容策划") && !Caption(file).Text.Contains("冬日午后"),
            "resize at minimum width keeps directory match visible");
        panel.Search.Text = "湖畔";
        panel.SwitchView(ViewMode.Compact);
        RenderExample(panel, "file-cards-compact", screenshots);
        Check(Caption(file).Text == "千岛湖 · 湖畔日落.jpg", "compact card gives filename priority over a custom title");
        panel.Width = 446;
        panel.SwitchView(ViewMode.Grid);
        RenderExample(panel, "file-cards-grid", screenshots);
        Check(Caption(file).Text.Contains("湖畔日落.jpg") && (Caption(file).ToolTip as TextBlock)?.Text == file,
            "grid retains filename and full path");
        panel.SwitchView(ViewMode.Rich);
        panel.Search.Text = "湖畔 冬日";
        RenderExample(panel, "file-cards-rich", screenshots);
        Check(Caption(file).Text.Contains("湖畔日落.jpg") && Caption(file).Text.EndsWith("冬日午后"),
            "switching back remeasures path with simultaneous name and parent matches");
        panel.Disconnect();
        panel.Close();
    }
}
