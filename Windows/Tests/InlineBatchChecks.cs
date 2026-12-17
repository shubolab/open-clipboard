using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckInlineBatches(IntPtr owner, byte[] a, byte[] b)
    {
        using var history = History.Demo([]);
        var first = history.Add(InlineEntry("早晨🌿日出 湖畔", "<b>早晨🌿</b>" + ImgTag(a).Replace("晨昏", "日出") + " <i>湖畔</i>"));
        var second = history.Add(Entry.FromText("AB", "writer", null, RtfDoc(@"A\b " + RtfImage(b) + RtfImage(a) + "B")));
        var photo = history.Add(new Entry(Clip.FromImage(b, "Paint"), b));
        var footer = history.Add(Text("结束 & <br>"));
        long[] article = [second.Id, first.Id, footer.Id];
        var ids = new[] { first.Id, photo.Id, second.Id, footer.Id };
        string line = "[图片 2 × 1]", sunrise = "[图片 3 × 2]";
        string title = "早晨🌿日出 湖畔";
        string dusk = "A" + line + sunrise + "B";
        var text = dusk + "\r\n" + title + "\r\n" + footer.Text;
        var mixed = title + "\r\n" + line + "\r\n" + dusk + "\r\n" + footer.Text;
        var combined = history.PrepareOutput(article, false, false, default);
        Check(combined.Document?.Text == text && combined.Value == null, "combined rich articles keep adjacent image positions");
        var drag = history.GetSelection(article);
        var restored = StyledText.ReadInline(drag);
        Check(restored.Value.Text == text && restored.Images.Select(p => p.Width).SequenceEqual([2, 3, 3]) &&
            restored.Value.Pieces.Any(p => p.Style.Bold && p.Text == "早晨🌿") &&
            restored.Value.Pieces.Any(p => p.Style.Italic && p.Text == "湖畔"), "combined clip reopens with all images and formatting");
        Check(history.GetSelection(article, true).Item.Text == "AB\r\n" + title + "\r\n" + footer.Text,
            "explicit plain representation of text selection remains unchanged");
        using (var value = DragData.Prepare(history, [second, first, footer], false, () => true, (_, _, _) => throw new Exception()))
        {
            var drop = SystemClipboard.ImportDrop(value, "target", new());
            Check(drop.Text == text && StyledText.ReadInline(drop.Filter(new()).Entries.Single()).Count == 3,
                "OLE carries every figure in a rich text selection");
        }
        var product = history.PrepareOutput(ids, false, true, default, richEditor: true);
        var document = product.Document!;
        Check(document.Text == mixed && Encoding.ASCII.GetString(document.Rtf).Split([@"\pngblip"], StringSplitOptions.None).Length == 5,
            "mixed standalone and inline figures keep order and paragraphs");
        var simpler = history.PrepareOutput(ids, true, false, default).Document!;
        Check(simpler.Text == mixed && !Encoding.UTF8.GetString(simpler.Html).Contains("font-style:italic") &&
            Encoding.UTF8.GetString(simpler.Html).Split(["data:image/png;base64,"], StringSplitOptions.None).Length == 5,
            "clear styles only in a mixed document");
        uint written = SystemClipboard.WriteSelection(owner, history, ids, SystemClipboard.Sequence,
            false, true, () => false, default, richEditor: true);
        var incoming = SystemClipboard.ReadInsertion(written, true, default);
        Check(Clipboard.GetText() == mixed && Clipboard.ContainsData(DataFormats.Html) && Clipboard.ContainsData(DataFormats.Rtf) &&
            incoming.Images.Select(img => img.Width).SequenceEqual([3, 2, 2, 3]) &&
            incoming.Value.Text == "早晨🌿\uFFFC 湖畔\r\n\uFFFC\r\nA\uFFFC\uFFFCB\r\n结束 & <br>",
            "editor receives all images in a single operation");
        var boundary = history.Add(InlineEntry("原文", "原文" + string.Concat(Enumerable.Repeat(ImgTag(a), 64))));
        Fails<InvalidOperationException>(() => SystemClipboard.WriteSelection(owner, history, [first.Id, boundary.Id], written,
            false, false, () => false, default), "aggregate picture limit across mixed rich records");
        Fails<InvalidOperationException>(() => SystemClipboard.WriteSelection(owner, history, [boundary.Id, photo.Id], written,
            false, false, () => false, default), "aggregate limit includes standalone images");
        var longNote = history.Add(Text(new string('x', Clip.MaxText)));
        Fails<InvalidOperationException>(() => SystemClipboard.WriteSelection(owner, history, [longNote.Id, first.Id], written,
            false, false, () => false, default), "long text fallback cannot suppress inline pictures");
        Check(history.GetSelection([longNote.Id, first.Id], true).Item.Text.EndsWith("\r\n" + title),
            "explicit long plain text keeps original captions and full text");
        Check(SystemClipboard.Sequence == written && Clipboard.GetText() == mixed, "rejected batch leaves clipboard intact");
    }
}
