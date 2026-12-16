using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

public partial class ShortcutPage : UserControl
{
    private readonly MainWindow panel;
    private readonly Dictionary<GlobalAction, (Button Key, Button Reset, TextBlock State)> rows = new();
    private Preferences prefs;
    private GlobalAction? recording;
    private bool saving;

    internal ShortcutPage(MainWindow panel, Preferences current)
    {
        this.panel = panel;
        prefs = current;
        InitializeComponent();
        foreach (var action in HotKeys.Actions) AddRow(action);
        foreach (var action in PanelKeys.Actions) AddLocalRow(action);
        ShowTab(false);
    }

    private (Button Key, Button Reset, TextBlock State) MakeRow(StackPanel host, string id, string label, bool primary, Button? clear = null)
    {
        if (host.Children.Count != 0) host.Children.Add(new Border { Style = (Style)FindResource("SeparatorLine") });
        var line = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
        var reset = new Button
        {
            Style = (Style)FindResource("Icon"), Width = 25, Height = 29, Margin = new Thickness(4, 0, -3, 0),
            ToolTip = primary ? "恢复「" + label + "」默认快捷键" : "清除「" + label + "」快捷键",
            Content = new Symbol { Kind = primary ? "Return" : "Close", Width = 15, Height = 15 }
        };
        var key = new Button
        {
            Style = (Style)FindResource("Flat"), Padding = new Thickness(9, 0, 9, 0), Height = 31,
            MinWidth = 74, MaxWidth = 155, FontSize = 12.5, ToolTip = "录制「" + label + "」快捷键"
        };
        AutomationProperties.SetAutomationId(key, "Bind" + id);
        AutomationProperties.SetAutomationId(reset, (clear == null ? "Clear" : "Default") + id);
        AutomationProperties.SetName(reset, (string)reset.ToolTip);
        DockPanel.SetDock(reset, Dock.Right);
        DockPanel.SetDock(key, Dock.Right);
        line.Children.Add(reset);
        if (clear != null)
        {
            DockPanel.SetDock(clear, Dock.Right);
            line.Children.Add(clear);
        }
        line.Children.Add(key);
        line.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
        var state = new TextBlock { Style = (Style)FindResource("Small"), Margin = new Thickness(0, 0, 0, 4) };
        state.SetResourceReference(ForegroundProperty, "Accent");
        host.Children.Add(line);
        host.Children.Add(state);
        return (key, reset, state);
    }

    private void AddRow(GlobalAction action)
    {
        bool primary = action == GlobalAction.History;
        var row = MakeRow(Actions, action.ToString(), HotKeys.Label(action), primary);
        rows.Add(action, row);
        row.Reset.Click += (_, _) => Assign(action, primary ? HotKeys.Default : "");
        row.Key.Click += (_, _) =>
        {
            if (saving) return;
            recording = recording == action ? null : action;
            if (recording != null) row.Key.Focus();
            Render();
        };
    }

    internal void Sync(Preferences next)
    {
        prefs = next;
        Render();
    }

    private static void Select(Button button, bool selected)
    {
        button.SetResourceReference(ForegroundProperty, selected ? "Accent" : "Secondary");
        if (selected) button.SetResourceReference(BackgroundProperty, "AccentSoft");
        else button.ClearValue(BackgroundProperty);
        button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        AutomationProperties.SetItemStatus(button, selected ? "已选" : "");
    }

    private static void Keycap(Button button, string label, string key, bool listening)
    {
        var title = listening ? "请按组合键…" : key == "" ? "未设置" : key.Replace(" + ", "+");
        button.Content = new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis };
        button.SetResourceReference(BackgroundProperty, listening ? "Action" : "Overlay");
        if (listening) button.Foreground = System.Windows.Media.Brushes.White;
        else button.SetResourceReference(ForegroundProperty, key.Length == 0 ? "Muted" : "Accent");
        AutomationProperties.SetName(button, label + "  " + title);
    }

    private void Render()
    {
        RenderPanel();
        foreach (var action in HotKeys.Actions)
        {
            var (button, reset, state) = rows[action];
            var key = HotKeys.Get(prefs, action);
            Keycap(button, HotKeys.Label(action), key, recording == action);
            reset.IsEnabled = key != "" && (action != GlobalAction.History || key != HotKeys.Default);
            var active = panel.ActiveBinding(action);
            state.Text = key == active ? "" : HotKeys.Reserved(prefs, key) ? "数字快选优先，已暂停此键。"
                : "该组合已被占用，稍后自动重试。";
            if (action == GlobalAction.History && key != active)
                state.Text += active != "" ? " 当前使用 " + active : " 可从托盘打开。";
            state.Visibility = state.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        Tip.SetResourceReference(ForegroundProperty, recording != null ? "Accent" : "Muted");
        Tip.Text = recording != null ? "按下组合键即可保存。Esc 取消，退格键重置此项。"
            : "点按键位后录制。用 Ctrl、Alt、Shift 中至少两个键，再加字母、数字、空格或功能键。";
        Select(Latest, !prefs.QuickFromView);
        Select(Current, prefs.QuickFromView);
        SourceNote.Text = (prefs.QuickFromView ? "取当前视图的第一条。面板关闭时沿用呼出偏好，无匹配则保留剪贴板。"
            : "始终取首页第一条，忽略当前搜索和分组。") +
            (prefs.AutoPaste ? "在目标应用按快贴键，无需打开面板。" : "已关闭自动粘贴，快贴键仅复制。");
        Select(Alt, prefs.Numbers == NumberModifier.Alt);
        Select(Ctrl, prefs.Numbers == NumberModifier.Control);
        Select(Both, prefs.Numbers == NumberModifier.ControlAlt);
        var modifier = HotKeys.ModifierName(HotKeys.Modifier(prefs.Numbers));
        NumberNote.Text = $"按住 {modifier} 查看编号，1–9 和 0 选取前十条。加 Shift 临时" +
            (prefs.PlainText ? "使用原格式。" : "使用纯文本。") +
            (prefs.Numbers == NumberModifier.Control ? "布局改用 Alt + 1–3。" : "支持数字小键盘。");
    }

    internal bool Recording => recording != null || localRecording != null;

    internal bool StopRecording()
    {
        if (!Recording) return false;
        recording = null;
        localRecording = null;
        Render();
        return true;
    }

    internal void CaptureKey(ModifierKeys modifiers, Key key)
    {
        if (!Recording) return;
        if (key == Key.Escape) { StopRecording(); return; }
        if (key is Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin) return;
        if (localRecording is { } local)
        {
            if (key is Key.Back or Key.Delete && modifiers == ModifierKeys.None) AssignLocal(local, "");
            else
            {
                string name = PanelKeys.Format(modifiers, key);
                if (name == "") LocalError("此组合受保护或不支持，请尝试 Alt 加字母或 F6 等功能键。");
                else AssignLocal(local, name);
            }
            return;
        }
        if (recording is not { } action) return;
        if (key is Key.Back or Key.Delete && modifiers == ModifierKeys.None)
        {
            Assign(action, action == GlobalAction.History ? HotKeys.Default : "");
            return;
        }
        var value = HotKeys.Format(modifiers, key);
        if (value == "") Tip.Text = "该组合受保护或不支持，请试用 Ctrl + Alt + 字母。";
        else Assign(action, value);
    }

    internal void CaptureBinding(string key)
    {
        if (localRecording != null) LocalError("此键正在用于全局操作，请先修改对应的全局快捷键。");
        else if (recording is { } action) Assign(action, key);
    }

    private void Assign(GlobalAction action, string value)
    {
        if (HotKeys.Conflict(prefs, action, value) is string message)
        {
            Tip.Text = message;
            Tip.SetResourceReference(ForegroundProperty, "Danger");
            return;
        }
        Change(p => HotKeys.Set(p, action, value));
    }

    private async void Change(Action<Preferences> mutate)
    {
        if (saving) return;
        StopRecording();
        saving = true;
        var next = prefs.Clone();
        mutate(next);
        try { await panel.SavePreferences(next); }
        finally { saving = false; }
    }

    private void NumberClicked(object sender, RoutedEventArgs e) =>
        Change(p => p.Numbers = sender == Alt ? NumberModifier.Alt : sender == Ctrl ? NumberModifier.Control : NumberModifier.ControlAlt);

    private void SourceClicked(object sender, RoutedEventArgs e) => Change(p => p.QuickFromView = sender == Current);

    private void OpenPresets(object sender, RoutedEventArgs e)
    {
        StopRecording();
        var menu = new ContextMenu { PlacementTarget = Presets, Placement = PlacementMode.Bottom };
        foreach (var label in HotKeys.Options)
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => Assign(GlobalAction.History, label);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }
}
