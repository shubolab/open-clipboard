using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

internal sealed class PrivacyRow(Exclusion rule, RuleHit? hit)
{
    public Exclusion Rule { get; } = rule;
    public string Label => Rule.Name != "" ? Rule.Name : Rule.Pattern.Replace('\r', ' ').Replace('\n', ' ');
    public string HitLabel { get; } = hit == null ? "尚未命中" :
        $"命中 {hit.Count:N0} 次  ·  {new DateTime(hit.LastUtc, DateTimeKind.Utc).ToLocalTime():MM-dd HH:mm}";
    public string Accessible => Label + "，" + Rule.Summary + "，" + HitLabel;
}

public partial class PrivacyPage : UserControl
{
    private readonly MainWindow panel;
    private Exclusion[] entries = [];
    private RuleHit[] hits = [];
    private PrivacyRow? Selected => Rules.SelectedItem as PrivacyRow;
    private bool saving;

    internal PrivacyPage(MainWindow panel, Preferences p)
    {
        this.panel = panel;
        InitializeComponent();
        Sync(p);
        Loaded += (_, _) => panel.InspectHits(this);
    }

    internal void Sync(Preferences prefs, RuleHit[]? current = null)
    {
        if (current == null && entries.SequenceEqual(prefs.Rules) && Count.Text != "") return;
        var selected = Selected?.Rule.Id;
        if (current != null) hits = current;
        if (!entries.SequenceEqual(prefs.Rules))
        {
            Outcome.Text = "检查当前内容";
            Formats.Text = "只读测试，不保存内容或增加命中次数。";
            Formats.ToolTip = null;
        }
        entries = prefs.Rules;
        var rows = entries.Select(r => new PrivacyRow(r, hits.FirstOrDefault(h => h.Id == r.Id))).ToArray();
        Rules.ItemsSource = rows;
        Count.Text = $"已启用 {entries.Count(r => r.Enabled)} / {entries.Length}";
        Empty.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Rules.SelectedItem = rows.FirstOrDefault(r => r.Rule.Id == selected);
        Add.IsEnabled = Presets.IsEnabled = entries.Length < Exclusion.Limit;
    }

    internal void Highlight(string? id)
    {
        if (id != null && Rules.Items.Cast<PrivacyRow>().FirstOrDefault(r => r.Rule.Id == id) is { } row)
        {
            Rules.SelectedItem = row;
            Rules.ScrollIntoView(row);
        }
    }

    private void NewClicked(object sender, RoutedEventArgs e) => panel.EditExclusion();
    private void ShowPresets(object sender, RoutedEventArgs e) => PresetMenu().IsOpen = true;

    internal ContextMenu PresetMenu()
    {
        var menu = new ContextMenu { PlacementTarget = Presets, Placement = PlacementMode.Bottom };
        MenuItem Option(Exclusion rule)
        {
            var existing = entries.FirstOrDefault(r => r.SameAs(rule));
            var option = new MenuItem
            {
                Header = rule.Name,
                InputGestureText = existing != null ? "已添加" : rule.PresetId switch
                {
                    "builtin.netease-uuremote" => "Mac 路径",
                    "builtin.xiaomi-interconnect" => "同名格式",
                    _ => ""
                },
                ToolTip = existing != null ? "查看或修改已有规则，保留命中次数" : rule.Pattern
            };
            option.Click += (_, _) =>
            {
                if (panel.Page.Content == this)
                    panel.EditExclusion(entries.FirstOrDefault(r => r.SameAs(rule)) ?? rule);
            };
            return option;
        }
        foreach (var option in Exclusion.Presets()) menu.Items.Add(Option(option));
        menu.Items.Add(new Separator());
        var portable = new MenuItem { Header = "兼容 PasteNow" };
        foreach (var option in PasteNowCondition.Presets()) portable.Items.Add(Option(option));
        menu.Items.Add(portable);
        return menu;
    }

    private void ShowOptions(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = Options, Placement = PlacementMode.Bottom };
        var import = new MenuItem { Header = "导入内容规则…" };
        var export = new MenuItem { Header = "导出内容规则…", IsEnabled = entries.Length > 0 };
        import.Click += (_, _) => panel.TransferRules(true);
        export.Click += (_, _) => panel.TransferRules(false);
        menu.Items.Add(import);
        menu.Items.Add(export);
        menu.IsOpen = true;
    }

    private async void Change(PrivacyRow row, string command)
    {
        if (saving) return;
        int index = Array.IndexOf(entries, row.Rule);
        if (index < 0) return;
        var next = entries.ToList();
        switch (command)
        {
            case "edit": panel.EditExclusion(row.Rule); return;
            case "toggle": next[index] = row.Rule.Toggle(); break;
            case "remove":
                if (!panel.Ask("删除这条排除规则及其命中统计？已有历史会保留。")) return;
                next.RemoveAt(index);
                break;
            case "up" when index > 0: next.RemoveAt(index); next.Insert(index - 1, row.Rule); break;
            case "down" when index < entries.Length - 1: next.RemoveAt(index); next.Insert(index + 1, row.Rule); break;
            default: return;
        }
        saving = true;
        Rules.IsEnabled = false;
        bool applied = false;
        try
        {
            if (await panel.SaveRules(entries, next.ToArray()))
            {
                Highlight(command == "remove" ? next.ElementAtOrDefault(Math.Min(index, next.Count - 1))?.Id : row.Rule.Id);
                applied = true;
            }
        }
        finally
        {
            Rules.IsEnabled = true;
            saving = false;
            if (applied)
            {
                Rules.UpdateLayout();
                if (Selected != null && Rules.ItemContainerGenerator.ContainerFromItem(Selected) is ListBoxItem target)
                    target.Focus();
                else Rules.Focus();
            }
        }
    }

    private void Menu(PrivacyRow row, UIElement anchor, bool mouse)
    {
        Rules.SelectedItem = row;
        int index = Array.IndexOf(entries, row.Rule);
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = mouse ? PlacementMode.MousePoint : PlacementMode.Bottom };
        void Append(string label, string command, bool enabled = true, string key = "")
        {
            var option = new MenuItem { Header = label, IsEnabled = enabled, InputGestureText = key };
            option.Click += (_, _) => Change(row, command);
            if (command == "remove") option.SetResourceReference(ForegroundProperty, "Danger");
            menu.Items.Add(option);
        }
        Append(row.Rule.Enabled ? "停用" : "启用", "toggle", key: "Space");
        Append("编辑规则…", "edit", key: "Enter");
        Append("上移", "up", index > 0, "Ctrl+↑");
        Append("下移", "down", index < entries.Length - 1, "Ctrl+↓");
        menu.Items.Add(new Separator());
        Append("删除规则…", "remove", key: "Del");
        menu.IsOpen = true;
    }

    private void ListKey(object sender, KeyEventArgs e)
    {
        var row = (Keyboard.FocusedElement as FrameworkElement)?.DataContext as PrivacyRow ?? Selected;
        if (row == null) return;
        if (e.Key == Key.Apps || e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift)
            Menu(row, Rules.ItemContainerGenerator.ContainerFromItem(row) as UIElement ?? Rules, false);
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.Up or Key.Down)
            Change(row, e.Key == Key.Up ? "up" : "down");
        else if (Keyboard.Modifiers != ModifierKeys.None || Keyboard.FocusedElement is Button or CheckBox) return;
        else if (e.Key is Key.Space or Key.Enter or Key.Delete)
        {
            if (!e.IsRepeat) Change(row, e.Key == Key.Space ? "toggle" : e.Key == Key.Enter ? "edit" : "remove");
        }
        else return;
        e.Handled = true;
    }

    private void ToggleClicked(object sender, RoutedEventArgs e) => Change((PrivacyRow)((CheckBox)sender).DataContext, "toggle");
    private void EditClicked(object sender, RoutedEventArgs e) => Change((PrivacyRow)((Button)sender).DataContext, "edit");
    private void RuleOptions(object sender, RoutedEventArgs e) => Menu((PrivacyRow)((Button)sender).DataContext, (Button)sender, false);
    private void RuleMenu(object sender, MouseButtonEventArgs e)
    {
        Menu((PrivacyRow)((FrameworkElement)sender).DataContext, (FrameworkElement)sender, true);
        e.Handled = true;
    }

    private async void TestClicked(object sender, RoutedEventArgs e)
    {
        Test.IsEnabled = false;
        Outcome.Text = "正在检查…";
        try
        {
            var result = await panel.ProbeClipboard();
            Outcome.Text = result.Outcome;
            Formats.Text = result.Formats.Length == 0 ? "未读取内容" : string.Join("  ·  ", result.Formats);
            Formats.ToolTip = Formats.Text.Length > 300 ? Formats.Text.Substring(0, 300) + "…" : Formats.Text;
            Highlight(result.Match);
        }
        catch (Exception) { Outcome.Text = "暂时无法读取"; Formats.Text = "请检查剪贴板是否被占用。"; }
        finally { Test.IsEnabled = true; }
    }
}
