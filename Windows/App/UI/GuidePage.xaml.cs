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
        Subtitle.Text = demo ? "示例空间会在退出时清空。" : "随时找回复制过的文字、链接、图片和文件。";
        CaptureTitle.Text = current.Paused ? "剪贴板记录已暂停" : "像平常一样复制";
        CaptureHint.Text = current.Paused ? "从托盘右键菜单选择「继续记录」，或先试用示例。" :
            "在其他应用按 Ctrl + C，内容会加入本机历史。";
        HotKey.Text = key == "" ? "从托盘打开" : key;
        HistoryHint.Text = key == "" ? "快捷键已被占用，点托盘图标打开历史。" :
            current.RecallStandalone ? "优先唤回已打开的独立窗口。按 Ctrl + Shift + Space 切回浮窗。" :
            (key == current.HotKey ? "" : "备用组合已生效。") + "在要粘贴的位置呼出浮窗，直接输入关键词。";
        bool automatic = current.AutoPaste && key != "";
        TakeTitle.Text = automatic ? "选中后按 Enter 粘贴" : "选中后按 Enter 复制";
        TakeHint.Text = automatic ? "用 ↑ ↓ 选择，底栏显示粘贴目标。独立窗口中只复制。" :
            "回到原来的输入框，按 Ctrl + V 粘贴。";
        Privacy.Text = demo ? "示例不会写入正式历史。复制和粘贴会使用系统剪贴板。" :
            "历史使用当前 Windows 账户加密，可在设置里排除应用或内容。";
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
            GuideSection.Welcome => "创建示例项目", GuideSection.Keys => "快捷键设置", _ => "在 GitHub 查看"
        };
        SecondaryAction.ToolTip = section switch
        {
            GuideSection.Welcome => "只加入历史，不修改系统剪贴板",
            GuideSection.Keys => "修改呼出键和数字快选",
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
        catch (Exception) { if (IsVisible) MessageBox.Show(panel, "无法打开默认浏览器。", "Open Clipboard"); }
    }
}
