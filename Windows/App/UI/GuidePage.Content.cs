using System.Linq;
using System.Windows;
using System.Windows.Controls;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

public partial class GuidePage
{
    private Style StyleFor(string key) => (Style)FindResource(key);

    private void RenderKeys()
    {
        KeysSection.Children.Clear();
        StackPanel Group(string label)
        {
            KeysSection.Children.Add(new TextBlock { Text = label, Style = StyleFor("Label") });
            var stack = new StackPanel();
            KeysSection.Children.Add(new Border { Style = StyleFor("Group"), Child = stack, Padding = new Thickness(13, 5, 13, 5) });
            return stack;
        }

        void Row(StackPanel group, string name, string value)
        {
            var pair = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 5, 0, 5) };
            var shortcut = new Border
            {
                Style = StyleFor("Key"), Child = new TextBlock { Text = value, VerticalAlignment = VerticalAlignment.Center },
                Margin = new Thickness(10, 0, 0, 0)
            };
            shortcut.SetResourceReference(BackgroundProperty, "Surface");
            DockPanel.SetDock(shortcut, Dock.Right);
            pair.Children.Add(shortcut);
            pair.Children.Add(new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
            group.Children.Add(pair);
        }

        var format = settings.PasteKeys;
        string digits = HotKeys.ModifierName(format.Digits);
        var first = Group("在其他应用中");
        foreach (var action in HotKeys.Actions)
        {
            string key = panel.ActiveBinding(action);
            if (key.Length == 0 && HotKeys.Get(settings, action).Length == 0 && action != GlobalAction.History) continue;
            Row(first, HotKeys.Label(action), key.Length > 0 ? key : action == GlobalAction.History ? "从托盘打开" : "已暂停");
        }
        var paste = Group("搜索和取用");
        Row(paste, "搜索历史", "Ctrl + F");
        Row(paste, "选择上一条或下一条", "↑  /  ↓");
        Row(paste, settings.AutoPaste && panel.ActiveKey != "" ? "粘贴到目标窗口" : "复制到剪贴板", "Enter  /  双击");
        Row(paste, "只复制", "Ctrl + C");
        if (format.Switch != 0)
            Row(paste, "临时使用" + format.Alternate, format.Name + " + Enter");
        if (settings.FormatKey != TextModifier.Shift) Row(paste, "取用纯文本", "Shift + Enter");
        if (format.CopyHint != "") Row(paste, "只复制" + format.Alternate, format.CopyHint.Replace("+", " + "));
        Row(paste, format.Shared ? "快选使用" + format.Alternate : "按当前可见编号取用", digits + " + 1–9、0");
        if (!format.Shared && format.Switch != 0)
            Row(paste, "快选使用" + format.Alternate, HotKeys.ModifierName(format.Digits | format.Switch) + " + 数字");
        Row(paste, "多选相邻记录", "Shift + ↑  /  ↓");
        if (settings.AutoPaste) Row(paste, "向外部应用逐张粘贴图片", "Enter");
        Row(paste, "预览或收起", "空格");
        Row(paste, "在预览中显示或收起候选", "Ctrl + B");
        Row(paste, "本机文件内容预览、刷新", "F4、F5");
        Row(paste, "单条链接加载网页、显示网址", "F4");
        Row(paste, "查看或另存图片快照", "F6");
        Row(paste, "固定单条预览", "Ctrl + Shift + P");
        var edit = Group("编辑和整理");
        Row(edit, "新建文本", "Ctrl + N");
        Row(edit, "编辑文字或标记图片", "Ctrl + E");
        Row(edit, "修改标题或使用当前网页标题", "Ctrl + T");
        Row(edit, "置顶或取消置顶", "Ctrl + P");
        Row(edit, "整理到分组", "Ctrl + M");
        Row(edit, "撤销删除或创建示例", "Ctrl + Z");
        Row(edit, "打开原文件或链接", "Ctrl + O");
        Row(edit, "在资源管理器中定位", "Ctrl + Shift + O");
        Row(edit, "保存单条内容或多张图片", "Ctrl + S");
        var nav = Group("分组与窗口");
        foreach (var action in PanelKeys.Actions)
        {
            string active = PanelKeys.Active(settings, action);
            if (active != "") Row(nav, PanelKeys.Label(action), active);
            else if (PanelKeys.Get(settings, action) != "") Row(nav, PanelKeys.Label(action), "已暂停");
        }
        Row(nav, "切换显示布局", (settings.Numbers == NumberModifier.Control ? "Alt" : "Ctrl") + " + 1 / 2 / 3");
        Row(nav, "独立窗口与浮窗互换", "Ctrl + Shift + Space");
        Row(nav, "显示或隐藏分组侧栏", "Ctrl + B");
        Row(nav, "显示或隐藏状态栏", "Ctrl + /");
        Row(nav, "布局与更多操作", "右键齿轮");
        Row(nav, "查看数据库", "Ctrl + D");
        Row(nav, "查看剪贴板格式", "Ctrl + Shift + I");
        Row(nav, "打开设置", "Ctrl + ,");
        Row(nav, "常用操作", "F1");
        if (settings.Vim)
        {
            Row(nav, "切换条目", "K  /  J");
            Row(nav, "切换分组", "H  /  L");
        }
    }

    private void RenderNotes()
    {
        Versions.Children.Clear();
        ReleaseHeading.Text = Archive ? "Windows 历次更新" : "Windows " + ReleaseNotes.Current;
        ToggleArchive.Content = Archive ? "仅看本版" : "全部版本";
        ToggleArchive.ToolTip = Archive ? "本版摘要  Ctrl+[" : "全部版本  Ctrl+]";
        foreach (var note in ReleaseNotes.All.Take(Archive ? int.MaxValue : 1))
        {
            if (Archive) Versions.Children.Add(new TextBlock { Text = note.Number.ToString(), Style = StyleFor("Label") });
            var changes = new StackPanel();
            Versions.Children.Add(new Border { Style = StyleFor("Group"), Child = changes, Padding = new Thickness(15, 8, 15, 8) });
            foreach (var text in note.Changes.Take(Archive || expanded ? int.MaxValue : 3))
            {
                var line = new DockPanel { Margin = new Thickness(0, 5, 0, 5) };
                var dot = new Border
                {
                    Height = 6, Width = 6, Margin = new Thickness(0, 8, 11, 0),
                    VerticalAlignment = VerticalAlignment.Top, CornerRadius = new CornerRadius(3)
                };
                dot.SetResourceReference(BackgroundProperty, "Accent");
                line.Children.Add(dot);
                line.Children.Add(new TextBlock { Text = text, LineHeight = 21, TextWrapping = TextWrapping.Wrap });
                changes.Children.Add(line);
            }
            if (Archive || note.Changes.Length <= 3) continue;
            var more = new Button
            {
                Style = StyleFor("Flat"), Content = expanded ? "收起" : $"展开其余 {note.Changes.Length - 3} 条",
                HorizontalAlignment = HorizontalAlignment.Left
            };
            more.SetResourceReference(ForegroundProperty, "Accent");
            more.Click += (_, _) => { expanded = !expanded; RenderNotes(); };
            changes.Children.Add(more);
        }
        Scroll.ScrollToTop();
    }
}
