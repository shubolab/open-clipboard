using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using OpenClipboard.Core;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    private void BuildTabs()
    {
        countWork?.Cancel();
        countedItems = null;
        sideCounts.Clear();
        Tabs.Children.Clear();
        SideTabs.Children.Clear();
        foreach (var group in groups)
        {
            var tab = new Button
            {
                Style = (Style)FindResource("Flat"), Height = 30,
                MinWidth = 54, MaxWidth = 138, Padding = new Thickness(11, 0, 11, 0), Margin = new Thickness(1, 0, 1, 0),
                Content = new TextBlock { Text = group.Name, TextTrimming = TextTrimming.CharacterEllipsis }
            };
            ConfigureTab(tab, group);
            Tabs.Children.Add(tab);
            var side = SideTab(group);
            ConfigureTab(side, group);
            SideTabs.Children.Add(side);
        }
    }

    private void ConfigureTab(Button tab, ClipGroup group)
    {
        tab.Tag = group.Key;
        tab.ToolTip = group.Name + (group.Smart ? "  ·  智能分组" : group.CanAdd ? "  ·  可拖入记录" : "");
        AutomationProperties.SetName(tab, group.Name);
        tab.Click += (_, _) => ChangeFilter(group.Key);
        tab.PreviewMouseRightButtonUp += (_, e) => { e.Handled = true; TabMenu(tab, group); };
        BindTabDrag(tab, group);
    }

    private void TabScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (TabBar.ActualWidth <= 0) return;
        bool overflow = TabStrip.ExtentWidth > TabBar.ActualWidth + .5;
        GroupButton.Visibility = overflow ? Visibility.Visible : Visibility.Collapsed;
        if (e.ExtentWidthChange != 0 || e.ViewportWidthChange != 0) RevealGroup();
    }

    private void RevealGroup()
    {
        bool vertical = Sidebar.IsVisible;
        var strip = vertical ? SideScroll : TabStrip;
        var tabs = vertical ? SideTabs : Tabs;
        double viewport = vertical ? strip.ViewportHeight : strip.ViewportWidth;
        if (viewport < 1 || !strip.IsVisible) return;
        var active = tabs.Children.OfType<Button>().FirstOrDefault(b => (string)b.Tag == filter);
        if (active == null || active.ActualWidth < 1) return;
        var point = active.TranslatePoint(new Point(), tabs);
        double start = vertical ? point.Y : point.X;
        double end = start + (vertical ? active.ActualHeight : active.ActualWidth);
        double offset = vertical ? strip.VerticalOffset : strip.HorizontalOffset;
        if (start >= offset && end <= offset + viewport) return;
        double dest = start < offset ? Math.Max(0, start - 4) : end + 4 - viewport;
        if (vertical) strip.ScrollToVerticalOffset(dest);
        else strip.ScrollToHorizontalOffset(dest);
    }

    private void TabWheel(object sender, MouseWheelEventArgs e)
    {
        TabStrip.ScrollToHorizontalOffset(TabStrip.HorizontalOffset - e.Delta * .85);
        e.Handled = true;
    }

    internal bool DispatchPanelKey(ModifierKeys mods, Key key, bool repeat)
    {
        if (Page.Content != null || PanelKeys.Resolve(preferences, mods, key) is not { } action) return false;
        switch (action)
        {
            case PanelAction.Previous: CycleGroup(-1); break;
            case PanelAction.Next: CycleGroup(1); break;
            case PanelAction.Reset: if (!repeat) ResetView(); break;
            case PanelAction.Choose:
                if (!repeat)
                {
                    FrameworkElement anchor = Sidebar.IsVisible ? FindGroupButton :
                        GroupButton.IsVisible ? GroupButton : TabStrip;
                    QuickGroups(anchor, keyboard: true);
                }
                break;
        }
        return true;
    }

    private string GroupShortcut => PanelKeys.Active(preferences, PanelAction.Choose).Replace(" + ", "+");

    private void UpdateGroupKeys()
    {
        string suffix = GroupShortcut == "" ? "" : "  " + GroupShortcut;
        GroupButton.ToolTip = "切换分组" + suffix;
        FindGroupButton.ToolTip = "查找分组" + suffix;
    }

    private bool NavigateSidebar(Key key)
    {
        if (!Sidebar.IsVisible) return false;
        if (key == Key.Left && CurrentView != ViewMode.Grid && List.IsKeyboardFocusWithin)
        {
            var selected = SideTabs.Children.OfType<Button>().FirstOrDefault(button => (string)button.Tag == filter);
            if (selected == null) return false;
            CancelSelection();
            pending?.Cancel();
            selected.Focus();
            return true;
        }
        if (!SideTabs.IsKeyboardFocusWithin || Keyboard.FocusedElement is not Button current) return false;
        if (key == Key.Right)
        {
            if (List.Items.Count > 0) List.Focus();
            else Search.Focus();
            return true;
        }
        if (key is not (Key.Up or Key.Down or Key.Home or Key.End)) return false;
        int index = SideTabs.Children.IndexOf(current);
        if (index < 0) return false;
        int last = SideTabs.Children.Count - 1;
        int next = key switch
        {
            Key.Home => 0, Key.End => last, Key.Up => Math.Max(0, index - 1), _ => Math.Min(last, index + 1)
        };
        var target = (Button)SideTabs.Children[next];
        ChangeFilter((string)target.Tag);
        target.Focus();
        return true;
    }

    private void CycleGroup(int delta)
    {
        int index = Array.FindIndex(groups, g => g.Key == filter);
        ChangeFilter(groups[(index + delta + groups.Length) % groups.Length].Key);
    }

    private static void Command(ContextMenu menu, string title, Action action, string key = "", bool danger = false)
    {
        var option = new MenuItem { Header = new TextBlock { Text = title, MaxWidth = 260, TextTrimming = TextTrimming.CharacterEllipsis }, InputGestureText = key };
        if (danger) option.SetResourceReference(ForegroundProperty, "Danger");
        option.Click += (_, _) => action();
        menu.Items.Add(option);
    }

    private void NewMenu()
    {
        var menu = new ContextMenu { PlacementTarget = NewButton, Placement = PlacementMode.Bottom };
        Command(menu, "新建文本", () => EditText(null), "Ctrl+N");
        Command(menu, "新建富文本", () => EditText(null, rich: true));
        Command(menu, "在面板内速记", () => Detail(null, true));
        Command(menu, "新建普通分组", () => EditGroup(null, false), "Ctrl+Shift+N");
        Command(menu, "新建智能分组", () => EditGroup(null, true));
        Command(menu, "逐行导入文本…", async () => await ImportText(this, ActiveGroup), "Ctrl+I");
        Command(menu, "从 PasteNow 导入…", async () => await ImportPortable(this));
        if (OnHome || CanUndoSamples)
        {
            menu.Items.Add(new Separator());
            if (OnHome) Command(menu, "创建示例项目", AddSamples);
            if (CanUndoSamples) Command(menu, "撤销创建示例项目", UndoSamples);
        }
        menu.Items.Add(new Separator());
        Command(menu, "查找分组…", () => PickGroup(), GroupShortcut);
        Command(menu, "数据库视图", () => ShowDatabase(ActiveGroup.Key), "Ctrl+D");
        Command(menu, "剪贴板查看器", () => ShowInspector(), "Ctrl+Shift+I");
        if (ClipGroup.Defaults().Any(d => groups.All(g => g.Key != d.Key)))
            Command(menu, "恢复缺少的默认分组", async () =>
            {
                if (await Update(history.RestoreDefaults)) Notice("已恢复缺少的分组");
            });
        OpenPopup(menu);
    }

    private void GroupsClicked(object sender, RoutedEventArgs e) => QuickGroups(GroupButton);

    private void QuickGroups(FrameworkElement anchor, bool keyboard = false)
    {
        if (groups.Length > 20) { PickGroup(); return; }
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        Command(menu, "查找分组…", () => PickGroup(), GroupShortcut);
        menu.Items.Add(new Separator());
        foreach (var item in groups)
            Command(menu, item.Name, () => ChangeFilter(item.Key), item.Key == filter ? "✓" : item.Smart ? "智能" : "");
        if (keyboard)
        {
            int selected = Array.FindIndex(groups, g => g.Key == filter);
            if (selected >= 0) menu.Opened += (_, _) => ((MenuItem)menu.Items[selected + 2]).Focus();
        }
        OpenPopup(menu);
    }

    private void TabMenu(Button anchor, ClipGroup group)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        Command(menu, "在数据库中查看", () => ShowDatabase(group.Key), "Ctrl+D");
        if (group.Key == Filter.All)
        {
            Command(menu, "查找分组…", () => PickGroup(), GroupShortcut);
            if (groups.Length <= 20)
            {
                menu.Items.Add(new Separator());
                foreach (var item in groups)
                    Command(menu, item.Name, () => ChangeFilter(item.Key), item.Key == filter ? "✓" : item.Smart ? "智能" : "");
            }
            OpenPopup(menu);
            return;
        }
        Command(menu, group.SystemGroup ? "修改名称" : "编辑分组", () => EditGroup(group, group.Smart));
        if (group.CanAdd)
        {
            if (group.Order.Length > 0)
                Command(menu, "按时间排序", async () =>
                {
                    if (await Update(() => history.SetOrder(group.Key, []))) Notice("已按时间排序");
                });
            Command(menu, "在此新建文本", () => { ChangeFilter(group.Key); EditText(null); });
            Command(menu, "逐行导入到此分组…", async () => await ImportText(this, group));
            Command(menu, "导出分组为 PasteNow 格式…", async () => await ExportPortable(this, group));
        }
        int index = Array.IndexOf(groups, group);
        if (index > 0) Command(menu, anchor.Parent == SideTabs ? "向上移动" : "向左移动", () => MoveGroup(group.Key, index - 1));
        if (index + 1 < groups.Length) Command(menu, anchor.Parent == SideTabs ? "向下移动" : "向右移动", () => MoveGroup(group.Key, index + 1));
        if (!group.SystemGroup)
        {
            menu.Items.Add(new Separator());
            Command(menu, "删除分组…", () => DeleteGroup(group), danger: true);
        }
        OpenPopup(menu);
    }

    private async void MoveGroup(string key, int index) =>
        await Update(() => history.MoveGroup(key, index), offset: Scroller?.VerticalOffset);

    private async void DeleteGroup(ClipGroup group)
    {
        if (!Ask($"删除分组「{group.Name}」吗？\n记录会保留，未被其他分组或置顶保护的条目将遵循普通清理规则。")) return;
        if (await Update(() => history.DeleteGroup(group.Key), first: filter == group.Key)) Notice("已删除分组，记录已保留");
    }

    internal void PickGroup(long[]? ids = null)
    {
        if (ids != null && Busy) return;
        var chosen = ids == null ? null : new HashSet<long>(ids);
        var selection = chosen == null ? [] : items.Where(c => chosen.Contains(c.Id)).ToArray();
        if (ids != null && (ids.Length == 0 || selection.Length != ids.Length)) { Notice("请重新选择记录。"); return; }
        var plan = groups;
        var picker = new GroupPicker(plan, filter, selection);
        bool Current()
        {
            if (Page.Content != picker) return false;
            if (ids == null || !Busy && groups == plan && selection.SequenceEqual(items.Where(c => chosen!.Contains(c.Id)))) return true;
            ShowHistory();
            Notice("记录或分组已变化，请重新选择。");
            return false;
        }
        picker.Chosen += key =>
        {
            if (!Current()) return;
            ShowHistory();
            if (ids == null) ChangeFilter(key);
            else ApplyMembership(ids, key == "" ? null : key);
        };
        picker.CreateRequested += name => { if (Current()) EditGroup(null, false, name, ids); };
        ShowPage(picker, ids == null ? "查找分组" : "添加到分组");
    }

    internal MenuItem MembershipChoices(Core.Clip[] selected, Action<Action> run)
    {
        var menu = new MenuItem { Header = "添加到分组" };
        var ids = selected.Select(c => c.Id).ToArray();
        new MembershipIndex(selected).Populate(menu, groups,
            (key, add) => run(() => ApplyMembership(ids, key, add)),
            () => run(() => PickGroup(ids)),
            () => run(() => EditGroup(null, false, add: ids)), "Ctrl+M");
        return menu;
    }

    private async void ApplyMembership(long[] ids, string? key, bool? include = null)
    {
        bool added = false;
        bool leaving = filter == key || key == null && ActiveGroup.CanAdd;
        string name = groups.FirstOrDefault(g => g.Key == key)?.Name ?? "";
        if (!await Update(() => added = history.SetMembership(ids, key, include), ids[0], first: leaving,
            offset: leaving ? null : Scroller?.VerticalOffset)) return;
        Notice(key == null ? $"已移出所有分组并取消置顶，共 {ids.Length} 条" :
            $"{ids.Length} 条记录已{(added ? "加入" : "移出")}「{name}」");
    }

    internal void EditGroup(ClipGroup? old, bool smart, string initial = "", long[]? add = null)
    {
        var editor = new GroupEditor(old, smart, initial, items);
        editor.Save += async group =>
        {
            if (!editor.IsEnabled) return;
            editor.IsEnabled = false;
            bool ok = await Update(() => history.SaveGroup(group, add));
            editor.IsEnabled = true;
            if (!ok || Page.Content != editor) return;
            ShowHistory();
            if (add == null) ChangeFilter(group.Key);
            Notice(add == null ? $"已保存「{group.Name}」" : $"已将 {add.Length} 条记录加入「{group.Name}」");
        };
        ShowPage(editor, (old == null ? "新建" : "编辑") + (smart ? "智能分组" : "分组"));
    }
}
