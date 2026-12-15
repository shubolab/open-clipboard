using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static byte[] FormattedHtml(string body)
    {
        string Header(int start, int first, int last, int end) =>
            $"Version:0.9\r\nStartHTML:{start:D10}\r\nEndHTML:{end:D10}\r\nStartFragment:{first:D10}\r\nEndFragment:{last:D10}\r\n";
        const string head = "<html><body><!--StartFragment-->";
        const string tail = "<!--EndFragment--></body></html>";
        int start = Header(0, 0, 0, 0).Length;
        int first = start + head.Length;
        int last = first + Encoding.UTF8.GetByteCount(body);
        return Encoding.UTF8.GetBytes(Header(start, first, last, last + tail.Length) + head + body + tail + "\0");
    }

    private static void CheckRichHistory(string path)
    {
        const string text = "OC-WIN-FMT · 彩色样式 🌿";
        var html = FormattedHtml("<b data-id='secret-format-id'>" + text + "</b>");
        var rich = Entry.FromText(text, "chrome", html, null);
        var plain = Text(text);
        Check(rich.Item.KindName == "富文本" && rich.Item.Cost > plain.Item.Cost + html.Length, "count formatting towards text budget");
        Check(rich.Image == null && rich.Item.Digest != plain.Item.Digest, "rich and plain identities");
        long id;
        using (var history = new History(path))
        {
            history.Add(plain);
            id = history.Add(rich).Id;
            history.Pin(id);
            var duplicate = history.Add(Entry.FromText(text, "chrome", html.Concat(new byte[6]).ToArray(), null));
            Check(duplicate.Id == id && duplicate.Pinned && history.Items.Length == 2, "ignore allocator padding and preserve pins");
            history.Used(id);
            Check(history.Items[0].Serialize()[0] == 1, "v1 fallback remains readable");
            Check(UI.Results.Find(history.Items, UI.Filter.Text, "富文本", DateTime.Now).Single().Clip.Id == id, "search for formatted text");
        }
        var bytes = File.ReadAllBytes(Path.Combine(path, "history.sqlite"));
        Check(!Encoding.UTF8.GetString(bytes).Contains("secret-format-id"), "formatting encrypted on disk");
        using (var history = new History(path))
        {
            var entry = history.Get(id);
            Check(entry.Item.HasFormatting && entry.Item.Text == text &&
                TextFormats.Unpack(entry.Attachment!).Html!.SequenceEqual(html), "recover rich format after restart");
            history.Restore(history.Delete(id));
            var restored = history.Items.Single(x => x.HasFormatting);
            Check(history.Get(restored.Id).Attachment!.SequenceEqual(rich.Attachment!), "restore formatted entry");
            var edited = history.Edit(restored.Id, "manual edit");
            Check(!edited.HasFormatting && history.Get(edited.Id).Attachment == null, "edits detach old formatting");
        }
        using var db = new Database(Path.Combine(path, "history.sqlite"));
        using var query = db.Prepare("SELECT count(*) FROM history WHERE image IS NOT NULL");
        Check(query.Read() && query.Number(0) == 0, "no stale formatting retained on disk");
        Fails<InvalidDataException>(() => TextFormats.Unpack([1, 0xff, 0xff, 0xff, 0x7f, 0]), "reject invalid payload length");
        Check(TextFormats.Pack(html.Take(150).ToArray(), null) == null, "reject out of range HTML fragment");
        Check(TextFormats.Pack(null, Encoding.ASCII.GetBytes(@"{\rtf1" + "\0bad}")) == null, "ignore truncated RTF");
    }

    private static void CheckRichClipboard(IntPtr owner, Func<Entry?> read, Action<Entry, bool> write)
    {
        const string value = "OC-WIN-FMT 中文 🌿";
        byte[] html = FormattedHtml("<b>" + value + "</b>");
        byte[] rtf = Encoding.ASCII.GetBytes(@"{\rtf1\ansi \b OC-WIN-FMT\b0 }" + "\0");
        var formats = new Dictionary<uint, byte[]>
        {
            [13] = Encoding.Unicode.GetBytes(value + "\0"),
            [SystemClipboard.RegisterClipboardFormat("HTML Format")] = html,
            [SystemClipboard.RegisterClipboardFormat("Rich Text Format")] = rtf
        };
        SystemClipboard.WriteFormats(owner, formats, SystemClipboard.Sequence);
        var rich = read()!;
        Check(rich.Item.HasFormatting && rich.Item.Text == value, "capture both native rich formats");
        var payload = TextFormats.Unpack(rich.Attachment!);
        Check(html.SequenceEqual(payload.Html!) && rtf.SequenceEqual(payload.Rtf!), "exact HTML byte offsets and RTF");
        write(rich, true);
        Check(Clipboard.GetText() == value && !read()!.Item.HasFormatting &&
            !Clipboard.ContainsData(DataFormats.Html) && !Clipboard.ContainsData(DataFormats.Rtf), "force plain text only");
        write(rich, false);
        Check(Clipboard.GetText() == value && Clipboard.ContainsData(DataFormats.Html) &&
            Clipboard.ContainsData(DataFormats.Rtf) && read()!.Item.Digest == rich.Item.Digest, "restore both formats on the next pick");
        formats[SystemClipboard.RegisterClipboardFormat("HTML Format")] = new byte[TextFormats.Limit + 512];
        SystemClipboard.WriteFormats(owner, formats, SystemClipboard.Sequence);
        var small = TextFormats.Unpack(read()!.Attachment!);
        Check(small.Html == null && small.Rtf!.SequenceEqual(rtf), "oversized HTML keeps usable RTF");
        formats.Remove(SystemClipboard.RegisterClipboardFormat("Rich Text Format"));
        SystemClipboard.WriteFormats(owner, formats, SystemClipboard.Sequence);
        Check(read()!.Item.Text == value && !read()!.Item.HasFormatting, "oversized formatting keeps text");
    }
}
