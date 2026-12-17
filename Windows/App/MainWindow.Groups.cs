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
        Notice(Words.HiddenAll);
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
        group.Label + (group.Smart ? Words.SmartHint : group.CanAdd ? Words.DropHint :
            visibleGroups.Length > 1 ? Words.HideAllHint : "");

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

    private string GroupShortcut => Platform.KeyboardLayout.Display(PanelKeys.Active(preferences, PanelAction.Choose)).Replace(" + ", "+");

    private void UpdateGroupKeys()
    {
        string suffix = GroupShortcut == "" ? "" : "  " + GroupShortcut;
        GroupButton.ToolTip = Words.SwitchGroup + suffix;
        FindGroupButton.ToolTip = Words.FindGroup + suffix;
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
            Header = Words.ShowExtraGroups, IsCheckable = true,
            IsChecked = !hideExtraGroups, InputGestureText = hideExtraGroups ? "" : "✓",
            ToolTip = Words.ExtraGroupsHelp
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
        Command(menu, Words.NewText, () => EditText(null), "Ctrl+N");
        Command(menu, Words.NewRich, () => EditText(null, rich: true));
        Command(menu, Words.QuickNote, () => Detail(null, true));
        Command(menu, Words.NewRegular, () => EditGroup(null, false), "Ctrl+Shift+N");
        Command(menu, Words.NewSmart, () => EditGroup(null, true));
        Command(menu, Words.ImportLines, async () => await ImportText(this, ActiveGroup), "Ctrl+I");
        Command(menu, Words.ImportMacMenu, async () => await ImportMac(this));
        Command(menu, Words.ImportPasteNow, async () => await ImportPortable(this));
        if (OnHome || CanUndoSamples)
        {
            menu.Items.Add(new Separator());
            if (OnHome) Command(menu, Words.CreateSamples, AddSamples);
            if (CanUndoSamples) Command(menu, Words.UndoCreateSamples, UndoSamples);
        }
        menu.Items.Add(new Separator());
        Command(menu, Words.FindGroupMenu, () => PickGroup(), GroupShortcut);
        ExtraGroupsOption(menu);
        Command(menu, Words.DatabaseView, () => ShowDatabase(ActiveGroup.Key), "Ctrl+D");
        Command(menu, Words.Inspector, () => ShowInspector(), "Ctrl+Shift+I");
        if (allHidden) Command(menu, Words.ShowAll, () => ChangeFilter(Filter.All));
        if (ClipGroup.Defaults().Any(d => groups.All(g => g.Key != d.Key || g.Removed)))
            Command(menu, Words.RestoreGroups, async () =>
            {
                if (await Update(history.RestoreDefaults)) Notice(Words.RestoredGroups);
            });
        OpenPopup(menu);
    }

    private void GroupsClicked(object sender, RoutedEventArgs e) => QuickGroups(GroupButton);

    private void QuickGroups(FrameworkElement anchor, bool keyboard = false)
    {
        if (visibleGroups.Length > 20) { PickGroup(); return; }
        var menu = anchor == GroupButton ? HeaderMenu(anchor) :
            new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        Command(menu, Words.FindGroupMenu, () => PickGroup(), GroupShortcut);
        menu.Items.Add(new Separator());
        foreach (var item in visibleGroups)
            Command(menu, item.Label, () => ChangeFilter(item.Key), item.Key == filter ? "✓" : item.Smart ? Words.Smart : "");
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
        Command(menu, Words.ViewDatabase, () => ShowDatabase(group.Key), "Ctrl+D");
        if (alternate && !group.CanAdd) Command(menu, Words.ImportLines, async () => await ImportText(this, group));
        if (group.Key == Filter.All)
        {
            Command(menu, Words.FindGroupMenu, () => PickGroup(), GroupShortcut);
            ExtraGroupsOption(menu);
            if (alternate && visibleGroups.Length > 1) Command(menu, Words.HideAll, HideAll);
            if (visibleGroups.Length <= 20)
            {
                menu.Items.Add(new Separator());
                foreach (var item in visibleGroups)
                    Command(menu, item.Label, () => ChangeFilter(item.Key), item.Key == filter ? "✓" : item.Smart ? Words.Smart : "");
            }
            OpenPopup(menu);
            return;
        }
        Command(menu, group.SystemGroup ? Words.ChangeName : Words.EditGroup, () => EditGroup(group, group.Smart));
        if (group.CanAdd)
        {
            if (group.Order.Length > 0)
                Command(menu, Words.SortByTime, async () =>
                {
                    if (await Update(() => history.SetOrder(group.Key, []))) Notice(Words.SortedByTime);
                });
            Command(menu, Words.NewTextHere, () => { ChangeFilter(group.Key); EditText(null); });
            Command(menu, Words.ImportLinesHere, async () => await ImportText(this, group));
            Command(menu, Words.ExportMacGroupMenu, async () => await ExportMac(this, group));
            Command(menu, Words.ExportGroupPortable, async () => await ExportPortable(this, group));
        }
        var plan = visibleGroups;
        int index = Array.IndexOf(plan, group);
        void Move(int delta)
        {
            if (plan != visibleGroups) { Notice(Words.GroupChanged); return; }
            MoveGroup(group.Key, Array.IndexOf(groups, plan[index + delta]));
        }
        if (index > 0) Command(menu, anchor.Parent == SideTabs ? Words.MoveUp : Words.MoveLeft, () => Move(-1));
        if (index + 1 < visibleGroups.Length) Command(menu, anchor.Parent == SideTabs ? Words.MoveDown : Words.MoveRight, () => Move(1));
        menu.Items.Add(new Separator());
        if (group.Key == Filter.Pinned) Command(menu, Words.RemovePinned, () => RemovePinTab(group), danger: true);
        else Command(menu, Words.DeleteGroup, () => DeleteGroup(group), danger: true);
        OpenPopup(menu);
    }

    private async void MoveGroup(string key, int index) =>
        await Update(() => history.MoveGroup(key, index), offset: Scroller?.VerticalOffset);

    private async void DeleteGroup(ClipGroup group)
    {
        if (!Ask(string.Format(Words.DeleteGroupQuestion, group.Label))) return;
        if (await Update(() => history.DeleteGroup(group.Key), first: filter == group.Key)) Notice(Words.GroupDeleted);
    }

    internal void PickGroup(long[]? ids = null)
    {
        if (ids != null && Busy) return;
        var chosen = ids == null ? null : new HashSet<long>(ids);
        var selection = chosen == null ? [] : items.Where(c => chosen.Contains(c.Id)).ToArray();
        if (ids != null && (ids.Length == 0 || selection.Length != ids.Length)) { Notice(Words.SelectAgain); return; }
        var plan = groups;
        var picker = new GroupPicker(ids == null ? visibleGroups : plan, filter, selection);
        bool Current()
        {
            if (Page.Content != picker) return false;
            if (ids == null || !Busy && groups == plan && selection.SequenceEqual(items.Where(c => chosen!.Contains(c.Id)))) return true;
            ShowHistory();
            Notice(Words.GroupOrClipChanged);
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
        ShowPage(picker, ids == null ? Words.FindGroup : Words.AddTo);
    }

    internal MenuItem MembershipChoices(Core.Clip[] selected, Action<Action> run)
    {
        var menu = new MenuItem { Header = Words.AddTo };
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
        Notice(key == null ? string.Format(Words.RemovedAll, ids.Length) :
            string.Format(added ? Words.AddedNamed : Words.RemovedNamed, ids.Length, name));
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
            Notice(add == null ? string.Format(Words.SavedName, group.Label) : string.Format(Words.AddedNamed, add.Length, group.Label));
        };
        ShowPage(editor, old?.Key == Filter.Pinned ? Words.RenamePinned :
            old == null ? smart ? Words.NewSmart : Words.NewRegular :
            smart ? Words.EditSmart : Words.EditGroup);
    }
}
