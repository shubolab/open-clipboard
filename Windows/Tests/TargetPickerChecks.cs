using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using OpenClipboard.Core;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static IEnumerable<TargetCaption> Captions(DependencyObject root)
    {
        if (root is TargetCaption caption) yield return caption;
        else
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); ++i)
                foreach (var child in Captions(VisualTreeHelper.GetChild(root, i))) yield return child;
    }

    private static void CheckTargetRows(TargetPane pane, string label)
    {
        var fields = Captions(pane).Where(c => c.IsVisible && c.DataContext is TargetRow).ToArray();
        static string Shown(TargetCaption c) => string.Concat(c.Inlines.OfType<Run>().Select(run => run.Text));
        Check(fields.Any(c => c.Subtitle) && fields.Any(c => !c.Subtitle) &&
            fields.All(c => c.DataContext is TargetRow data && Shown(c) == (c.Subtitle ? data.Address : data.Name)),
            "actual two-line rendered text for " + label);
    }

    private static void CheckTargetPicker(MainWindow panel, Action<string> render)
    {
        string[] topics = ["晨雾中的木桥", "山脚下的村落", "旧码头日落", "沿湖骑行", "山间小径", "湖畔手记", "观鸟点", "山顶全景"];
        var paths = Enumerable.Range(1, 10000)
            .Select(i => $@"D:\旅行相册\云南\大理\第 {(i - 1) / 80 + 1:D2} 天\{topics[i % topics.Length]} · {i:D5}.png").ToArray();
        var row = new Row(Clip.FromFiles(paths, "explorer"), ["大理", "04050"], DateTime.Now);
        panel.Detail(row, false);
        Pump();
        var detail = (DetailPage)panel.Page.Content;
        Check(detail.CurrentTarget == paths[4049], "start on top-ranked file");
        detail.PageChoice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
        var picker = detail.Picker!;
        Check(picker.Index == 4049 && picker.Position.Text == "81 / 200" && picker.List.Links.Items.Count == 50,
            "open on matched page and retain source position");
        KeyDown(panel, Key.Down);
        Check(picker.Index == 4050 && picker.Position.Text == "82 / 200" && detail.CurrentTarget == paths[4049],
            "cross a boundary without changing the underlying file");
        KeyDown(panel, Key.PageDown);
        Check(picker.Index == 4100 && picker.Position.Text == "83 / 200", "keyboard page movement");
        KeyDown(panel, Key.PageUp);
        Pump();
        render("file-chooser");
        CheckTargetRows(picker.List, "paged files");
        picker.Last.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(picker.Index == 9999 && !picker.Last.IsEnabled && !picker.Next.IsEnabled, "jump to end");
        picker.First.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(picker.Index == 0 && !picker.First.IsEnabled && !picker.Previous.IsEnabled, "jump to start");
        picker.Query.Text = "日落";
        picker.Query.Text = "湖畔 099";
        Check(picker.Filtering && picker.Index < 0 && !picker.Choose.IsEnabled, "stale results unavailable immediately");
        KeyDown(panel, Key.Enter);
        Check(detail.Picker == picker, "no selection while filtering");
        WaitFor(() => !picker.Filtering, "async target filter");
        int[] expected = Enumerable.Range(0, paths.Length).Where(i => paths[i].Contains("湖畔") && paths[i].Contains("099")).ToArray();
        Check(expected.Length > 1 && picker.Index == expected[0] && picker.List.Links.Items.Count == expected.Length,
            "only the latest request may replace results");
        Theme.Apply("Dark");
        double width = panel.Width, height = panel.Height;
        panel.Width = 366;
        panel.Height = 418;
        Pump();
        render("file-filter");
        CheckTargetRows(picker.List, "filtered files");
        Check(picker.Rows.ActualHeight > 72 && picker.Choose.ActualWidth > 60 && picker.Position.IsVisible,
            "compact picker footer and list remain visible");
        KeyDown(panel, Key.Down);
        KeyDown(panel, Key.Enter);
        Check(detail.Picker == null && detail.CurrentTarget == paths[expected[1]] && detail.Body.Text == paths[expected[1]],
            "filter returns original index and exact path");
        KeyDown(panel, Key.Left);
        Check(detail.CurrentTarget == paths[expected[1] - 1], "resume full source order after filter");
        panel.Width = width;
        panel.Height = height;
        Theme.Apply("Light");
        detail.ChooseTarget(open: true);
        Pump();
        picker = detail.Picker!;
        Check(picker.Choose.Content.ToString() == "打开文件", "distinguish opening a supported document from preview");
        picker.Query.Text = "没有这样的路径";
        WaitFor(() => !picker.Filtering, "empty picker results");
        Check(picker.Empty.IsVisible && !picker.Choose.IsEnabled && picker.Index == -1, "no match cannot launch a file");
        picker.Query.Clear();
        Check(picker.Index == expected[1] - 1, "clearing restarts at current target");
        picker.Query.Text = "大理";
        KeyDown(panel, Key.Escape);
        Check(detail.Picker == null && detail.CurrentTarget == paths[expected[1] - 1] &&
            !detail.Local!.EnabledForGroup, "cancel pending filter without starting a file preview");
        var detached = new PinnedPreview(panel, row, detail) { Left = -24000, Top = -24000,
            ShowInTaskbar = false, ShowActivated = false, Width = 366, Height = 350 };
        detached.Show();
        Pump();
        detached.Detail.ChooseTarget();
        Pump();
        picker = detached.Detail.Picker!;
        picker.Last.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
        Check(picker.Index == 9999 && picker.Rows.ActualHeight >= 60 &&
            picker.List.Links.ItemContainerGenerator.ContainerFromIndex(49) is FrameworkElement last &&
            last.TranslatePoint(new Point(), picker.List.Links).Y + last.ActualHeight <= picker.List.Links.ActualHeight + 2,
            "last file scrolled into view at minimum detached dimensions");
        KeyDown(detached, Key.Enter);
        Check(detached.Detail.CurrentTarget == paths.Last() && detail.CurrentTarget != paths.Last(), "detached file choice independent");
        detached.Close();
        panel.ShowHistory();
        Pump();
    }
}
