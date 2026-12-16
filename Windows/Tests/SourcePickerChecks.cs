using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckSourcePicker(SerialWorker io, bool screenshots)
    {
        if (screenshots) Directory.CreateDirectory(".build/previews");
        using var store = History.Demo(Examples.Demo(DateTime.Now));
        var panel = new MainWindow(store, io)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -22600, Top = -21700,
            ShowInTaskbar = false, Width = 366, Height = 478
        };
        panel.Show();
        WaitFor(() => panel.List.Items.Count == 9 && panel.List.IsHitTestVisible, "load source picker fixtures");
        panel.EditGroup(null, true);
        Pump();
        var editor = (GroupEditor)panel.Page.Content;
        var rule = (RuleEditor)editor.Rules.Children[0];
        const string original = "记事本, chrome, DrawingKit.exe";
        rule.Set(new SmartRule(RuleField.Source, original));
        SourcePicker Open()
        {
            rule.Sources.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            return editor.Sources.Content as SourcePicker ?? throw new Exception("source overlay is missing");
        }
        var picker = Open();
        bool Press(Key key, ModifierKeys mods = ModifierKeys.None, bool repeat = false) => picker.HandleKey(key, mods, repeat);
        void Compose()
        {
            picker.Composing(true);
            picker.Search.Text = "记事";
            var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(picker), 0, Key.Escape)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            picker.Search.RaiseEvent(escape);
            Check(!escape.Handled && picker.IsVisible && picker.ComposingText && !picker.All.IsEnabled &&
                !picker.Commit.IsEnabled && !Press(Key.Enter) && !Press(Key.A, ModifierKeys.Control),
                "return Escape and commands to the input method during composition");
            picker.Composing(false);
            Check(picker.List.Items.Count == 1 && picker.List.IsEnabled, "finish composition before filtering");
        }
        Compose();
        Check(picker.Search.IsKeyboardFocusWithin && !Press(Key.A, ModifierKeys.Control), "Ctrl+A selects only search text");
        ApplicationCommands.SelectAll.Execute(null, picker.Search);
        Check(picker.Search.SelectedText == "记事" && picker.ResultCount.Text == "1 / 1", "unchanged checks after selecting query");
        Check(Press(Key.Down) && picker.List.IsKeyboardFocusWithin && Press(Key.A, ModifierKeys.Control | ModifierKeys.Shift),
            "enter list and uncheck results by keyboard");
        Check(picker.ResultCount.Text == "0 / 1" && picker.Count.Text.Contains("2 个应用") &&
            picker.Value.Contains("DrawingKit.exe") && !picker.Value.Contains("notepad"), "retain hidden and manual entries");
        Check(Press(Key.A, ModifierKeys.Control) && picker.ResultCount.Text == "1 / 1" && Press(Key.Space, repeat: true)
            && picker.ResultCount.Text == "1 / 1" && Press(Key.Space) && picker.ResultCount.Text == "0 / 1",
            "list Ctrl+A checks only results and Space ignores autorepeat");
        Check(Press(Key.Up) && picker.Search.IsKeyboardFocusWithin && Press(Key.Down) && Press(Key.F, ModifierKeys.Control)
            && picker.Search.SelectedText == "记事", "navigate between results and query");
        picker.Search.Text = "e";
        RenderExample(panel, "sources-narrow", screenshots);
        Check(picker.ResultCount.Text == "2 / 7" && picker.ResultCount.ActualWidth >= 20 && picker.Count.ActualWidth > 88 && picker.Commit.IsVisible, "narrow counts remain visible");
        Theme.Apply("Dark");
        panel.Height = 640;
        picker.Search.Clear();
        RenderExample(panel, "sources-dark", screenshots);
        Theme.Apply("Light");
        KeyDown(picker.Search, Key.Escape);
        Check(editor.Sources.Content == null && rule.Input.Text == original && rule.Input.IsKeyboardFocusWithin,
            "cancel leaves original aliases and spelling intact and returns focus");
        picker = Open();
        picker.Clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!picker.Commit.IsEnabled && Press(Key.Enter) && picker.IsVisible, "cannot submit an empty source condition");
        picker.Search.Text = "Chrome.exe";
        Check(Press(Key.Down) && Press(Key.Space) && Press(Key.Enter) && rule.Input.Text == "Chrome",
            "apply precise executable after choosing a result");
        panel.ShowHistory();
        panel.ManageExcludedApps();
        var privacy = (ExcludedAppsPage)panel.Page.Content;
        privacy.FromHistory.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
        picker = (SourcePicker)privacy.Picker.Content;
        Compose();
        KeyDown(picker.Search, Key.Escape);
        Check(privacy.Home.IsVisible && privacy.Picker.Content == null, "after composition Escape only closes picker");
        var full = string.Join(",", Enumerable.Range(0, ProcessNames.MaxItems).Select(n => "App" + n));
        picker = new SourcePicker(store.Items, full, panel.ApplicationIcons, excluding: true);
        picker.Include(["APP0"]);
        Check(!picker.Commit.IsEnabled && picker.Value == "", "browsing excludes existing names too");
        picker.Include(["NewApp"]);
        Check(!picker.Commit.IsEnabled && picker.Count.Text.Contains("上限"), "check combined exclusion limits before commit");
        panel.Hide();
        panel.Disconnect();
        panel.Close();
    }
}
