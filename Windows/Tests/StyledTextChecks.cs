using System;
using System.IO;
using System.Linq;
using System.Text;
using OpenClipboard.Core;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckStyledText(string path)
    {
        StyledText Html(string text, string fragment) => StyledText.Read(Entry.FromText(text, "Chrome", FormattedHtml(fragment), null));
        StyledText Rtf(string text, string raw) => StyledText.Read(Entry.FromText(text, "Writer", null, Encoding.ASCII.GetBytes(raw)));
        const string html = "<script>fetch('about:blank')</script><img src='file://server/image.png'><style>.xx{}</style>" +
            "<b>标题</b><span style=\"font-family:'Georgia',serif;color:rgb(90, 59, 204);font-size:18px; background-color:#abc\"><i>示例🌿</i></span>" +
            "<br><br><u>&lt;网页&gt; &amp; &#x1F33F;</u> <del>结束</del>";
        var styled = Html("标题 示例🌿\r\n\r\n<网页> & 🌿 结束", html);
        Check(styled.Pieces[0].Style.Bold && styled.Pieces[0].Text == "标题", "markup cannot inject scripts or external images");
        var mark = styled.Pieces.Single(p => p.Style.Italic);
        Check(mark.Text == "示例🌿" && mark.Style.Ink == 0x5A3BCC && mark.Style.Paper == 0xAABBCC &&
            mark.Style.HalfPoints == 27 && mark.Style.Face == TypefaceKind.Serif, "bounded styled CSS, px, colors, entities and sizes");
        Check(styled.Pieces.Any(p => p.Style.Underline && p.Text == "<网页> & 🌿") && styled.Pieces.Last().Style.Strike,
            "inherited markup and exact visible source");
        Check(!Html("safe", "<b>hidden safe</b>").Styled, "ignore inconsistent html");
        Check(!Html("safe", "<b>safe</b><script>truncated").Styled, "truncated tags fall back");
        Check(!Html("x", string.Concat(Enumerable.Repeat("<b>", 200)) + "x").Styled, "nested markup cap");
        Check(!Html("x", "<div style='background-image:url(file://remote);font-family:url(//invalid);color:expression()'>x</div>").Styled,
            "style vocabulary has no URL, external font or expression channel");
        var literal = Html("x", "<span title='> <' style='font-weight:700;text-decoration:underline line-through'>x</span>");
        Check(literal.Pieces[0].Style.Bold && literal.Pieces[0].Style.Strike && literal.Pieces[0].Style.Underline,
            "quoted attributes do not create tokens");

        const string rich = @"{\rtf1\ansi\ansicpg936{\fonttbl{\f0\fnil Arial;}{\f1\fnil Consolas;}}{\colortbl;\red12\green18\blue36;}" +
            @"{\*\unused should not appear}{\object{\pict garbage}}{\b\'d6\'d0\'ce\'c4}{\f1\cf1\fs30\i\uc1\u23383?}\par \tab {\ul\strike ab}\{\\\}}";
        var rtf = Rtf("中文字\r\n\tab{\\}", rich);
        Check(rtf.Pieces[0].Style.Bold && rtf.Pieces[0].Text == "中文", "RTF group and GBK byte escapes");
        var chinese = rtf.Pieces.Single(p => p.Style.Italic);
        Check(chinese.Text == "字" && chinese.Style.Face == TypefaceKind.Mono && chinese.Style.Ink == 0x0C1224 &&
            chinese.Style.HalfPoints == 30, "RTF font, size, foreground and Unicode escapes");
        Check(rtf.Pieces.Single(p => p.Style.Strike).Style.Underline && rtf.Pieces.Last().Text == "{\\}", "RTF literal braces and slash");
        Check(Rtf("A中C", @"{\rtf1\b A\uc2\u20013\'ab\'cdC}").Styled, "RTF bounded Unicode fallback");
        Check(!Rtf("safe", @"{\rtf1\bin4\b safe}").Styled && !Rtf("safe", @"{\rtf1\b{{ safe}").Styled &&
            !Rtf("safe", @"{\rtf1\b\fs99999999999999999999999 safe}").Styled, "incomplete, binary or unbounded control rejected");

        var both = new StyledText.Builder();
        both.Add("Begin &\r\n ");
        both.Add(styled);
        both.Add("\t \r\n");
        both.Add(rtf);
        both.Add("<img src='file://host/share'>\\{📐}", new LetterStyle { Bold = true, Face = TypefaceKind.YaHei });
        var doc = both.Build();
        var encoded = doc.Encode("Open Clipboard");
        var (htmlBytes, rtfBytes) = TextFormats.Unpack(encoded.Attachment!);
        Check(htmlBytes != null && rtfBytes != null && htmlBytes.Last() == 0 && rtfBytes.Last() == 0, "dual formats and terminators");
        Check(!Encoding.UTF8.GetString(htmlBytes!).Contains("<img") && !Encoding.UTF8.GetString(htmlBytes!).Contains("<script"),
            "literal text is escaped on export");
        Check(doc.SameAs(StyledText.Read(encoded)), "CF_HTML round trip, blank lines, Unicode and all styles");
        Check(doc.SameAs(StyledText.Read(Entry.FromText(doc.Text, "", null, rtfBytes))), "RTF round trip, emoji signed escapes and color table");
        Check(doc.SameAs(StyledText.Read(Entry.FromText(doc.Text, "", FormattedHtml("other"), rtfBytes))), "RTF fallback for inconsistent HTML");
        Check(!StyledText.Plain("unchanged").Encode("source").Item.HasFormatting, "unstyled text remains plain");
        var large = new StyledText.Builder();
        large.Add(new string('大', Clip.MaxText), new LetterStyle { Bold = true });
        var largeResult = large.Build().Encode("test");
        var formats = TextFormats.Unpack(largeResult.Attachment!);
        Check(formats.Html != null && formats.Rtf == null && largeResult.Item.HasFormatting, "HTML preserved if RTF would exceed budget");
        Fails<InvalidDataException>(() => large.Add("!"), "draft length bound");
        var excessive = new StyledText.Builder();
        Fails<InvalidDataException>(() =>
        {
            for (int i = 0; i < 5000; ++i) excessive.Add("x", new LetterStyle { Bold = i % 2 == 0 });
        }, "style transition bound");

        long id;
        using (var history = new History(path))
        {
            var entry = history.Add(Entry.FromText("original", "Chrome", FormattedHtml("<i>original</i>"), null));
            id = entry.Id;
            history.Rename(id, "保留标题");
            history.Pin(id);
            var updated = history.EditText(id, entry.Digest, doc);
            Check(updated.CopiedUtc == entry.CopiedUtc && updated.Pinned && updated.Title == "保留标题" && updated.Source == "Chrome",
                "preserve current metadata under an independent editor");
            Check(StyledText.Read(history.Get(id)).SameAs(doc) && history.EditText(id, updated.Digest, doc) == updated,
                "atomic update and no-op edit");
            Fails<InvalidOperationException>(() => history.EditText(id, entry.Digest, StyledText.Plain("changed")), "prevent stale write");
            history.Add(Text("duplicate"));
            Fails<InvalidOperationException>(() => history.EditText(id, updated.Digest, StyledText.Plain("duplicate")), "reject duplicate");
            Check(history.Get(id).Item.Digest == updated.Digest, "conflict leaves original format intact");
        }
        using var reopened = new History(path);
        Check(StyledText.Read(reopened.Get(id)).SameAs(doc), "encrypted native payload survives restart");
        var converted = reopened.EditText(id, reopened.Get(id).Item.Digest, StyledText.Plain(doc.Text));
        Check(!converted.HasFormatting && reopened.Get(id).Attachment == null && converted.Text == doc.Text, "remove formats explicitly");
        reopened.Delete(id);
        Fails<InvalidOperationException>(() => reopened.EditText(id, converted.Digest, doc), "deleted item stays deleted");
    }
}
