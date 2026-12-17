using System;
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
    private static string ImgTag(byte[] bytes, string type = "png") =>
        $"<img alt=\"晨昏\" data-role='test' src=\"data:image/{type};base64,{Convert.ToBase64String(bytes)}\">";

    private static string RtfImage(byte[] bytes, string type = "png") =>
        "{\\pict\\" + type + "blip\\picw3\\pich2\\picwgoal45\\pichgoal30\r\n" +
        BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant() + "\r\n}";

    private static void CheckEmbeddedPictures()
    {
        var a = AlphaSample();
        var b = Pixels();
        var jpeg = EncodedRaster(RasterKind.Jpeg, 6);
        string markup = "<div>" + ImgTag(a) + " <br>" + ImgTag(jpeg, "jpeg") + "\r\n" + ImgTag(a) + "</div>";
        var html = FormattedHtml(markup);
        var rich = RtfDoc(RtfImage(a) + @"\par " + RtfImage(jpeg, "jpeg") + @"\line " + RtfImage(a));
        foreach (var pair in new (byte[]? Html, byte[]? Rich)[] { (html, rich), (html, null), (null, rich) })
        {
            var pictures = StyledText.PicturesOnly(pair.Html, pair.Rich);
            var entry = pictures?.ToEntry("writer");
            Check(entry?.Item.ImageCount == 3 && entry.Item.Source == "writer" &&
                a.SequenceEqual(entry.PictureBytes(0)) && a.SequenceEqual(entry.PictureBytes(2)) &&
                Pictures.Dimensions(entry.PictureBytes(1)) == (1, 2), "inline alpha, repeated images and JPEG orientation");
        }
        var tags = new DataObject();
        tags.SetData(DataFormats.Html, new MemoryStream(html), false);
        tags.SetData(DataFormats.Rtf, new MemoryStream(rich), false);
        var drop = SystemClipboard.ImportDrop((ComData)tags, "browser", new());
        var size = drop.Size;
        Check(drop.Filter(new()).Entries.Single().Item.ImageCount == 3 && drop.Size == size &&
            size >= html.Length + rich.Length, "OLE copies raw bytes once and defers decoding");
        var imageRule = PasteNowCondition.Presets().Single(rule => rule.Pattern == "public.image");
        foreach (var rule in new[] { imageRule, RuleSuggestion.Images(), new Exclusion(ExclusionField.Format, Comparison.Exact, "HTML Format"),
            new Exclusion(ExclusionField.Format, Comparison.Exact, "image/jpeg") })
        {
            var rejected = drop.Filter(new() { Rules = [rule] });
            Check(rejected.Match == rule.Id && rejected.Entries.Length == 0 && !rejected.Formats.Contains("image/jpeg"),
                "image and container exclusions without fictitious provider formats");
        }
        Check(drop.Filter(new() { Images = false }).Entries.Length == 0, "images disabled during queued OLE drop");
        tags.SetData(DataFormats.UnicodeText, new MemoryStream([0, 0]), false);
        Check(SystemClipboard.ImportDrop((ComData)tags, "browser", new()).Filter(new()).Entries.Single().Item.ImageCount == 3,
            "empty native plain alternative to OLE pictures");

        var hidden = ImgTag(b).Replace("<img ", "<img hidden ");
        var page = StyledText.PicturesOnly(FormattedHtml($"<script>{ImgTag(b)}</script>{hidden}<!--{ImgTag(b)}-->{ImgTag(a)}"), null);
        Check(page?.ToEntry("chrome") is Entry first && first.Item.ImageCount == 1 && first.Image!.SequenceEqual(a),
            "only visible inline images without markup, comments or hidden data");
        Check(StyledText.PicturesOnly(null, RtfDoc(@"{\v " + RtfImage(a) + "}" + RtfImage(b)))?.ToEntry("app") is Entry only &&
            only.Image!.SequenceEqual(b), "ignore hidden RTF pictures");
        string marker = ImgTag(a);
        foreach (var bad in new[] { "<img src='https://example.invalid/not-loaded'>", "<img src='file:///not-read.png'>",
            "<img src='cid:attachment'>", "<img>", "<img src=x srcset='y'>", "<img src='data:image/png;base64,=='>",
            ImgTag(b, "jpeg"), ImgTag(a.Take(a.Length - 1).ToArray()), "<div>标题</div>", "原文", "<br><object>",
            marker.Replace("data-role=", "src="), marker.Replace("<img", "<img srcset='x'"), "<picture>" + marker + "</picture>",
            "<iframe></iframe>", "<svg><rect/></svg>", "<object></object>", string.Concat(Enumerable.Repeat(marker, 64)) })
            Check(StyledText.PicturesOnly(FormattedHtml(marker + bad), null) == null, "no partial group after unsupported markup");
        foreach (var bad in new[] { RtfImage(b, "jpeg"), RtfImage(b, "emf"), RtfImage(b).Replace("30\r\n", "30\r\n0"),
            @"{\pict\pngblip\bin3 aaa}", @"{\pict\pngblip xx}", @"{\object unsafe}", "正文", @"\pict " })
            Check(StyledText.PicturesOnly(null, RtfDoc(RtfImage(a) + bad)) == null, "invalid RTF group rejected atomically");
        Check(StyledText.PicturesOnly(FormattedHtml(string.Concat(Enumerable.Repeat(marker, 64))), null)?.Count == 64,
            "exact picture count limit");
        var counted = StyledText.PicturesOnly(html, null)!;
        long total = 0;
        Check(counted.ToEntry("app", pixels => total += pixels) != null && total == 14,
            "charge every picture against migration pixel budget");
        Fails<OperationCanceledException>(() => counted.ToEntry("app", null, new(true)), "cancel before first decode");
        var article = new CaptureInput("browser", ["text/html"])
        {
            Alternative = new AlternativeText(null, Encoding.UTF8.GetBytes("文字" + marker), true, null, true)
        };
        Check(article.Filter(new()).Entries.Single().Item is { Text: "文字", HasFormatting: true }, "mixed selection retains searchable text");
        var blank = new CaptureInput("browser", ["text/html", "text/plain"])
        {
            Alternative = new AlternativeText([0, 65], html, false, null, true)
        };
        Check(blank.Filter(new()).Entries.Length == 0, "malformed plain alternative is not blank");
        var source = ImageGroup.Create([b, a, b], "test");
        var document = PictureDocument.Create([source.Item], _ => source, default);
        foreach (var item in new[] { StyledText.PicturesOnly(document.Html, null), StyledText.PicturesOnly(null, document.Rtf) })
            Check(item?.ToEntry("test")?.Item.Digest == source.Item.Digest, "round-trip generated rich picture document");

        foreach (var format in new[] { ("public.html", Encoding.UTF8.GetBytes(markup)), ("public.rtf", rich) })
        {
            string json = "{\"lists\":[],\"applications\":[],\"excludeRules\":[],\"items\":[{\"timestamp\":12,\"checksum\":\"photos\",\"baseUniformType\":\"" + format.Item1 +
                "\",\"pasteItemDataStructArray\":[{\"type\":\"" + format.Item1 + "\",\"data\":\"" +
                Convert.ToBase64String(format.Item2) + "\"}]}]}";
            var imported = PasteNow.Read(new MemoryStream(Encoding.UTF8.GetBytes(json)));
            Check(imported.Entries.Single().Item.ImageCount == 3, "PasteNow " + format.Item1 + " image-only document");
        }
    }

    private static void CheckNativeEmbeddedPictures(IntPtr owner)
    {
        uint Id(string format) => SystemClipboard.RegisterClipboardFormat(format);
        uint Put(params (uint Type, byte[] Bytes)[] formats) =>
            SystemClipboard.WriteFormats(owner, formats.ToDictionary(f => f.Type, f => f.Bytes), SystemClipboard.Sequence);
        CaptureResult Read(Preferences? prefs = null) => SystemClipboard.Read(SystemClipboard.Sequence, prefs ?? new(), IntPtr.Zero);
        var a = AlphaSample();
        var b = Pixels();
        string markup = ImgTag(a) + "<br>" + ImgTag(b);
        var html = FormattedHtml(markup);
        var rtf = RtfDoc(RtfImage(a) + @"\line " + RtfImage(b));
        var digest = ImageGroup.Create([a, b], "test").Item.Digest;
        foreach (string type in new[] { "HTML Format", "text/html", "Rich Text Format", "text/rtf", "application/rtf" })
        {
            var content = type switch { "HTML Format" => html, "text/html" => Encoding.UTF8.GetBytes(markup + "\0"), _ => rtf };
            uint seq = Put((Id(type), content));
            Check(Read().Entries.Single().Item.Digest == digest && SystemClipboard.Sequence == seq, "native image-only " + type);
            Check(Read(new() { Images = false }).Entries.Length == 0, "native image switch " + type);
            var rule = new Exclusion(ExclusionField.Format, Comparison.Exact, "PNG");
            Check(Read(new() { Rules = [rule] }).Match == rule.Id, "derived PNG exclusion " + type);
            Put((13, Encoding.Unicode.GetBytes(" \r\n\0")), (Id(type), content));
            Check(Read().Entries.Single().Item.Digest == digest, "empty companion " + type);
        }
        Put((Id("text/plain"), [0]), (Id("HTML Format"), html));
        Check(Read().Entries.Single().Item.Digest == digest, "blank UTF-8 with pure pictures");
        Put((13, [0, 0]), (Id("HTML Format"), FormattedHtml("secret" + markup)));
        Check(Read().Entries.Length == 0, "never expose mixed data through blank companion");
        Put((13, [0, 0, 65, 0, 0, 0, 0, 0]), (Id("HTML Format"), html));
        Check(Read().Entries.Length == 0, "malformed native companion blocks capture");
        Put((13, Encoding.Unicode.GetBytes("文字\0")), (Id("HTML Format"), html));
        Check(Read().Entries.Single().Item.Text == "文字", "nonempty text wins over images");
        string pair = ImgTag(a).Replace("晨昏", "晨曦 &amp; 天空") + " " + ImgTag(b).Replace("晨昏", "夕阳 🌇");
        string labels = "晨曦 & 天空  夕阳 🌇";
        Put((13, Encoding.Unicode.GetBytes(labels + "\0")), (Id("HTML Format"), FormattedHtml(pair)));
        var browser = Read().Entries.Single().Item;
        Check(browser.Digest == digest && browser.Title == "晨曦 & 天空 夕阳 🌇", "Chrome uses image alt text as the plain selection");
        var exclude = new Exclusion(ExclusionField.Text, Comparison.Contains, "天空");
        Check(Read(new() { Rules = [exclude] }).Match == exclude.Id && Read(new() { Images = false }).Entries.Length == 0,
            "image recording and text exclusions still apply to alt text");
        foreach (string extra in new[] { "x" + labels, labels + "x", "晨曦 & 天空", "晨曦 & 天空 其他 夕阳 🌇", "夕阳 🌇 晨曦 & 天空" })
        {
            Put((13, Encoding.Unicode.GetBytes(extra + "\0")), (Id("HTML Format"), FormattedHtml(pair)));
            Check(Read().Entries.Single().Item.Text == extra, "image captions do not consume partial or extra plain text");
        }
        Put((13, Encoding.Unicode.GetBytes(labels + "\0")), (Id("HTML Format"), FormattedHtml(pair + "正文")));
        Check(Read().Entries.Single().Item.Text == labels, "visible body precludes image-only selection");
        Put((Id("PNG"), b), (Id("HTML Format"), html));
        Check(Read().Entries.Single().Item.ImageCount == 1, "native bitmap takes precedence");
        Put((Id("CanIncludeInClipboardHistory"), new byte[4]), (Id("HTML Format"), html));
        Check(Read().Entries.Length == 0, "no opt-out bypass for embedded pictures");
    }
}
