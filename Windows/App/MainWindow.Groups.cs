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
    // Navigation can omit special tabs without losing the underlying group
    // plan used for archives, memberships and full-library searches.
    private bool allHidden, hideExtraGroups;
    private ClipGroup[] NavigationGroups()
    {
        bool Visible(ClipGroup g) => !g.Removed && (!hideExtraGroups || !g.ExtraFilter);
        if (allHidden && !groups.Any(g => Visible(g) && g.Key != Filter.All)) allHidden = false;
        if (!allHidden && groups.All(Visible)) return groups;
        return groups.Where(g => Visible(g) && (!allHidden || g.Key != Filter.All)).ToArray();
    }

    internal void HideAll()
    {
        if (allHidden || visibleGroups.Length < 2 || choosingFile || writing) return;
        pending?.Cancel();
        CancelSelection();
        bool leaving = filter == Filter.All;
        allHidden = true;
        BuildTabs();
        if (leaving && linkedSearch) Search.Clear();
        else Refresh(leaving ? null : SelectedId, resumeOffset: leaving ? null : Scroller?.VerticalOffset);
        FocusBrowser();
        Notice("已临时隐藏「全部」，可从 ＋ 恢复。重启后自动显示。");
    }

    private void RevealAll()
    {
        if (!allHidden) return;
        allHidden = false;
        BuildTabs();
    }

    private void BuildTabs()
    {
        visibleGroups = NavigationGroups();
        filter = ActiveGroup.Key;
        countWork?.Cancel();
        countedItems = null;
        sideCounts.Clear();
        Tabs.Children.Clear();
        SideTabs.Children.Clear();
        foreach (var group in visibleGroups)
        {
            var tab = new Button
            {
                Style = (Style)FindResource("Flat"), Height = 30,
                MinWidth = 54, MaxWidth = 138, Padding = new Thickness(11, 0, 11, 0), Margin = new Thickness(1, 0, 1, 0),
                Content = new TextBlock { Text = group.Label, TextTrimming = TextTrimming.CharacterEllipsis }
            };
            ConfigureTab(tab, group);
            Tabs.Children.Add(tab);
            var side = SideTab(group);
            ConfigureTab(side, group);
            SideTabs.Children.Add(side);
        }
    }

    private string TabHint(ClipGroup group) =>
        group.Label + (group.Smart ? "  ·  智能分组" : group.CanAdd ? "  ·  可拖入记录" :
            visibleGroups.Length > 1 ? "  ·  Alt + 右键可临时隐藏" : "");

    private void ConfigureTab(Button tab, ClipGroup group)
    {
        tab.Tag = group.Key;
        tab.ToolTip = TabHint(group);
        AutomationProperties.SetName(tab, group.Label);
        tab.Click += (_, _) => ChangeFilter(group.Key);
        tab.PreviewMouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            TabMenu(tab, group, (Keyboard.Modifiers & ModifierKeys.Alt) != 0);
        };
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
        int index = Array.FindIndex(visibleGroups, g => g.Key == filter);
        ChangeFilter(visibleGroups[(index + delta + visibleGroups.Length) % visibleGroups.Length].Key);
    }

    private static void Command(ContextMenu menu, string title, Action action, string key = "", bool danger = false)
    {
        var option = new MenuItem { Header = new TextBlock { Text = title, MaxWidth = 260, TextTrimming = TextTrimming.CharacterEllipsis }, InputGestureText = key };
        if (danger) option.SetResourceReference(ForegroundProperty, "Danger");
        option.Click += (_, _) => action();
        menu.Items.Add(option);
    }

    private void ExtraGroupsOption(ContextMenu menu)
    {
        var option = new MenuItem
        {
            Header = "显示富文本、文件和颜色分组", IsCheckable = true,
            IsChecked = !hideExtraGroups, InputGestureText = hideExtraGroups ? "" : "✓",
            ToolTip = "仅影响默认分组的显示。改过名称或规则的分组会保留。"
        };
        option.Click += async (_, _) =>
        {
            var next = preferences.Clone();
            next.HideExtraGroups = !next.HideExtraGroups;
            if (await SavePreferences(next) && Page.Content == null && IsActive) FocusBrowser();
        };
        menu.Items.Add(option);
    }

    private void NewMenu()
    {
        var menu = HeaderMenu(NewButton);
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
        ExtraGroupsOption(menu);
        Command(menu, "数据库视图", () => ShowDatabase(ActiveGroup.Key), "Ctrl+D");
        Command(menu, "剪贴板查看器", () => ShowInspector(), "Ctrl+Shift+I");
        if (allHidden) Command(menu, "显示「全部」", () => ChangeFilter(Filter.All));
        if (ClipGroup.Defaults().Any(d => groups.All(g => g.Key != d.Key || g.Removed)))
            Command(menu, "恢复缺少的默认分组", async () =>
            {
                if (await Update(history.RestoreDefaults)) Notice("已恢复缺少的分组");
            });
        OpenPopup(menu);
    }

    private void GroupsClicked(object sender, RoutedEventArgs e) => QuickGroups(GroupButton);

    private void QuickGroups(FrameworkElement anchor, bool keyboard = false)
    {
        if (visibleGroups.Length > 20) { PickGroup(); return; }
        var menu = anchor == GroupButton ? HeaderMenu(anchor) :
            new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        Command(menu, "查找分组…", () => PickGroup(), GroupShortcut);
        menu.Items.Add(new Separator());
        foreach (var item in visibleGroups)
            Command(menu, item.Label, () => ChangeFilter(item.Key), item.Key == filter ? "✓" : item.Smart ? "智能" : "");
        if (keyboard)
        {
            int selected = Array.FindIndex(visibleGroups, g => g.Key == filter);
            if (selected >= 0) menu.Opened += (_, _) => ((MenuItem)menu.Items[selected + 2]).Focus();
        }
        OpenPopup(menu);
    }

    private void TabMenu(Button anchor, ClipGroup group, bool alternate)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        Command(menu, "在数据库中查看", () => ShowDatabase(group.Key), "Ctrl+D");
        if (alternate && !group.CanAdd) Command(menu, "逐行导入文本…", async () => await ImportText(this, group));
        if (group.Key == Filter.All)
        {
            Command(menu, "查找分组…", () => PickGroup(), GroupShortcut);
            ExtraGroupsOption(menu);
            if (alternate && visibleGroups.Length > 1) Command(menu, "临时隐藏「全部」", HideAll);
            if (visibleGroups.Length <= 20)
            {
                menu.Items.Add(new Separator());
                foreach (var item in visibleGroups)
                    Command(menu, item.Label, () => ChangeFilter(item.Key), item.Key == filter ? "✓" : item.Smart ? "智能" : "");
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
        var plan = visibleGroups;
        int index = Array.IndexOf(plan, group);
        void Move(int delta)
        {
            if (plan != visibleGroups) { Notice("分组已变化，请重新选择。"); return; }
            MoveGroup(group.Key, Array.IndexOf(groups, plan[index + delta]));
        }
        if (index > 0) Command(menu, anchor.Parent == SideTabs ? "向上移动" : "向左移动", () => Move(-1));
        if (index + 1 < visibleGroups.Length) Command(menu, anchor.Parent == SideTabs ? "向下移动" : "向右移动", () => Move(1));
        menu.Items.Add(new Separator());
        if (group.Key == Filter.Pinned) Command(menu, "移除置顶分组…", () => RemovePinTab(group), danger: true);
        else Command(menu, "删除分组…", () => DeleteGroup(group), danger: true);
        OpenPopup(menu);
    }

    private async void MoveGroup(string key, int index) =>
        await Update(() => history.MoveGroup(key, index), offset: Scroller?.VerticalOffset);

    private async void DeleteGroup(ClipGroup group)
    {
        if (!Ask($"删除分组「{group.Label}」吗？\n记录会保留，未被其他分组或置顶保护的条目将遵循普通清理规则。")) return;
        if (await Update(() => history.DeleteGroup(group.Key), first: filter == group.Key)) Notice("已删除分组，记录已保留");
    }

    internal void PickGroup(long[]? ids = null)
    {
        if (ids != null && Busy) return;
        var chosen = ids == null ? null : new HashSet<long>(ids);
        var selection = chosen == null ? [] : items.Where(c => chosen.Contains(c.Id)).ToArray();
        if (ids != null && (ids.Length == 0 || selection.Length != ids.Length)) { Notice("请重新选择记录。"); return; }
        var plan = groups;
        var picker = new GroupPicker(ids == null ? visibleGroups : plan, filter, selection);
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
        string name = groups.FirstOrDefault(g => g.Key == key)?.Label ?? "";
        if (!await Update(() => added = history.SetMembership(ids, key, include), ids[0], first: leaving,
            offset: leaving ? null : Scroller?.VerticalOffset)) return;
        Notice(key == null ? $"已移出所有分组并取消置顶，共 {ids.Length} 条" :
            $"{ids.Length} 条记录已{(added ? "加入" : "移出")}「{name}」");
    }

    internal void EditGroup(ClipGroup? old, bool smart, string initial = "", long[]? add = null)
    {
        var editor = new GroupEditor(old, smart, initial, items, sourceIcons);
        editor.Save += async group =>
        {
            if (!editor.IsEnabled) return;
            editor.IsEnabled = false;
            bool ok = await Update(() => history.SaveGroup(group, add));
            editor.IsEnabled = true;
            if (!ok || Page.Content != editor) return;
            ShowHistory();
            if (add == null) ChangeFilter(group.Key);
            Notice(add == null ? $"已保存「{group.Label}」" : $"已将 {add.Length} 条记录加入「{group.Label}」");
        };
        ShowPage(editor, old?.Key == Filter.Pinned ? "修改置顶分组名称" :
            (old == null ? "新建" : "编辑") + (smart ? "智能分组" : "分组"));
    }
}
