using System;
using System.IO;
using System.Linq;
using System.Text;
using OpenClipboard.Core;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckGroups(string path)
    {
        const string title = "密封标题測試-901";
        var today = new DateTime(2026, 12, 16, 15, 20, 0, DateTimeKind.Local);
        var monday = today.AddDays(-2).ToUniversalTime();
        var text = Clip.FromText("Café４２", "notepad").With(time: monday);
        var files = Clip.FromFiles([@"D:\work\data.xls", @"E:\a b\DEMO.Pdf"], "explorer");
        bool Matches(RuleField field, string term, Clip c) => new SmartRule(field, term).Matches(c, today);
        Check(Matches(RuleField.Date, "本周", text) && !Matches(RuleField.Date, "本周", text.With(time: monday.AddDays(-1))),
            "week begins on Monday");
        Check(Matches(RuleField.Date, "2026-12-14", text) && Matches(RuleField.Date, "本月", text)
            && !Matches(RuleField.Date, "今天", text), "date rules use local calendar");
        Check(Matches(RuleField.Date, "昨天", text.With(time: monday.AddDays(1))), "yesterday");
        Check(Matches(RuleField.Source, "chrome, 记事本", text) && Matches(RuleField.Source, "Notepad.EXE", text)
            && !Matches(RuleField.Source, "note", text), "source identifiers and aliases");
        Check(Matches(RuleField.Extension, "docx，*.pdf", files) && !Matches(RuleField.Extension, "pdf", text), "all paths in file selection");
        var smart = new ClipGroup("智能滤镜-701", [new(RuleField.Source, "notepad"), new(RuleField.Extension, "PDF")], true);
        var both = new ClipGroup("复合条件", [new(RuleField.Source, "notepad"), new(RuleField.Contains, "cafe42")]);
        Check(smart.Matches(files, today) && smart.Matches(text, today) && both.Matches(text, today)
            && !both.Matches(files, today), "smart any/all and width folding");
        var group = new ClipGroup("独立收藏-703");
        var ids = new long[2];
        using (var history = new History(path))
        {
            history.SaveGroup(group);
            history.SaveGroup(smart);
            history.MoveGroup(group.Key, 0);
            var before = history.Groups;
            Fails<InvalidOperationException>(() => history.SaveGroup(new ClipGroup(group.Name)), "duplicate group");
            Fails<InvalidDataException>(() => history.SaveGroup(new ClipGroup("坏日期", [new(RuleField.Date, "2025-02-29")])), "invalid date");
            Check(history.Groups == before && before[0].Key == group.Key, "failed mutation leaves plan intact");
            ids[0] = history.Add(new Entry(text), group.Key).Id;
            ids[1] = history.Add(new Entry(files)).Id;
            history.Rename(ids[0], "  " + title + " ");
            Check(history.Add(new Entry(text)).Title == title && history.Get(ids[0]).Item.Protected,
                "duplicate retains title and membership");
            Check(history.Edit(ids[0], "hello").Title == title && Matches(RuleField.Contains, title, history.Get(ids[0]).Item),
                "edit preserves searchable title");
            Fails<InvalidOperationException>(() => history.SetMembership([ids[0], 77777], group.Key), "stale batch");
            Fails<InvalidOperationException>(() => history.SetMembership(ids, smart.Key), "smart group is read only");
            Check(history.SetMembership(ids, group.Key) && history.Items.All(c => c.Protected), "partial membership fills in");
            history.SetOrder(group.Key, ids);
            history.SetMembership(ids, "Pinned");
            Check(history.Items.All(c => c.Pinned), "bulk pin");
            Check(!history.SetMembership(ids, "Pinned") && history.Items.All(c => !c.Pinned), "bulk unpin");
            history.AddSamples([Text("foo"), Text("bar")]);
            history.Clear();
            Check(history.Items.Length == 2 && history.Items.All(c => c.Protected), "grouped items survive ordinary clear");
            var hidden = history.DeleteMany(ids);
            Check(history.Items.Length == 0, "delete batch");
            Check(history.RestoreMany(hidden) == 2 && history.Get(ids[0]).Item.Title == title &&
                history.Get(ids[1]).Item.Paths.Length == 2, "undo restores IDs and annotations");
            Fails<InvalidOperationException>(() => history.DeleteMany([ids[0], ids[0]]), "duplicate ID rejected");
        }

        var raw = File.ReadAllBytes(Path.Combine(path, "history.sqlite"));
        foreach (var value in new[] { group.Name, title, group.Key, smart.Name, "notepad" })
            Check(!Encoding.UTF8.GetString(raw).Contains(value) && !Encoding.Unicode.GetString(raw).Contains(value),
                "encrypted group, title and rule");
        using (var history = new History(path))
        {
            Check(history.Groups[0].Key == group.Key && history.Groups[0].Order.SequenceEqual(ids)
                && history.Groups.Last().Matches(files, today), "encrypted plan reload");
            Check(history.Get(ids[0]).Item.Title == title && history.Items.All(c => c.Groups.Contains(group.Key)), "annotations reload");
            Check(history.Groups[0].Arrange(history.Items).Select(c => c.Id).SequenceEqual(ids), "manual order");
            history.SetMembership([ids[1]], null);
            Check(!history.Get(ids[1]).Item.Protected && history.Items.Length == 2, "remove all memberships, preserve history");
            var pending = history.DeleteMany(ids);
            history.DeleteGroup(group.Key);
            var newer = history.Add(Text("hello"));
            Check(history.RestoreMany(pending) == 1 && history.Get(newer.Id).Item.Title == "" &&
                history.Items.All(c => !c.Protected), "undo never replaces new copy or recreates deleted groups");
            history.DeleteGroup("Text");
            history.SaveGroup(new ClipGroup("文本"));
            history.RestoreDefaults();
            Check(history.Groups.Single(g => g.Key == "Text").Name == "文本 2", "restore defaults without conflicting names");
        }
        using var reopened = new History(path);
        Check(reopened.Items.Length == 2 && reopened.Items.All(c => !c.Protected && c.Title == ""), "annotation cleanup persisted");
    }
}
