using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using OpenClipboard.Platform;

namespace OpenClipboard.UI;

// The list, database and each preview share one decision. A group can mix
// documents, directories and other types, so decide after picking the row.
internal static class TargetCommands
{
    internal static string Label(TargetAction action) => action switch
    {
        TargetAction.Document => Words.OpenFile,
        TargetAction.Locate => Words.ShowFile,
        _ => Words.OpenBrowser
    };

    internal static void Add(ContextMenu menu, TargetList targets, Action<bool> choose)
    {
        if (targets.Count == 0) return;
        bool group = targets.Count > 1;
        var primary = DocumentOpening.ActionFor(targets.Values[0], targets.Files);
        string title = group ? targets.Files ? Words.ChooseFileToOpen : Words.OpenBrowserMenu : Label(primary);
        var open = new MenuItem { Header = title, InputGestureText = "Ctrl+O" };
        open.Click += (_, _) => choose(false);
        menu.Items.Add(open);
        if (targets.Files && (group || primary == TargetAction.Document))
        {
            var locate = new MenuItem { Header = group ? Words.LocateFile : Words.ShowFile, InputGestureText = "Ctrl+Shift+O" };
            locate.Click += (_, _) => choose(true);
            menu.Items.Add(locate);
        }
        if (!group && primary != TargetAction.Locate)
            menu.Opened += (_, _) => ShowApplication(menu, open, targets);
    }

    private static async void ShowApplication(ContextMenu menu, MenuItem item, TargetList targets)
    {
        try
        {
            string? name = await Task.Run(() => DocumentOpening.Association(targets.Values[0], targets.Files));
            if (!menu.IsOpen || string.IsNullOrWhiteSpace(name)) return;
            string label = string.Format(Words.OpenWith, name);
            item.Header = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 245 };
            System.Windows.Automation.AutomationProperties.SetName(item, label);
            item.ToolTip = label;
        }
        catch (Exception) { /* The generic action stays available without a shell hint. */ }
    }
}
