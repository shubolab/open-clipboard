using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using OpenClipboard.Core;
using OpenClipboard.UI;
using OpenClipboard.Platform;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static SettingsPage CheckSections(MainWindow panel, History history, Action<string> render)
    {
        panel.Settings();
        Pump();
        var page = (SettingsPage)panel.Page.Content;
        page.SelectSection(SettingsSection.General);
        render("settings");
        Check(page.AdaptRich.IsChecked == true && !history.Settings.OriginalRichColors, "adaptive previews by default");
        Theme.Apply("Dark");
        render("settings-rich-dark");
        foreach (bool enabled in new[] { false, true })
        {
            page.AdaptRich.IsChecked = enabled;
            page.AdaptRich.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(() => history.Settings.OriginalRichColors == !enabled && page.AdaptRich.IsChecked == enabled,
                "persist preview colors " + enabled);
            Pump();
            if (!enabled) render("settings-rich-source");
        }
        Theme.Apply("Light");
        page.AnchorButton.BringIntoView();
        Pump();
        Check(page.AnchorButton.IsVisible && page.AnchorLabel.Text.Length > 0 && page.AnchorNote.Text.Length > 0 &&
            System.Windows.Automation.AutomationProperties.GetItemStatus(page.AnchorButton) == page.AnchorLabel.Text,
            "placement control shows and announces its active mode");
        page.Scroll.ScrollToTop();
        Check(page.FormatNote.Text.Contains("Shift + Enter") && page.FormatNote.Text.Contains("纯文本"),
            "default paste guidance includes the effective format");
        void Choose(Button button, string expected)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(() => page.FormatNote.Text.Contains(expected), "updated format hint " + expected);
            Pump();
            Check(System.Windows.Automation.AutomationProperties.GetItemStatus(button) == "已选中",
                "current format choice announced");
        }
        Choose(page.UseNone, "右键菜单");
        Choose(page.UseCtrl, "Ctrl + C 仍按默认");
        Choose(page.UseAlt, "数字快选也会直接使用纯文本");
        Check(panel.PasteKeys.Shared && page.FormatNote.Text.Contains("Ctrl + Alt + C"), "shared Alt with digits");
        page.Scroll.ScrollToEnd();
        render("format-keys");
        Choose(page.UseShift, "Shift + Enter");
        page.Scroll.ScrollToTop();
        Pump();
        Check(page.Sections.Columns == 4 && page.Shortcut.IsVisible && !page.ManageApps.IsVisible, "compact settings navigation");
        Check(page.HandleKey(Key.Tab, ModifierKeys.Control), "settings next section");
        render("settings-privacy");
        Check(page.ManageApps.IsVisible && page.Record.IsVisible && !page.Limit.IsVisible, "together on privacy page");
        CheckCommandUi(panel, history, page);
        page.HandleKey(Key.D3, ModifierKeys.Control);
        render("storage");
        Check(page.Limit.IsVisible && page.Backup.IsVisible && page.ResetData.IsVisible && page.Scroll.VerticalOffset == 0,
            "all retention, backup, migration and reset actions on the data page");
        panel.Width = 366;
        panel.Height = 418;
        Pump();
        Check(page.HandleKey(Key.PageDown, ModifierKeys.None), "page down from the settings navigation");
        Pump();
        Check(page.Scroll.VerticalOffset > 0 && page.Data.IsVisible, "page down scrolls the active category");
        Check(page.HandleKey(Key.PageUp, ModifierKeys.None), "page up from the settings navigation");
        Pump();
        Check(page.Scroll.VerticalOffset < 1, "page up returns to top");
        Check(page.HandleKey(Key.End, ModifierKeys.Control), "jump to end of settings category");
        Pump();
        double offset = page.Scroll.VerticalOffset;
        Check(Math.Abs(page.Scroll.ScrollableHeight - offset) < 1, "Ctrl+End reaches the last setting");
        var horizontal = new ScrollBar
        {
            Style = (Style)page.FindResource(typeof(ScrollBar)),
            Orientation = Orientation.Horizontal, Minimum = 0, Maximum = 180, Value = 30, ViewportSize = 72
        };
        horizontal.ApplyTemplate();
        horizontal.Measure(new Size(220, 12));
        horizontal.Arrange(new Rect(0, 0, 220, 12));
        var slider = (Track)horizontal.Template.FindName("PART_Track", horizontal);
        Check(slider.Orientation == Orientation.Horizontal && !slider.IsDirectionReversed &&
            slider.Thumb.ActualWidth > 30 && slider.Thumb.ActualHeight <= 12 &&
            slider.IncreaseRepeatButton.Command == ScrollBar.PageRightCommand &&
            slider.DecreaseRepeatButton.Command == ScrollBar.PageLeftCommand,
            "horizontal scrollbars use horizontal geometry and left/right commands");
        var vertical = (ScrollBar)page.Scroll.Template.FindName("PART_VerticalScrollBar", page.Scroll);
        var track = (Track)vertical.Template.FindName("PART_Track", vertical);
        var corner = track.Thumb.TranslatePoint(new Point(track.Thumb.ActualWidth, 0), panel.Surface);
        Check(track.Thumb.ActualWidth >= 10 && corner.X <= panel.Surface.ActualWidth - 5,
            $"the entire draggable thumb is clear of the window resize border {track.Thumb.ActualWidth}, {corner.X} of {panel.Surface.ActualWidth}, scroll {page.Scroll.ActualWidth}, vertical {vertical.ActualWidth}");
        page.HandleKey(Key.Home, ModifierKeys.Control);
        Pump();
        Check(page.Scroll.VerticalOffset == 0, "Ctrl+Home returns to the top of the same category");
        page.HandleKey(Key.End, ModifierKeys.Control);
        Pump();
        Check(offset > 40, "data section scrolls at minimum size");
        Check(page.HandleKey(Key.Tab, ModifierKeys.Control | ModifierKeys.Shift), "settings previous section");
        Pump();
        Check(page.Privacy.IsVisible && page.Scroll.VerticalOffset == 0, "scroll positions are per section");
        page.SelectSection(SettingsSection.Data);
        Pump();
        Check(Math.Abs(offset - page.Scroll.VerticalOffset) < 2, "restore scrolled position");
        render("settings-narrow");
        panel.ShowHistory();
        Pump();
        panel.Settings();
        page = (SettingsPage)panel.Page.Content;
        Pump();
        Check(page.Data.IsVisible && Math.Abs(page.Scroll.VerticalOffset - offset) < 2,
            "closing and reopening settings restores last section without keeping the old controls");
        page.SelectSection(SettingsSection.About);
        panel.Width = 806;
        panel.Height = 654;
        Pump();
        WaitFor(() => page.Added.Text != "—", "about usage loaded");
        Check(page.About.IsVisible && page.Sections.Columns == 1 && page.QuitWide.IsVisible &&
            !page.Quit.IsVisible && page.Version.Text.Contains(ReleaseNumber()), "sidebar navigation at large size");
        render("settings-about");
        page.Diagnostics.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
        var report = (DiagnosticsPage)panel.Page.Content;
        Check(!report.Clear.IsEnabled && report.Count.Text == "0 / 100" && report.Save.IsEnabled, "empty diagnostic snapshot");
        var log = new DiagnosticLog();
        log.Restart(RestartStatus.Off);
        log.Settings(true, false, true, true, true);
        log.Capture(true);
        log.Settings(true, true, true, true, true);
        log.Settings(true, false, true, true, true);
        log.Delivery(PasteOutcome.Sent);
        panel.Page.Content = report = new DiagnosticsPage(panel, log);
        panel.Width = 436;
        panel.Height = 736;
        render("diagnostics");
        Check(report.Changes.Text.Contains("按键已发送") && report.Count.Text == "4 / 100",
            "show categorized history with snapshot");
        log.Delivery(PasteOutcome.FocusChanged);
        report.Clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        KeyDown(panel, Key.Escape);
        Check(panel.Page.Content == report && !report.Changes.Text.Contains("焦点已改变") && log.Take().Events.Count == 5,
            "escape cancels clear and keeps the report unchanged");
        report.Clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        report.Clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(report.Count.Text == "1 / 100" && report.Changes.Text.Contains("焦点已改变"), "only remove displayed events");
        log.Delivery(PasteOutcome.Sent);
        KeyDown(panel, Key.F5);
        Check(report.Count.Text == "2 / 100" && report.Changes.Text.Contains("按键已发送"), "explicit refresh");
        panel.Width = 366;
        panel.Height = 418;
        Pump();
        report.Scroll.ScrollToEnd();
        render("diagnostics-compact");
        Check(report.Scroll.ScrollableHeight > 0 && report.Save.ActualWidth > 75, "diagnostic actions in small windows");
        report.ShowExport("test.txt");
        render("diagnostics-export");
        Check(report.Done.IsKeyboardFocused && report.ShareReport.IsVisible && report.ShareReport.ActualWidth > 84 &&
            !report.Save.IsVisible && !report.Clear.IsEnabled, "share diagnostics is a separate explicit action, done focused");
        KeyDown(panel, Key.Escape);
        Check(panel.Page.Content == report && !report.ShareReport.IsVisible && report.Save.IsVisible &&
            report.Clear.IsEnabled, "Escape returns to diagnostics before leaving settings");
        KeyDown(panel, Key.Escape);
        panel.Width = 806;
        panel.Height = 654;
        Pump();
        page = (SettingsPage)panel.Page.Content;
        Check(page.About.IsVisible, "return from diagnostics to about");
        Theme.Apply("Dark");
        page.SelectSection(SettingsSection.Privacy);
        render("settings-wide");
        Check(page.ManageApps.IsVisible && page.Record.IsVisible && page.Navigation.ActualWidth > 150, "wide privacy page");
        void ChooseColors(HexRecognition mode)
        {
            var next = history.Settings.Clone();
            next.HexMode = mode;
            var change = panel.SavePreferences(next);
            WaitFor(() => change.IsCompleted && change.Result &&
                (page.BareSample.IsVisible == (mode == HexRecognition.IncludeBare)) &&
                (page.HashSample.IsVisible == (mode != HexRecognition.Off)) &&
                (page.ShortSample.IsVisible == (mode != HexRecognition.Off)), "hex samples follow committed mode " + mode);
        }
        ChooseColors(HexRecognition.Off);
        ChooseColors(HexRecognition.IncludeBare);
        page.Scroll.ScrollToEnd();
        render("hex-settings");
        panel.Width = 366;
        panel.Height = 418;
        Pump();
        page.MonitorPreferences.BringIntoView();
        Pump();
        Check(page.IntervalLabel.Text == "仅系统通知" && page.ToneLabel.Text == "水滴" &&
            page.PlayCaptureSound.IsChecked == false && page.Audition.IsEnabled, "watch and sound defaults");
        var initial = history.Settings.Clone();
        var preferences = initial.Clone();
        preferences.Watch = WatchMode.Adaptive;
        preferences.Tone = CaptureTone.Bubble;
        var saved = panel.SavePreferences(preferences);
        WaitFor(() => saved.IsCompleted && saved.Result && page.IntervalNote.Text.Contains("0.4 秒") &&
            page.ToneLabel.Text == "气泡", "settings reflect changed watch and selected tone");
        var normal = panel.Feedback;
        int calls = 0;
        panel.Feedback = new CaptureFeedback(_ => ++calls == 2);
        page.Audition.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => page.Audition.IsEnabled && page.SoundNote.Text.Contains("无法播放"), "playback failure announced");
        page.Audition.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => page.Audition.IsEnabled && page.SoundNote.Text.Contains("气泡"), "retry preview");
        Check(!history.Settings.PlayCaptureSound && calls == 2, "preview does not implicitly enable sound");
        page.PlayCaptureSound.IsChecked = true;
        page.PlayCaptureSound.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => history.Settings.PlayCaptureSound && page.PlayCaptureSound.IsChecked == true, "opt into feedback");
        Pump();
        page.MonitorPreferences.BringIntoView();
        Pump();
        render("monitor-small");
        Check(page.MonitorPreferences.ActualHeight <= page.Scroll.ViewportHeight && page.Audition.ActualWidth > 60 &&
            page.Interval.ActualWidth < page.Scroll.ActualWidth - 110 && page.Scroll.ScrollableWidth < 1, "watch controls fit 366 DIP");
        panel.Feedback = normal;
        saved = panel.SavePreferences(initial);
        WaitFor(() => saved.IsCompleted && saved.Result && page.PlayCaptureSound.IsChecked == false, "reset sound and interval");
        page.HexMode.BringIntoView();
        Pump();
        Check(page.HexMode.ActualWidth > 118 && page.HexMode.ActualWidth < page.Scroll.ActualWidth - 117 &&
            !string.IsNullOrWhiteSpace(page.HexNote.Text), "longest hex label fits in narrow settings");
        ChooseColors(HexRecognition.WithHash);
        Check(!history.Settings.LoadWebPages && page.LoadWebPages.IsChecked == false, "web loading is opt-in");
        page.LoadWebPages.BringIntoView();
        Pump();
        render("web-settings");
        foreach (bool choice in new[] { true, false })
        {
            page.LoadWebPages.IsChecked = choice;
            page.LoadWebPages.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(() => history.Settings.LoadWebPages == choice && panel.LoadWebPages == choice, "apply preview policy " + choice);
            Pump();
        }
        Check(page.FetchLinkTitles.IsChecked == false && !history.Settings.FetchLinkTitles, "independent title consent");
        panel.Height = 520;
        Pump();
        page.WebPreferences.BringIntoView();
        Pump();
        render("title-settings");
        foreach (bool choice in new[] { true, false })
        {
            page.FetchLinkTitles.IsChecked = choice;
            page.FetchLinkTitles.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(() => history.Settings.FetchLinkTitles == choice && !history.Settings.LoadWebPages, "update title consent " + choice);
            Pump();
        }
        page.Scroll.ScrollToTop();
        Theme.Apply("Light");
        panel.Width = 436;
        panel.Height = 736;
        Pump();
        Check(page.Sections.Columns == 4 && page.Privacy.IsVisible, "narrow layout retains the section");
        page.SelectSection(SettingsSection.General);
        Pump();
        return page;

        static string ReleaseNumber() => typeof(App).Assembly.GetName().Version.ToString(3);
    }
}
