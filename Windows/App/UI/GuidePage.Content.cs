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
        var first = Group(Words.InOtherApps);
        foreach (var action in HotKeys.Actions)
        {
            string key = panel.ActiveBinding(action);
            if (key.Length == 0 && HotKeys.Get(settings, action).Length == 0 && action != GlobalAction.History) continue;
            Row(first, HotKeys.Label(action), key.Length > 0 ? key : action == GlobalAction.History ? Words.FromTray : Words.PausedShort);
        }
        var paste = Group(Words.SearchAndUse);
        Row(paste, Words.SearchClips, "Ctrl + F");
        Row(paste, Words.PreviousOrNext, "↑  /  ↓");
        Row(paste, settings.AutoPaste && panel.ActiveKey != "" ? Words.PasteTarget : Words.CopyClipboard, Words.EnterDoubleClick);
        Row(paste, Words.CopyOnly, "Ctrl + C");
        if (format.Switch != 0)
            Row(paste, Words.Temporary + format.Alternate, format.Name + " + Enter");
        if (settings.FormatKey != TextModifier.Shift) Row(paste, Words.GetPlain, "Shift + Enter");
        if (format.CopyHint != "") Row(paste, format.Plain ? Words.CopyOriginal : Words.CopyPlain, format.CopyHint.Replace("+", " + "));
        Row(paste, format.Shared ? Words.QuickUses + format.Alternate : Words.NumberVisible, digits + " + 1–9" + Words.ListSeparator + "0");
        if (!format.Shared && format.Switch != 0)
            Row(paste, Words.QuickUses + format.Alternate, HotKeys.ModifierName(format.Digits | format.Switch) + Words.PlusDigit);
        Row(paste, Words.SelectAdjacent, "Shift + ↑  /  ↓");
        if (settings.AutoPaste) Row(paste, Words.PasteInSequence, "Enter");
        Row(paste, Words.ShowHidePreview, Words.SpaceKey);
        Row(paste, Words.ToggleQuickList, "Ctrl + B");
        Row(paste, Words.PreviewReload, "F4" + Words.ListSeparator + "F5");
        Row(paste, Words.PageOrUrl, "F4");
        Row(paste, Words.SnapshotOrSave, "F6");
        Row(paste, Words.DetachOne, "Ctrl + Shift + P");
        var edit = Group(Words.EditOrganize);
        Row(edit, Words.NewText, "Ctrl + N");
        Row(edit, Words.EditAnnotate, "Ctrl + E");
        Row(edit, Words.ChangeOrUseTitle, "Ctrl + T");
        Row(edit, Words.TogglePin, "Ctrl + P");
        Row(edit, Words.Organize, "Ctrl + M");
        Row(edit, Words.UndoDeleteSample, "Ctrl + Z");
        Row(edit, Words.OpenTarget, "Ctrl + O");
        Row(edit, Words.ShowInExplorer, "Ctrl + Shift + O");
        Row(edit, Words.SaveClips, "Ctrl + S");
        var nav = Group(Words.GroupsWindows);
        foreach (var action in PanelKeys.Actions)
        {
            string active = PanelKeys.Active(settings, action);
            if (active != "") Row(nav, PanelKeys.Label(action), Platform.KeyboardLayout.Display(active));
            else if (PanelKeys.Get(settings, action) != "") Row(nav, PanelKeys.Label(action), Words.PausedShort);
        }
        Row(nav, Words.ChangeLayout, (settings.Numbers == NumberModifier.Control ? "Alt" : "Ctrl") + " + 1 / 2 / 3");
        Row(nav, Words.SwapWindows, "Ctrl + Shift + Space");
        Row(nav, Words.ToggleGroupBar, "Ctrl + B");
        Row(nav, Words.ToggleStatus, Platform.KeyboardLayout.Display("Ctrl + /"));
        Row(nav, Words.LayoutMore, Words.RightClickSettings);
        Row(nav, Words.ViewDb, "Ctrl + D");
        Row(nav, Words.CheckFormats, "Ctrl + Shift + I");
        Row(nav, Words.OpenSettings, Platform.KeyboardLayout.Display("Ctrl + ,"));
        Row(nav, Words.CommonActions, "F1");
        if (settings.Vim)
        {
            Row(nav, Words.SwitchClip, "K  /  J");
            Row(nav, Words.SwitchGroup, "H  /  L");
        }
    }

    private void RenderNotes()
    {
        Versions.Children.Clear();
        ReleaseHeading.Text = Archive ? Words.AllReleases : "Windows " + ReleaseNotes.Current;
        ToggleArchive.Content = Archive ? Words.CurrentOnly : Words.AllVersions;
        ToggleArchive.ToolTip = Archive ? Words.ReleaseSummaryTip : Words.AllVersionsTip;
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
                Style = StyleFor("Flat"), Content = expanded ? Words.Collapse : string.Format(Words.ExpandNotes, note.Changes.Length - 3),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            more.SetResourceReference(ForegroundProperty, "Accent");
            more.Click += (_, _) => { expanded = !expanded; RenderNotes(); };
            changes.Children.Add(more);
        }
        Scroll.ScrollToTop();
    }
}
