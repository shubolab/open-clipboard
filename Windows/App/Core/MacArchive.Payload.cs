using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml;

namespace OpenClipboard.Core;

internal static partial class MacArchive
{
    // A bare paragraph pasted into the middle of a contenteditable selection
    // can leave a trailing <br> in Chromium, despite looking like one line.
    // Only unwrap one unstyled block with inline children and a matching
    // plain representation. Preserve the exact bytes of its contents.
    internal static byte[] InlineFragment(byte[] fragment, string? plain)
    {
        if (string.IsNullOrEmpty(plain) || plain!.IndexOfAny(['\r', '\n']) >= 0 ||
            fragment.Length is < 8 or > TextFormats.Limit) return fragment;
        try
        {
            const StringComparison cmp = StringComparison.OrdinalIgnoreCase;
            var utf8 = new UTF8Encoding(false, true);
            string html = utf8.GetString(fragment).Trim();
            int tag = html.StartsWith("<p>", cmp) && html.EndsWith("</p>", cmp) ? 3 :
                html.StartsWith("<div>", cmp) && html.EndsWith("</div>", cmp) ? 5 : 0;
            if (tag == 0 || html.Length <= 2 * tag + 1) return fragment;
            using var reader = XmlReader.Create(new StringReader(html), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = TextFormats.Limit
            });
            int offset = 0, nodes = 0;
            while (reader.Read())
            {
                if (reader.Depth > 32 || ++nodes > 65536) return fragment;
                if (reader.NodeType == XmlNodeType.Element)
                {
                    if (reader.Depth > 0 && reader.Name.ToLowerInvariant() is not ("a" or "span" or "b" or
                        "strong" or "i" or "em" or "u" or "s" or "strike" or "del" or "code" or "font" or
                        "small" or "mark" or "sup" or "sub")) return fragment;
                }
                else if (reader.NodeType is XmlNodeType.Text or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)
                {
                    string value = reader.Value;
                    if (offset + value.Length > plain.Length ||
                        string.CompareOrdinal(plain, offset, value, 0, value.Length) != 0) return fragment;
                    offset += value.Length;
                }
                else if (reader.NodeType != XmlNodeType.EndElement) return fragment;
            }
            return offset == plain.Length ? utf8.GetBytes(html.Substring(tag, html.Length - 2 * tag - 1)) : fragment;
        }
        catch (Exception e) when (e is XmlException or DecoderFallbackException) { return fragment; }
    }

    private static Entry? ConvertPayload(byte[] bytes, string kind, string source, PasteNow.ImageBudget budget,
        CancellationToken token, ILookup<string, string> legacy, out bool fallback)
    {
        fallback = false;
        var items = PropertyList.ClipboardItems(bytes, token);
        // Inspect every item before converting any image or recovering text.
        if (items.Any(item => item.Keys.Any(PrivacyMarkers.BlocksImport))) return null;
        var entries = new List<Entry>();
        long total = 0;
        foreach (var formats in items)
        {
            token.ThrowIfCancellationRequested();
            // ClipKind applies to the whole capture. It cannot describe
            // every pasteboard item in an image / text / image selection.
            bool formatted = formats.ContainsKey("public.html") || formats.ContainsKey("public.rtf");
            bool textSelection = kind is "text" or "richText" && (formatted ||
                formats.Keys.Any(PasteNow.IsImageType) && PasteNow.ReadPlain(formats) != null);
            string primary = kind switch
            {
                "file" => "public.file-url",
                "image" when items.Length == 1 || formats.Keys.Any(PasteNow.IsImageType) => "public.image",
                "link" => "public.url",
                "richText" when formatted || items.Length == 1 => "public.rtf",
                "color" => "public.color",
                _ when !textSelection && formats.ContainsKey(PdfData.Apple) => PdfData.Apple,
                _ when formats.ContainsKey("public.url") => "public.url",
                _ => "public.text"
            };
            // Only a real representation may supply the text. Search excerpts
            // in a Swift archive may be incomplete or contain unrelated metadata.
            if (formats.TryGetValue("public.html", out var html))
                formats["public.html"] = InlineFragment(html, PasteNow.ReadPlain(formats));
            var entry = PasteNow.ConvertFormats(formats, primary, null, source, budget, token, out bool plain, textSelection);
            if (entry == null) return null;
            fallback |= plain;
            if (items.Length == 1) return entry;
            total += entry.Item.HistoryBytes;
            if (total > PropertyList.ArchiveLimit) return null;
            entries.Add(entry);
        }
        // Preserve a multi-object selection as a unit or skip it in full.
        if (entries.All(e => e.Item.Kind == Kind.Image && !e.Item.Vector))
            return ImageGroup.Create(entries.SelectMany(e => Enumerable.Range(0, e.Item.ImageCount)
                .Select(e.PictureBytes)), source, token);
        if (!entries.All(e => e.Item.Editable || e.Item.Kind == Kind.Image && !e.Item.Vector)) return null;
        if (entries.All(e => e.Item.Kind == Kind.Link))
        {
            var links = entries.SelectMany(e => e.Item.Bookmarks.Length > 0
                ? e.Item.Bookmarks : BrowserLinks.TryLink(e.Item.Text, "") is Bookmark b ? [b] : Array.Empty<Bookmark>()).ToArray();
            if (links.Length == entries.Sum(e => Math.Max(1, e.Item.Bookmarks.Length)) &&
                BrowserLinks.Imported(links, source, null, null, null) is Entry linked) return linked;
        }
        if (entries.Any(e => e.Item.Kind == Kind.Image || e.Item.HasFormatting))
        {
            var batch = new InlineBatch();
            foreach (var entry in entries)
            {
                token.ThrowIfCancellationRequested();
                var part = entry.Item.Kind == Kind.Image ? InlineDocument.FromPictures(entry, token) :
                    StyledText.ReadInline(entry, token, budget.Count);
                if (part.OmittedImages) return null;
                if (entry.Item.HasFormatting && part.Count == 0 && !part.Value.Styled) fallback = true;
                // Document limits skip this clip. The global archive pixel
                // budget above must still stop an expensive import entirely.
                try { batch.Append(part, false, token); }
                catch (InvalidOperationException) { return null; }
            }
            try { return EncodeSelection(batch.Build().Symbols(), source, legacy, token); }
            catch (InvalidOperationException) { return null; }
        }
        return new Entry(Clip.FromPlainText(string.Join("\r\n", entries.Select(e => e.Item.Text)), source));
    }

    // A synthesized alt is part of the plaintext and the CF_HTML bytes.
    // Keep both stable across UI languages. Match 0.86 imports against
    // their complete digest, never just matching dimensions or captions.
    private static Entry EncodeSelection(InlineDocument document, string source, ILookup<string, string> legacy,
        CancellationToken token)
    {
        if (document.Images.All(image => image.UsableAlt)) return document.Encode(source);
        InlineDocument Labeled(string marker) => new(document.Value, document.Images.Select(p => p.UsableAlt ? p :
            new InlinePicture(p.Start, p.Length, string.Format(System.Globalization.CultureInfo.InvariantCulture,
                marker, p.Width, p.Height), p.Png, p.Width, p.Height)).ToArray());
        if (legacy.Count > 0)
        {
            foreach (string marker in new[] { "[图片 {0} × {1}]", "[Image {0} × {1}]" })
            {
                token.ThrowIfCancellationRequested();
                var candidate = Labeled(marker);
                var text = new StringBuilder();
                int previous = 0;
                foreach (var picture in candidate.Images)
                {
                    text.Append(candidate.Value.Text, previous, picture.Start - previous).Append(picture.Alt);
                    previous = picture.Start + picture.Length;
                }
                text.Append(candidate.Value.Text, previous, candidate.Value.Text.Length - previous);
                string plain = text.ToString();
                if (!legacy.Contains(plain)) continue;
                var encoded = candidate.Encode(source);
                if (legacy[plain].Contains(encoded.Item.Digest)) return encoded;
            }
        }
        return Labeled("[{0} × {1} px]").Encode(source);
    }

    private static PasteNowFields? MatchFields(Database.Statement row, Clip item, string kind)
    {
        string primary = row.String(9, 512, true);
        string secondary = row.String(10, 512, true);
        string? text = PasteNowFields.Body(item);
        if (!row.Missing(11))
        {
            text = row.Integer(11) switch
            {
                0 => null,
                1 or 3 => row.String(12, Clip.MaxText * 4),
                _ => throw Bad()
            };
        }
        if (kind == "file" && primary == "public.text" && row.Missing(11))
        {
            // Native Finder lists may be indexed by their fallback text.
            // Keep that match as well as file counts and the first suffix.
            if (secondary == "") secondary = primary;
            primary = "public.file-url";
        }
        if (primary == "" && kind == "file") primary = "public.file-url";
        if (primary == "" && text == PasteNowFields.Body(item)) return null;
        if (primary == "") primary = PasteNowFields.Types(item).Primary;
        if (primary == "public.file-url" && text != null && row.Missing(11))
        {
            int line = text.IndexOfAny(['\r','\n']);
            if (line > 0) text = text.Substring(0, line);
        }
        return PasteNowFields.Import(item, primary, secondary == "" ? null : secondary, text);
    }
}
