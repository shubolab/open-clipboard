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
    private const string Article = "<head><title>private</title></head><style>b{}</style><script>ignored()</script>" +
        "<p>   <b>山色</b>   &amp;  <i>湖畔</i> 🌿 </p>\n <p>一<br>二<br><br>三</p>" +
        "<table><tr><td>甲</td><td>17</td></tr><tr><td>乙</td><td>20</td></tr></table>" +
        "<pre>  a\n\tb  </pre><p>末尾</p>";
    private const string Prose = "山色 & 湖畔 🌿\r\n一\r\n二\r\n\r\n三\r\n甲\t17\r\n乙\t20\r\n  a\r\n\tb  \r\n末尾";
    private static byte[] RtfDoc(string body) => Encoding.ASCII.GetBytes(@"{\rtf1\ansi " + body + "}\0");

    private static void CheckTextRecovery()
    {
        CheckEmbeddedPictures();
        CheckInlineDocuments();
        CheckTextAliases();
        var html = FormattedHtml(Article);
        var page = StyledText.Recover(html, null)!.Value;
        Check(page.Text == Prose && page.Html!.SequenceEqual(html) && page.Rtf == null, "HTML blocks, cells, pre and hidden tags");
        var fromPage = Entry.FromText(page.Text, "writer", page.Html, null);
        var styles = StyledText.Read(fromPage);
        Check(styles.Text == Prose && styles.Pieces.Any(p => p.Style.Bold && p.Text == "山色") &&
            styles.Pieces.Any(p => p.Style.Italic && p.Text == "湖畔"), "plain spacing does not shift rich styles");
        var rtf = RtfDoc(@"{\info{\title hidden}}{\*\comment secret}\b Note\b0\par \v HIDDEN\v0 \u20013?\u25991?");
        var note = StyledText.Recover(null, rtf)!.Value;
        Check(note.Text == "Note\r\n中文" && note.Rtf!.SequenceEqual(rtf) && note.Html == null, "RTF without Unicode clipboard");
        Check(StyledText.Recover(html, rtf) is { Text: Prose, Rtf: null }, "no unrelated RTF paired with extracted HTML");
        Check(StyledText.Recover(FormattedHtml("<p>Note</p><p>中文</p>"), rtf) is { Html: not null, Rtf: not null },
            "keep both verified representations");
        Check(StyledText.Recover(FormattedHtml("<img src='file:///not-opened'>"), rtf) is { Text: "Note\r\n中文", Html: null },
            "image-only markup falls through to readable RTF");
        Check(StyledText.Recover(FormattedHtml("<br><script>ignored</script>   "), null) == null, "no empty markup records");
        var start = new string('s', 4095);
        Check(StyledText.Recover(null, RtfDoc(@"\ansicpg936 " + start + @"\'d6\'d0"))?.Text == start + "中",
            "DBCS byte pair spanning old buffer boundary");
        Check(StyledText.Recover(null, RtfDoc(@"\ansicpg936 \'d6")) == null, "incomplete DBCS");
        Check(StyledText.Recover(null, RtfDoc(@"\u0?x")) == null && StyledText.Recover(null, RtfDoc(@"\u-10179?")) == null,
            "no NUL or unpaired surrogate recovered");
        foreach (string broken in new[] { @"{\rtf2 not v1}", @"{\rtf1 x\bin4 data}", @"{\rtf1 foo}tail}",
            @"{\rtf1 \ansicpg12345 abc}", @"{\rtf1 {abc}", "{\\rtf1 " + new string('{', 100) + "x" + new string('}', 101) })
            Check(StyledText.Recover(null, Encoding.ASCII.GetBytes(broken)) == null, "unsupported RTF skipped");
        Check(StyledText.Recover(FormattedHtml(new string('x', Clip.MaxText + 1)), null) == null, "plain text cap enforced");
        Check(StyledText.Recover(FormattedHtml("abc<script>never closed"), null) == null, "malformed hidden block");
        var visible = StyledText.Recover(FormattedHtml("<b>One</b><span hidden><span>hidden</span>more</span>" +
            "<section style='DISPLAY: none !important'>inert</section><script>abc</scripture>private</script>" +
            "<template><template>inner</template>outer</template><p style='white-space:pre-wrap'>  Two   </p>"), null);
        Check(visible?.Text == "One\r\n  Two   ", "nested hidden content, script lookalike and preserved whitespace");
        Check(StyledText.Recover(FormattedHtml("<div style='visibility:hidden'>do not show</div>"), null) == null,
            "no preview of a hidden-only selection");
        var bad = FormattedHtml("abc");
        var byteAt = Array.IndexOf(bad, (byte)'b', Encoding.ASCII.GetString(bad).IndexOf("abc", StringComparison.Ordinal));
        bad[byteAt] = 255;
        Check(StyledText.Recover(bad, null) == null, "strict UTF8 without plain representation");
        var wrongStart = Encoding.UTF8.GetString(FormattedHtml("visible"));
        int position = wrongStart.IndexOf("StartFragment:", StringComparison.Ordinal) + "StartFragment:".Length;
        wrongStart = wrongStart.Remove(position, 10).Insert(position, "0000000000");
        Check(StyledText.Recover(Encoding.UTF8.GetBytes(wrongStart), null) == null,
            "a fragment cannot expose the CF_HTML header");
        var sheet = new CaptureInput("EXCEL", ["HTML Format"])
        {
            Alternative = new AlternativeText(null, FormattedHtml(new string('x', 100001)), false, rtf, true)
        };
        Check(sheet.Filter(new()).Entries.Length == 0 && sheet.Filter(new() { KeepLargeExcel = true }).Entries.Single().Item.HasFormatting,
            "Excel without text obeys large sheet setting");
        var large = new CaptureInput("writer", ["text/html"])
        {
            Alternative = new AlternativeText(null, Encoding.UTF8.GetBytes(new string('字', 230000)), true, null, true)
        };
        Check(large.Filter(new() { ItemMiB = 1 }).Entries.Length == 0 && large.Filter(new()).Entries.Length == 1, "combined size cap");
        var formatOnly = new DataObject();
        formatOnly.SetData(DataFormats.Html, new MemoryStream(html), false);
        Check(SystemClipboard.CanImportDrop((ComData)formatOnly), "allow HTML-only OLE object");
        var dragged = SystemClipboard.ImportDrop((ComData)formatOnly, "writer", new());
        long original = dragged.Size;
        Check(original >= html.Length && dragged.Filter(new()).Entries.Single().Item.Text == Prose &&
            dragged.Size == original, "decode after OLE returns, keep queue accounting stable");
        var rule = new Exclusion(ExclusionField.Text, Comparison.Contains, "山色 & 湖畔");
        Check(dragged.Filter(new() { Rules = [rule] }).Match == rule.Id, "dragged decoded content checked against rules");
        var fromRtf = new DataObject();
        fromRtf.SetData(DataFormats.Rtf, new MemoryStream(rtf), false);
        Check(SystemClipboard.ImportDrop((ComData)fromRtf, "writer", new()).Filter(new()).Entries.Single().Item.Text == note.Text,
            "RTF-only OLE object");
        var migration = MacExample().Replace(",\"text\":\"要点\"", "");
        PasteNow.Incoming Import(string value) => PasteNow.Read(new MemoryStream(Encoding.UTF8.GetBytes(value)));
        var rich = Import(migration).Entries.Single(e => e.Item.HasFormatting);
        Check(rich.Item.Text == "要点" && TextFormats.Unpack(rich.Attachment!).Rtf == null, "no PasteNow excerpt, recover HTML only");
        var noHtml = migration.Replace(Convert.ToBase64String(Encoding.UTF8.GetBytes("<b>要点</b>")), "");
        Check(Import(noHtml).Entries.Single(e => e.Item.HasFormatting).Item.Text == "hello", "RTF-only PasteNow data");
    }

    private static void CheckNativeTextRecovery(IntPtr owner)
    {
        CheckNativeEmbeddedPictures(owner);
        CheckNativeInline(owner);
        CheckLiveTextAliases(owner);
        uint Id(string format) => SystemClipboard.RegisterClipboardFormat(format);
        uint Put(params (uint Type, byte[] Bytes)[] formats) =>
            SystemClipboard.WriteFormats(owner, formats.ToDictionary(f => f.Type, f => f.Bytes), SystemClipboard.Sequence);
        CaptureResult Read(params Exclusion[] rules) => SystemClipboard.Read(SystemClipboard.Sequence,
            new Preferences { Rules = rules }, IntPtr.Zero);
        var html = FormattedHtml(Article);
        var rtf = RtfDoc(@"\b Note\b0\par \u20013?\u25991?");
        foreach (string type in new[] { "HTML Format", "text/html", "public.html", "text/html; charset=utf-8", "text/html;charset=utf-8" })
        {
            byte[] data = type != "HTML Format" ? Encoding.UTF8.GetBytes(Article + "\0") : html;
            uint stamp = Put((Id(type), data));
            var result = Read();
            var item = result.Entries.Single();
            Check(result.Formats.Contains(type) && !result.Formats.Contains("CF_UNICODETEXT") &&
                item.Item.Text == Prose && item.Item.HasFormatting && TextFormats.Unpack(item.Attachment!).Html!.SequenceEqual(
                    type != "HTML Format" ? TextFormats.Html(Encoding.UTF8.GetBytes(Article))! : html), "native HTML only " + type);
            Check(SystemClipboard.ReadDraft(stamp, true).Styled && !SystemClipboard.ReadDraft(stamp, false).Styled &&
                SystemClipboard.ReadDraft(stamp, false).Text == Prose, "HTML-only edit and paste as plain");
            var textRule = new Exclusion(ExclusionField.Text, Comparison.Contains, "山色 & 湖畔");
            var formatRule = new Exclusion(ExclusionField.Format, Comparison.Exact, type);
            Check(Read(textRule).Match == textRule.Id && Read(formatRule).Match == formatRule.Id, "native recovered rule checks");
            Check(SystemClipboard.Sequence == stamp && !Clipboard.ContainsText(), "inspecting rich-only data never changes clipboard");
            SystemClipboard.Write(owner, item, stamp);
            Check(Clipboard.GetText() == Prose && Clipboard.ContainsData(DataFormats.Html), "normal paste advertises both values");
            SystemClipboard.Write(owner, item, SystemClipboard.Sequence, true);
            Check(Clipboard.GetText() == Prose && !Clipboard.ContainsData(DataFormats.Html), "plain paste contains only extracted text");
        }
        foreach (string type in new[] { "Rich Text Format", "text/rtf", "application/rtf", "public.rtf" })
        {
            var stamp = Put((Id(type), rtf));
            var item = Read().Entries.Single();
            Check(item.Item.Text == "Note\r\n中文" && TextFormats.Unpack(item.Attachment!).Rtf!.SequenceEqual(rtf) &&
                SystemClipboard.ReadDraft(stamp, true).Styled, "native RTF without Unicode " + type);
        }
        foreach (string type in new[] { "UTF8_STRING", "text/plain" })
        {
            Put((Id(type), Encoding.UTF8.GetBytes("\uFEFFplain 猫 🐱\0")), (Id("HTML Format"), html));
            Check(Read().Entries.Single().Item.Text == "plain 猫 🐱", "explicit UTF-8 is authoritative");
            foreach (byte[] data in new byte[][] { [0], [255, 0], [97, 0, 98] })
            {
                Put((Id(type), data), (Id("HTML Format"), html));
                Check(Read().Entries.Length == 0, "no recovery from hidden alternatives when UTF8 is empty or damaged");
            }
        }
        Put((13, [0, 0]), (Id("HTML Format"), html));
        Check(Read().Entries.Length == 0, "respect explicit empty native plain text");
        Put((Id("PNG"), Pixels()), (Id("HTML Format"), html));
        Check(Read().Entries.Single().Item.Kind == Kind.Image, "HTML does not replace a copied picture");
        Put((Id("CanIncludeInClipboardHistory"), new byte[4]), (Id("HTML Format"), html));
        Check(Read().Entries.Length == 0, "history privacy marker applies to rich-only representations");
        Put((Id("HTML Format"), FormattedHtml("<a href='https://example.org/private'>公示</a>")));
        var address = new Exclusion(ExclusionField.Text, Comparison.Contains, "example.org/private");
        Check(Read(address).Match == address.Id, "recovered bookmark target filtered");
    }
}
