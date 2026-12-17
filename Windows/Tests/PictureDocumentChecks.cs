using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckPictureDocument(IntPtr owner)
    {
        using var history = History.Demo([]);
        byte[] first = Pixels();
        byte[] noise = new byte[1024 * 640 * 4];
        new Random(621).NextBytes(noise);
        byte[] large = Pictures.AsPng(BitmapSource.Create(1024, 640, 96, 96, PixelFormats.Bgra32, null, noise, 4096));
        var a = history.Add(new Entry(Clip.FromImage(first, "Snip"), first));
        var b = history.Add(new Entry(Clip.FromImage(large, "Paint"), large));
        var title = history.Add(Entry.FromText("春日 🌿", "Edge", FormattedHtml(
            "<b style=\"color:#8A291C\">春日 🌿</b><img src=\"https://invalid.test/hidden.png\">"), null));
        var end = history.Add(Text(@"<img src=x> & {\pict}"));
        var file = history.Add(new Entry(Clip.FromFiles([@"C:\hidden.png"], "Files")));
        long[] selection = [title.Id, a.Id, end.Id, b.Id];
        var original = history.Items;
        var doc = history.PrepareOutput(selection, false, false, default).Document!;
        string plain = title.Text + "\r\n[图片 2 × 1]\r\n" + end.Text + "\r\n[图片 1024 × 640]";
        Check(doc.Text == plain && doc.Html.Last() == 0 && doc.Rtf.Last() == 0, "mixed fallback and termination");
        Check(doc.Html.Length > TextFormats.Limit && TextFormats.Fragment(doc.Html) == null &&
            TextFormats.Pack(doc.Html, doc.Rtf) == null, "larger outbound document never expands incoming limits");
        string head = Encoding.ASCII.GetString(doc.Html, 0, 105);
        int Offset(string key) => int.Parse(head.Substring(head.IndexOf(key, StringComparison.Ordinal) + key.Length, 10));
        int start = Offset("StartFragment:"), last = Offset("EndFragment:");
        string html = Encoding.UTF8.GetString(doc.Html, start, last - start);
        Check(html.StartsWith("<span") && html.EndsWith("</span>") && Offset("EndHTML:") == doc.Html.Length - 1 &&
            !html.Contains("invalid.test") && html.Contains("&lt;img src=x&gt; &amp;") &&
            html.Contains("font-weight:bold") && html.Contains("color:#8A291C"), "literal content and safe HTML styles");
        Check(!html.Contains(" width=") && !html.Contains(" height=") && html.Contains("max-width:100%;width:auto;height:auto"),
            "let a constrained editor preserve intrinsic proportions");
        var parts = html.Split(["data:image/png;base64,"], StringSplitOptions.None);
        Check(parts.Length == 3 && parts[0].Contains("春日 🌿") && parts[1].Contains("&lt;img") &&
            Convert.FromBase64String(parts[1].Split('"')[0]).SequenceEqual(first) &&
            Convert.FromBase64String(parts[2].Split('"')[0]).SequenceEqual(large),
            "UTF-8 offsets and Base64 recover both PNGs in display order including non-aligned tail");
        string rtf = Encoding.ASCII.GetString(doc.Rtf);
        string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        Check(rtf.Contains(@"\picw2\pich1\picwgoal30\pichgoal15 " + Hex(first) + "}") &&
            rtf.Contains(@"\picw1024\pich640\picwgoal15360\pichgoal9600 " + Hex(large) + "}") &&
            rtf.Contains(@"\{\\pict\}") && rtf.Contains(@"\b\cf1") && rtf.Contains(@"\u26149?") &&
            rtf.Split([@"\pngblip"], StringSplitOptions.None).Length == 3, "RTF uses one style table and exact PNG data");

        Clipboard.SetText("keep");
        uint seq = SystemClipboard.Sequence;
        uint Send(long[] ids, bool editor = false) => SystemClipboard.WriteSelection(owner, history, ids,
            seq, false, editor, () => false, default);
        Fails<InvalidOperationException>(() => Send(selection, true), "plain editor does not accept pictures");
        Fails<InvalidOperationException>(() => SystemClipboard.WriteSelection(owner, history, selection, seq, false, true,
            () => false, default, richEditor: true), "reject oversized combined rich edit before changing clipboard");
        Fails<InvalidOperationException>(() => SystemClipboard.WriteSelection(owner, history, [b.Id], seq, false, true,
            () => false, default, richEditor: true), "reject oversized single picture before changing clipboard");
        Fails<InvalidOperationException>(() => Send([a.Id, file.Id]), "file lists cannot become embedded pictures");
        Fails<OperationCanceledException>(() => history.PrepareOutput(selection, false, false, new(true)), "cancel mixed batch");
        Fails<OperationCanceledException>(() => SystemClipboard.WriteSelection(owner, history, selection, seq,
            false, false, () => true, default), "cancel before commit");
        Fails<ClipboardChangedException>(() => SystemClipboard.WriteSelection(owner, history, selection, seq - 1,
            false, false, () => false, default), "newer clipboard wins");
        Entry Never(Clip _) => throw new Exception("must preflight before reading attachments");
        Fails<InvalidOperationException>(() => PictureDocument.Create(Enumerable.Repeat(a, 65).ToArray(), Never, default), "64 picture limit");
        Fails<InvalidOperationException>(() => PictureDocument.Create(Enumerable.Repeat(b, 10).ToArray(), Never, default), "24 MiB PNG limit");
        Fails<InvalidDataException>(() => PictureDocument.Create([a, b], _ => new Entry(a, large), default), "stale bytes");
        Check(Clipboard.GetText() == "keep" && SystemClipboard.Sequence == seq && history.Items.SequenceEqual(original),
            "all failed output leaves clipboard and history intact");
        seq = Send(selection);
        Check(Clipboard.GetText() == plain && Clipboard.ContainsText(TextDataFormat.Html) && Clipboard.ContainsText(TextDataFormat.Rtf) &&
            !Clipboard.ContainsImage() && !Clipboard.ContainsFileDropList(), "multi-format Windows transfer with no first-image fallback");
        Send([b.Id, a.Id]);
        Check(Clipboard.GetText() == "[图片 1024 × 640]\r\n[图片 2 × 1]" && history.Items.SequenceEqual(original),
            "image-only document follows selection order independent of history");
        Clipboard.Clear();
    }
}
