using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckTrayOptions(string path, SerialWorker worker, bool screenshots)
    {
        if (screenshots) Directory.CreateDirectory(".build/previews");
        static void Ignore() { }
        static void Toggle(CheckBox toggle, bool value)
        {
            toggle.IsChecked = value;
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        var prefs = new Preferences { Anchor = PanelAnchor.Taskbar };
        Check(prefs.TrayVisible(HotKeys.Default) && prefs.AnchorOptions.Count() == 4, "tray shown by default");
        prefs.HideTrayIcon = true;
        Check(prefs.Anchor == PanelAnchor.Pointer && !prefs.AnchorOptions.Contains(PanelAnchor.Taskbar),
            "no taskbar anchoring without the tray icon");
        prefs.Anchor = PanelAnchor.Taskbar;
        Check(prefs.Anchor == PanelAnchor.Pointer, "stale menu cannot restore incompatible anchor");
        foreach (var mode in new[] { PanelAnchor.Center, PanelAnchor.Previous, PanelAnchor.Pointer })
        {
            var copy = new Preferences { Anchor = mode, HideTrayIcon = true };
            copy.Validate();
            Check(copy.Anchor == mode && !copy.TrayVisible(copy.HotKey), "other placements survive " + mode);
        }
        using (var badge = Tray.PausedIcon())
        using (var pixels = badge.ToBitmap())
            Check(pixels.Width >= 16 && pixels.Height >= 16 &&
                pixels.GetPixel(pixels.Width / 2, pixels.Height / 2).A > 0, "embedded paused artwork works at the shell size");
        using (var tray = new Tray(Dispatcher.CurrentDispatcher, Ignore, Ignore, Ignore, Ignore, Ignore,
            Ignore, Ignore, Ignore, Ignore, _ => { }, _ => { }, Ignore, Ignore, Ignore, Ignore))
        {
            Check(!tray.Visible, "tray starts unpublished");
            tray.Update(prefs.HotKey, prefs, "", "", "");
            Check(!tray.Visible && !tray.ShowsPause, "no tray flash on hidden startup");
            prefs.Paused = true;
            tray.Update(HotKeys.Options[1], prefs, "", "", "");
            Check(tray.Visible && tray.ShowsPause, "fallback temporarily shows paused tray");
            tray.Update("", prefs, "", "", "");
            Check(tray.Visible, "all shortcuts busy still leaves a route to history");
            tray.Update(prefs.HotKey, prefs, "", "", "");
            Check(!tray.Visible && tray.LastClick == null, "preferred shortcut returns and stale pointer is cleared");
            prefs.HideTrayIcon = false;
            prefs.Paused = false;
            tray.Update(prefs.HotKey, prefs, "", "", "");
            Check(tray.Visible && !tray.ShowsPause, "resume restores the main artwork");
        }
        using (var store = new History(path))
        {
            var initial = store.Settings.Clone();
            initial.Paused = true;
            initial.WelcomePending = false;
            store.Save(initial);
            var panel = new MainWindow(store, worker)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -22000, Top = -22000, ShowActivated = false, ShowInTaskbar = false, Width = 436, Height = 672
            };
            panel.Show();
            panel.Settings();
            Pump();
            var page = (SettingsPage)panel.Page.Content;
            page.SelectSection(SettingsSection.General);
            Pump();
            void FocusTray(string name)
            {
                page.Scroll.ScrollToVerticalOffset(Math.Max(0, page.ShowTray.TranslatePoint(new Point(), page.Scroll).Y +
                    page.Scroll.VerticalOffset - 122));
                RenderExample(panel, name, screenshots);
            }
            FocusTray("tray-status");
            Check(page.ShowTray.IsChecked == true && page.TrayPreview.Tag is true &&
                page.TrayNote.Text.Contains(Words.TrayPositionChange), "explain anchor change before hiding");
            Toggle(page.ShowTray, false);
            WaitFor(() => store.Settings.HideTrayIcon && page.TrayNote.Text.Contains(HotKeys.Default), "tray switch saved");
            Check(page.AnchorLabel.Text == Words.Pointer && panel.HideWindow.ToolTip as string == Words.HideBackgroundTip &&
                store.Settings.Paused && page.Record.ToolTip as string == Words.CaptureKeys, "hidden tray labels match behavior");
            Theme.Apply("Dark");
            panel.Width = 366;
            panel.Height = 586;
            Pump();
            FocusTray("tray-hidden");
            Check(page.TrayNote.ActualHeight > 22 && page.Scroll.ScrollableWidth == 0, "tray note wraps on narrow settings");
            Toggle(page.RecallStandalone, true);
            WaitFor(() => store.Settings.RecallStandalone && page.RecallNote.Text == Words.RecallWithoutTray,
                "recall shortcut with no tray");
            panel.Guide(GuideSection.Welcome);
            Check(panel.Page.Content is GuidePage guide && guide.CaptureHint.Text == Words.WelcomePanelResume,
                "welcome does not send users to a hidden icon");
            panel.ShowHistory();
            var menu = panel.LayoutMenu(true).Items.OfType<MenuItem>().Select(i => (i.Header as TextBlock)?.Text).ToArray();
            Check(menu.Contains(Words.SaveClipboardNow) && menu.Contains(Words.ClearCurrentMenu) && menu.Contains(Words.ResumeClipboard),
                "manual clipboard commands remain reachable");
            panel.Settings();
            page = (SettingsPage)panel.Page.Content;
            Pump();
            Toggle(page.ShowTray, true);
            WaitFor(() => !store.Settings.HideTrayIcon && page.RecallNote.Text == Words.StandaloneHelp, "restore tray");
            Check(page.AnchorLabel.Text == Words.Pointer && store.Settings.AnchorOptions.Count() == 4,
                "showing the icon does not move the next panel unexpectedly");
            Toggle(page.ShowTray, false);
            WaitFor(() => store.Settings.HideTrayIcon, "persist the user preference");
            Pump();
            panel.Hide();
            panel.Disconnect();
            panel.Close();
        }
        using var reopened = new History(path);
        Check(reopened.Settings.HideTrayIcon && reopened.Settings.Anchor == PanelAnchor.Pointer &&
            reopened.Settings.Paused && !reopened.Settings.TrayVisible(HotKeys.Default), "restart restores tray and placement choices");
        Theme.Apply("Light");
        CheckFloatingButtons(Path.Combine(path, "buttons"), worker, screenshots);
    }

    private static void CheckFloatingButtons(string path, SerialWorker worker, bool screenshots)
    {
        var unknown = new Preferences { PanelButtons = (FloatingButtons)99 };
        unknown.Validate();
        Check(unknown.PanelButtons == FloatingButtons.Both, "unknown button layout returns to the default");
        using (var store = new History(path))
        {
            store.Save(new Preferences { WelcomePending = false, Paused = true });
            store.Add(Text("湖畔春日"));
            var panel = new MainWindow(store, worker)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -22000, Top = -22000, ShowActivated = false, ShowInTaskbar = false, Width = 436, Height = 660
            };
            void Click(Button button)
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump();
            }
            void CommandFromMenu(string label)
            {
                panel.LayoutMenu(true).Items.OfType<MenuItem>().Single(i => (i.Header as TextBlock)?.Text == label)
                    .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Pump();
            }
            SettingsPage OpenChoices()
            {
                panel.Settings();
                var settings = (SettingsPage)panel.Page.Content;
                settings.SelectSection(SettingsSection.General);
                Pump();
                settings.Scroll.ScrollToVerticalOffset(Math.Max(0, settings.WindowChoices.TranslatePoint(
                    new Point(), settings.Scroll).Y + settings.Scroll.VerticalOffset - 138));
                Pump();
                return settings;
            }
            panel.Open(floating: true);
            WaitFor(() => panel.WindowMode.IsVisible && panel.StayButton.IsVisible, "both buttons visible by default");
            panel.Width = 366;
            panel.Height = 598;
            var page = OpenChoices();
            Click(page.PinOnly);
            WaitFor(() => store.Settings.PanelButtons == FloatingButtons.Pin && page.WindowChoiceNote.Text == Words.PinButtonHelp,
                "switch to single pin");
            RenderExample(panel, "pin-options", screenshots);
            foreach (Button choice in page.WindowChoices.Children)
                Check(((FrameworkElement)choice.Content).ActualWidth + 8 <= choice.ActualWidth,
                    "title bar choice fits at minimum width: " + choice.Name);
            panel.ShowHistory();
            Pump();
            Check(panel.StayButton.IsVisible && !panel.WindowMode.IsVisible, "single pin on panel");
            Click(panel.StayButton);
            Check(panel.Topmost && panel.PinIcon.Kind == "PinOn", "button reflects pinned state");
            CommandFromMenu(Words.Standalone);
            Check(!panel.Topmost && panel.StayButton.IsVisible && panel.WindowMode.IsVisible &&
                panel.ModeIcon.Kind == "Collapse", "independent window has both actions");
            Click(panel.WindowMode);
            Check(panel.Topmost && !panel.WindowMode.IsVisible, "pin retained when returning to panel");
            page = OpenChoices();
            Click(page.WindowOnly);
            WaitFor(() => store.Settings.PanelButtons == FloatingButtons.Window && page.WindowChoiceNote.Text == Words.WindowButtonHelp,
                "switch to window only");
            panel.ShowHistory();
            Pump();
            Check(panel.Topmost && panel.StayButton.IsVisible && !panel.WindowMode.IsVisible, "pinned panel offers unpin");
            Click(panel.StayButton);
            Check(!panel.Topmost && !panel.StayButton.IsVisible && panel.WindowMode.IsVisible, "single window button");
            CommandFromMenu(Words.Sticky);
            Check(panel.Topmost && panel.StayButton.IsVisible && !panel.WindowMode.IsVisible, "pin via Settings menu");
            Click(panel.StayButton);
            panel.Hide();
            panel.Disconnect();
            panel.Close();
        }
        using var reopened = new History(path);
        Check(reopened.Settings.PanelButtons == FloatingButtons.Window, "persist compact panel preference");
    }
}
