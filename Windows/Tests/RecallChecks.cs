using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckRecall(SerialWorker io, bool screenshots)
    {
        if (screenshots) Directory.CreateDirectory(".build/previews");
        using var store = History.Demo(Examples.Create(DateTime.Now));
        var prefs = store.Settings.Clone();
        prefs.Resume = ResumeMode.Reset;
        prefs.QuickFromView = true;
        store.Save(prefs);
        var panel = new MainWindow(store, io)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -22900, Top = -24000,
            ShowActivated = false, ShowInTaskbar = false, Width = 816, Height = 736
        };
        void Click(Button b)
        {
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
        }
        void Activate(bool shortcut)
        {
            panel.Toggle(shortcut);
            Pump();
        }
        panel.Open();
        panel.Settings();
        Pump();
        var settings = (SettingsPage)panel.Page.Content;
        settings.SelectSection(SettingsSection.General);
        Check(!store.Settings.RecallStandalone && settings.RecallStandalone.IsChecked == false &&
            settings.RecallNote.Text.Contains("浮窗"), "immediate paste remains default for Windows users");
        settings.RecallStandalone.IsChecked = true;
        settings.RecallStandalone.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => store.Settings.RecallStandalone && settings.RecallNote.Text.Contains("托盘"), "opt in to window recall");
        settings.RecallNote.BringIntoView();
        Pump();
        settings.Scroll.ScrollToVerticalOffset(Math.Max(0, settings.RecallStandalone.TranslatePoint(new Point(), settings.Scroll).Y +
            settings.Scroll.VerticalOffset - 300));
        RenderExample(panel, "recall", screenshots);
        panel.Width = 366;
        panel.Height = 418;
        Pump();
        settings.Scroll.ScrollToVerticalOffset(Math.Max(0, settings.RecallStandalone.TranslatePoint(new Point(), settings.Scroll).Y +
            settings.Scroll.VerticalOffset - 76));
        RenderExample(panel, "recall-narrow", screenshots);
        Check(settings.RecallNote.ActualHeight > 23 && settings.RecallNote.ActualWidth > 200, "help wraps at minimum width");
        panel.Width = 816;
        panel.Height = 736;
        panel.ShowHistory();
        panel.ChangeFilter("Text");
        panel.Search.Text = "收藏";
        panel.Search.Select(1, 1);
        Pump();
        long chosen = ((Row)panel.List.SelectedItem).Clip.Id;
        Click(panel.StayButton);
        Check(panel.Topmost && ((string)panel.StayButton.ToolTip).Contains("置顶"), "independent window is on top");
        Activate(false);
        Check(!panel.IsVisible && panel.HistorySuspended && panel.List.ItemsSource == null &&
            panel.QuickQuery() == ("Text", "收藏"), "left click hides and suspends without dismissing the view");
        var edit = panel.ModifyLibrary(h => h.Add(new Entry(Clip.FromText("收藏一条新记录", "notepad"))));
        WaitFor(() => edit.IsCompleted && !edit.IsFaulted, "capture during tray hide");
        Activate(true);
        Check(panel.IsVisible && panel.Topmost && !panel.HistorySuspended && panel.ModeIcon.Kind == "Collapse" &&
            panel.Search.Text == "收藏" && panel.List.Items.Count == 2 && ((Row)panel.List.SelectedItem).Clip.Id == chosen &&
            panel.ConfirmVerb.Text == "复制", "history shortcut restores independent view without enabling automatic paste");
        Click(panel.WindowMode);
        Check(!panel.Topmost && panel.ModeIcon.Kind == "Expand" && panel.Search.Text == "收藏" &&
            panel.ConfirmVerb.Text == "复制" && ((Row)panel.List.SelectedItem).Clip.Id == chosen, "switch without any external origin");
        panel.Search.Select(1, 1);
        Click(panel.WindowMode);
        Check(panel.Topmost && panel.Search.SelectedText == "藏", "restore standalone pin without changing search selection");
        Click(panel.StayButton);
        panel.WindowState = WindowState.Maximized;
        Pump();
        Click(panel.Minimize);
        Check(panel.HistorySuspended, "suspend a maximized window");
        Activate(true);
        Check(panel.IsVisible && panel.WindowState == WindowState.Maximized && !panel.HistorySuspended &&
            panel.List.SelectedIndex == 1, "shortcut reopens at original maximization");
        panel.WindowState = WindowState.Normal;
        panel.Detail(null, true);
        var draft = (DetailPage)panel.Page.Content;
        draft.Body.Text = "未完成";
        Activate(false);
        Check(!panel.IsVisible && panel.HistorySuspended && draft.Dirty, "tray temporarily hides unsaved draft");
        Activate(false);
        Check(panel.IsVisible && !panel.HistorySuspended && panel.Page.Content == draft &&
            draft.Body.Text == "未完成", "tray restore keeps inline draft");
        draft.Body.Clear();
        panel.ShowHistory();
        panel.Close();
        Pump();
        Activate(true);
        Check(panel.IsVisible && !panel.Topmost && panel.ModeIcon.Kind == "Expand" && panel.Search.Text == "" &&
            panel.List.Items.Count == 9, "close cancels recall and next shortcut goes to floating mode");
        Click(panel.StayButton);
        Click(panel.WindowMode);
        Check(!panel.Topmost && panel.ModeIcon.Kind == "Collapse", "pinned float leaves independent window unchanged");
        Click(panel.WindowMode);
        Check(panel.Topmost && ((string)panel.StayButton.ToolTip).Contains("浮窗"), "pinned float is remembered");
        panel.Hide();
        panel.Disconnect();
        panel.Close();
    }
}
