using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckGroupPicker(SerialWorker worker, bool screenshots)
    {
        if (screenshots) Directory.CreateDirectory(".build/previews");
        bool zh = Words.IsChinese;
        using var history = History.Demo([Text("Blue"), Text("Green"), Text("Gold")]);
        var ids = history.Items.Select(c => c.Id).ToArray();
        string prefix = zh ? "湖畔旅行 · 十二月摄影专题与访谈素材整理 · " : "December Lakeside · Field notes · ";
        string[] labels = ["Café４２", "Café１２", "Café８６"];
        var lists = labels.Select(x => new ClipGroup(prefix + x)).ToArray();
        history.SaveGroup(lists[0], [ids[0]]);
        history.SaveGroup(lists[1], ids);
        history.SaveGroup(lists[2]);
        for (int i = 1; i <= 21; i++) history.SaveGroup(new ClipGroup("Set " + i.ToString("00")));
        var panel = new MainWindow(history, worker)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Top = -23200, Left = -23200,
            Width = 360, Height = 510, ShowActivated = false, ShowInTaskbar = false
        };
        panel.Show();
        try
        {
            WaitFor(() => panel.List.Items.Count == 3 && panel.List.IsHitTestVisible, "picker fixture");
            panel.ChangeFilter("Text");
            Pump();
            panel.PickGroup();
            Pump();
            var picker = (GroupPicker)panel.Page.Content;
            var start = picker.Options.SelectedItem;
            Check(start != null && picker.Options.SelectedIndex > 0, "start on current filter");
            picker.Query.Text = "no such group";
            picker.Composing(true);
            picker.Composing(false);
            Check(picker.Status.Text == Words.CreateGroupHelp, "unchanged empty results clear composition status");
            Check(!picker.Choose.IsEnabled && picker.Clear.IsVisible, "empty results cannot be submitted");
            KeyDown(picker.Query, Key.Enter);
            Check(panel.Page.Content == picker, "Enter with no matches leaves the picker open");
            picker.Query.Text = "cafe42";
            Check(picker.Options.Items.Count == 1, "width and accent insensitive group search");
            Click(picker.Clear);
            Check(start == picker.Options.SelectedItem, "clear filter to active group");
            picker.Query.Text = Words.HistoryShort;
            Check(picker.Options.Items.Count == 1, "history alias finds All");
            picker.Query.Text = "Set ";
            KeyDown(picker.Query, Key.Down);
            var snapshot = picker.Options.ItemsSource;
            var selected = picker.Options.SelectedItem;
            picker.Composing(true);
            picker.Query.Text = "Set 15";
            picker.Query.Text = "Set";
            picker.Composing(false);
            Check(snapshot == picker.Options.ItemsSource && selected == picker.Options.SelectedItem,
                "unchanged composition preserves result rows and selection");
            int before = picker.Options.SelectedIndex;
            KeyDown(picker.Query, Key.PageDown);
            Check(picker.Options.SelectedIndex > before + 1, "page down steps beyond the next row");
            KeyDown(picker.Query, Key.PageUp);
            Check(picker.Options.SelectedIndex == before, "page up returns to previous group");
            picker.Query.Text = "cafe12";
            Pump();
            Check(picker.Choose.IsEnabled && (string)picker.Choose.Content == Words.SwitchGroup, "switch action");
            Click(picker.Choose);
            WaitFor(() => panel.Page.Content == null && panel.List.Items.Count == ids.Length &&
                panel.List.IsHitTestVisible, "open collection from chooser button");
            panel.PickGroup(ids);
            Pump();
            picker = (GroupPicker)panel.Page.Content;
            Check((string)picker.Choose.Content == Words.LeaveGroup && picker.Status.Text.Contains("3 / 3"),
                "current membership selected on open");
            picker.Query.Text = "cafe";
            Check(picker.Options.SelectedIndex == 1, "keep active group among matches");
            KeyDown(picker.Query, Key.Up);
            picker.Composing(true);
            Check(!picker.Choose.IsEnabled && !picker.Clear.IsEnabled && picker.Status.Text == Words.Composing,
                "block confirmation during composition");
            Click(picker.Choose);
            Check(panel.Page.Content == picker, "a queued click cannot bypass composition");
            picker.Composing(false);
            Check((string)picker.Choose.Content == Words.JoinGroup && picker.Status.Text.Contains("1 / 3"),
                "partial group adds the rest");
            RenderExample(panel, zh ? "group-picker" : "group-picker-en", screenshots);
            if (!zh) CheckEnglishLabels(picker, "membership search");
            var row = (ListBoxItem)picker.Options.ItemContainerGenerator.ContainerFromIndex(0);
            var caption = (GroupCaption)row.Template.FindName("Caption", row);
            Check(caption.Text.Contains(labels[0]) && caption.Text.Contains("…") &&
                caption.Inlines.OfType<Run>().Any(run => run.Text == "Café"), "narrow result keeps the matched suffix highlighted");
            Check(AutomationProperties.GetHelpText(row) == (string)row.ToolTip &&
                row.ToolTip.ToString().Contains(lists[0].Name) && row.ToolTip.ToString().Contains("1 / 3"),
                "full name and counts available to hover and accessibility");
            Check(picker.Status.ActualWidth > 90 && picker.Choose.ActualWidth >= 68, "narrow status and action space");
            panel.Width = 730;
            Pump();
            Check(caption.Text == lists[0].Name, "resize reveals full name");
            picker.Query.Text = "📌";
            Check((string)picker.Choose.Content == Words.Pin, "pin has a distinct action");
            picker.Query.Text = Words.None;
            Check((string)picker.Choose.Content == Words.LeaveEveryGroup && picker.Status.Text == Words.KeepSelection,
                "the unassigned option spells out the action");
            Click(picker.Clear);
            Check((string)picker.Choose.Content == Words.LeaveGroup, "clear membership search to current collection");
            picker.Query.Text = "cafe42";
            Click(picker.Choose);
            WaitFor(() => panel.Page.Content == null && panel.List.IsHitTestVisible &&
                ids.All(id => history.Get(id).Item.Groups.Contains(lists[0].Key)), "apply exactly the chosen membership");
            Check(ids.All(id => history.Get(id).Item.Groups.Contains(lists[1].Key)), "preserve all other memberships");
        }
        finally
        {
            panel.Close();
            Pump();
        }
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}
