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
            ToolTip = primary ? Words.RestoreKeyPrefix + label + Words.DefaultKeySuffix : Words.ClearKeyPrefix + label + Words.KeySuffix,
            Content = new Symbol { Kind = primary ? "Return" : "Close", Width = 15, Height = 15 }
        };
        var key = new Button
        {
            Style = (Style)FindResource("Flat"), Padding = new Thickness(9, 0, 9, 0), Height = 31,
            MinWidth = 74, MaxWidth = 155, FontSize = 12.5, ToolTip = Words.RecordKeyPrefix + label + Words.KeySuffix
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
        AutomationProperties.SetItemStatus(button, selected ? Words.Selected : "");
    }

    private static void Keycap(Button button, string label, string key, bool listening)
    {
        var title = listening ? Words.PressKeys : key == "" ? Words.Unset : key.Replace(" + ", "+");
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
            state.Text = key == active ? "" : HotKeys.Reserved(prefs, key) ? Words.ConflictingKeys
                : Words.KeyInUse;
            if (action == GlobalAction.History && key != active)
                state.Text += active != "" ? Words.ActiveKey + active : Words.OpenFromTray;
            state.Visibility = state.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        Tip.SetResourceReference(ForegroundProperty, recording != null ? "Accent" : "Muted");
        Tip.Text = recording != null ? Words.RecordPanel
            : Words.ShortcutInstructions;
        Select(Latest, !prefs.QuickFromView);
        Select(Current, prefs.QuickFromView);
        var gap = Words.IsChinese ? "" : " ";
        SourceNote.Text = (prefs.QuickFromView ? Words.QuickCurrent : Words.QuickRecent) + gap +
            (prefs.AutoPaste ? Words.QuickHint : Words.QuickCopy);
        Select(Alt, prefs.Numbers == NumberModifier.Alt);
        Select(Ctrl, prefs.Numbers == NumberModifier.Control);
        Select(Both, prefs.Numbers == NumberModifier.ControlAlt);
        NumberNote.Text = prefs.PasteKeys.DigitHint + gap +
            (prefs.Numbers == NumberModifier.Control ? Words.LayoutAlt : Words.NumericPad);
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
                if (name == "") LocalError(Words.ReservedPanel);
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
        if (value == "") Tip.Text = Words.ReservedGlobal;
        else Assign(action, value);
    }

    internal void CaptureBinding(string key)
    {
        if (localRecording != null) LocalError(Words.InUseGlobal);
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
