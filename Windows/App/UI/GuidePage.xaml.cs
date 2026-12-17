using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.UI;

internal enum GuideSection { Welcome, Keys, Changes }

public partial class GuidePage : UserControl
{
    private readonly MainWindow panel;
    private readonly bool demo;
    private Preferences settings;
    private bool expanded;
    internal GuideSection Section { get; private set; }
    internal bool First { get; }
    internal bool FromSettings { get; }
    internal bool Archive { get; private set; }

    internal GuidePage(MainWindow owner, Preferences current, GuideSection section, bool first, bool fromSettings, bool demo)
    {
        panel = owner;
        settings = current;
        First = first;
        FromSettings = fromSettings;
        this.demo = demo;
        InitializeComponent();
        Art.Source = Examples.Art("Welcome");
        Sync(current);
        Select(section);
        Loaded += (_, _) => OpenHistory.Focus();
        SizeChanged += (_, _) =>
        {
            Art.Visibility = ActualHeight < 490 ? Visibility.Collapsed : Visibility.Visible;
            Art.Height = ActualHeight < 550 ? 56 : 86;
        };
    }

    internal void Sync(Preferences current)
    {
        settings = current;
        string key = panel.ActiveKey;
        Subtitle.Text = demo ? Words.DemoClears : Words.WelcomeMessage;
        CaptureTitle.Text = current.Paused ? Words.WelcomePaused : Words.WelcomeCopy;
        CaptureHint.Text = !current.Paused ? Words.WelcomeOtherApp :
            current.TrayVisible(key) ? Words.WelcomeResume : Words.WelcomePanelResume;
        HotKey.Text = key == "" ? Words.FromTray : key;
        HistoryHint.Text = key == "" ? Words.WelcomeBusy :
            current.RecallStandalone ? Words.WelcomeStandalone :
            (key == current.HotKey ? "" : Words.WelcomeFallback) + Words.WelcomeSearch;
        bool automatic = current.AutoPaste && key != "";
        TakeTitle.Text = automatic ? Words.WelcomePaste : Words.WelcomeCopyOnly;
        TakeHint.Text = automatic ? Words.WelcomeChoose :
            Words.WelcomeManual;
        Privacy.Text = demo ? Words.DemoPrivacy :
            Words.WelcomeEncryption;
        if (Section == GuideSection.Keys) RenderKeys();
    }

    internal void Select(GuideSection section)
    {
        Section = section;
        Archive = expanded = false;
        void Toggle(Button tab, UIElement content, bool selected)
        {
            if (selected) tab.SetResourceReference(BackgroundProperty, "Card");
            else tab.ClearValue(BackgroundProperty);
            tab.SetResourceReference(ForegroundProperty, selected ? "Accent" : "Secondary");
            tab.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
            content.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        }
        Toggle(StartTab, StartSection, section == GuideSection.Welcome);
        Toggle(KeysTab, KeysSection, section == GuideSection.Keys);
        Toggle(UpdatesTab, UpdatesSection, section == GuideSection.Changes);
        SecondaryAction.Content = section switch
        {
            GuideSection.Welcome => Words.CreateSamples, GuideSection.Keys => Words.ShortcutSettings, _ => Words.ViewGithub
        };
        SecondaryAction.ToolTip = section switch
        {
            GuideSection.Welcome => Words.SamplesHelp,
            GuideSection.Keys => Words.ShortcutHelp,
            _ => ReleaseNotes.PublicUrl
        };
        if (section == GuideSection.Keys) RenderKeys();
        if (section == GuideSection.Changes) RenderNotes();
        Scroll.ScrollToTop();
    }

    internal bool HandleKey(Key key, ModifierKeys mods, bool repeat)
    {
        if (key == Key.Enter && mods == ModifierKeys.None && (Keyboard.FocusedElement is not Button || Keyboard.FocusedElement == OpenHistory))
        { if (!repeat) panel.ShowHistory(); }
        else if (key == Key.Tab && mods is ModifierKeys.Control or (ModifierKeys.Control | ModifierKeys.Shift))
            Select((GuideSection)(((int)Section + (mods == ModifierKeys.Control ? 1 : 2)) % 3));
        else if (mods == ModifierKeys.Control && key is Key.OemOpenBrackets or Key.OemCloseBrackets)
        {
            if (Section != GuideSection.Changes) Select(GuideSection.Changes);
            Archive = key == Key.OemCloseBrackets;
            RenderNotes();
        }
        else if (mods == ModifierKeys.None && key == Key.PageDown) Scroll.PageDown();
        else if (mods == ModifierKeys.None && key == Key.PageUp) Scroll.PageUp();
        else if (mods == ModifierKeys.None && key == Key.End) Scroll.ScrollToEnd();
        else if (mods == ModifierKeys.None && key == Key.Home) Scroll.ScrollToTop();
        else return false;
        return true;
    }

    private void WelcomeClicked(object sender, RoutedEventArgs e) => Select(GuideSection.Welcome);
    private void KeysClicked(object sender, RoutedEventArgs e) => Select(GuideSection.Keys);
    private void UpdatesClicked(object sender, RoutedEventArgs e) => Select(GuideSection.Changes);
    private void OpenClicked(object sender, RoutedEventArgs e) => panel.ShowHistory();
    private void ToggleArchiveClicked(object sender, RoutedEventArgs e)
    {
        Archive = !Archive;
        RenderNotes();
    }

    private async void SecondaryClicked(object sender, RoutedEventArgs e)
    {
        if (Section == GuideSection.Welcome) { panel.AddSamples(); return; }
        if (Section == GuideSection.Keys) { panel.Shortcuts(); return; }
        try { await Task.Run(() => Exports.Reveal(ReleaseNotes.PublicUrl, false)); }
        catch (Exception) { if (IsVisible) MessageBox.Show(panel, Words.NoDefaultBrowser, "Open Clipboard"); }
    }
}
