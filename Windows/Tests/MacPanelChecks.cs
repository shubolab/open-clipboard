using System;
using System.IO;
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
    private static void CheckMacPanel(string path, SerialWorker worker, bool screenshots)
    {
        if (screenshots) Directory.CreateDirectory(".build/previews");
        string archive = SwiftArchive(path, "Open Clipboard · Mac.ocarchive");
        string suffix = Words.IsChinese ? "" : "-en";
        using var store = new History(Path.Combine(path, "local"));
        store.Save(new Preferences { WelcomePending = false, Paused = true, Retention = 30 });
        store.Add(Text("Clipboard migration"));
        var panel = new MainWindow(store, worker)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -23000, Top = -22000,
            Width = 436, Height = 684, ShowInTaskbar = false, ShowActivated = false
        };
        panel.Show();
        WaitFor(() => panel.List.Items.Count == 1 && panel.List.IsHitTestVisible, "open migration panel");
        TransferSheet Import() => new(Words.ImportMac, archive, "Database", t => panel.PrepareMacImport(archive, t));
        var sheet = Import();
        var run = panel.RunTransfer(panel, Words.ImportMac, () => sheet);
        WaitFor(() => sheet.Apply.IsVisible, "review Swift archive");
        Check(sheet.Summary.Text == string.Format(Words.ImportSummary, 8, 7) &&
            sheet.Detail.Text.Contains(string.Format(Words.PlannedContent, 8, 0)) &&
            sheet.Detail.Text.Contains(string.Format(Words.UnsupportedClips, 1)) && !sheet.PrivacyRow.IsVisible &&
            sheet.Detail.Text.Contains(string.Format(Words.MacStatus, 2, 1)) &&
            sheet.Detail.Text.Contains(string.Format(Words.HideWarning, 5)) &&
            sheet.Hint.Text.Contains(Words.MacGroup) && !sheet.Detail.Text.Contains("雾桥") &&
            !sheet.RulesCard.IsVisible && store.Items.Length == 1, "counts only, no auto commit or private content");
        RenderExample(panel, "mac-import" + suffix, screenshots);
        KeyDown(panel, Key.Escape);
        WaitFor(() => run.IsCompleted && run.Result == null && panel.Workspace.IsEnabled, "cancel without writing");
        Check(store.Items.Length == 1 && !store.Groups.Any(g => g.Key == MacArchive.HoldingKey), "no artifacts on cancel");
        var db = OffscreenDatabase(panel);
        sheet = Import();
        run = panel.RunTransfer(db, Words.ImportMac, () => sheet);
        WaitFor(() => sheet.Apply.IsVisible && sheet.Apply.IsEnabled, "same plan in database");
        sheet.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => run.IsCompleted && !db.Searching, "finish Mac import");
        Check(run.Result != null && store.Items.Length == 9 && store.Settings.Paused &&
            store.Groups.Single(g => g.Key == MacArchive.HoldingKey).Label == Words.MacGroup, "merge keeps Windows settings intact");
        db.Close();
        panel.Width = 360;
        panel.Height = 474;
        Theme.Apply("Dark");
        sheet = Import();
        run = panel.RunTransfer(panel, Words.ImportMac, () => sheet);
        WaitFor(() => sheet.Apply.IsVisible && sheet.Apply.IsEnabled, "review second import");
        panel.UpdateLayout();
        Check(sheet.Detail.Text.Contains(string.Format(Words.PlannedContent, 0, 8)) &&
            sheet.Apply.TranslatePoint(new Point(), panel).Y + sheet.Apply.ActualHeight < panel.ActualHeight &&
            sheet.Review.ActualHeight > 60, "counts and confirmation accessible at compact size");
        RenderExample(panel, "mac-repeat" + suffix, screenshots);
        sheet.RequestCancel();
        WaitFor(() => run.IsCompleted, "close second import");
        var marked = SwiftArchive(path, "Selection.ocarchive", "selection");
        sheet = new TransferSheet(Words.ImportMac, marked, "Database", t => panel.PrepareMacImport(marked, t));
        run = panel.RunTransfer(panel, Words.ImportMac, () => sheet);
        WaitFor(() => sheet.Apply.IsVisible && sheet.Apply.IsEnabled, "review mixed and concealed entries");
        panel.UpdateLayout();
        Check(sheet.PrivateSummary.IsVisible && sheet.PrivateSummary.Text == string.Format(Words.MarkedClips, 1)
            && sheet.Detail.Text.Contains(string.Format(Words.UnsupportedClips, 2)) &&
            !sheet.Detail.Text.Contains("Private") && !sheet.PrivateSummary.Text.Contains("私有数据") &&
            sheet.Apply.TranslatePoint(new Point(), panel).Y + sheet.Apply.ActualHeight < panel.ActualHeight,
            "anonymous marked count is separate from malformed data in the small window");
        sheet.Review.ScrollToBottom();
        Pump();
        Check(sheet.PrivacyRow.TranslatePoint(new Point(), sheet.Review).Y >= -1 &&
            sheet.PrivateSummary.ActualWidth >= 150, "marked summary fits inside scrolled review");
        RenderExample(panel, "mac-marked-small" + suffix, screenshots);
        panel.Height = 684;
        panel.Width = 436;
        Theme.Apply("Light");
        sheet.Review.ScrollToTop();
        Pump();
        RenderExample(panel, "mac-marked" + suffix, screenshots);
        KeyDown(panel, Key.Escape);
        WaitFor(() => run.IsCompleted && panel.Workspace.IsEnabled, "cancel marked review");
        string portable = Path.Combine(path, "Privacy.json");
        const string tagged = """
            {"checksum":"test","baseUniformType":"public.text","timestamp":0,"text":"hidden sample",
             "pasteItemDataStructArray":[{"type":"net.antelle.keeweb","data":""}]}
            """;
        const string valid = """
            {"checksum":"test2","baseUniformType":"public.text","timestamp":1,"text":"allowed","pasteItemDataStructArray":[]}
            """;
        TransferSheet Portable() => new(Words.ImportFromPasteNow, portable, "Database", t => panel.PreparePortableImport(portable, t));
        void Write(string clips) => File.WriteAllText(portable,
            "{\"items\":[" + clips + "],\"lists\":[],\"applications\":[],\"excludeRules\":[]}");
        Write(tagged + "," + valid);
        sheet = Portable();
        run = panel.RunTransfer(panel, Words.ImportFromPasteNow, () => sheet);
        WaitFor(() => sheet.Apply.IsVisible, "review imported marker with regular data");
        Check(sheet.PrivateSummary.IsVisible && sheet.PrivateSummary.Text == string.Format(Words.MarkedClips, 1)
            && sheet.Detail.Text.Contains(string.Format(Words.PlannedContent, 1, 0))
            && !sheet.Detail.Text.Contains("hidden sample"), "PasteNow counts only readable entries");
        sheet.RequestCancel();
        WaitFor(() => run.IsCompleted, "cancel portable counts");
        Write(tagged);
        sheet = Portable();
        run = panel.RunTransfer(panel, Words.ImportFromPasteNow, () => sheet);
        WaitFor(() => sheet.Summary.Text == Words.Incomplete, "no importable clips after filtering");
        Check(!sheet.Apply.IsVisible && sheet.Detail.Text.Contains(string.Format(Words.MarkedClips, 1)) &&
            !sheet.Detail.Text.Contains("hidden sample") && !sheet.Detail.Text.Contains("keeweb") && store.Items.Length == 9,
            "all marked is read-only and anonymous");
        sheet.RequestCancel();
        WaitFor(() => run.IsCompleted, "exit read-only marked report");
        panel.Width = 360;
        Theme.Apply("Dark");
        panel.Height = 590;
        panel.EditGroup(store.Groups.Single(g => g.Key == "Image"), true);
        var active = (GroupEditor)panel.Page.Content;
        var first = (RuleEditor)active.Rules.Children[0];
        WaitFor(() => first.Choice.IsVisible && active.Status.Text != Words.Filtering, "show built-in rule");
        Check(!active.Dirty && first.ValueName.Text == Words.Image && first.TypeId.Text == "public.image" &&
            first.Explanation.Text == Words.TypeImageHelp && first.TypeId.ActualWidth > 58 &&
            first.ValueName.ActualWidth > 56, "localized title, identifier and description fit narrow editor");
        RenderExample(panel, "default-view" + suffix, screenshots);
        void Select(string item)
        {
            first.SuggestionMenu().Items.OfType<MenuItem>().Single(i => (string)i.Header == item)
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump();
        }
        Select(Words.TypeByHand);
        Check(!active.Dirty && first.Input.IsVisible && first.Input.SelectedText == "public.image", "enter raw type without changing rule");
        first.Input.Text = "public.sample-custom";
        Check(active.Dirty && first.Rule.Value == first.Input.Text && active.Commit.IsEnabled, "custom type remains editable");
        Select(Words.Text);
        Check(first.Choice.IsVisible && !first.Input.IsVisible && first.ValueName.Text == Words.Text &&
            first.Rule.Value == "public.text" && first.Explanation.Text == Words.TypeTextHelp, "friendly choice after custom type");
        Select(Words.Image);
        Check(!active.Dirty && first.TypeId.Text == "public.image", "restoring preset returns to clean state");
        panel.ShowHistory();
        Theme.Apply("Light");
        panel.Width = 436;
        panel.Height = 754;
        panel.EditGroup(store.Groups.Single(g => g.Name == "春潮精选"), true);
        var groupEditor = (GroupEditor)panel.Page.Content;
        var editor = (RuleEditor)groupEditor.Rules.Children[1];
        WaitFor(() => editor.Kinds.IsVisible && groupEditor.Status.Text != Words.Filtering, "kind choices loaded");
        Check(editor.Rule.Value == "链接,图片" && editor.ValueName.Text ==
            Words.RuleValue("链接") + " / " + Words.RuleValue("图片"), "combined condition survives the editor");
        var boxes = editor.Kinds.Children.OfType<CheckBox>().ToArray();
        Check(!groupEditor.Dirty && boxes.Length == 6 && boxes.Count(b => b.IsChecked == true) == 2 &&
            boxes.All(b => b.ActualWidth > 70 && b.ActualHeight >= 30), "checked, keyboard reachable kinds");
        RenderExample(panel, "smart-kinds" + suffix, screenshots);
        foreach (var box in boxes) box.IsChecked = false;
        Check(!groupEditor.Commit.IsEnabled && groupEditor.Dirty, "cannot commit a condition with no kinds");
        boxes[0].IsChecked = true;
        boxes[2].IsChecked = true;
        WaitFor(() => groupEditor.Status.Text != Words.Filtering, "recount multi-kind choice");
        Check(groupEditor.Commit.IsEnabled && editor.Rule.Value == "文本,图片", "checked items form one OR clause");
        panel.ShowHistory();
        CheckMacExportPanel(path, panel, store, screenshots, suffix);
        panel.Hide();
        panel.Disconnect();
        panel.Close();
    }

    private static void CheckMacExportPanel(string path, MainWindow panel, History store, bool screenshots, string suffix)
    {
        var output = Path.Combine(path, "Open Clipboard · Windows.ocarchive");
        panel.Width = 436;
        panel.Height = 656;
        panel.Search.Text = "旧编码";
        WaitFor(() => panel.List.Items.Count == 1, "export scope is independent of current search");
        TransferSheet Export(ClipGroup? selected) => new(selected == null ? Words.ExportMac : Words.ExportMacGroup,
            output, "Save", t => panel.PrepareMacExport(output, selected, t));
        var sheet = Export(null);
        var run = panel.RunTransfer(panel, sheet.Heading.Text, () => sheet);
        WaitFor(() => sheet.Apply.IsVisible, "review Mac archive output");
        Check(sheet.Summary.Text == string.Format(Words.ExportSummary, 9) && sheet.Hint.Text == Words.MacPlainWarning &&
            sheet.Detail.Text.Contains(string.Format(Words.MacLocalViews, 7)) &&
            sheet.Detail.Text.Contains(Words.AllHistoryScope) && (string)sheet.Apply.Content == Words.ExportMacPlain &&
            sheet.Apply.TranslatePoint(new Point(), panel).X + sheet.Apply.ActualWidth < panel.ActualWidth &&
            !File.Exists(output), "plaintext and scope warning before touching disk");
        RenderExample(panel, "mac-export" + suffix, screenshots);
        KeyDown(panel, Key.Escape);
        WaitFor(() => run.IsCompleted && run.Result == null, "cancel Mac export review");
        Check(!File.Exists(output), "no staging on cancelled preview");
        var selected = store.Groups.Single(g => g.Name == "雾桥资料");
        panel.Width = 360;
        panel.Height = 484;
        Theme.Apply("Dark");
        sheet = Export(selected);
        run = panel.RunTransfer(panel, sheet.Heading.Text, () => sheet);
        WaitFor(() => sheet.Apply.IsVisible && sheet.Apply.IsEnabled, "review group output");
        panel.UpdateLayout();
        Check(sheet.Summary.Text == string.Format(Words.ExportSummary, 3) &&
            sheet.Detail.Text.Contains(string.Format(Words.GroupScope, selected.Label)) &&
            sheet.Apply.TranslatePoint(new Point(), panel).X + sheet.Apply.ActualWidth < panel.ActualWidth &&
            sheet.Cancel.TranslatePoint(new Point(), panel).X >= 0, "show the chosen list and both actions at compact size");
        RenderExample(panel, "mac-export-group" + suffix, screenshots);
        sheet.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => run.IsCompleted || (string)sheet.Cancel.Content == Words.Close, "export from real worker");
        Check(run.IsCompleted && run.Result == string.Format(Words.ExportedCount, 3), "export committed " + sheet.Detail.Text);
        var migrated = MacArchive.Read(output);
        Check(migrated.Entries.Length == 3 && migrated.Groups.Any(g => g.Name == selected.Name) &&
            migrated.Entries.All(e => e.Item.Text != "旧编码"), "individual group scope unaffected by search");
        Theme.Apply("Light");
    }
}
