using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using ComData = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private const string Caption = "Café４２ · 湖畔 🐱";
    private static byte[] CaptionHtml => Encoding.UTF8.GetBytes("<p><i>" + Caption + "</i></p>\0");

    private static IEnumerable<(string Name, byte[] Bytes)> TextFixtures()
    {
        byte[] utf8 = Encoding.UTF8.GetBytes("\uFEFF" + Caption + "\0");
        byte[] big = Encoding.BigEndianUnicode.GetBytes("\uFEFF" + Caption + "\0");
        yield return ("public.utf8-plain-text", utf8);
        yield return ("public.text", utf8);
        yield return ("public.plain-text", big);
        yield return ("public.utf16-plain-text", Encoding.Unicode.GetBytes(Caption + "\0"));
        yield return ("public.utf16-external-plain-text", big);
        yield return ("text/plain; charset=UTF-8", utf8);
        yield return ("text/plain;charset=utf-8", utf8);
    }

    private static void CheckTextAliases()
    {
        foreach (var (name, bytes) in TextFixtures())
        {
            var source = new DataObject();
            var registered = DataFormats.GetDataFormat((int)SystemClipboard.RegisterClipboardFormat(name)).Name;
            source.SetData(registered, new MemoryStream(bytes), false);
            source.SetData("public.html", new MemoryStream(CaptionHtml), false);
            var drag = (ComData)source;
            var input = SystemClipboard.ImportDrop(drag, "notes", new());
            Check(input.Size >= bytes.Length + CaptionHtml.Length, "includes original plain data " + name);
            var entry = input.Filter(new()).Entries.Single();
            Check(entry.Item.Text == Caption && StyledText.Read(entry).Pieces.Any(p => p.Style.Italic),
                "paired OLE text and style " + name);
            Check(input.Formats.Contains(name, StringComparer.OrdinalIgnoreCase) &&
                input.Filter(new() { Rules = [PortableRule("pasteboardType", "public.plain-text")] }).Entries.Length == 0 &&
                input.Filter(new() { Rules = [PortableRule("pasteboardType", "public.html")] }).Entries.Length == 0,
                "drag respects portable format rules " + name);
            var dropped = SystemClipboard.InspectDrop(drag);
            Check(dropped.Formats.Any(f => f.Plain) && dropped.Formats.Any(f => f.Html), "offered " + name +
                " saw " + string.Join(", ", dropped.Formats.Select(f => f.Name + " " + f.Code + " " + f.Category)));
            var format = dropped.Formats.Single(f => f.Plain);
            Check(format.Limit == FormatPreview.TextLimit && dropped.Read(format).Text == Caption &&
                dropped.Formats.Single(f => f.Html).Category == "HTML", "decode drop preview " + name);
        }
        // WPF may list a case variant while returning DV_E_FORMATETC
        // for its registered name. Never use the unrelated HTML in that case.
        var inconsistent = new DataObject();
        var canonical = DataFormats.GetDataFormat((int)SystemClipboard.RegisterClipboardFormat("text/plain; charset=utf-8")).Name;
        inconsistent.SetData(canonical == canonical.ToLowerInvariant() ? canonical.ToUpperInvariant() : canonical.ToLowerInvariant(),
            new MemoryStream(Encoding.UTF8.GetBytes("chosen")), false);
        inconsistent.SetData("public.html", new MemoryStream(CaptionHtml), false);
        try
        {
            var input = SystemClipboard.ImportDrop((ComData)inconsistent, "notes", new());
            Check(input.Filter(new()).Entries.Single().Item.Text == "chosen", "if plain text is readable it must win");
        }
        catch (InvalidDataException e) when (e.Message == Words.UnreadableDrop)
        {
            Check(true, "refused an inaccessible plain representation");
        }
        var pair = new DataObject();
        pair.SetText(Caption);
        pair.SetData("text/html; charset=utf-8", new MemoryStream(CaptionHtml), false);
        var combined = SystemClipboard.ImportDrop((ComData)pair, "writer", new());
        Check(combined.Text == Caption && combined.HtmlFragment && combined.Filter(new()).Entries.Single().Item.HasFormatting,
            "native Unicode with a MIME companion");
        var spreadsheet = new DataObject();
        spreadsheet.SetText("Data");
        spreadsheet.SetData("public.html", new MemoryStream(new byte[TextFormats.Limit + 128]), false);
        spreadsheet.SetData("public.rtf", new MemoryStream(RtfDoc(@"\b Data")), false);
        var excel = SystemClipboard.ImportDrop((ComData)spreadsheet, "excel", new());
        Check(excel.Html == null && excel.Rtf != null && !excel.Filter(new()).Entries.Single().Item.HasFormatting &&
            excel.Filter(new() { KeepLargeExcel = true }).Entries.Single().Item.HasFormatting,
            "unavailable oversized HTML must not bypass Excel compaction through a secondary alias");
        var wide = new ClipFormat(0xc202, "PUBLIC.UTF16-EXTERNAL-PLAIN-TEXT");
        var head = Encoding.BigEndianUnicode.GetBytes("\uFEFF" + new string('a', 23998) + "🌿");
        var trimmed = FormatPreview.Create(wide, head.Take(48000).ToArray(), (ulong)head.Length);
        Check(trimmed.Text == new string('a', 23998) && trimmed.Note != null,
            "drop a split surrogate pair at the 48k prefix boundary");
        Check(FormatHints.From(["public.html", "public.text", "public.rtf", "text/plain; charset=UTF-8",
            "public.utf16-plain-text", "example.private"]).SequenceEqual(new[] { "example.private" }), "no alias as a private format hint");
        Check(!new ClipFormat(0xc211, "public.utf-17").Text &&
            TextRepresentations.Decode("public.utf16-plain-text", [0, 0xd8]) == null &&
            TextRepresentations.Decode("public.utf16-plain-text", [65, 0, 0]) == null &&
            TextRepresentations.Decode("public.utf16-external-plain-text", [0xfe, 0xff, 0, 65, 0, 0, 0, 66]) == null,
            "no unknown aliases, split scalars, odd lengths or partial strings");
    }

    private static void CheckLiveTextAliases(IntPtr owner)
    {
        uint Id(string name) => SystemClipboard.RegisterClipboardFormat(name);
        uint Put(params (uint Format, byte[] Data)[] pairs) =>
            SystemClipboard.WriteFormats(owner, pairs.ToDictionary(p => p.Format, p => p.Data), SystemClipboard.Sequence);
        CaptureResult Read(params Exclusion[] rules) => SystemClipboard.Read(SystemClipboard.Sequence,
            new Preferences { Rules = rules }, IntPtr.Zero);

        var html = Id("public.html");
        foreach (var (name, bytes) in TextFixtures())
        {
            uint id = Id(name);
            uint stamp = Put((id, bytes), (html, CaptionHtml));
            var entry = Read().Entries.Single();
            Check(entry.Item.Text == Caption && entry.Item.HasFormatting &&
                Encoding.UTF8.GetString(TextFormats.Fragment(TextFormats.Unpack(entry.Attachment!).Html)!) == "<i>" + Caption + "</i>",
                "paired clipboard text and inline HTML " + name);
            Check(SystemClipboard.ReadDraft(stamp, true).Styled && SystemClipboard.ReadDraft(stamp, false).Text == Caption,
                "plain and formatted editor insertion " + name);
            var prefs = new Preferences();
            var index = SystemClipboard.Inspect(prefs);
            var format = index.Formats.Single(f => f.Id == id);
            Check(format.Text && SystemClipboard.InspectFormat(prefs, index, format).Text == Caption &&
                SystemClipboard.Sequence == stamp, "read-only inspection of native alias " + name);
            var rule = new Exclusion(ExclusionField.Text, Comparison.Contains, "湖畔");
            Check(Read(rule).Match == rule.Id && Read(PortableRule("pasteboardType", "public.text")).Entries.Length == 0,
                "clip rules see normalized text and original alias " + name);
            Put((id, bytes), (Id("org.nspasteboard.ConcealedType"), new byte[4]));
            Check(Read().Entries.Length == 0, "privacy marker before alias " + name);
        }
        byte[] original = Encoding.Unicode.GetBytes(Caption + "\0");
        var sequence = Put((13, original), (Id("public.text"), Encoding.UTF8.GetBytes("unrelated")), (html, CaptionHtml));
        var clip = Read().Entries.Single();
        Check(clip.Item.Text == Caption && StyledText.Read(clip).Styled && SystemClipboard.ReadDraft(sequence, true).Styled,
            "native Unicode wins and still gets a supported style");
        SystemClipboard.Write(owner, clip, sequence);
        Check(Clipboard.GetText() == Caption && Clipboard.ContainsData(DataFormats.Html) &&
            !Clipboard.ContainsData("public.html") && !Clipboard.ContainsData("public.text"), "only Windows representations pasted back");
        foreach (var encoding in new[] { "public.utf16-external-plain-text", "public.utf16-plain-text", "public.text" })
        {
            Put((Id(encoding), new byte[4]), (html, CaptionHtml));
            Check(Read().Entries.Length == 0, "empty explicit text blocks unrelated HTML recovery " + encoding);
        }
        Put((Id("public.utf16-plain-text"), Encoding.Unicode.GetBytes("a\0b\0")), (html, CaptionHtml));
        Check(Read().Entries.Length == 0, "never recover markup for a malformed UTF-16 string");
        string longText = new string('A', Clip.MaxText + 1) + "💧";
        var seq = Put((Id("public.utf8-plain-text"), Encoding.UTF8.GetBytes(longText)), (html, CaptionHtml));
        var full = Read().Entries.Single().Item;
        Check(full.LongText && full.Text == longText && !full.HasFormatting, "long plain aliases remain complete");
        Fails<InvalidDataException>(() => SystemClipboard.ReadDraft(seq, true), "long alias still respects the single draft limit");
    }
}
