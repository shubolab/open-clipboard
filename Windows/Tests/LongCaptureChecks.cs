using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using OpenClipboard.Core;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private const string LongTail = "末尾 Café４２ 🪷 \r\n";

    // Includes an emoji and a CRLF straddling default preview breaks.
    private static string LongBody(int size)
    {
        string lead = " " + new string('文', TextSections.Size - 2) + "🌿" +
            new string('湖', TextSections.Size - 3) + "\r\n";
        return lead + new string('水', size - lead.Length - LongTail.Length) + LongTail;
    }

    private static void CheckLongCaptures(string root)
    {
        var folder = Path.Combine(root, "source");
        Directory.CreateDirectory(folder);
        string text = LongBody(Clip.MaxCapturedText);
        var input = new CaptureInput("writer", ["CF_UNICODETEXT", "HTML Format"])
            { Text = text, Html = FormattedHtml("<b>只是一段摘要</b>") };
        var item = input.Filter(new Preferences { ItemMiB = 12 }).Entries.Single();
        Check(item.Item.Kind == Kind.Text && item.Item.LongText && !item.Item.HasFormatting && item.Attachment == null &&
            item.Item.Cost == Clip.MaxImage && text.Length == Clip.MaxCapturedText && item.Item.Text == text,
            "12 MiB of UTF-16 captured without treating partial HTML as the original");
        Check(input.Filter(new Preferences { ItemMiB = 11 }).Reason == Words.OverClipLimit, "long record honors custom cap");
        Check(input.Filter(new Preferences { ItemMiB = 0 }).Entries.Single().Item.Digest == item.Item.Digest,
            "no custom limit uses the same fingerprint");
        foreach (var rule in new[] { new Exclusion(ExclusionField.Text, Comparison.EndsWith, LongTail),
            new Exclusion(ExclusionField.Format, Comparison.Exact, "HTML Format") })
        {
            var hit = input.Filter(new Preferences { Rules = [rule] });
            Check(hit.Entries.Length == 0 && hit.Match == rule.Id, "exclusion at tail or on discarded format prevents capture");
        }
        Check(new CaptureInput("writer", []) { Text = text + "!" }.Filter(new Preferences { ItemMiB = 0 })
            .Reason == Words.TextTooLong, "hard cap never truncates");
        Fails<InvalidDataException>(() => Clip.FromPlainText(text + "x", "writer"), "one code unit over storage cap");
        Fails<InvalidDataException>(() => Clip.FromPlainText(text.Substring(1) + "\0", "writer"), "embedded zero rejected");
        Fails<InvalidDataException>(() => Clip.FromText(text, "writer"), "rich/draft cap independent");
        var pages = new TextSections(text, true);
        Check(pages.Count > 380 && string.Concat(Enumerable.Range(0, pages.Count).Select(i => pages.Slice(i))) == text &&
            Enumerable.Range(0, pages.Count).All(i => !char.IsLowSurrogate(pages.Slice(i)[0]) && !pages.Slice(i).EndsWith("\r")),
            "paged display preserves CRLF, emoji and every character");
        Check(pages.SectionAt(text.Length - LongTail.Length) == pages.Count - 1, "tail in last section");
        var full = new LongDraft(text);
        Fails<InvalidDataException>(() => full.Move(full.Visible + "a", 1), "reject length growth before leaving the edit");
        Check(full.Text == text && full.Page == 0 && !full.CanUndo, "no staged changes after a rejected edit");
        var boundary = new string('a', TextSections.Size - 1) + "跨段" + new string('b', Clip.MaxText);
        var book = new LongDraft(boundary);
        book.Reveal(book.Visible, TextSections.Size - 1, 2);
        Check(book.Visible.EndsWith("跨段") && !book.Dirty(book.Visible), "reveal complete match straddling two edit sections");
        string revised = book.Visible.Replace("跨段", "新🌿");
        book.Move(revised, 1);
        Check(book.Text == boundary.Replace("跨段", "新🌿") && book.CanUndo, "extension is spliced only once");
        book.Replay(false);
        Check(book.Text == boundary && book.CanRedo && !book.Dirty(book.Visible), "restore boundary match");
        book.Move(book.Visible + "!", int.MaxValue);
        Check(book.CanUndo && !book.CanRedo, "new edit discards earlier redo");
        var growth = TextEdits.ReplaceAll(boundary, "b", "1234567890123", Clip.MaxCapturedText);
        Check(growth.Count < 0 && growth.Text == boundary, "over-budget full replacement is atomic");
        var group = new ClipGroup("文库");
        long id;
        using (var history = new History(folder))
        {
            history.SaveGroup(group);
            id = history.Add(item, group.Key).Id;
            history.Rename(id, "长文");
            history.SetMembership([id], "Pinned");
            Check(history.Add(new Entry(Clip.FromPlainText(text, "writer"))).Id == id &&
                history.Items.Length == 1, "large duplicate retains row identity");
            var shortClip = history.Add(Text("第一篇"));
            var combined = history.GetSelection([shortClip.Id, id], true);
            Check(combined.Item.Text == "第一篇\r\n" + text, "multi-record output preserves original");
            Fails<InvalidDataException>(() => combined.Item.Serialize(), "combined text is never persisted");
        }
        using var reopened = new History(folder);
        var original = reopened.Get(id);
        Check(original.Item.Text == text && original.Item.Digest == item.Item.Digest &&
            original.Item.Pinned && original.Item.Title == "长文" && original.Item.Groups.Contains(group.Key), "encrypted restart and metadata");
        var timer = Stopwatch.StartNew();
        Check(HistorySearch.Matches(original.Item, ["cafe42"]) && !HistorySearch.Matches(original.Item, ["cafe77"]),
            "search matches accents and full width numbers at the very end");
        long search = timer.ElapsedMilliseconds;
        var row = new Row(original.Item.With(title: ""), ["cafe42"], DateTime.Now);
        Check(row.Caption.Length < 512 && row.Caption.Contains("Café４２"), "result card centers a bounded snippet on the tail");
        using var stream = new MemoryStream();
        reopened.WriteArchive(stream);
        Check(stream.GetBuffer()[6] == 10 && stream.Length > 16 * 1024 * 1024, "v10 stores worst-case UTF-8 in a bounded encrypted frame");
        stream.Position = 0;
        using var restored = new History(Path.Combine(root, "target"));
        restored.ImportArchive(ArchiveFile.Read(stream));
        var saved = restored.Items.Single(c => c.LongText);
        Check(saved.Text == text && saved.Digest == item.Item.Digest && saved.Pinned && saved.Groups.Length == 1 &&
            saved.Title == "长文" && restored.Items.Length == 2, "archive restores full text and metadata, alongside short rows");
        var edit = restored.EditText(saved.Id, saved.Digest, StyledText.Plain(boundary));
        Check(edit.Text == boundary && edit.Title == saved.Title && edit.Groups.SequenceEqual(saved.Groups) &&
            edit.Pinned && edit.CopiedUtc == saved.CopiedUtc, "edit long record preserves current metadata");
        Fails<InvalidOperationException>(() => restored.EditText(saved.Id, saved.Digest, StyledText.Plain("stale")), "no stale overwrite");
        Check(restored.Get(saved.Id).Item.Text == boundary, "preserve newer document on save conflict");
        stream.GetBuffer()[stream.Length - 1] ^= 1;
        stream.Position = 0;
        Fails<InvalidDataException>(() => ArchiveFile.Read(stream), "reject a modified long record");
        Console.WriteLine($"Long capture: {text.Length} UTF-16 units / {Encoding.UTF8.GetByteCount(text)} UTF-8 bytes, " +
            $"{pages.Count} sections. Tail hit + miss {search} ms");
    }
}
