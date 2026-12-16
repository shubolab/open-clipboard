using System;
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
    private static void CheckIntroductionUi(MainWindow panel, History history, SerialWorker worker, Action<string> render)
    {
        int before = history.Items.Length;
        panel.Launch();
        worker.Run(() => true).Wait();
        render("welcome");
        var page = (GuidePage)panel.Page.Content;
        Check(page.First && page.StartSection.IsVisible && page.HotKey.Text == HotKeys.Default &&
            !history.Settings.WelcomePending && history.Items.Length == before,
            "interactive launch consumes welcome once without touching history");
        Check(page.TakeTitle.Text.Contains("粘贴") && page.SecondaryAction.IsVisible, "auto-paste and sample invitation");
        var manual = history.Settings.Clone();
        manual.Paused = true;
        manual.AutoPaste = false;
        page.Sync(manual);
        Check(page.TakeTitle.Text.Contains("复制") && page.CaptureTitle.Text.Contains("暂停"), "manual and paused accurately reflected");
        page.Sync(history.Settings);
        KeyDown(panel, Key.Enter);
        Check(panel.Page.Content == null && panel.IsVisible && panel.Empty.IsVisible, "Enter goes directly to history");
        panel.Launch();
        Check(panel.Page.Content == null, "no welcome on repeat launch");
        KeyDown(panel, Key.F1);
        page = panel.Page.Content as GuidePage ?? throw new Exception("F1 did not open help");
        render("help");
        Check(!page.First && page.KeysSection.IsVisible && page.KeysSection.Children.Count > 5, "F1 opens keyboard help");
        Check(page.HandleKey(Key.OemCloseBrackets, ModifierKeys.Control, false) && page.Archive &&
            page.Versions.Children.Count == 2 * ReleaseNotes.All.Count, "offline history of all versions");
        Check(page.HandleKey(Key.OemOpenBrackets, ModifierKeys.Control, false) && !page.Archive &&
            page.ReleaseHeading.Text.EndsWith(ReleaseNotes.Current), "back to current notes");
        var content = (StackPanel)((Border)page.Versions.Children[0]).Child;
        Check(content.Children.OfType<DockPanel>().Count() == Math.Min(3, ReleaseNotes.All[0].Changes.Length),
            "release highlights limited to three");
        if (ReleaseNotes.All[0].Changes.Length > 3)
        {
            content.Children.OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            content = (StackPanel)((Border)page.Versions.Children[0]).Child;
            Check(content.Children.OfType<DockPanel>().Count() == ReleaseNotes.All[0].Changes.Length,
                "read the rest without leaving the application");
        }
        Theme.Apply("Dark");
        render("changes");
        double width = panel.Width, height = panel.Height;
        panel.Width = panel.MinWidth;
        panel.Height = panel.MinHeight;
        page.Select(GuideSection.Welcome);
        render("welcome-compact");
        Check(!page.Art.IsVisible && page.SecondaryAction.IsVisible && page.Scroll.ScrollableHeight > 0 &&
            page.Scroll.ScrollableWidth == 0, "compact welcome scrolls vertically with fixed actions");
        panel.Width = width;
        panel.Height = height;
        Theme.Apply("Light");
        KeyDown(panel, Key.Escape);
        Check(panel.Page.Content == null && panel.IsVisible, "manual help returns to history");
        panel.Settings();
        var settings = panel.Page.Content as SettingsPage ?? throw new Exception("Settings did not open");
        settings.SelectSection(SettingsSection.About);
        Pump();
        settings.Updates.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(panel.Page.Content is GuidePage { Section: GuideSection.Changes, FromSettings: true }, "settings to release notes");
        KeyDown(panel, Key.Escape);
        Check(panel.Page.Content is SettingsPage { About.Visibility: Visibility.Visible }, "back to about from notes");
        panel.Guide(GuideSection.Welcome, true);
        KeyDown(panel, Key.Escape);
        Check(!panel.IsVisible && panel.Page.Content == null, "Esc from first launch dismisses window entirely");
        panel.Open(fromTray: true);
        Check(panel.Page.Content == null && panel.IsVisible, "next activation ready to search");
    }
}
