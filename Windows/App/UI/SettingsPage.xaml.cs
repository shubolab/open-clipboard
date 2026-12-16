using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

public partial class SettingsPage : UserControl
{
    private Preferences prefs;
    private readonly Func<Preferences, Task<bool>> save;
    private readonly MainWindow panel;

    private bool entered;
    internal bool Dirty => Exclude.Text != prefs.Exclusions;

    internal SettingsPage(MainWindow panel, Preferences current, Func<Preferences, Task<bool>> save)
    {
        this.panel = panel;
        this.save = save;

        prefs = current.Clone();
        InitializeComponent();
        Version.Text = "Windows 探索版   " + typeof(App).Assembly.GetName().Version.ToString(3);
        foreach (var (name, label) in new[] { ("System", "跟随系统"), ("Light", "浅色"), ("Dark", "深色") })
        {
            var button = new Button { Style = (Style)FindResource("Flat"), Content = label, Height = 30, Tag = name };
            button.Click += (_, _) => Change(p => p.Theme = name);
            Themes.Children.Add(button);
        }
        Exclude.Text = prefs.Exclusions;
        Render();
    }

    private void Render()
    {
        foreach (Button button in Themes.Children)
        {
            bool active = (string)button.Tag == prefs.Theme;
            button.SetResourceReference(ForegroundProperty, active ? "Accent" : "Secondary");
            if (active) button.SetResourceReference(BackgroundProperty, "AccentSoft");
            else button.ClearValue(BackgroundProperty);
        }
        KeyLabel.Text = panel.ActiveKey == "" ? "选择快捷键" : panel.ActiveKey;
        ShortcutNote.Visibility = panel.ActiveKey == prefs.HotKey ? Visibility.Collapsed : Visibility.Visible;
        ShortcutNote.Text = panel.ActiveKey == "" ? "快捷键均不可用，请从托盘打开历史。"
            : prefs.HotKey + " 已被占用，正使用备用组合。下次打开时会重试。";
        LimitLabel.Text = prefs.Limit + " 条";
        ResumeLabel.Text = ResumeChoices[(int)prefs.Resume];
        Paste.IsChecked = prefs.AutoPaste;
        Plain.IsChecked = prefs.PlainText;
        FormatNote.Text = prefs.PlainText
            ? "复制和粘贴时忽略文本格式。右键可选原格式。"
            : "保留原格式。按 Shift + Enter 可临时使用纯文本。";
        NearPointer.IsChecked = prefs.NearPointer;
        Vim.IsChecked = prefs.Vim;
        ShowFooter.IsChecked = !prefs.HideFooter;
        FloatInTaskbar.IsChecked = prefs.FloatInTaskbar;
        Record.IsChecked = !prefs.Paused;
        Images.IsChecked = prefs.Images;
        Files.IsChecked = prefs.Files;
        ApplyIgnore.IsEnabled = Dirty;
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
        p.AutoPaste = Paste.IsChecked == true;
        p.PlainText = Plain.IsChecked == true;
        p.NearPointer = NearPointer.IsChecked == true;
        p.Vim = Vim.IsChecked == true;
        p.HideFooter = ShowFooter.IsChecked != true;
        p.FloatInTaskbar = FloatInTaskbar.IsChecked == true;
        p.Images = Images.IsChecked == true;
        p.Files = Files.IsChecked == true;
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

    private void ChooseShortcut(object sender, RoutedEventArgs e) =>
        Choose(Shortcut, HotKeys.Options, key => Change(p => p.HotKey = key));

    private static readonly string[] ResumeChoices = ["有新复制时重置", "始终恢复上次位置", "始终回到全部"];
    private void ChooseResume(object sender, RoutedEventArgs e) =>
        Choose(Resume, ResumeChoices, choice => Change(p => p.Resume = (ResumeMode)Array.IndexOf(ResumeChoices, choice)));

    private void ChooseLimit(object sender, RoutedEventArgs e) =>
        Choose(Limit, ["100", "300", "500", "1000"], value =>
        {
            int limit = int.Parse(value);
            if (limit >= prefs.Limit || panel.Ask("缩小上限会立即清理超出的普通记录。继续吗？"))
                Change(p => p.Limit = limit);
        });

    private void IgnoreClicked(object sender, RoutedEventArgs e) => Change(p => p.Exclusions = Exclude.Text);
    private void ExclusionsChanged(object sender, TextChangedEventArgs e) => ApplyIgnore.IsEnabled = Dirty;
    private void SamplesClicked(object sender, RoutedEventArgs e) => panel.AddSamples();
    private void RemoveClicked(object sender, RoutedEventArgs e) => panel.RemoveSamples();
    private void ClearClicked(object sender, RoutedEventArgs e) => panel.ClearOrdinary();
    private void ExitClicked(object sender, RoutedEventArgs e) => panel.Exit();
}
