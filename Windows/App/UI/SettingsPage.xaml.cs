using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.UI;

public partial class SettingsPage : UserControl
{
    private Preferences prefs;
    private readonly Func<Preferences, Task<bool>> save;
    private readonly MainWindow panel;
    private readonly bool demo;

    private bool entered;

    internal SettingsPage(MainWindow panel, Preferences current, Func<Preferences, Task<bool>> save,
        SettingsPosition position, bool demo)
    {
        this.panel = panel;
        this.demo = demo;
        this.save = save;
        this.position = position;

        prefs = current.Clone();
        InitializeComponent();
        InitializeNavigation(demo);
        if (demo)
        {
            LanguageButton.IsEnabled = false;
            LanguageButton.ToolTip = LanguageNote.Text = Words.DemoLanguage;
            AutomationProperties.SetHelpText(LanguageButton, Words.DemoLanguage);
        }
        Welcome.Click += (_, _) => panel.Guide(GuideSection.Welcome);
        Keys.Click += (_, _) => panel.Guide(GuideSection.Keys);
        Diagnostics.Click += (_, _) => panel.ShowDiagnostics();
        Login.Click += (_, _) => panel.ToggleLogin();
        Restart.Click += (_, _) => Change(p => p.OfferRestart = Restart.IsChecked == true);
        LowMemory.Click += (_, _) => Change(p => p.WarnLowMemory = LowMemory.IsChecked == true);
        RetryRestart.Click += (_, _) => panel.RetryRestart();
        RestoreSuggestions.Click += (_, _) => Change(p => p.SkipRestartSuggestions = false);
        Updates.Click += (_, _) => panel.Guide(GuideSection.Changes);
        Version.Text = Words.WinPreview + typeof(App).Assembly.GetName().Version.ToString(3);
        foreach (var (name, label) in new[] { ("System", Words.UseSystem), ("Light", Words.Light), ("Dark", Words.Dark) })
        {
            var button = new Button { Style = (Style)FindResource("Flat"), Content = label, Height = 30, Tag = name };
            button.Click += (_, _) => Change(p => p.Theme = name);
            Themes.Children.Add(button);
        }
        ManageApps.Click += (_, _) => panel.ManageExcludedApps();
        FreshPrivacy.Click += (_, _) => SelectSection(SettingsSection.Privacy);
        var sample = new StyledText.Builder();
        sample.Add(Words.Memo, new LetterStyle { Bold = true, Ink = 0x294EAD, Paper = 0xEBEFFA });
        sample.Add("  ");
        sample.Add(Words.FocusSample, new LetterStyle { Ink = 0x7B480E, Paper = 0xFFE092 });
        PreviewColors.Bind(RichSample, RichSample.Inlines, sample.Build());
        Render();
        Loaded += (_, _) => panel.InspectStorage(this);
    }

    private static void Highlight(Button button, bool active)
    {
        button.SetResourceReference(ForegroundProperty, active ? "Accent" : "Secondary");
        if (active) button.SetResourceReference(BackgroundProperty, "AccentSoft");
        else button.ClearValue(BackgroundProperty);
        AutomationProperties.SetItemStatus(button, active ? Words.ActiveChoice : "");
    }

    internal void ShowLogin(LoginState state, bool busy)
    {
        Login.IsChecked = state.Enabled;
        Login.IsEnabled = state.CanChange && !busy;
        Login.Opacity = Login.IsEnabled ? 1 : .64;
        LoginNote.Text = busy ? Words.UpdatingLogin : state.Note;
        LoginNote.SetResourceReference(ForegroundProperty, !string.IsNullOrEmpty(state.Error) ||
            state.Status is LoginStatus.Missing or LoginStatus.Conflict or LoginStatus.Unavailable ? "Danger" : "Secondary");
        Login.ToolTip = LoginNote.Text;
        AutomationProperties.SetItemStatus(Login, LoginNote.Text);
    }

    internal void ShowMemory()
    {
        LowMemory.IsChecked = prefs.WarnLowMemory;
        LowMemory.IsEnabled = panel.ConservingMemory.HasValue;
        LowMemory.Opacity = LowMemory.IsEnabled ? 1 : .64;
        MemoryNote.Text = panel.ConservingMemory switch
        {
            true => Words.MemoryLimited, false => Words.MemoryHelp, null => Words.MemoryUnavailable
        };
        MemoryNote.SetResourceReference(ForegroundProperty, panel.ConservingMemory == true ? "WarningText" : "Secondary");
        LowMemory.ToolTip = MemoryNote.Text;
    }

    private void ShowRestart()
    {
        var state = panel.RestartState;
        bool failed = state is RestartStatus.Failed or RestartStatus.Temporary;
        Restart.IsChecked = prefs.OfferRestart;
        Restart.IsEnabled = state != RestartStatus.Demo;
        Restart.Opacity = Restart.IsEnabled ? 1 : .64;
        RestartNote.SetResourceReference(ForegroundProperty, failed ? "Danger" : "Secondary");
        RetryRestart.Visibility = failed ? Visibility.Visible : Visibility.Collapsed;
        RestoreSuggestions.Visibility = prefs.SkipRestartSuggestions && !prefs.OfferRestart && Restart.IsEnabled
            ? Visibility.Visible : Visibility.Collapsed;
        RestartNote.Text = state switch
        {
            RestartStatus.Demo => Words.DemoRestart,
            RestartStatus.Failed => Words.RegistrationFailed,
            RestartStatus.Temporary => Words.RegisteredThisRun,
            RestartStatus.Ready => Words.RegisteredReady,
            RestartStatus.Suggest => Words.InterruptedRestart,
            _ => Words.RestartDetails
        };
        Restart.ToolTip = RestartNote.Text;
        AutomationProperties.SetItemStatus(Restart, RestartNote.Text);
    }

    private void FormatClicked(object sender, RoutedEventArgs e) =>
        Change(p => p.FormatKey = (TextModifier)FormatChoices.Children.IndexOf((Button)sender));

    private void WindowChoiceClicked(object sender, RoutedEventArgs e) =>
        Change(p => p.PanelButtons = (FloatingButtons)WindowChoices.Children.IndexOf((Button)sender));

    private void Render()
    {
        FreshStatus.Visibility = prefs.Paused ? Visibility.Visible : Visibility.Collapsed;
        foreach (Button button in Themes.Children) Highlight(button, (string)button.Tag == prefs.Theme);
        ShowRestart();
        ShowMemory();
        AdaptRich.IsChecked = !prefs.OriginalRichColors;
        for (int i = 0; i < FormatChoices.Children.Count; ++i)
            Highlight((Button)FormatChoices.Children[i], (int)prefs.FormatKey == i);
        for (int i = 0; i < WindowChoices.Children.Count; ++i)
            Highlight((Button)WindowChoices.Children[i], (int)prefs.PanelButtons == i);
        WindowChoiceNote.Text = prefs.PanelButtons switch
        {
            FloatingButtons.Pin => Words.PinButtonHelp,
            FloatingButtons.Window => Words.WindowButtonHelp,
            _ => Words.BothButtonsHelp
        };
        KeyLabel.Text = panel.ActiveKey == "" ? Words.ChooseHotkey : panel.ActiveKey;
        if (KeyLabel.Text.Length > 20) KeyLabel.Text = KeyLabel.Text.Replace(" + ", "+");
        var digit = HotKeys.ModifierName(HotKeys.Modifier(prefs.Numbers));
        KeyHelp.Text = string.Format(Words.BasicKeys, digit);
        ShortcutNote.Visibility = panel.ActiveKey == prefs.HotKey ? Visibility.Collapsed : Visibility.Visible;
        ShortcutNote.Text = panel.ActiveKey == "" ? Words.NoShortcut
            : prefs.HotKey + Words.UsingFallback;
        LimitLabel.Text = Words.CountClips(prefs.Limit);
        ShowUsage(panel.CurrentUsage);
        AgeLabel.Text = Ages.TryGetValue(prefs.Retention, out var label) ? label : prefs.Retention + Words.DaySuffix;
        AgeNote.Text = prefs.Retention == 0 ? Words.KeepBySize
            : Words.Expiration;
        ResumeLabel.Text = ResumeChoices[(int)prefs.Resume];
        LanguageLabel.Text = demo ? Languages[Words.IsChinese ? (int)UiLanguage.Chinese : (int)UiLanguage.English] :
            Languages[(int)prefs.Language];
        AutomationProperties.SetItemStatus(LanguageButton, LanguageLabel.Text);
        Paste.IsChecked = prefs.AutoPaste;
        Promote.IsChecked = !prefs.KeepOrder;
        Plain.IsChecked = prefs.PlainText;
        var format = prefs.PasteKeys;
        FormatNote.Text = prefs.FormatKey == TextModifier.Off
            ? Words.OffHelp
            : string.Format(Words.FormatHelp, format.Name, format.Name, format.Alternate) +
              (prefs.FormatKey == TextModifier.Control ? Words.ControlHelp
                : string.Format(Words.ModifiedCopy, format.Name, format.Alternate)) +
              (format.Shared ? string.Format(Words.QuickFormat, format.Alternate) : "");
        bool trayVisible = prefs.TrayVisible(panel.ActiveKey);
        ShowTray.IsChecked = !prefs.HideTrayIcon;
        if (TrayPreview.Tag is not bool paused || paused != prefs.Paused)
        {
            TrayPreview.Source = Examples.Art(prefs.Paused ? "Paused" : "Brand");
            TrayPreview.Tag = prefs.Paused;
        }
        TrayNote.Text = !prefs.HideTrayIcon
            ? Words.TrayActiveHelp + (prefs.Anchor == PanelAnchor.Taskbar ? " " + Words.TrayPositionChange : "")
            : trayVisible ? Words.TrayFallbackHelp : string.Format(Words.TrayHiddenHelp, panel.ActiveKey);
        Record.ToolTip = trayVisible ? Words.CaptureHelp : Words.CaptureKeys;
        AnchorLabel.Text = AnchorChoices[(int)prefs.Anchor];
        AutomationProperties.SetItemStatus(AnchorButton, AnchorLabel.Text);
        AnchorNote.Text = prefs.Anchor switch
        {
            PanelAnchor.Taskbar => Words.TaskbarPosition,
            PanelAnchor.Pointer => Words.MousePosition,
            PanelAnchor.Center => Words.CenterPosition,
            _ => Words.RememberPosition
        };
        Vim.IsChecked = prefs.Vim;
        ShowFooter.IsChecked = !prefs.HideFooter;
        ShowFooter.ToolTip = KeyboardLayout.Display("Ctrl + /");
        FloatInTaskbar.IsChecked = prefs.FloatInTaskbar;
        ExtraGroups.IsChecked = !prefs.HideExtraGroups;
        RecallStandalone.IsChecked = prefs.RecallStandalone;
        RecallNote.Text = !prefs.RecallStandalone ? Words.FloatHelp :
            trayVisible ? Words.StandaloneHelp : Words.RecallWithoutTray;
        Record.IsChecked = !prefs.Paused;
        PauseNote.Visibility = prefs.Paused ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetItemStatus(Record, prefs.Paused ? Words.PausedShort : Words.Recording);
        PlayCaptureSound.IsChecked = prefs.PlayCaptureSound;
        ToneLabel.Text = CaptureFeedback.Label(prefs.Tone);
        AutomationProperties.SetItemStatus(Tone, ToneLabel.Text);
        IntervalLabel.Text = ClipboardWatch.Label(prefs.Watch);
        AutomationProperties.SetItemStatus(Interval, IntervalLabel.Text);
        IntervalNote.Text = (panel.NotificationsUnavailable
            ? Words.NotificationsOff
            : prefs.Watch == WatchMode.Notifications ? Words.InstantCapture : Words.InstantEnabled) +
            (prefs.Watch switch
            {
                WatchMode.Notifications => panel.NotificationsUnavailable
                    ? Words.FallbackPolling : Words.PollingHelp,
                WatchMode.Adaptive => Words.AdaptiveHelp,
                _ => string.Format(Words.IntervalHelp, IntervalLabel.Text)
            });
        Images.IsChecked = prefs.Images;
        Files.IsChecked = prefs.Files;
        Split.IsChecked = prefs.SplitFiles;
        Split.IsEnabled = prefs.Files;
        FileImages.IsChecked = prefs.FileImages;
        LoadWebPages.IsChecked = prefs.LoadWebPages;
        FetchLinkTitles.IsChecked = prefs.FetchLinkTitles;
        FileImages.IsEnabled = prefs.Files && prefs.Images;
        FileImages.ToolTip = FileImages.IsEnabled ? Words.SnapshotLimitTip : Words.NeedsImages;
        Excel.IsChecked = !prefs.KeepLargeExcel;
        HexModeLabel.Text = HexChoices[(int)prefs.HexMode];
        AutomationProperties.SetItemStatus(HexMode, HexModeLabel.Text);
        HashSample.Visibility = ShortSample.Visibility = prefs.HexMode == HexRecognition.Off
            ? Visibility.Collapsed : Visibility.Visible;
        BareSample.Visibility = prefs.HexMode == HexRecognition.IncludeBare ? Visibility.Visible : Visibility.Collapsed;
        HexNote.Text = prefs.HexMode switch
        {
            HexRecognition.Off => Words.HexOffHelp,
            HexRecognition.IncludeBare => Words.HexBroadHelp,
            _ => Words.HexHelp
        };
        ItemLimitLabel.Text = prefs.ItemMiB == 0 ? Words.ByFormat : prefs.ItemMiB + " MiB";
        RuleCount.Text = prefs.Rules.Length == 0 ? Words.AddTest : string.Format(Words.EnabledCount, prefs.Rules.Count(r => r.Enabled));
        int count = ProcessNames.Read(prefs.Exclusions).Length;
        AppCount.Text = count > 0 ? string.Format(Words.ExcludedCount, count) : Words.AddApp;
        AppHint.Text = count > 0 ? Words.ExclusionHelp : Words.ChooseAppHelp;
    }

    internal void Sync(Preferences current)
    {
        if (entered) return;
        prefs = current.Clone();
        Render();
    }

    private async void Change(Action<Preferences> mutation)
    {
        if (entered) { Render(); return; }
        entered = true;
        var next = prefs.Clone();
        mutation(next);
        if (await save(next)) prefs = next;
        Render();
        entered = false;
    }

    private void SwitchChanged(object sender, RoutedEventArgs e) => Change(p =>
    {
        p.Paused = Record.IsChecked != true;
        p.PlayCaptureSound = PlayCaptureSound.IsChecked == true;
        p.AutoPaste = Paste.IsChecked == true;
        p.KeepOrder = Promote.IsChecked != true;
        p.PlainText = Plain.IsChecked == true;
        p.Vim = Vim.IsChecked == true;
        p.OriginalRichColors = AdaptRich.IsChecked != true;
        p.HideFooter = ShowFooter.IsChecked != true;
        p.FloatInTaskbar = FloatInTaskbar.IsChecked == true;
        p.RecallStandalone = RecallStandalone.IsChecked == true;
        p.HideExtraGroups = ExtraGroups.IsChecked != true;
        p.Images = Images.IsChecked == true;
        p.Files = Files.IsChecked == true;
        p.SplitFiles = Split.IsChecked == true;
        p.FileImages = FileImages.IsChecked == true;
        p.LoadWebPages = LoadWebPages.IsChecked == true;
        p.FetchLinkTitles = FetchLinkTitles.IsChecked == true;
        p.KeepLargeExcel = Excel.IsChecked != true;
    });

    // Keep the typed value in the click handler. Labels may be translated,
    // abbreviated or identical and must never be parsed back into settings.
    private static ContextMenu Choices<T>(Button owner, IEnumerable<T> values, Func<T, string> label, Action<T> selected)
    {
        var menu = new ContextMenu { Placement = PlacementMode.Bottom, PlacementTarget = owner };
        foreach (var value in values)
        {
            var item = new MenuItem { Header = label(value) };
            item.Click += (_, _) => selected(value);
            menu.Items.Add(item);
        }
        return menu;
    }

    private static void ChooseEnum<T>(Button owner, Func<T, string> label, Action<T> selected) where T : struct, Enum =>
        Choices(owner, (T[])Enum.GetValues(typeof(T)), label, selected).IsOpen = true;

    private void ChooseShortcut(object sender, RoutedEventArgs e) => panel.Shortcuts();

    private static readonly string[] Languages = [Words.UseSystem, "简体中文", "English"];
    private void ChooseLanguage(object sender, RoutedEventArgs e)
    {
        if (!demo) LanguageMenu().IsOpen = true;
    }

    internal ContextMenu LanguageMenu() => Choices(LanguageButton,
        (UiLanguage[])Enum.GetValues(typeof(UiLanguage)), l => Languages[(int)l], choice => Change(p => p.Language = choice));

    private void ChooseTone(object sender, RoutedEventArgs e) =>
        ChooseEnum<CaptureTone>(Tone, CaptureFeedback.Label, tone =>
        {
            if (tone != prefs.Tone) Change(p => p.Tone = tone);
            Listen(tone);
        });

    private void PreviewTone(object sender, RoutedEventArgs e) => Listen(prefs.Tone);

    private async void Listen(CaptureTone tone)
    {
        if (!Audition.IsEnabled) return;
        Audition.IsEnabled = false;
        PlayLabel.Text = Words.Play;
        var result = await panel.Feedback.Play(tone);
        PlayLabel.Text = Words.Listen;
        Audition.IsEnabled = true;
        SoundNote.Text = result switch
        {
            Playback.Busy => Words.ToneBusy,
            Playback.Unavailable => Words.ToneError,
            _ => string.Format(Words.PlayedTone, CaptureFeedback.Label(tone))
        };
    }

    private void ChooseInterval(object sender, RoutedEventArgs e) =>
        ChooseEnum<WatchMode>(Interval, ClipboardWatch.Label, choice => Change(p => p.Watch = choice));

    private void TrayClicked(object sender, RoutedEventArgs e) => Change(p => p.HideTrayIcon = ShowTray.IsChecked != true);

    private static readonly string[] AnchorChoices = [Words.LastPosition, Words.Pointer, Words.NearTaskbar, Words.Center];
    private static readonly string[] HexChoices = [Words.HasHash, Words.HexOrBare, Words.Off];
    private void ChooseHexMode(object sender, RoutedEventArgs e) =>
        ChooseEnum<HexRecognition>(HexMode, m => HexChoices[(int)m], choice => Change(p => p.HexMode = choice));

    private void ChooseAnchor(object sender, RoutedEventArgs e) =>
        Choices(AnchorButton, prefs.AnchorOptions, a => AnchorChoices[(int)a], choice => Change(p => p.Anchor = choice)).IsOpen = true;

    private static readonly string[] ResumeChoices = [Words.ResetIfNew, Words.RestoreAlways, Words.ResetAlways];
    private void ChooseResume(object sender, RoutedEventArgs e) =>
        ChooseEnum<ResumeMode>(Resume, m => ResumeChoices[(int)m], choice => Change(p => p.Resume = choice));

    private void RulesClicked(object sender, RoutedEventArgs e) => panel.Privacy();
    internal ContextMenu ItemLimits() => Choices<int>(ItemLimit, [1, 2, 4, 8, 12, 16, 0],
        n => n == 0 ? Words.ByFormat : n + " MiB", n => Change(p => p.ItemMiB = n));
    private void ChooseItemLimit(object sender, RoutedEventArgs e) => ItemLimits().IsOpen = true;

    private static readonly Dictionary<int, string> Ages = new()
    {
        [0] = Words.NoTimeLimit, [1] = Words.OneDay, [2] = Words.TwoDays, [3] = Words.ThreeDays, [7] = Words.OneWeek, [14] = Words.TwoWeeks,
        [30] = Words.ThirtyDays, [-1] = Words.OneMonth, [-2] = Words.TwoMonths, [-6] = Words.HalfYear, [-12] = Words.OneYear
    };

    private void ChooseAge(object sender, RoutedEventArgs e) =>
        Choices(Age, Ages.Keys.Cast<int?>().Append(null), n => n == null ? Words.EnterDays : Ages[n.Value], choice =>
        {
            if (choice == null)
            {
                CustomLimit.Visibility = Visibility.Collapsed;
                Days.Text = prefs.Retention < 0 ? "" : prefs.Retention.ToString();
                CustomAge.Visibility = Visibility.Visible;
                Days.Focus();
                Days.SelectAll();
                return;
            }
            SetAge(choice.Value);
        }).IsOpen = true;

    private void ApplyAge(object sender, RoutedEventArgs e)
    {
        if (int.TryParse(Days.Text, out int days) && days is >= 0 and <= 36500) SetAge(days);
        else
        {
            AgeNote.Text = Words.AgeRange;
            Days.Focus();
        }
    }

    private void SetAge(int age)
    {
        var next = prefs.Clone();
        next.Retention = age;
        if (age != prefs.Retention && !panel.ConfirmRetention(next)) return;
        CustomAge.Visibility = Visibility.Collapsed;
        Change(p => p.Retention = age);
    }

    private void SamplesClicked(object sender, RoutedEventArgs e) => panel.AddSamples();
    private void RemoveClicked(object sender, RoutedEventArgs e) => panel.RemoveSamples();
    private void SaveBoardClicked(object sender, RoutedEventArgs e) => panel.SaveCurrent();
    private void ClearBoardClicked(object sender, RoutedEventArgs e) => panel.ConfirmClear(true);
    private void ClearClicked(object sender, RoutedEventArgs e) => panel.ConfirmClear(false);
    private async void BackupClicked(object sender, RoutedEventArgs e) => await panel.ExportArchive(panel);
    private void DatabaseClicked(object sender, RoutedEventArgs e) => panel.ShowDatabase();
    private void InspectClicked(object sender, RoutedEventArgs e) => panel.ShowInspector();
    private void RefreshClicked(object sender, RoutedEventArgs e) => panel.InspectStorage(this);
    private void LocateClicked(object sender, RoutedEventArgs e) => panel.LocateStore();
    private void ResetClicked(object sender, RoutedEventArgs e) => panel.ResetStore(this);
    private async void RestoreClicked(object sender, RoutedEventArgs e) => await panel.ImportArchive(panel);
    private async void ImportMacClicked(object sender, RoutedEventArgs e) => await panel.ImportMac(panel);
    private async void ExportMacClicked(object sender, RoutedEventArgs e) => await panel.ExportMac(panel);
    private async void ExportJsonClicked(object sender, RoutedEventArgs e) => await panel.ExportPortable(panel);
    private async void ImportJsonClicked(object sender, RoutedEventArgs e) => await panel.ImportPortable(panel);
    private void ExitClicked(object sender, RoutedEventArgs e) => panel.Exit();
}
