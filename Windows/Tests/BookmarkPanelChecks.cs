using System;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckSingleLink(SerialWorker io, bool screenshots)
    {
        const string target = "https://guide.example.org/album/2026?season=summer#lakeside";
        using var store = History.Demo([LinkFixture("湖畔手记 · 初夏篇", $"<a href='{target}'>湖畔手记 · 初夏篇</a>")]);
        var panel = new MainWindow(store, io)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Top = -24000, Left = -24000,
            ShowActivated = false, ShowInTaskbar = false, Width = 436, Height = 620
        };
        panel.Show();
        WaitFor(() => panel.List.Items.Count == 1, "single link history loaded");
        panel.Detail((Row)panel.List.Items[0], false);
        Pump();
        var detail = (DetailPage)panel.Page.Content;
        Check(!panel.LoadWebPages && detail.Body.IsVisible && detail.WebTools.IsVisible && detail.WebHost.Text == "guide.example.org" &&
            !detail.WebCard.IsVisible && detail.Body.Text.Contains(target) && detail.Body.Text.Contains("湖畔手记") && detail.Session == null,
            "single link presents actual host and unshortened URL before any network contact");
        RenderExample(panel, "web-preview", screenshots);
        Theme.Apply("Dark");
        panel.Width = 366;
        panel.Height = 416;
        detail.OpenFind();
        detail.FindBox.Text = "lakeside";
        WaitFor(() => detail.Body.SelectedText == "lakeside", "offline search within the displayed URL");
        RenderExample(panel, "web-small", screenshots);
        Check(detail.WebHost.ActualWidth > 110 && detail.Body.ActualHeight > 48 && detail.BrowserMenu.ActualWidth > 20,
            "offline link still searchable at minimum height");
        Theme.Apply("Light");
        panel.Disconnect();
        panel.Close();
    }

    private static void CheckBookmarkPanel(SerialWorker io, bool screenshots)
    {
        CheckSingleLink(io, screenshots);
        string[] names = ["山水画册 · 初夏篇", "湖畔手记 · 远山与白鹭", "沿湖摄影路线", "日落时分的栈道", "旅行装备清单", "返程列车时刻"];
        string[] urls = ["album", "notes", "route", "pier", "pack", "train"];
        var entry = LinkFixture(string.Join("\r\n", names), string.Join("<br>", names.Select((name, index) =>
            $"<a href='https://guide.example.org/{urls[index]}' title='{(index == 2 ? "从芦苇荡出发，沿湖步行约四十分钟" : "")}'>{name}</a>")));
        using var store = History.Demo([entry]);
        var item = store.Items.Single();
        Check(TextOutput.Format([item], OutputFormat.WebAddresses) ==
            string.Join("\r\n", urls.Select(p => "https://guide.example.org/" + p)), "copy every URL in browser order");
        Check(TextOutput.Format([item], OutputFormat.WebTitles).StartsWith("山水画册 · 初夏篇\r\nhttps://guide.example.org/album\r\n湖畔"),
            "title and address output preserves both lines");
        var panel = new MainWindow(store, io)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Top = -24000, Left = -24000,
            ShowActivated = false, ShowInTaskbar = false, Width = 436, Height = 706
        };
        panel.Show();
        WaitFor(() => panel.List.Items.Count == 1, "bookmark list loaded");
        panel.Search.Text = "路线";
        var row = (Row)panel.List.SelectedItem;
        Check(row.Caption.Contains("沿湖摄影路线") && row.Caption.Contains("/route") && row.Meta.Contains("6 个链接"),
            "history caption pairs actual URL with matched title");
        panel.Detail(row, false);
        Pump();
        var detail = (DetailPage)panel.Page.Content;
        Check(!detail.WebTools.IsVisible && detail.Session == null, "URL groups remain offline");
        var links = detail.Overview!.Links;
        Check(links.Items.Count == 6 && links.SelectedIndex == 2 && detail.CurrentTarget!.EndsWith("/route") &&
            detail.Body.SelectedText == "路线" && detail.ResourceName.Text == "guide.example.org", "land on matching card with visible host");
        Check(detail.Body.Text.Contains("芦苇荡") && detail.Body.Text.EndsWith("/route"),
            "group description and complete URL are visible beside the selected title");
        RenderExample(panel, "bookmark-group", screenshots);
        CheckTargetRows(detail.Overview, "bookmark addresses");
        detail.ChooseTarget(open: true);
        Pump();
        var picker = detail.Picker!;
        Check(picker.Index == 2 && picker.Choose.Content.ToString() == "打开链接", "open chooser starts on best title");
        picker.Query.Text = "芦苇 route";
        Check(picker.Index == 2 && picker.List.Links.Items.Count == 1 &&
            ((TargetRow)picker.List.Links.Items[0]).Name.Contains("芦苇"), "description hits are visible in the chooser");
        picker.Query.Text = "白鹭 notes";
        Check(picker.Index == 1 && picker.List.Links.Items.Count == 1, "combine title and URL filters");
        KeyDown(panel, Key.Escape);
        Check(detail.Picker == null && detail.CurrentTarget!.EndsWith("/route"), "escape leaves the original URL in place");
        KeyDown(panel, Key.Right);
        Check(links.SelectedIndex == 3 && detail.Body.Text.EndsWith("/pier"), "paging highlights associated title");
        links.SelectedIndex = 0;
        Check(detail.CurrentTarget!.EndsWith("/album") && detail.Body.Text.StartsWith(names[0]), "select without launching browser");
        detail.OpenFind();
        detail.FindBox.Text = "清单";
        WaitFor(() => links.SelectedIndex == 4 && detail.Body.SelectedText == "清单", "preview find matches titles across group");
        Theme.Apply("Dark");
        panel.Width = 366;
        panel.Height = 416;
        detail.FindBox.Text = "芦苇";
        WaitFor(() => links.SelectedIndex == 2 && detail.Body.SelectedText == "芦苇", "find a description at minimum size");
        Pump();
        Check(detail.Body.GetLastVisibleLineIndex() >= 2 && (string)detail.Body.ToolTip == detail.CurrentTarget &&
            detail.CurrentTarget!.EndsWith("/route"), "three lines and current address tooltip at minimum size");
        RenderExample(panel, "bookmark-description", screenshots);
        detail.FindBox.Text = "清单";
        WaitFor(() => links.SelectedIndex == 4 && detail.Body.SelectedText == "清单", "restore active title after description");
        Check((string)detail.Body.ToolTip == detail.CurrentTarget, "small group tooltip tracks switched target");
        RenderExample(panel, "bookmark-small", screenshots);
        Check(links.ActualHeight > 52 && detail.Body.IsVisible, "minimum window still displays selectable group");
        bool VisibleSelection()
        {
            if (links.ItemContainerGenerator.ContainerFromIndex(4) is not FrameworkElement row) return false;
            double y = row.TranslatePoint(new Point(0, 0), links).Y;
            return y >= -1 && y + row.ActualHeight <= links.ActualHeight + 1;
        }
        WaitFor(VisibleSelection, "selected URL stays on screen after shrinking and revealing the search field");
        var detached = new PinnedPreview(panel, row, detail) { Left = -24000, Top = -24000,
            ShowInTaskbar = false, ShowActivated = false, Width = 366, Height = 438 };
        detached.Show();
        Pump();
        Check(detached.Detail.Overview?.Links.SelectedIndex == 4 && detached.Detail.CurrentTarget!.EndsWith("/pack"),
            "independent preview preserves title match");
        detached.Detail.Flip(1);
        Check(links.SelectedIndex == 4 && detached.Detail.CurrentTarget!.EndsWith("/train"), "independent navigation");
        detached.Close();
        Theme.Apply("Light");
        panel.Disconnect();
        panel.Close();
    }
}
