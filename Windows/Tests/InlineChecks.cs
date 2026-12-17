using System;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static Entry InlineEntry(string text, string markup) => Entry.FromText(text, "chrome", FormattedHtml(markup), null);

    private static void CheckInlineDocuments()
    {
        var a = AlphaSample();
        var b = Pixels();
        string first = ImgTag(a).Replace("晨昏", "云 &amp; 山");
        string second = ImgTag(b).Replace("晨昏", "晚霞");
        string html = "<b>🌅 晨</b><br>" + first + "<i>湖畔</i>" + second + "  结束";
        var sample = InlineEntry("🌅 晨\n云 & 山湖畔晚霞  结束", html);
        var view = StyledText.ReadInline(sample);
        Check(view.Count == 2 && view.Value.Text == "🌅 晨\r\n云 & 山湖畔晚霞  结束", "browser alt, CRLF and non-BMP plain offsets");
        Check(view.Images[0].Start == 6 && view.Images[0].Length == 5 && view.Images[1].Start == 13 &&
            view.Images[1].Length == 2 && view.Images[0].Png.SequenceEqual(a) && view.Images[1].Png.SequenceEqual(b),
            "two alt spans anchored at original text positions");
        Check(view.Value.Pieces.Any(p => p.Style.Bold && p.Text.Contains("晨")) &&
            view.Value.Pieces.Any(p => p.Style.Italic && p.Text == "湖畔"), "preserve styles on both sides of an image");
        var symbols = view.Symbols();
        Check(symbols.Value.Text == "🌅 晨\r\n\uFFFC湖畔\uFFFC  结束" && symbols.Images[0].Start == 6 &&
            symbols.Images[1].Start == 9 && symbols.Images.All(p => p.Length == 1), "single symbol per picture in editor");
        var edited = symbols.Encode("source");
        Check(edited.Item.Text == view.Value.Text && StyledText.ReadInline(edited).Symbols().SameAs(symbols),
            "restore original captions and formatting in storage");
        Check(StyledText.ReadInline(InlineEntry("A\uFFFCB", "A\uFFFC" + first + "B")).Symbols() is { Count: 1 } replacement &&
            replacement.Value.Text == "A\uFFFC\uFFFCB" && replacement.Images.Single().Start == 2,
            "literal object character cannot become an attachment");
        var hostile = StyledText.ReadInline(InlineEntry("AB", "A" + first.Replace("云 &amp; 山",
            "&quot; onerror=&quot;&lt;img&gt; &amp; &apos;🌿") + "B")).Symbols();
        var escaped = hostile.Encode("test");
        var tag = Encoding.UTF8.GetString(TextFormats.Fragment(TextFormats.Unpack(escaped.Attachment!).Html)!);
        Check(!tag.Contains("\" onerror=") && !tag.Contains("<img>") &&
            StyledText.ReadInline(escaped).Symbols().SameAs(hostile), "edited alt cannot break out of an HTML attribute");
        var excessive = new InlineDocument(StyledText.Plain("\uFFFC"), [new InlinePicture(0, 1, "", new byte[TextFormats.Limit], 1, 1)]);
        Fails<System.IO.InvalidDataException>(() => excessive.Encode("test"), "a large picture never silently degrades to plain text");
        using (var store = History.Demo([sample]))
        {
            var row = store.Items.Single();
            store.Rename(row.Id, "保留");
            store.Pin(row.Id);
            var saved = store.EditText(row.Id, row.Digest, hostile);
            Check(saved.Pinned && saved.Title == "保留" && saved.Source == row.Source &&
                StyledText.ReadInline(store.Get(row.Id)).Symbols().SameAs(hostile), "picture draft keeps metadata and encrypted images");
            Fails<InvalidOperationException>(() => store.EditText(row.Id, row.Digest, symbols), "reject stale picture draft");
            Fails<System.IO.InvalidDataException>(() => store.EditText(row.Id, saved.Digest, excessive), "oversize draft rejected");
            Check(store.Get(row.Id).Item.Digest == saved.Digest, "failed image edit leaves original intact");
        }
        var slice = view.Slice(6, 7, p => p.Start == 6);
        var copy = PictureDocument.FromInline(slice, default);
        var fragment = Encoding.UTF8.GetString(TextFormats.Fragment(copy.Html)!);
        Check(copy.Text == "[图片 3 × 2]湖畔" && fragment.Contains(Convert.ToBase64String(a)) && !fragment.Contains(Convert.ToBase64String(b)) &&
            fragment.Contains("font-style:italic") && !fragment.Contains("<br>"), "copy only selected picture and adjacent text without extra line");
        Check(StyledText.ReadInline(Entry.FromText(copy.Text, "test", copy.Html, copy.Rtf)).Images.Single().Png.SequenceEqual(a),
            "copied section can be viewed again");
        var without = StyledText.ReadInline(InlineEntry("🌅 晨\n湖畔结束", html));
        Check(without.Count == 2 && without.Images.All(p => p.Length == 0) &&
            without.Images[0].Start == 6 && without.Images[1].Start == 8, "image-only ranges have zero plain width");
        var adjacent = StyledText.ReadInline(InlineEntry("AB", first + "A" + second + first + "B" + second));
        var all = PictureDocument.FromInline(adjacent, default);
        Check(all.Text == "[图片 3 × 2]A[图片 2 × 1][图片 3 × 2]B[图片 2 × 1]", "leading, adjacent and trailing pictures");
        var rtf = RtfDoc(@"\b A\b0 " + RtfImage(a) + @"\i B\i0 " + RtfImage(b) + "C");
        var embedded = StyledText.ReadInline(Entry.FromText("A\uFFFCB\uFFFCC", "writer", null, rtf));
        Check(embedded.Count == 2 && embedded.Images.All(i => i.Length == 1) && embedded.Value.Pieces.Any(p => p.Style.Italic && p.Text == "B"),
            "RTF mixed pictures keep inline styling and object markers");
        var safe = StyledText.ReadInline(InlineEntry("正文", first + "不对应的文字"));
        Check(safe.Count == 0 && safe.Value.Text == "正文", "mismatch cannot inject pictures or replace plain text");
        var remote = StyledText.ReadInline(InlineEntry("来源", first + "来源<img src='https://example.invalid/hidden'>"));
        Check(remote.Count == 0 && remote.Value.Text == "来源" && remote.OmittedImages && remote.Symbols().OmittedImages,
            "no partial rendering when an image cannot be read locally and inform the editor");
        Fails<OperationCanceledException>(() => StyledText.ReadInline(sample, new(true)), "cancel before assembling a preview");
        var jpeg = EncodedRaster(RasterKind.Jpeg, 6);
        var original = new CaptureInput("chrome", ["HTML Format", "Rich Text Format"])
        {
            Text = "正文", Html = FormattedHtml("<b>正</b>" + first.Replace("data:image/png", "DATA:IMAGE/PNG") + "文"),
            Rtf = RtfDoc("AB" + RtfImage(jpeg, "jpeg"))
        };
        long bytes = original.Size;
        foreach (var rule in new[] { RuleSuggestion.Images(), new Exclusion(ExclusionField.Format, Comparison.Exact, "image/jpeg"),
            PasteNowCondition.Presets().Single(r => r.Pattern == "public.image"), new Exclusion(ExclusionField.Format, Comparison.Exact, "PNG") })
        {
            var blocked = original.Filter(new() { Rules = [rule] });
            Check(blocked.Match == rule.Id && blocked.Formats.Length == 2 && blocked.Entries.Length == 0,
                "image rules see either alternative even when the preview chooses HTML");
        }
        Check(original.Filter(new() { Images = false }).Entries.Single() is
            { Item.Text: "正文", Item.HasFormatting: false, Attachment: null }, "no image bytes in mixed capture when images disabled");
        Check(bytes == original.Size && StyledText.ReadInline(original.Filter(new()).Entries.Single()).Count == 1,
            "policy check never mutates queued mixed formats");
        original.Html = null;
        Check(original.Filter(new() { Images = false }).Entries.Single().Attachment == null, "RTF-only images opt-out");
        original.Rtf = null;
        original.Html = FormattedHtml("<b>正文</b>");
        Check(original.Filter(new() { Images = false, Rules = [RuleSuggestion.Images()] }).Entries.Single().Item.HasFormatting,
            "unrelated formatting still captured");
    }

    private static void CheckNativeInline(IntPtr owner)
    {
        var a = AlphaSample();
        var b = Pixels();
        var view = StyledText.ReadInline(InlineEntry("甲乙丙", "甲" + ImgTag(a) + "<b>乙</b>" + ImgTag(b) + "丙"));
        var image = view.Slice(1, 0, i => i.Start == 1);
        uint stamp = SystemClipboard.WriteInline(owner, image, SystemClipboard.Sequence, default);
        var photo = SystemClipboard.ReadInsertion(stamp, true, default);
        Check(photo.Count == 1 && photo.OnlyPictures && photo.Value.Text == "\uFFFC" && photo.Images[0].Png.SequenceEqual(a),
            "explicit native picture paste");
        Fails<System.IO.InvalidDataException>(() => SystemClipboard.ReadInsertion(stamp, false, default),
            "plain editor does not accept image bytes");
        Check(SystemClipboard.Read(stamp, new(), IntPtr.Zero).Entries.Single().Image!.SequenceEqual(a),
            "single inline selection exposes original native PNG");
        var pair = view.Slice(1, 1, _ => true);
        stamp = SystemClipboard.WriteInline(owner, pair, stamp, default);
        Check(Clipboard.GetText() == "[图片 3 × 2]乙[图片 2 × 1]" && Clipboard.ContainsData(DataFormats.Html) &&
            Clipboard.ContainsData(DataFormats.Rtf), "selected rich range keeps both adjacent images and no unrelated text");
        var roundTrip = StyledText.ReadInline(SystemClipboard.Read(stamp, new(), IntPtr.Zero).Entries.Single());
        Check(SystemClipboard.ReadInsertion(stamp, true, default).Symbols().SameAs(roundTrip.Symbols()),
            "native mixed rich paste retains both pictures");
        Fails<ClipboardChangedException>(() => SystemClipboard.ReadInsertion(stamp - 1, true, default), "stale picture paste rejected");
        Fails<OperationCanceledException>(() => SystemClipboard.ReadInsertion(stamp, true, new(true)), "editor closed before image paste");
        Check(roundTrip.Count == 2 && roundTrip.Images[1].Png.SequenceEqual(b) && roundTrip.Value.Pieces.Any(p => p.Style.Bold && p.Text == "乙"),
            "clipboard rich fragment is readable with images and text styles");
        Fails<OperationCanceledException>(() => SystemClipboard.WriteInline(owner, pair, stamp, new(true)), "cancel copy before writing");
        Check(SystemClipboard.Sequence == stamp, "cancelled inline copy never changes the clipboard");
        CheckInlineBatches(owner, a, b);
    }
}
