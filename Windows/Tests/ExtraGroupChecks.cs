using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void ShowExtraGroups(MainWindow panel, History store, bool show)
    {
        panel.Settings();
        var option = ((SettingsPage)panel.Page.Content).ExtraGroups;
        Check(option.IsChecked != show, "navigation switch reflects current profile");
        option.IsChecked = show;
        option.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        WaitFor(() => store.Settings.HideExtraGroups != show && panel.Tabs.Children.Count ==
            store.Groups.Count(g => !g.Removed && (show || !g.ExtraFilter)), "navigation switch commits");
        panel.ShowHistory();
        Pump();
    }

    private static void CheckExtraGroups(string path, SerialWorker worker, bool screenshots)
    {
        if (screenshots) Directory.CreateDirectory(".build/previews");
        using (var store = new History(path))
        {
            var prefs = store.Settings.Clone();
            Check(prefs.HideExtraGroups && store.Groups.Count(g => g.ExtraFilter) == 3,
                "new profiles keep three optional defaults in storage");
            prefs.QuickFromView = true;
            store.Save(prefs);
            store.AddSamples(Examples.Create(DateTime.Now));
            var panel = new MainWindow(store, worker)
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -21800, Top = -21700,
                ShowActivated = false, ShowInTaskbar = false, Width = 486, Height = 535
            };
            string[] Tabs(Panel tabs) => tabs.Children.Cast<Button>().Select(b => (string)b.Tag).ToArray();
            void Plan(params string[] keys) => Check(Tabs(panel.Tabs).SequenceEqual(keys) &&
                Tabs(panel.SideTabs).SequenceEqual(keys), "both navigation strips honor the same order");
            void Change(Action<History> action)
            {
                var task = panel.ModifyLibrary(h => { action(h); return true; });
                WaitFor(() => task.IsCompleted && task.Result, "edit group plan");
                Pump();
            }
            panel.Show();
            Pump();
            Plan("All", "Pinned", "Today", "Text", "Image", "Link");
            Check(!panel.GroupButton.IsVisible && panel.List.Items.Count == 8, "all six fit, optional items still in history");
            RenderExample(panel, "group-defaults", screenshots);
            panel.PickGroup();
            var picker = (GroupPicker)panel.Page.Content;
            Check(picker.Options.Items.Count == 6, "picker shares hidden filters");
            picker.Query.Text = "颜色";
            Check(picker.Options.Items.Count == 0, "no stale option");
            picker.Query.Text = "📌";
            Check(picker.Options.Items.Count == 1, "pin emoji still locates pinned");
            panel.ShowHistory();
            panel.MoveSelection(2, false);
            panel.MoveSelection(-1, true);
            var original = panel.SelectionFor((Row)panel.List.SelectedItem);
            ShowExtraGroups(panel, store, true);
            Plan("All", "Pinned", "Today", "Text", "Image", "Link", "Files", "Rich", "Color");
            Check(panel.GroupButton.IsVisible && original.Length == 2 &&
                original.SequenceEqual(panel.SelectionFor((Row)panel.List.SelectedItem)), "selection survives new overflow");
            panel.MoveSelection(-1, true);
            Check(panel.List.SelectedItems.Count == 3, "backwards selection keeps its lead");
            Change(h => { h.MoveGroup("Color", 0); h.MoveGroup("Text", 1); });
            panel.ChangeFilter("Color");
            panel.Search.Text = "#";
            Check(panel.List.Items.Count == 1, "color found");
            panel.HideAll();
            Check(!Tabs(panel.Tabs).Contains("All"), "temporary all hide");
            ShowExtraGroups(panel, store, false);
            Plan("Text", "All", "Pinned", "Today", "Image", "Link");
            Check(panel.QuickQuery() == ("All", "#") && panel.List.Items.Count >= 1,
                "hiding active optional tab reveals all, even when reordered, preserving the query");
            panel.Search.Clear();
            Change(h =>
            {
                h.DeleteGroup("Files");
                h.SaveGroup(new ClipGroup("自定色板", [new SmartRule(RuleField.Kind, "颜色")], key: "Color"));
                h.SaveGroup(new ClipGroup("富文本", [new SmartRule(RuleField.Contains, "品牌")], key: "Rich"));
            });
            Plan("Color", "Text", "All", "Pinned", "Today", "Image", "Link", "Rich");
            Change(h => h.RestoreDefaults());
            Plan("Color", "Text", "All", "Pinned", "Today", "Image", "Link", "Rich");
            ShowExtraGroups(panel, store, true);
            Plan("Color", "Text", "All", "Pinned", "Today", "Image", "Link", "Rich", "Files");
            Check(store.Items.Length == 8, "visibility never mutates content");
            panel.Hide();
            panel.Disconnect();
            panel.Close();
            worker.Run(() => true).Wait();
        }
        using var again = new History(path);
        Check(!again.Settings.HideExtraGroups && again.Groups.First().Key == "Color" &&
            again.Groups.Last().Key == "Files", "absent field in legacy or opted-in profiles preserves expanded order");
    }
}
