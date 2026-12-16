using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

public partial class ShortcutPage
{
    private readonly Dictionary<PanelAction, (Button Key, Button Reset, Button Clear, TextBlock State)> localRows = [];
    private PanelAction? localRecording;

    private void ShowTab(bool local)
    {
        recording = null;
        localRecording = null;
        PanelSection.Visibility = local ? Visibility.Visible : Visibility.Collapsed;
        GlobalSection.Visibility = local ? Visibility.Collapsed : Visibility.Visible;
        Select(GlobalTab, !local);
        Select(PanelTab, local);
        Scroller.ScrollToTop();
        Render();
    }

    private void TabClicked(object sender, RoutedEventArgs e) => ShowTab(sender == PanelTab);

    private void AddLocalRow(PanelAction action)
    {
        string label = PanelKeys.Label(action);
        var clear = new Button
        {
            Style = (Style)FindResource("Icon"), Width = 25, Height = 29, Margin = new Thickness(4, 0, 0, 0),
            ToolTip = "清除「" + label + "」快捷键", Content = new Symbol { Kind = "Close", Width = 15, Height = 15 }
        };
        AutomationProperties.SetAutomationId(clear, "ClearPanel" + action);
        AutomationProperties.SetName(clear, (string)clear.ToolTip);
        var (key, reset, state) = MakeRow(LocalActions, "Panel" + action, label, true, clear);
        reset.ToolTip += "  " + PanelKeys.Default(action);
        localRows.Add(action, (key, reset, clear, state));
        key.Click += (_, _) =>
        {
            if (saving) return;
            localRecording = localRecording == action ? null : action;
            if (localRecording != null) key.Focus();
            Render();
        };
        reset.Click += (_, _) => AssignLocal(action, PanelKeys.Default(action));
        clear.Click += (_, _) => AssignLocal(action, "");
    }

    private void RenderPanel()
    {
        foreach (var action in PanelKeys.Actions)
        {
            var (key, reset, clear, state) = localRows[action];
            string name = PanelKeys.Get(prefs, action);
            Keycap(key, PanelKeys.Label(action), name, localRecording == action);
            reset.IsEnabled = name != PanelKeys.Default(action);
            clear.IsEnabled = name != "";
            state.Text = PanelKeys.Reserved(prefs, name) ? "数字快选、格式切换或布局优先，已暂停此键。" : "";
            state.Visibility = state.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        RestorePanel.IsEnabled = prefs.PanelBindings?.Count > 0;
        LocalTip.SetResourceReference(ForegroundProperty, localRecording == null ? "Muted" : "Accent");
        LocalTip.Text = localRecording != null ? "按下组合键即可保存。Esc 取消，退格键清除。" :
            "只在历史面板生效。点击键位后按新组合，或使用 F6 等功能键。";
    }

    private void LocalError(string text)
    {
        LocalTip.SetResourceReference(ForegroundProperty, "Danger");
        LocalTip.Text = text;
        LocalTip.BringIntoView();
    }

    private void AssignLocal(PanelAction action, string key)
    {
        if (PanelKeys.Conflict(prefs, action, key) is string conflict) { LocalError(conflict); return; }
        Change(p => PanelKeys.Set(p, action, key));
    }

    private void RestoreClicked(object sender, RoutedEventArgs e) => Change(p => p.PanelBindings = null);
}
