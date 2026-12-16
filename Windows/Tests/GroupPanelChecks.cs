using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenClipboard.Core;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckGroupUi(MainWindow panel, History history, Action<string> render)
    {
        void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
        Check(panel.Tabs.Children.Count == 9 && panel.GroupButton.IsVisible, "default filters and quick picker");
        panel.Width = 820;
        Pump();
        Check(!panel.GroupButton.IsVisible, "wide window hides chooser");
        panel.Width = 436;
        panel.ChangeFilter("Color");
        Pump();
        Check(panel.List.Items.Count == 1 && panel.TabStrip.HorizontalOffset > 0, "scroll to last group");
        panel.ChangeFilter("Text");
        Check(panel.CurrentView == ViewMode.Compact, "default compact text layout");
        panel.MoveSelection(1, false);
        panel.ChangeFilter("Text");
        Check(panel.List.SelectedIndex == 1, "reselecting same group keeps selection");
        panel.ChangeFilter("Image");
        Pump();
        Check(panel.CurrentView == ViewMode.Grid && panel.List.Items.Count == 1, "default image grid");
        panel.ChangeFilter("All");
        panel.EditGroup(null, false);
        var edit = (GroupEditor)panel.Page.Content;
        edit.GroupName.Text = "工作素材";
        render("new-group");
        edit.Submit();
        WaitFor(() => panel.Page.Content == null && panel.Tabs.Children.Count == 10 && panel.List.Items.Count == 0, "create regular group");
        var group = history.Groups.Last();
        Check(group.Name == "工作素材" && group.Regular, "regular group retained");
        panel.Detail(null, true);
        var note = panel.Page.Content as DetailPage ?? throw new Exception();
        note.Body.Text = "同组新建的便笺";
        note.Submit();
        WaitFor(() => panel.Page.Content == null && panel.List.Items.Count == 1, "new entry inside regular group");
        var noteId = ((Row)panel.List.SelectedItem).Clip.Id;
        Check(history.Get(noteId).Item.Groups.Contains(group.Key), "new text gets membership");
        panel.ChangeFilter("All");
        panel.MoveSelection(1, true);
        var ids = panel.SelectionFor((Row)panel.List.SelectedItem);
        panel.PickGroup(ids);
        var picker = panel.Page.Content as GroupPicker ?? throw new Exception();
        render("membership");
        picker.Query.Text = "工作";
        Check(picker.Options.Items.Count == 1 && picker.Status.Text.Contains("1 / 2"), "mixed membership and picker filtering");
        KeyDown(picker.Query, Key.Enter);
        WaitFor(() => panel.Page.Content == null && ids.All(id => history.Get(id).Item.Groups.Contains(group.Key)) &&
            panel.List.SelectedItems.Count == 2 && panel.Toast.IsVisible, "add missing members");
        panel.PickGroup();
        Pump();
        picker = panel.Page.Content as GroupPicker ?? throw new Exception();
        picker.Query.Text = "📌";
        Check(picker.Options.Items.Count == 1, "search pin emoji");
        picker.Query.Text = "工作";
        KeyDown(picker.Query, Key.Enter);
        Check(panel.List.Items.Count == 2, "activate regular group from picker");
        panel.SwitchView(ViewMode.Grid);
        render("group");
        panel.EditGroup(null, true);
        edit = panel.Page.Content as GroupEditor ?? throw new Exception();
        edit.GroupName.Text = "设计与灵感";
        ((RuleEditor)edit.Rules.Children[0]).Set(new SmartRule(RuleField.Kind, "文本"));
        edit.Add(new SmartRule(RuleField.Contains, "设计"));
        WaitFor(() => edit.Status.Text.Contains("匹配 1 条"), "live match count for combined smart rules");
        render("smart");
        edit.Add(new SmartRule(RuleField.Source, "记事本, chrome"));
        Click(((RuleEditor)edit.Rules.Children[2]).Sources);
        var sources = (SourcePicker)edit.Sources.Content;
        render("sources");
        Check(sources.Count.Text.Contains("2 个应用"), "recognize prior source choices");
        sources.Search.Text = "chrome";
        Check(sources.List.Items.Count == 1 && sources.Count.Text.Contains("2 个应用"), "source search retains hidden checks");
        Check(!sources.All.IsEnabled && sources.Clear.IsEnabled && sources.ResultCount.Text == "1 / 1", "bulk selection availability");
        Click(sources.Clear);
        Check(sources.Value == "notepad" && sources.All.IsEnabled && !sources.Clear.IsEnabled && sources.ResultCount.Text == "0 / 1",
            "uncheck only matching sources, keep filtered-out entries");
        sources.Composing(true);
        sources.Search.Text = "";
        Click(sources.All);
        Check(!sources.Commit.IsEnabled && !sources.List.IsEnabled && sources.Value == "notepad", "IME cannot select stale results");
        sources.Composing(false);
        Click(sources.All);
        Check(!sources.All.IsEnabled && ProcessNames.Read(sources.Value).Contains("chrome", StringComparer.OrdinalIgnoreCase) &&
            sources.List.Items.Count > 2 && ProcessNames.Read(sources.Value).Length == sources.List.Items.Count, "select new results after composition");
        sources.Search.Text = "__absent__";
        Check(!sources.All.IsEnabled && !sources.Clear.IsEnabled && sources.ResultCount.Text == "0 / 0", "empty query results do not mutate selection");
        sources.Include(["NewProgram", "newprogram"]);
        Check(sources.Search.Text == "" && ProcessNames.Read(sources.Value).Count(n => n == "NewProgram") == 1, "merge explicitly selected applications");
        KeyDown(panel, Key.Escape);
        Check(panel.Page.Content == edit && edit.Sources.Content == null, "escape dismisses just source chooser");
        edit.Submit();
        WaitFor(() => panel.Page.Content == null && panel.List.Items.Count == 1 && panel.Tabs.Children.Count == 11,
            "save and use composite smart group");
        Check(((Row)panel.List.Items[0]).Clip.Text.Contains("设计"), "filtered expected text");
        panel.ChangeFilter(group.Key);
        Check(panel.CurrentView == ViewMode.Grid, "custom group remembers layout");
        var current = panel.List.Items.Cast<Row>().Select(r => r.Clip.Id).ToArray();
        panel.List.SelectedIndex = 0;
        panel.List.Focus();
        panel.SaveOrder([current[1], current[0]], [current[0]]);
        WaitFor(() => panel.List.SelectedIndex == 1 && ((Row)panel.List.SelectedItem).Clip.Id == current[0],
            "dragged item remains selected after ordering");
        Pump();
        Check(panel.List.SelectedIndex == 1 && panel.SelectionFor((Row)panel.List.SelectedItem).Single() == current[0],
            "recycling leaves confirmation on dragged ID");
        Check(MainWindow.Reorder([10,20,30,40,50], [40,20], 50, true).SequenceEqual(new long[] {10,30,50,20,40}),
            "dragged range keeps display order");
        panel.ChangeFilter("All");
        panel.HandleAction("Delete", (Row)panel.List.Items[0]);
        WaitFor(() => panel.List.Items.Count == 8 && history.Get(noteId).Item.Hidden, "remove grouped item just from home");
        panel.Search.Text = "同组新建的便笺";
        Check(panel.List.Items.Count == 1, "search includes hidden records");
        panel.HandleAction("Reveal", (Row)panel.List.Items[0]);
        WaitFor(() => !history.Get(noteId).Item.Hidden && panel.ToastText.Text.Contains("首页显示"), "show in home from search");
        panel.Search.Clear();
        Check(panel.List.Items.Count == 9, "explicitly returned to home");
        panel.Search.Text = "同组新建的便笺";
        panel.HandleAction("Delete", (Row)panel.List.Items[0]);
        WaitFor(() => panel.List.Items.Count == 0, "delete grouped record in search");
        Check(!history.Items.Any(c => c.Id == noteId), "fixture cleanup");
        panel.Search.Clear();
    }
}
