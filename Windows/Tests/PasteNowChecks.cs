using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using OpenClipboard.Core;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    // Deliberately constructed independently of the Windows writer. Covers
    // ClipboardCore's testPasteNowMigrationCollectionIdentity and the extra
    // membership rows produced by PasteNowJSONWriter.nativeItem.
    private static string MacExample()
    {
        static string B64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
        return $$"""
        {
          "lists": [
            {"listType":0,"name":"📌","sortType":1},
            {"listType":0,"name":"设计","sortType":1,"sortWeight":1},
            {"listType":0,"name":"从 PasteNow 导入的条目"},
            {"listType":1,"name":"无法识别","filterRuleData":"e30="}
          ],
          "items":[
            {"checksum":"open-clipboard-1","baseUniformType":"public.utf8-plain-text","timestamp":42.125,
              "appBundleID":"com.example.notes","title":"备忘","text":"short excerpt","listName":"📌","sortOrder":8,
              "pasteItemDataStructArray":[{"type":"public.utf8-plain-text","data":"{{B64("OC-WIN-621-设计 🎈\n\n原文")}}"}]},
            {"checksum":"open-clipboard-2","baseUniformType":"public.utf8-plain-text","timestamp":42.125,
              "removedFromAll":true,"listName":"设计","sortOrder":2,
              "pasteItemDataStructArray":[{"type":"public.utf8-plain-text","data":"{{B64("OC-WIN-621-设计 🎈\n\n原文")}}"}]},
            {"checksum":"open-clipboard-3","baseUniformType":"public.url","timestamp":40,
              "urlData":"{{B64("https://example.org/abc")}}","removedFromAll":true,"listName":"设计","sortOrder":1,"pasteItemDataStructArray":[]},
            {"checksum":"open-clipboard-4","baseUniformType":"public.image","timestamp":43,
              "listName":"📌","sortOrder":4,"pasteItemDataStructArray":[{"type":"public.png","data":"{{Convert.ToBase64String(Pixels())}}"}]},
            {"checksum":"open-clipboard-5","baseUniformType":"public.html","timestamp":44.5,"text":"要点",
              "pasteItemDataStructArray":[{"type":"public.html","data":"{{B64("<b>要点</b>")}}"},{"type":"public.rtf","data":"{{B64(@"{\rtf1 hello}")}}"}]},
            {"checksum":"open-clipboard-6","baseUniformType":"public.file-url","timestamp":45.2,
              "pasteItemDataStructArray":[{"type":"public.file-url","data":"{{B64("file://example.invalid/data/foo")}}"}]},
            {"checksum":"open-clipboard-7","baseUniformType":"x.unknown","timestamp":46.2,
              "pasteItemDataStructArray":[{"type":"x.unknown","data":"YWJj"}]},
            {"checksum":"open-clipboard-8","baseUniformType":"public.utf8-plain-text","timestamp":47,"text":"#AABBCC",
              "listName":"从 PasteNow 导入的条目","pasteItemDataStructArray":[]}
          ],
          "applications":[{"bundleID":"com.example.notes","name":"备忘录","path":"","icon":""}],
          "excludeRules":[{"enabled":true}],"contentExcludeRules":[]
        }
        """;
    }

    private static void CheckPasteNow(string path)
    {
        static PasteNow.Incoming Read(string json) => PasteNow.Read(new MemoryStream(Encoding.UTF8.GetBytes(json)));
        string example = MacExample();
        var data = Read("\uFEFF" + example);
        foreach (var marker in MacNoHistory.Concat(new[] { "COM.AGILEBITS.ONEPASSWORD", "ExcludeClipboardContentFromMonitorProcessing",
                     "Clipboard Viewer Ignore", "CanIncludeInClipboardHistory" }))
        {
            var tagged = example.Replace("\"timestamp\":47", "\"timestamp\":47,\"secondaryUniformType\":\"" + marker + "\"")
                .Replace("\"type\":\"public.file-url\"", "\"type\":\"" + marker + "\",\"data\":\"\"},{\"type\":\"public.file-url\"")
                .Replace("\"baseUniformType\":\"public.image\"", "\"baseUniformType\":\"" + marker + "\"");
            var filtered = Read(tagged);
            Check(filtered.Entries.Length == 3 && filtered.Skipped == 4 && filtered.PrivateSkipped == 3 &&
                filtered.Unsupported == 1 && filtered.Entries.All(e =>
                e.Item.Kind is not (Kind.Image or Kind.Color) && !e.Item.Text.StartsWith("file://")),
                "skip opt-outs in payload, primary type and secondary type including text-only fallback: " + marker);
        }
        Check(data.Entries.Length == 6 && data.Repeated == 1 && data.Skipped == 1 && data.TextFallbacks == 1, "migration counts");
        Check(data.Exclusions == 1 && data.SkippedGroups == 1, "incompatible options disclosed");
        var note = data.Entries.Single(e => e.Item.Title == "备忘").Item;
        Check(note.Pinned && !note.Hidden && note.Text == "OC-WIN-621-设计 🎈\n\n原文" &&
            note.Source == "备忘录" && note.Groups.Length == 2, "first visible member wins");
        Check(note.CopiedUtc == new DateTime(2001, 1, 1, 0, 0, 42, 125, DateTimeKind.Utc), "Apple reference date");
        var rich = data.Entries.Single(e => e.Item.HasFormatting);
        var formats = TextFormats.Unpack(rich.Attachment!);
        Check(Encoding.UTF8.GetString(TextFormats.Fragment(formats.Html)!) == "<b>要点</b>" &&
            Encoding.ASCII.GetString(formats.Rtf!) == "{\\rtf1 hello}\0", "fragment indices count UTF-8 bytes, not chars");
        Check(data.Entries.Single(e => e.Item.Text.StartsWith("file://")).Item.Kind == Kind.Text, "foreign file references remain inert");
        Check(data.Entries.Single(e => e.Item.Kind == Kind.Link).Item.Hidden, "all-hidden member");
        Check(data.Entries.Single(e => e.Item.Kind == Kind.Image).Image!.SequenceEqual(Pixels()), "PNG bytes");
        Check(data.Entries.Single(e => e.Item.Kind == Kind.Color).Item.Groups.Length == 2, "same-name holding collection is separate");
        Fails<InvalidDataException>(() => Read(example.Replace("YWJj", "***")), "invalid base64 fails the batch");
        Fails<InvalidDataException>(() => Read(example.Replace("42.125", "7e40")), "timestamp overflow");
        Fails<InvalidDataException>(() => Read(example + "{}"), "trailing archive");
        Fails<InvalidDataException>(() => Read(example.Replace("excludeRules", "wrongKey")), "missing required list");
        Fails<InvalidDataException>(() => Read(example.Substring(0, example.Length - 4)), "truncated JSON");
        Fails<InvalidDataException>(() => Read(example.Replace("42.125", "42.125,\"timestamp\":0")), "duplicate required field");
        Fails<OperationCanceledException>(() => PasteNow.Read(Stream.Null, new CancellationToken(true)), "cancel before parsing");
        using (var store = new History(path))
        {
            var group = new ClipGroup("设计");
            store.SaveGroup(group);
            store.SaveGroup(new ClipGroup("从 PasteNow 导入的条目", [new SmartRule(RuleField.Kind, "图片")]));
            var existing = store.Add(Text(note.Text));
            store.Rename(existing.Id, "本机标题");
            Fails<OperationCanceledException>(() => store.ImportPasteNow(data, new CancellationToken(true)), "cancel import");
            Check(store.Items.Length == 1 && !store.Items[0].Pinned, "no visible change until transaction");
            var counts = store.ImportPasteNow(data);
            Check(counts.Added == 5 && counts.Merged == 1 && store.Items.Length == 6, "merge with existing");
            Check(store.Get(existing.Id).Item.Title == "本机标题" && store.Get(existing.Id).Item.Pinned, "keeps local title and joins pin");
            var design = store.Groups.Single(g => g.Name == "设计");
            Check(design.Key == group.Key && design.Order.Length == 2 && design.Order[1] == existing.Id, "manual membership order");
            var pins = store.Groups.Single(g => g.Key == "Pinned");
            Check(pins.Order.Length == 2 && store.Get(pins.Order[0]).Item.Kind == Kind.Image, "manual pin order");
            Check(store.Groups.Single(g => g.Key == PasteNow.HoldingKey).Name.EndsWith("(2)") &&
                store.Items.All(c => c.Groups.Contains(PasteNow.HoldingKey)), "holding group protects historical dates");
            int count = store.Groups.Length;
            store.SaveGroup(new ClipGroup("迁入", key: PasteNow.HoldingKey));
            var again = store.ImportPasteNow(Read(example));
            Check(again.Added == 0 && again.Merged == 6 && store.Groups.Length == count &&
                store.Groups.Single(g => g.Key == PasteNow.HoldingKey).Name == "迁入", "idempotent with renamed holding list");
        }
        CheckSmartMigration(Path.Combine(path, "smart"));
        CheckSmartSubjects(Path.Combine(path, "subjects"));
        CheckPasteNowFields(Path.Combine(path, "fields"));
        CheckPortableExport(Path.Combine(path, "export"));
        using var reopened = new History(path);
        Check(reopened.Items.Length == 6 && reopened.Items.Count(c => c.Pinned) == 2, "protected items survive lifetime pruning");
    }

    private static void CheckSmartMigration(string path)
    {
        static PasteNow.Incoming Smart(string predicate)
        {
            var rule = """{"ruleName":"筛选","composeType":1,"predicateTypes":[{"containText":"设计"},""" + predicate + "]}";
            string json = MacExample().Replace("e30=", Convert.ToBase64String(Encoding.UTF8.GetBytes(rule)));
            return PasteNow.Read(new MemoryStream(Encoding.UTF8.GetBytes(json)));
        }
        var imported = Smart("""{"appBundleID":"com.example.notes"}""");
        var source = imported.Groups.Single(g => g.Smart);
        Check(source.Rules.Length == 2 && !source.Any && source.Rules[1].Value == "备忘录" &&
            !source.Matches(imported.Entries.Single(e => e.Item.Title == "备忘").Item, DateTime.Today) &&
            source.Matches(Clip.FromText("设计", "备忘录"), DateTime.Today),
            "source app and body compound predicate");
        Check(!source.Matches(Clip.FromText("别的", "备忘录").With(title: "设计"), DateTime.Today), "match body, not title");
        Check(Smart("""{"creationDate":{"dynamicDate":"thisWeek"}}""").Groups.Single(g => g.Smart).Rules[1].Value == "本周",
            "Monday calendar period");
        var unknown = Smart("""{"containText":"方案","unexpected":true}""");
        Check(unknown.SkippedGroups == 1 && unknown.Groups.All(g => !g.Smart), "reject entire filter for extra predicate key");
        Check(Smart("""{"uniformType":"public.image"}""").Groups.Single(g => g.Smart).Rules[1].Field == RuleField.UniformType,
            "retain an exact type rather than converting to a local kind");
        using var local = new History(path);
        local.Add(new Entry(Clip.FromText("设计", "notepad")));
        local.SaveGroup(new ClipGroup("设计日", [new(RuleField.Body, "设计"), new(RuleField.Date, "2026-12-16")]));
        local.SaveGroup(new ClipGroup("常用", [new(RuleField.Source, "记事本,chrome")]));
        local.SaveGroup(new ClipGroup("不可展开", [new(RuleField.Source, "记事本,chrome"), new(RuleField.Body, "字")]));
        using var buffer = new MemoryStream();
        PasteNow.Export(local.Groups, local.Items, null, c => local.Get(c.Id)).Write(buffer);
        buffer.Position = 0;
        var read = PasteNow.Read(buffer);
        var filter = read.Groups.Single(g => g.Name == "设计日");
        Check(filter.Rules[0].Field == RuleField.Body && filter.Rules[1].Value == "2026-12-16", "exact date filter round trip");
        var apps = read.Groups.Single(g => g.Name == "常用");
        Check(apps.Any && apps.Rules.Length == 2 && apps.Matches(local.Items.Single(), DateTime.Today), "OR aliases resolve to exported applications");
        Check(read.Groups.All(g => g.Name != "不可展开"), "cannot flatten nested AND/OR");
        local.ImportPasteNow(read);
        Check(local.Groups.Count(g => g.Name.StartsWith("今天")) == 1 && local.Groups.Count(g => g.Name.StartsWith("设计日")) == 1,
            "reuse identical local filters");
    }

    private static void CheckPortableExport(string path)
    {
        static byte[] Bytes(PasteNow.Outgoing export)
        {
            using var stream = new MemoryStream();
            export.Write(stream);
            return stream.ToArray();
        }
        using var h = new History(path);
        var selected = new ClipGroup("便签");
        var other = new ClipGroup("私有项目");
        h.SaveGroup(selected);
        h.SaveGroup(other);
        var a = h.Add(Text("OC-WIN-621-引用 \"原文\" 💡\r\n\r\n{} \\"), selected.Key);
        var url = h.Add(Text("https://example.org/测试?ab=c&d=1"), selected.Key);
        var pic = Pixels();
        var image = h.Add(new Entry(Clip.FromImage(pic, "mspaint"), pic), other.Key);
        var rich = h.Add(Entry.FromText("你好", "edge", FormattedHtml("<b>你好</b>"), Encoding.ASCII.GetBytes(@"{\rtf1 hi}")), selected.Key);
        var file = h.Add(new Entry(Clip.FromFiles([@"C:\private.txt"], "explorer")), other.Key);
        h.Add(new Entry(Clip.FromText("unrelated-secret", "unrelated-process")));
        h.SetMembership([a.Id], other.Key);
        h.SetMembership([a.Id, image.Id], "Pinned");
        h.SetOrder("Pinned", [a.Id, image.Id]);
        h.SetOrder(selected.Key, [url.Id, rich.Id, a.Id]);
        h.Rename(a.Id, "标记");
        h.Remove([url.Id], true);
        var output = PasteNow.Export(h.Groups, h.Items, null, c => h.Get(c.Id));
        Check(output.Count == 6 && output.Rows == 9 && output.Hidden == 1 && output.Paths == 1, "copy each additional membership");
        var bytes = Bytes(output);
        string json = Encoding.UTF8.GetString(bytes);
        Check(output.Bytes == bytes.Length && json.Contains("\"excludeRules\":[]") && json.Contains("\"contentExcludeRules\":[]") &&
            json.Contains("\"sortOrder\":1") && json.Contains("\"timestamp\":") && json.Contains("\"removedFromAll\":true"),
            "portable contract has Apple fields, numeric order and no exclusions");
        Check(json.Contains("\"baseUniformType\":\"public.image\"") && json.Contains("\"urlData\":") &&
            json.Contains("\"rtfData\":") && !json.Contains("Version:0.9"), "Apple types and no Windows HTML header");
        var read = PasteNow.Read(new MemoryStream(bytes));
        Check(read.Entries.Length == 6 && read.Repeated == 3 && read.Skipped == 0, "portable content round trip");
        Check(read.Entries.Single(e => e.Item.Title == "标记").Item.Text == a.Text, "escaped text and non-BMP round trip");
        Check(read.Entries.Single(e => e.Item.Kind == Kind.Image).Image!.SequenceEqual(pic), "portable PNG");
        Check(read.Entries.Single(e => e.Item.Text == url.Text).Item.Hidden, "hidden link");
        Check(read.Entries.Single(e => e.Item.Text == file.Text).Item.Kind == Kind.Text, "file exported as path only");
        Check(read.Entries.Single(e => e.Item.HasFormatting).Item.Source == rich.Source, "portable rich source");
        Check(Math.Abs((read.Entries.Single(e => e.Item.Title == "标记").Item.CopiedUtc - a.CopiedUtc).Ticks) < 10,
            "sub-microsecond timestamp precision");

        var one = PasteNow.Export(h.Groups, h.Items, selected.Key, c => h.Get(c.Id));
        var content = Bytes(one);
        string scoped = Encoding.UTF8.GetString(content);
        Check(!scoped.Contains(other.Name) && !scoped.Contains("unrelated") && !scoped.Contains("private") &&
            !scoped.Contains("explorer") && !scoped.Contains("public.png") && !scoped.Contains("📌"), "no out-of-scope history or app names");
        var single = PasteNow.Read(new MemoryStream(content));
        var ids = single.Groups.Single(g => g.Name == selected.Name).Order;
        Check(one.Count == 3 && one.Rows == 3 && one.Groups == 1 && single.Entries.All(e => !e.Item.Pinned) &&
            ids.Select(id => single.Entries.Single(e => e.Item.Id == id).Item.Text).SequenceEqual(new[] { url.Text, rich.Text, a.Text }),
            "ordered scoped export, no extra pins");
        var pins = PasteNow.Export(h.Groups, h.Items, "Pinned", c => h.Get(c.Id));
        var pinned = PasteNow.Read(new MemoryStream(Bytes(pins)));
        Check(pins.Count == 2 && pins.Groups == 1 && pinned.Entries.All(e => e.Item.Pinned && e.Item.Groups.Length == 1),
            "pinned only, no extra groups");
        Fails<InvalidOperationException>(() => PasteNow.Export(h.Groups, h.Items, "missing", c => h.Get(c.Id)), "removed scope");
        Fails<InvalidOperationException>(() => PasteNow.Export(h.Groups, h.Items, "Today", c => h.Get(c.Id)), "smart scope");
        Fails<InvalidOperationException>(() => PasteNow.Export(h.Groups, h.Items, null, _ => Text("stale")), "stale payload");
        Fails<OperationCanceledException>(() => output.Write(Stream.Null, new CancellationToken(true)), "cancel write");
        Fails<InvalidDataException>(() => PasteNow.Export(h.Groups, Enumerable.Repeat(a, 10001).ToArray(), null, _ => Text("unused")), "item limit");
        var over = Clip.FromPlainText(new string('a', Clip.MaxText + 1), "app");
        var large = PasteNow.Export(h.Groups, [over], null, _ => Text("unused"));
        Check(PasteNow.Read(new MemoryStream(Bytes(large))).Entries.Single().Item.Text == over.Text, "large base64 field");
        Fails<InvalidDataException>(() => PasteNow.Export(h.Groups, Enumerable.Repeat(over, 32).ToArray(), null, _ => Text("unused")), "byte limit");
    }
}
