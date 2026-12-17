using System;
using System.IO;
using System.Linq;
using System.Text;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckFormatHints(string folder)
    {
        const string name = "com.example.design-clipboard";
        string[] formats = ["CF_TEXT", "CF_UNICODETEXT", "Rich Text Format", "HTML Format", "FileNameW",
            "Shell IDList Array", "Preferred DropEffect", "CanIncludeInClipboardHistory", "", " ", new string('x', 256),
            @"D:\folder\not-a-format.txt", "https://example.org/abc", "a\tb", "a\u202Eb", "a\nb", name,
            "COM.EXAMPLE.DESIGN-CLIPBOARD", "My Canvas Image", "example/svg", "ignored-by-limit"];
        var expected = new[] { name, "My Canvas Image", "example/svg" };
        Check(FormatHints.From(formats).SequenceEqual(expected), "bounded, distinct, non-system custom format identifiers");
        Fails<InvalidDataException>(() => FormatHints.Validate(["same", "SAME"]), "case-insensitive duplicate");
        Fails<InvalidDataException>(() => FormatHints.Validate([.. expected, "extra"]), "archive count bounded");
        Fails<InvalidDataException>(() => FormatHints.Validate(["bad\nname"]), "no control characters in archived identifiers");
        Check(FormatHints.From(["bad\ud83c", "bad\udf31", "format🌱"]).SequenceEqual(["format🌱"]),
            "preserve supplementary characters and skip malformed custom identifiers");
        var note = new CaptureInput("studio", formats) { Text = "木材纹理" };
        var rule = new Exclusion(ExclusionField.Format, Comparison.Exact, name);
        var skipped = note.Filter(new Preferences { Rules = [rule] });
        Check(skipped.Entries.Length == 0 && skipped.Match == rule.Id, "blocked item has no stored hints");
        string path = Path.Combine(folder, "source");
        byte[] backup;
        long id;
        using (var history = new History(path))
        {
            UseClassicGroupRules(history);
            var result = note.Filter(history.Settings);
            var saved = history.Accept(result).Single();
            id = saved.Id;
            Check(saved.SuggestedFormats.SequenceEqual(expected) && !saved.Protected && saved.Title == "",
                "suggestions alone do not protect or rename records");
            Check(SystemClipboard.NativeFormats(history.Get(id)).Keys.SequenceEqual(new uint[] { 13 }) &&
                Results.Find(history.Items, "All", name, DateTime.Now).Length == 0,
                "never publish hints to a paste target or to search");
            var file = new CaptureInput("studio", [name, "CF_HDROP"]) { Paths = [@"C:\one.txt", @"D:\two.png"] };
            var split = history.Accept(file.Filter(history.Settings));
            Check(split.Length == 2 && split.All(c => c.SuggestedFormats.SequenceEqual([name])),
                "split-file hints follow both accepted entries");
            var image = new FileSnapshot(0, split[1].Paths[0], Pixels());
            history.Add(new Entry(split[1], snapshots: [image]));
            history.Pin(id);
            history.Restore(history.Delete(id));
            Check(history.Get(id).Item.SuggestedFormats.SequenceEqual(expected), "metadata retained through undo and pin");
            using var stream = new MemoryStream();
            history.WriteArchive(stream);
            backup = stream.ToArray();
            Check(backup[6] == 3 && !Encoding.ASCII.GetString(backup).Contains(name), "private format metadata in encrypted v3");
        }
        Check(!Encoding.ASCII.GetString(File.ReadAllBytes(Path.Combine(path, "history.sqlite"))).Contains(name),
            "private format names absent from clear database pages");
        var archive = ArchiveFile.Read(new MemoryStream(backup));
        using (var other = new History(Path.Combine(folder, "restored")))
        {
            Check(other.ImportArchive(archive).Added == 3 &&
                other.Items.Single(c => c.Text == note.Text).SuggestedFormats.SequenceEqual(expected) &&
                other.Items.Single(c => c.FileImages.Length == 1).SuggestedFormats.SequenceEqual([name]),
                "archive restores file snapshots and hint metadata together");
            var damaged = backup.ToArray();
            damaged[6] = 2;
            Fails<InvalidDataException>(() => ArchiveFile.Read(new MemoryStream(damaged)), "archive version cryptographically bound");
            other.Reset();
            Check(other.Items.Length == 0, "reset removes records with custom formats");
        }
        using (var reopened = new History(path))
        {
            Check(reopened.Get(id).Item.SuggestedFormats.SequenceEqual(expected), "local metadata on ungrouped entries");
            var current = reopened.Accept(new CaptureInput("newer", ["other.app.format"]) { Text = note.Text }
                .Filter(reopened.Settings)).Single();
            Check(current.Id == id && current.Pinned && current.SuggestedFormats.SequenceEqual(["other.app.format"]),
                "recopy replaces hints with those of the new source without affecting pins");
            reopened.ImportArchive(archive);
            Check(reopened.Get(id).Item.SuggestedFormats.SequenceEqual(["other.app.format"]), "older archive cannot overwrite newer hints");
            reopened.Edit(id, "已编辑");
            Check(reopened.Get(id).Item.SuggestedFormats.Length == 0, "editing removes obsolete suggestions");
        }
        using var final = new History(path);
        Check(final.Get(id).Item.SuggestedFormats.Length == 0, "stale annotation removed on disk");
    }
}
