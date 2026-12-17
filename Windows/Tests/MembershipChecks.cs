using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckBulkGroups(SerialWorker io, bool screenshots)
    {
        using var history = History.Demo([Text("晨间笔记 甲"), Text("晨间笔记 乙"), Text("晨间笔记 丙")]);
        var ids = history.Items.Take(2).Select(c => c.Id).ToArray();
        history.Pin(ids[0]);
        var groups = Enumerable.Range(1, 21).Select(i => new ClipGroup($"旅行资料 {i:00}")).ToArray();
        foreach (var group in groups.Take(20)) history.SaveGroup(group);
        history.SetMembership([ids[1]], groups[0].Key);
        var panel = new MainWindow(history, io)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Top = -24000, Left = -24000,
            ShowActivated = false, ShowInTaskbar = false
        };
        panel.Show();
        panel.Search.Text = "晨间";
        WaitFor(() => panel.List.Items.Count == 3, "small membership menu fixture");
        panel.MoveSelection(1, true);
        MenuItem Menu() => panel.MembershipChoices(panel.List.SelectedItems.Cast<Row>().Select(r => r.Clip).ToArray(), run => run());
        MenuItem Option(MenuItem menu, string key) => menu.Items.OfType<MenuItem>().Single(i => (string?)i.Tag == key);
        var small = Menu();
        var first = Option(small, groups[0].Key);
        Check(small.Items.OfType<MenuItem>().Count(i => i.Tag is string) == 22 && first.InputGestureText.Contains("1 / 2") &&
            Option(small, "Pinned").InputGestureText.Contains("−") && Option(small, groups[19].Key).InputGestureText == "",
            "20 regular groups independent of built-ins, smart lists and pin");
        first.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        WaitFor(() => panel.Toast.IsVisible && panel.List.SelectedItems.Count == 2 && ids.All(id =>
            history.Get(id).Item.Groups.Contains(groups[0].Key)), "partial group adds missing memberships");
        var completed = Option(Menu(), groups[0].Key);
        Check(completed.InputGestureText == "✓" && panel.Search.Text == "晨间", "all items show check without losing query");
        completed.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        WaitFor(() => panel.ToastText.Text.Contains("移出") && ids.All(id => !history.Get(id).Item.Groups.Contains(groups[0].Key)),
            "all members toggle out");
        var saved = panel.ModifyLibrary(h => { h.SaveGroup(groups[20], [ids[0]]); return true; });
        WaitFor(() => saved.IsCompleted, "save 21st regular group");
        saved.GetAwaiter().GetResult();
        var large = Menu();
        Check(large.Items.OfType<MenuItem>().Count(i => i.Tag is string) == 2 && Option(large, "Pinned").IsEnabled &&
            Option(large, "").IsEnabled, "large menu exposes search, pin and none without 21 stale options");
        large.Items.OfType<MenuItem>().First().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Pump();
        var picker = (GroupPicker)panel.Page.Content;
        var previous = picker.Options.SelectedItem;
        picker.Composing(true);
        picker.Query.Text = "21";
        Check(picker.Options.Items.Count == 23 && !picker.Options.IsEnabled && !picker.Create.IsEnabled &&
            previous == picker.Options.SelectedItem, "composition retains prior search without accepting stale clicks");
        picker.Composing(false);
        Check(picker.Options.Items.Count == 1 && picker.Status.Text.Contains("1 / 2"), "committed query resolves mixed membership");
        KeyDown(picker.Query, Key.Enter);
        WaitFor(() => panel.Page.Content == null && panel.List.SelectedItems.Count == 2 &&
            panel.ToastText.Text.Contains("加入") && ids.All(id => history.Get(id).Item.Groups.Contains(groups[20].Key)),
            "apply search result to entire selection");

        var data = OffscreenDatabase(panel);
        data.Table.SelectedItems.Add(data.Table.Items[0]);
        data.Table.SelectedItems.Add(data.Table.Items[1]);
        GroupChoiceSheet Show()
        {
            data.Membership.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            return (GroupChoiceSheet)data.TransferHost.Content;
        }
        var sheet = Show();
        Check(sheet.Picker.Options.Items.Count == 23 && !sheet.Picker.Create.IsVisible && !data.Workspace.IsEnabled,
            "database opens same picker directly and isolates keyboard actions");
        sheet.Picker.Query.Text = "Not found";
        sheet.Picker.Composing(true);
        sheet.Picker.Composing(false);
        Check(!sheet.Picker.Choose.IsEnabled && sheet.Picker.Status.Text == Words.AnotherName,
            "empty database choices do not offer creation after composition");
        sheet.Picker.Query.Text = "旅行资料 2";
        Check((string)sheet.Picker.Choose.Content == Words.JoinGroup, "database offer to add");
        KeyDown(sheet.Picker.Query, Key.Down);
        Check(sheet.Picker.Options.Items.Count == 2 && sheet.Picker.Status.Text.Contains("2 / 2") &&
            (string)sheet.Picker.Choose.Content == Words.LeaveGroup, "database membership count and removal action");
        Pump();
        if (screenshots)
        {
            var surface = data.Surface;
            var bitmap = new RenderTargetBitmap((int)surface.ActualWidth, (int)surface.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(surface);
            File.WriteAllBytes(".build/previews/database-groups.png", Pictures.AsPng(bitmap));
        }
        KeyDown(sheet.Picker.Query, Key.Escape);
        WaitFor(() => data.Workspace.IsEnabled && data.TransferHost.Content == null, "cancel only database sheet");
        Check(data.Table.SelectedItems.Count == 2 && ids.All(id => history.Get(id).Item.Protected), "cancel keeps rows");
        sheet = Show();
        sheet.Picker.Query.Text = "21";
        data.Table.SelectedIndex = 2;
        sheet.Picker.Choose.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => data.TransferHost.Content == null && data.Status.Text.Contains("变化"), "stale database picker cannot modify new selection");
        data.Table.UnselectAll();
        data.Table.SelectedItems.Add(data.Table.Items[0]);
        data.Table.SelectedItems.Add(data.Table.Items[1]);
        sheet = Show();
        sheet.Picker.Query.Text = "无";
        KeyDown(sheet.Picker.Query, Key.Enter);
        WaitFor(() => data.TransferHost.Content == null && !data.Working && !data.Searching &&
            history.Items.All(c => !c.Protected), "clear pin and regular membership without deleting");
        Check(data.Table.SelectedItems.Count == 2 && data.Table.Items.Count == 3 && panel.Search.Text == "晨间",
            "clear memberships preserves selection across windows");
        data.Scope.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
        sheet = (GroupChoiceSheet)data.TransferHost.Content;
        sheet.Picker.Query.Text = "首页已隐藏";
        Check(sheet.Picker.Options.Items.Count == 1 && (string)sheet.Picker.Choose.Content == Words.SwitchGroup,
            "hidden is accessible as a database filter");
        sheet.Picker.Choose.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => data.TransferHost.Content == null && !data.Searching && data.Table.Items.Count == 0 &&
            data.ScopeName.Text == "首页已隐藏", "switch database scope");
        data.Close();
        panel.Disconnect();
        panel.Close();
    }
}
