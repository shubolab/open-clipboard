using System;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using OpenClipboard.Core;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    // v1–v4 archives predate format conditions. Exercise those readers with
    // actual all-local group rules, even after the built-in templates change.
    private static void UseClassicGroupRules(History history)
    {
        foreach (var g in history.Groups.Where(g => g.Key is "Today" or "Text" or "Image" or "Link"))
            history.SaveGroup(new ClipGroup(g.Name,
                [new SmartRule(g.Key == "Today" ? RuleField.Date : RuleField.Kind, g.Name)], key: g.Key));
    }

    private static void CheckDefaultViews(string path)
    {
        using (var store = new History(path))
        {
            var note = store.Add(Text("雨后"));
            var color = store.Add(Text("#009966"));
            var link = store.Add(Text("https://example.org/"));
            var rich = store.Add(Entry.FromText("朝霞", "browser", FormattedHtml("<b>朝霞</b>"), null));
            var png = Pixels();
            var pic = store.Add(new Entry(Clip.FromImage(png, "camera"), png));
            var imageFile = Clip.FromFiles([@"C:\image.png"], "explorer");
            var snapped = store.Add(new Entry(imageFile, snapshots: [new FileSnapshot(0, imageFile.Paths[0], png)]));
            store.Add(new Entry(Clip.FromFiles([@"C:\no-snapshot.png"], "explorer")));
            long[] Matches(string key) => store.Items.Where(c => store.Groups.Single(g => g.Key == key)
                .Matches(c, DateTime.Now)).Select(c => c.Id).OrderBy(x => x).ToArray();
            Check(Matches("Text").SequenceEqual(new[] { note.Id, color.Id, rich.Id }) &&
                Matches("Link").SequenceEqual(new[] { link.Id }) &&
                Matches("Image").SequenceEqual(new[] { pic.Id, snapped.Id }),
                "default text includes styles and color, image requires evidence, plain URL is a link");
            var named = Text("带标题的链接").Item.With(portable: new PasteNowFields("public.url", "public.text", true, null));
            Check(store.Groups.Where(g => g.Key is "Link" or "Text").All(g => g.Matches(named, DateTime.Now)),
                "a named link is visible under both declared formats");
            using var archive = new MemoryStream();
            store.WriteArchive(archive);
            Check(archive.ToArray()[6] == 5, "format-based defaults signal the minimum local reader");
            archive.Position = 0;
            var definitions = ArchiveFile.Read(archive).Groups;
            Check(definitions.Zip(store.Groups, (g, original) => g.SameDefinition(original)).All(same => same),
                "local backup retains full typed definitions");
            var export = new MacArchive.ExportPlan(store.Groups, store.Items);
            Check(export.Groups == 0 && export.LocalViews == 7 && export.Skipped == 0,
                "do not create localized copies of unmodified views on Mac");
            var image = store.Groups.Single(g => g.Key == "Image");
            store.SaveGroup(new ClipGroup("有图", image.Rules, key: image.Key));
            store.SaveGroup(new ClipGroup("图片", image.Rules));
            store.SaveGroup(new ClipGroup("链接", [new SmartRule(RuleField.Contains, "旅行")], key: "Link"));
            store.DeleteGroup("Today");
            export = new MacArchive.ExportPlan(store.Groups, store.Items);
            Check(export.Groups == 3 && export.LocalViews == 4, "renamed, custom and edited defaults stay portable");
            string output = Path.Combine(path, "manual.ocarchive");
            export.Save(output, false, store.GetFull);
            var read = MacArchive.Read(output);
            Check(read.Groups.Where(g => g.Smart).Select(g => g.Name).OrderBy(n => n)
                .SequenceEqual(new[] { "有图", "图片", "链接" }.OrderBy(n => n)), "custom definitions on disk");
            Check(read.Entries.Where(e => e.Item.Text.StartsWith(@"C:\")).All(e => e.Item.Kind == Kind.Text &&
                e.Item.Portable?.Primary == "public.file-url" && e.Item.Portable.Secondary != "public.image" &&
                e.Snapshots.Length == 0), "inert paths retain matching context without disclosing snapshots");
            store.SaveGroup(new ClipGroup("文本", [new SmartRule(RuleField.Kind, "文本")], key: "Text"));
        }
        using (var reopened = new History(path))
            Check(reopened.Groups.Single(g => g.Key == "Text").Rules[0].Field == RuleField.Kind,
                "explicit return to a classic condition survives relaunch");

        using (var legacy = new History(Path.Combine(path, "previous")))
        {
            UseClassicGroupRules(legacy);
            legacy.MoveGroup("Image", 0);
            legacy.SaveGroup(new ClipGroup("我的文本", [new SmartRule(RuleField.Kind, "文本")], key: "Text"));
            legacy.SaveGroup(new ClipGroup("链接", [new SmartRule(RuleField.Contains, "海岸")], key: "Link"));
            legacy.DeleteGroup("Color");
            using var json = new MemoryStream();
            new DataContractJsonSerializer(typeof(ClipGroup[])).WriteObject(json, legacy.Groups);
            string old = Encoding.UTF8.GetString(json.ToArray()).Replace(",\"keepClassicRule\":true", "");
            Check(!old.Contains("keepClassicRule"), "recreate previous Windows group schema");
            using var writer = new Database(Path.Combine(path, "previous", "history.sqlite"));
            writer.Execute("UPDATE library SET data=? WHERE id=1", SealedFixture(Encoding.UTF8.GetBytes(old)));
        }
        using var upgraded = new History(Path.Combine(path, "previous"));
        Check(upgraded.Groups[0].Key == "Image" && upgraded.Groups[0].Rules.Single().Value == "public.image" &&
            upgraded.Groups.Single(g => g.Key == "Today").Rules.Single().Field == RuleField.PortableDate &&
            upgraded.Groups.Single(g => g.Key == "Text").Name == "我的文本" &&
            upgraded.Groups.Single(g => g.Key == "Text").Rules.Single().Field == RuleField.Kind &&
            upgraded.Groups.Single(g => g.Key == "Link").Rules.Single().Value == "海岸" &&
            !upgraded.Groups.Any(g => g.Key == "Color"), "upgrade untouched views in place without resetting changes");
    }

    private static void CheckViewArchive(string path, bool create)
    {
        using var store = History.Demo(Examples.Demo(DateTime.Now));
        if (create)
        {
            var export = new MacArchive.ExportPlan(store.Groups, store.Items);
            Check(export.Count == 9 && export.LocalViews == 7 && export.Groups == 0, "same scope as desktop demo");
            export.Save(path, false, store.GetFull);
        }
        var incoming = MacArchive.Read(path);
        Check(incoming.LocalViews == (create ? 0 : 4) && incoming.SkippedGroups == 0 &&
            incoming.Groups.All(g => g.SystemGroup || g.Key == MacArchive.HoldingKey), "reuse localized Swift templates");
        var result = store.ImportPasteNow(incoming);
        Check(result.Added == 0 && result.Merged == 9 && store.Groups.Length == 10, "no extra entries or duplicated views");
        int Matches(string key) => store.Items.Count(c => store.Groups.Single(g => g.Key == key).Matches(c, DateTime.Now));
        Check(Matches("Text") == 6 && Matches("Link") == 2 && Matches("Image") == 1 && Matches("Pinned") == 1,
            "same default text, link, image and pin counts after import");
    }
}
