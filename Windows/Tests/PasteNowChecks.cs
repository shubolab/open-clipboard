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
        using var reopened = new History(path);
        Check(reopened.Items.Length == 6 && reopened.Items.Count(c => c.Pinned) == 2, "protected items survive lifetime pruning");
    }
}
