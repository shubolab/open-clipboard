using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using OpenClipboard.Core;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static ShortcutPage CheckPanelRecording(MainWindow panel, ShortcutPage keys, History history, Action<string> render)
    {
        void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Button Get(string id) => keys.LocalActions.Children.OfType<DockPanel>().SelectMany(line => line.Children.OfType<Button>())
            .Single(b => AutomationProperties.GetAutomationId(b) == id);
        void Updated(PanelAction action, string key)
        {
            WaitFor(() => PanelKeys.Get(history.Settings, action) == key, "save panel key " + action);
            Pump();
        }
        Click(keys.PanelTab);
        Pump();
        Check(keys.PanelSection.IsVisible && !keys.GlobalSection.IsVisible && keys.Ctrl.IsVisible, "show local key preferences");
        Check(!Get("DefaultPanelChoose").IsVisible && !Get("ClearPanelChoose").IsEnabled &&
            !panel.GroupButton.ToolTip.ToString().Contains("Ctrl+J"), "picker is available without a forced shortcut");
        render("panel-keys-default");
        Click(Get("BindPanelChoose"));
        keys.CaptureKey(ModifierKeys.Control, Key.J);
        Updated(PanelAction.Choose, "Ctrl + J");
        Check(Get("ClearPanelChoose").IsEnabled && panel.GroupButton.ToolTip.ToString().Contains("Ctrl+J"),
            "optional key can be assigned");
        Click(Get("BindPanelNext"));
        panel.RefreshKeyboardLabels();
        Check(keys.Recording && Get("BindPanelNext").ToolTip.ToString().Contains(
            Platform.KeyboardLayout.Display("Ctrl + Shift + ]")), "layout refresh keeps recording and describes actual alias");
        keys.CaptureKey(ModifierKeys.Control, Key.C);
        Check(keys.Recording && keys.LocalTip.Text == Words.ReservedPanel, "leave ordinary copy alone");
        keys.CaptureKey(ModifierKeys.Control, Key.J);
        Check(keys.Recording && keys.LocalTip.Text.Contains(Words.QuickGroup), "conflict with panel");
        keys.CaptureBinding(HotKeys.Default);
        Check(keys.Recording && keys.LocalTip.Text == Words.InUseGlobal, "active WM_HOTKEY cannot change application state when recording");
        keys.CaptureKey(ModifierKeys.None, Key.F6);
        Updated(PanelAction.Next, "F6");
        Check(!Get("BindPanelNext").ToolTip.ToString().Contains("Ctrl"), "discontinued alias disappears on reassignment");
        Click(Get("ClearPanelChoose"));
        Updated(PanelAction.Choose, "");
        Check(!Get("ClearPanelChoose").IsEnabled && !panel.GroupButton.ToolTip.ToString().Contains("Ctrl+J"),
            "clear removes picker hint");
        Click(Get("BindPanelChoose"));
        keys.CaptureKey(ModifierKeys.Alt, Key.J);
        Updated(PanelAction.Choose, "Alt + J");
        Check(panel.GroupButton.ToolTip.ToString().Contains("Alt+J"), "chooser hint reflects actual key");
        Click(Get("BindPanelChoose"));
        keys.CaptureKey(ModifierKeys.Alt, Key.OemOpenBrackets);
        Updated(PanelAction.Choose, "Alt + [");
        panel.RefreshKeyboardLabels();
        string displayed = Platform.KeyboardLayout.Display("Alt+[");
        Check(AutomationProperties.GetName(Get("BindPanelChoose")).EndsWith(displayed) &&
            panel.GroupButton.ToolTip.ToString().Contains(displayed) &&
            PanelKeys.Get(history.Settings, PanelAction.Choose) == "Alt + [", "layout-aware labels separate from saved binding");
        Click(Get("BindPanelChoose"));
        keys.CaptureKey(ModifierKeys.Alt, Key.J);
        Updated(PanelAction.Choose, "Alt + J");
        Click(Get("ClearPanelPrevious"));
        Updated(PanelAction.Previous, "");
        Check(!Get("ClearPanelPrevious").IsEnabled && Get("DefaultPanelPrevious").IsEnabled, "clear and reset are independent");
        Click(Get("DefaultPanelPrevious"));
        Updated(PanelAction.Previous, "Ctrl + Shift + Tab");
        Click(Get("BindPanelReset"));
        keys.CaptureKey(ModifierKeys.Control, Key.D9);
        Updated(PanelAction.Reset, "Ctrl + 9");
        render("panel-keys");
        Click(keys.Ctrl);
        WaitFor(() => history.Settings.Numbers == NumberModifier.Control, "change digits");
        Pump();
        Check(keys.LocalActions.Children.OfType<TextBlock>().Any(t => t.IsVisible && t.Text == Words.PausedKey), "suspension is visible");
        panel.Width = 366;
        render("panel-keys-small");
        Check(keys.ReservedNote.IsVisible && keys.ReservedNote.ActualWidth < panel.ActualWidth - 40 &&
            (Words.IsChinese || keys.ReservedNote.ActualHeight >= 36 &&
                !keys.NumberNote.Text.Contains(".Add") && !keys.NumberNote.Text.Contains(".Layouts") &&
                !keys.SourceNote.Text.Contains(".Use")), "narrow shortcut notes wrap and separate sentences");
        panel.Width = 436;
        Click(keys.Alt);
        WaitFor(() => history.Settings.Numbers == NumberModifier.Alt, "free digits");
        Pump();
        Check(!panel.DispatchPanelKey(ModifierKeys.None, Key.F6, false), "no history shortcuts in settings");
        panel.ShowHistory();
        panel.ChangeFilter(Filter.All);
        panel.Search.Text = "湖畔";
        KeyDown(panel, Key.F6);
        Pump();
        Check(panel.Search.Text == "湖畔" && !panel.DispatchPanelKey(ModifierKeys.Control, Key.Tab, false),
            "custom group navigation retains search and disables old shortcut");
        Check(panel.DispatchPanelKey(ModifierKeys.Control, Key.D9, false), "restored digit key");
        Pump();
        Check(panel.Search.Text == "" && panel.List.Items.Count == 8, "local reset returns to start");
        KeyDown(panel, Key.F1);
        var help = (GuidePage)panel.Page.Content;
        var labels = help.KeysSection.Children.OfType<Border>().SelectMany(item =>
            ((StackPanel)item.Child).Children.OfType<DockPanel>()).SelectMany(pair =>
            pair.Children.OfType<Border>()).Select(b => ((TextBlock)b.Child).Text).ToArray();
        Check(labels.Contains("F6") && labels.Contains("Alt + J") && labels.Contains("Ctrl + 9") &&
            !labels.Contains("Ctrl + Tab"), "guide reflects assigned and disabled defaults");
        panel.Shortcuts();
        keys = (ShortcutPage)panel.Page.Content;
        Pump();
        Click(keys.PanelTab);
        Click(keys.RestorePanel);
        WaitFor(() => history.Settings.PanelBindings == null, "restore default panel bindings");
        Pump();
        Check(PanelKeys.Get(history.Settings, PanelAction.Choose) == "" &&
            PanelKeys.Get(history.Settings, PanelAction.Next) == "Ctrl + Tab" && history.Settings.QuickKey != "" &&
            history.Settings.QuickFromView && !keys.RestorePanel.IsEnabled, "restore preserves global actions, quick paste source and digit modifier");
        return keys;
    }
}
