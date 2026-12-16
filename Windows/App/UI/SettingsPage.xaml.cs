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

    private bool entered;

    internal SettingsPage(MainWindow panel, Preferences current, Func<Preferences, Task<bool>> save,
        SettingsPosition position, bool demo)
    {
        this.panel = panel;
        this.save = save;
        this.position = position;

        prefs = current.Clone();
        InitializeComponent();
        InitializeNavigation(demo);
        Welcome.Click += (_, _) => panel.Guide(GuideSection.Welcome);
        Keys.Click += (_, _) => panel.Guide(GuideSection.Keys);
        Diagnostics.Click += (_, _) => panel.ShowDiagnostics();
        Login.Click += (_, _) => panel.ToggleLogin();
        Restart.Click += (_, _) => Change(p => p.OfferRestart = Restart.IsChecked == true);
        RetryRestart.Click += (_, _) => panel.RetryRestart();
        RestoreSuggestions.Click += (_, _) => Change(p => p.SkipRestartSuggestions = false);
        Updates.Click += (_, _) => panel.Guide(GuideSection.Changes);
        Version.Text = "Windows 探索版   " + typeof(App).Assembly.GetName().Version.ToString(3);
        foreach (var (name, label) in new[] { ("System", "跟随系统"), ("Light", "浅色"), ("Dark", "深色") })
        {
            var button = new Button { Style = (Style)FindResource("Flat"), Content = label, Height = 30, Tag = name };
            button.Click += (_, _) => Change(p => p.Theme = name);
            Themes.Children.Add(button);
        }
        ManageApps.Click += (_, _) => panel.ManageExcludedApps();
        var sample = new StyledText.Builder();
        sample.Add(" 备忘 ", new LetterStyle { Bold = true, Ink = 0x294EAD, Paper = 0xEBEFFA });
        sample.Add("  ");
        sample.Add(" 重点 ", new LetterStyle { Ink = 0x7B480E, Paper = 0xFFE092 });
        PreviewColors.Bind(RichSample, RichSample.Inlines, sample.Build());
        Render();
        Loaded += (_, _) => panel.InspectStorage(this);
    }

    private static void Highlight(Button button, bool active)
    {
        button.SetResourceReference(ForegroundProperty, active ? "Accent" : "Secondary");
        if (active) button.SetResourceReference(BackgroundProperty, "AccentSoft");
        else button.ClearValue(BackgroundProperty);
        AutomationProperties.SetItemStatus(button, active ? "已选中" : "");
    }

    internal void ShowLogin(LoginState state, bool busy)
    {
        Login.IsChecked = state.Enabled;
        Login.IsEnabled = state.CanChange && !busy;
        Login.Opacity = Login.IsEnabled ? 1 : .64;
        LoginNote.Text = busy ? "正在更改启动项…" : state.Note;
        LoginNote.SetResourceReference(ForegroundProperty, !string.IsNullOrEmpty(state.Error) ||
            state.Status is LoginStatus.Missing or LoginStatus.Conflict or LoginStatus.Unavailable ? "Danger" : "Secondary");
        Login.ToolTip = LoginNote.Text;
        AutomationProperties.SetItemStatus(Login, LoginNote.Text);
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
            RestartStatus.Demo => "示例空间不注册系统恢复，也不记录退出状态。",
            RestartStatus.Failed => "未能注册到 Windows。可重试或关闭此项。",
            RestartStatus.Temporary => "本次运行仍已注册。请重试关闭，或手动退出应用。",
            RestartStatus.Ready => "已向 Windows 注册。运行满 1 分钟后，系统可能提示重新打开。确认后回到托盘。",
            RestartStatus.Suggest => "上次可能未正常退出。可开启系统提示，确认后回到托盘。",
            _ => "开启后，Windows 可在应用崩溃或无响应时询问是否重新打开。无法恢复未保存的编辑。"
        };
        Restart.ToolTip = RestartNote.Text;
        AutomationProperties.SetItemStatus(Restart, RestartNote.Text);
    }

    private void FormatClicked(object sender, RoutedEventArgs e) =>
        Change(p => p.FormatKey = (TextModifier)FormatChoices.Children.IndexOf((Button)sender));

    private void Render()
    {
        foreach (Button button in Themes.Children) Highlight(button, (string)button.Tag == prefs.Theme);
        ShowRestart();
        AdaptRich.IsChecked = !prefs.OriginalRichColors;
        for (int i = 0; i < FormatChoices.Children.Count; ++i)
            Highlight((Button)FormatChoices.Children[i], (int)prefs.FormatKey == i);
        KeyLabel.Text = panel.ActiveKey == "" ? "选择快捷键" : panel.ActiveKey;
        if (KeyLabel.Text.Length > 20) KeyLabel.Text = KeyLabel.Text.Replace(" + ", "+");
        var digit = HotKeys.ModifierName(HotKeys.Modifier(prefs.Numbers));
        KeyHelp.Text = $"↑ ↓ 选择   ·   空格预览   ·   {digit} + 数字快选\nCtrl + P 置顶   ·   Ctrl + E 编辑   ·   Del 删除";
        ShortcutNote.Visibility = panel.ActiveKey == prefs.HotKey ? Visibility.Collapsed : Visibility.Visible;
        ShortcutNote.Text = panel.ActiveKey == "" ? "快捷键均不可用，请从托盘打开历史。"
            : prefs.HotKey + " 暂不可用，正使用备用组合。";
        LimitLabel.Text = prefs.Limit.ToString("N0") + " 条";
        ShowUsage(panel.CurrentUsage);
        AgeLabel.Text = Ages.TryGetValue(prefs.Retention, out var label) ? label : prefs.Retention + " 天";
        AgeNote.Text = prefs.Retention == 0 ? "仅按条数和容量清理。置顶和普通分组中的内容会保留。"
            : "到期后删除普通记录，已分组的只从首页隐藏。置顶不受影响。";
        ResumeLabel.Text = ResumeChoices[(int)prefs.Resume];
        LanguageLabel.Text = Languages[(int)prefs.Language];
        AutomationProperties.SetItemStatus(LanguageButton, LanguageLabel.Text);
        Paste.IsChecked = prefs.AutoPaste;
        Promote.IsChecked = !prefs.KeepOrder;
        Plain.IsChecked = prefs.PlainText;
        var format = prefs.PasteKeys;
        FormatNote.Text = prefs.FormatKey == TextModifier.Off
            ? "Shift + Enter 可粘贴纯文本。也可以从右键菜单选择格式。"
            : $"按 {format.Name} + Enter 或按住 {format.Name} 双击，临时使用{format.Alternate}。" +
              (prefs.FormatKey == TextModifier.Control ? "Ctrl + C 仍按默认格式复制。"
                : $"Ctrl + {format.Name} + C 只复制{format.Alternate}。") +
              (format.Shared ? $"数字快选也会直接使用{format.Alternate}。" : "");
        AnchorLabel.Text = AnchorChoices[(int)prefs.Anchor];
        AutomationProperties.SetItemStatus(AnchorButton, AnchorLabel.Text);
        AnchorNote.Text = prefs.Anchor switch
        {
            PanelAnchor.Taskbar => "快捷键在当前屏幕的任务栏角落打开。点击托盘图标时靠近图标。",
            PanelAnchor.Pointer => "快捷键在鼠标旁打开，靠近屏幕边缘时自动避让。",
            PanelAnchor.Center => "快捷键在当前应用所在屏幕的工作区居中打开。",
            _ => "记住每个屏幕上手动拖动的位置。首次居中打开。"
        };
        Vim.IsChecked = prefs.Vim;
        ShowFooter.IsChecked = !prefs.HideFooter;
        FloatInTaskbar.IsChecked = prefs.FloatInTaskbar;
        ExtraGroups.IsChecked = !prefs.HideExtraGroups;
        RecallStandalone.IsChecked = prefs.RecallStandalone;
        RecallNote.Text = prefs.RecallStandalone
            ? "按 Ctrl + Shift + Space 切回浮窗粘贴。单击托盘图标可隐藏或还原独立窗口。"
            : "在其他应用按历史快捷键会打开浮窗，方便直接粘贴。";
        Record.IsChecked = !prefs.Paused;
        PauseNote.Visibility = prefs.Paused ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetItemStatus(Record, prefs.Paused ? "已暂停" : "记录中");
        PlayCaptureSound.IsChecked = prefs.PlayCaptureSound;
        ToneLabel.Text = CaptureFeedback.Label(prefs.Tone);
        AutomationProperties.SetItemStatus(Tone, ToneLabel.Text);
        IntervalLabel.Text = ClipboardWatch.Label(prefs.Watch);
        AutomationProperties.SetItemStatus(Interval, IntervalLabel.Text);
        IntervalNote.Text = (panel.NotificationsUnavailable
            ? "系统通知不可用。"
            : prefs.Watch == WatchMode.Notifications ? "收到系统通知后立即记录。" : "保留即时通知。") +
            (prefs.Watch switch
            {
                WatchMode.Notifications => panel.NotificationsUnavailable
                    ? "已自动改为每 0.5 秒检查一次。" : "如果偶尔漏记，可以开启定时检查。",
                WatchMode.Adaptive => "每 0.2 秒检查一次，空闲 5 秒后改为每 0.4 秒一次。",
                _ => $"每 {IntervalLabel.Text} 检查一次，仅在内容变化时读取。"
            });
        Images.IsChecked = prefs.Images;
        Files.IsChecked = prefs.Files;
        Split.IsChecked = prefs.SplitFiles;
        Split.IsEnabled = prefs.Files;
        FileImages.IsChecked = prefs.FileImages;
        LoadWebPages.IsChecked = prefs.LoadWebPages;
        FetchLinkTitles.IsChecked = prefs.FetchLinkTitles;
        FileImages.IsEnabled = prefs.Files && prefs.Images;
        FileImages.ToolTip = FileImages.IsEnabled ? "快照总计最多 64 MiB，空间用完后只保留文件路径" : "请同时开启记录图片和记录文件路径";
        Excel.IsChecked = !prefs.KeepLargeExcel;
        HexModeLabel.Text = HexChoices[(int)prefs.HexMode];
        AutomationProperties.SetItemStatus(HexMode, HexModeLabel.Text);
        HashSample.Visibility = ShortSample.Visibility = prefs.HexMode == HexRecognition.Off
            ? Visibility.Collapsed : Visibility.Visible;
        BareSample.Visibility = prefs.HexMode == HexRecognition.IncludeBare ? Visibility.Visible : Visibility.Collapsed;
        HexNote.Text = prefs.HexMode switch
        {
            HexRecognition.Off => "颜色代码按文本显示。原文和格式都会保留。",
            HexRecognition.IncludeBare => "六位数字也可能显示为色块。直接粘贴时保留原文。",
            _ => "带 # 的三位或六位色值显示为色块，粘贴时保留原文。"
        };
        ItemLimitLabel.Text = prefs.ItemMiB == 0 ? "按格式限制" : prefs.ItemMiB + " MiB";
        RuleCount.Text = prefs.Rules.Length == 0 ? "添加与测试" : $"已启用 {prefs.Rules.Count(r => r.Enabled)} 条";
        int count = ProcessNames.Read(prefs.Exclusions).Length;
        AppCount.Text = count > 0 ? $"已排除 {count:N0} 个" : "添加应用";
        AppHint.Text = count > 0 ? "可批量增删排除项。无法确认来源时也会跳过。" : "选择应用，或输入要排除的进程名。";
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

    private static void Choose(Button owner, IEnumerable<string> values, Action<string> selected)
    {
        var menu = new ContextMenu { Placement = PlacementMode.Bottom, PlacementTarget = owner };
        foreach (string value in values)
        {
            var item = new MenuItem { Header = value };
            item.Click += (_, _) => selected(value);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void ChooseShortcut(object sender, RoutedEventArgs e) => panel.Shortcuts();

    private static readonly string[] Languages = [Words.UseSystem, "简体中文", "English"];
    private void ChooseLanguage(object sender, RoutedEventArgs e) =>
        Choose(LanguageButton, Languages, choice => Change(p => p.Language = (UiLanguage)Array.IndexOf(Languages, choice)));

    private static readonly CaptureTone[] Tones = (CaptureTone[])Enum.GetValues(typeof(CaptureTone));

    private void ChooseTone(object sender, RoutedEventArgs e) =>
        Choose(Tone, Tones.Select(CaptureFeedback.Label), choice =>
        {
            var tone = Tones.Single(value => CaptureFeedback.Label(value) == choice);
            if (tone != prefs.Tone) Change(p => p.Tone = tone);
            Listen(tone);
        });

    private void PreviewTone(object sender, RoutedEventArgs e) => Listen(prefs.Tone);

    private async void Listen(CaptureTone tone)
    {
        if (!Audition.IsEnabled) return;
        Audition.IsEnabled = false;
        PlayLabel.Text = "播放";
        var result = await panel.Feedback.Play(tone);
        PlayLabel.Text = "试听";
        Audition.IsEnabled = true;
        SoundNote.Text = result switch
        {
            Playback.Busy => "正在播放另一声提示音，请稍后再试。",
            Playback.Unavailable => "无法播放，请检查音频输出设备。",
            _ => $"已试听「{CaptureFeedback.Label(tone)}」。一次复制多项只响一次。"
        };
    }

    private static readonly WatchMode[] Intervals = (WatchMode[])Enum.GetValues(typeof(WatchMode));

    private void ChooseInterval(object sender, RoutedEventArgs e) =>
        Choose(Interval, Intervals.Select(ClipboardWatch.Label), choice =>
            Change(p => p.Watch = Intervals.Single(mode => ClipboardWatch.Label(mode) == choice)));

    private static readonly string[] AnchorChoices = ["上次位置", "鼠标旁", "任务栏旁", "屏幕中央"];
    private static readonly string[] HexChoices = ["仅带 #", "带 # 或六位色值", "关闭"];
    private void ChooseHexMode(object sender, RoutedEventArgs e) =>
        Choose(HexMode, HexChoices, choice => Change(p => p.HexMode = (HexRecognition)Array.IndexOf(HexChoices, choice)));

    private void ChooseAnchor(object sender, RoutedEventArgs e) =>
        Choose(AnchorButton, AnchorChoices, choice => Change(p => p.Anchor = (PanelAnchor)Array.IndexOf(AnchorChoices, choice)));

    private static readonly string[] ResumeChoices = ["有新复制时重置", "始终恢复上次位置", "始终回到全部"];
    private void ChooseResume(object sender, RoutedEventArgs e) =>
        Choose(Resume, ResumeChoices, choice => Change(p => p.Resume = (ResumeMode)Array.IndexOf(ResumeChoices, choice)));

    private void RulesClicked(object sender, RoutedEventArgs e) => panel.Privacy();
    private void ChooseItemLimit(object sender, RoutedEventArgs e) =>
        Choose(ItemLimit, ["1 MiB", "2 MiB", "4 MiB", "8 MiB", "12 MiB", "16 MiB", "按格式限制"],
            value => Change(p => p.ItemMiB = value.StartsWith("按", StringComparison.Ordinal) ? 0 : int.Parse(value.Split(' ')[0])));

    private static readonly Dictionary<int, string> Ages = new()
    {
        [0] = "不按时间清理", [1] = "1 天", [2] = "2 天", [3] = "3 天", [7] = "1 周", [14] = "2 周",
        [30] = "30 天", [-1] = "1 个月", [-2] = "2 个月", [-6] = "半年", [-12] = "1 年"
    };

    private void ChooseAge(object sender, RoutedEventArgs e) =>
        Choose(Age, Ages.Values.Concat(["自定义天数…"]), choice =>
        {
            if (choice == "自定义天数…")
            {
                CustomLimit.Visibility = Visibility.Collapsed;
                Days.Text = prefs.Retention < 0 ? "" : prefs.Retention.ToString();
                CustomAge.Visibility = Visibility.Visible;
                Days.Focus();
                Days.SelectAll();
                return;
            }
            SetAge(Ages.Single(pair => pair.Value == choice).Key);
        });

    private void ApplyAge(object sender, RoutedEventArgs e)
    {
        if (int.TryParse(Days.Text, out int days) && days is >= 0 and <= 36500) SetAge(days);
        else
        {
            AgeNote.Text = "请输入 0 到 36,500 之间的整数。";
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
    private async void ExportJsonClicked(object sender, RoutedEventArgs e) => await panel.ExportPortable(panel);
    private async void ImportJsonClicked(object sender, RoutedEventArgs e) => await panel.ImportPortable(panel);
    private void ExitClicked(object sender, RoutedEventArgs e) => panel.Exit();
}
