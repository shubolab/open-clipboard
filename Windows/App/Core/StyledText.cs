using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace OpenClipboard.Core;

// The editor only handles literal text and a finite set of inline attributes.
// Neither an external font URI nor a markup node can reach a FlowDocument.
internal enum TypefaceKind { Default, Serif, Mono, Song, Kai, Arial, Times, YaHei }

internal struct LetterStyle : IEquatable<LetterStyle>
{
    internal bool Bold, Italic, Underline, Strike;
    internal TypefaceKind Face;
    internal int HalfPoints;
    internal int? Ink, Paper;

    public bool Equals(LetterStyle other) =>
        Bold == other.Bold && Italic == other.Italic && Underline == other.Underline && Strike == other.Strike &&
        Face == other.Face && HalfPoints == other.HalfPoints && Ink == other.Ink && Paper == other.Paper;

    internal static string Font(TypefaceKind face) => face switch
    {
        TypefaceKind.Serif => "Georgia", TypefaceKind.Mono => "Consolas", TypefaceKind.Song => "SimSun",
        TypefaceKind.Kai => "KaiTi", TypefaceKind.Arial => "Arial", TypefaceKind.Times => "Times New Roman",
        TypefaceKind.YaHei => "Microsoft YaHei", _ => "Segoe UI"
    };

    // Keep Windows display fallbacks out of the transferable HTML/RTF.
    // Framework 4.8 misses newer Unicode symbols in its default fallback map.
    internal static string DisplayFont(TypefaceKind face) => Font(face) + ", Microsoft YaHei UI, Segoe UI Emoji";
    internal static TypefaceKind DisplayFace(string source) => Family(source.Split(',')[0]);

    internal static TypefaceKind Family(string font) => font.Trim(' ', '\t', '\r', '\n', '\'', '"').ToLowerInvariant() switch
    {
        "georgia" or "serif" => TypefaceKind.Serif,
        "courier new" or "consolas" or "courier" or "menlo" or "monaco" or "monospace" or "cascadia code" or "sfmono-regular" => TypefaceKind.Mono,
        "times" or "times new roman" => TypefaceKind.Times,
        "simsun" or "宋体" or "songti sc" => TypefaceKind.Song, "kaiti" or "楷体" or "kaiti sc" => TypefaceKind.Kai,
        "arial" or "helvetica" or "helvetica neue" => TypefaceKind.Arial,
        "microsoft yahei" or "微软雅黑" => TypefaceKind.YaHei, _ => TypefaceKind.Default
    };

    internal static int ClampSize(int halfPoints) => Math.Max(16, Math.Min(192, halfPoints));
}

internal sealed partial class StyledText
{
    internal const int MaxPieces = 4096;
    internal string Text { get; }
    internal IReadOnlyList<(string Text, LetterStyle Style)> Pieces { get; }
    internal bool Styled => Pieces.Any(p => !p.Style.Equals(default));

    private StyledText(string text, (string, LetterStyle)[] pieces) => (Text, Pieces) = (text, pieces);
    internal static StyledText Plain(string text) => new(text, text.Length == 0 ? [] : [(text, default)]);

    internal bool SameAs(StyledText other) => Text == other.Text && Pieces.Count == other.Pieces.Count &&
        Pieces.Zip(other.Pieces, (a, b) => a.Text == b.Text && a.Style.Equals(b.Style)).All(same => same);

    internal StyledText Slice(int start, int length)
    {
        if (start < 0 || length < 0 || length > Text.Length - start) throw new ArgumentOutOfRangeException();
        var result = new Builder();
        foreach (var (part, style) in Pieces)
        {
            if (length == 0) break;
            if (start >= part.Length) { start -= part.Length; continue; }
            int take = Math.Min(length, part.Length - start);
            result.Add(part.Substring(start, take), style);
            length -= take;
            start = 0;
        }
        return result.Build();
    }

    // Replace against the original string once. A match may cross several
    // runs. Its first character supplies the style for the replacement.
    internal (StyledText Value, int Count) ReplaceAll(string find, string replacement)
    {
        if (find.Length == 0 || find == replacement) return (this, 0);
        var output = new Builder();
        int pos = 0, run = 0, start = 0, hits = 0;
        void Advance(int end, bool include)
        {
            while (pos < end)
            {
                var piece = Pieces[run];
                int next = Math.Min(end, start + piece.Text.Length);
                if (include) output.Add(piece.Text.Substring(pos - start, next - pos), piece.Style);
                pos = next;
                if (pos == start + piece.Text.Length) { run++; start = pos; }
            }
        }
        while (pos < Text.Length)
        {
            int index = Text.IndexOf(find, pos, StringComparison.Ordinal);
            if (index < 0) break;
            Advance(index, true);
            output.Add(replacement, Pieces[run].Style);
            ++hits;
            Advance(index + find.Length, false);
        }
        if (hits == 0) return (this, 0);
        Advance(Text.Length, true);
        return (output.Build(), hits);
    }

    internal StyledText WindowsLines()
    {
        var result = new Builder();
        bool carriage = false;
        foreach (var (part, style) in Pieces)
        {
            foreach (char c in part)
            {
                if (c == '\n' && carriage) { carriage = false; continue; }
                carriage = c == '\r';
                if (c is '\r' or '\n') result.Add("\r\n", style);
                else result.Add(c, style);
            }
        }
        return result.Build();
    }

    // Keep the clipboard's Unicode text authoritative, including tabs, spaces,
    // emoji, CRLF and blank lines. A markup mismatch never supplies extra text.
    internal static StyledText Read(Entry entry)
    {
        var text = entry.Item.Text;
        if (!entry.Item.HasFormatting || entry.Attachment == null) return Plain(text);
        var (html, rtf) = TextFormats.Unpack(entry.Attachment);
        if (TextFormats.Fragment(html) is byte[] fragment)
        {
            try
            {
                var value = ParseHtml(new UTF8Encoding(false, true).GetString(fragment)).Align(text);
                if (value.Styled) return value;
            }
            catch (Exception e) when (e is ArgumentException or InvalidDataException) { }
        }
        if (rtf != null)
        {
            try { return ParseRtf(rtf).Align(text); }
            catch (Exception e) when (e is ArgumentException or InvalidDataException) { }
        }
        return Plain(text);
    }

    private StyledText Align(string source, Func<int, int, int>? anchor = null)
    {
        if (anchor == null && Text == source) return this;
        var output = new Builder();
        int index = 0, raw = 0;
        void Mark()
        {
            int after = anchor!(raw++, index);
            if (after == index) return;
            output.Add(source.Substring(index, after - index));
            index = after;
        }
        foreach (var (part, style) in Pieces)
        {
            foreach (char c in part)
            {
                if (anchor != null) Mark();
                if (char.IsWhiteSpace(c))
                {
                    if (index < source.Length && char.IsWhiteSpace(source[index])) output.Add(source[index++], style);
                    continue;
                }
                while (index < source.Length && char.IsWhiteSpace(source[index])) output.Add(source[index++], default);
                if (index >= source.Length || c != source[index++]) throw new InvalidDataException();
                output.Add(c, style);
            }
        }
        if (anchor != null) Mark();
        while (index < source.Length && char.IsWhiteSpace(source[index])) output.Add(source[index++], default);
        if (index != source.Length) throw new InvalidDataException();
        return output.Build();
    }

    internal sealed class Builder
    {
        private readonly StringBuilder text = new();
        internal int Length => text.Length;
        private readonly List<(string, LetterStyle)> pieces = [];
        private LetterStyle previous;
        private int offset;

        internal void Add(string value, LetterStyle style = default)
        {
            if (value.Length == 0) return;
            Prepare(value.Length, style);
            text.Append(value);
        }

        internal void Add(char c, LetterStyle style)
        {
            Prepare(1, style);
            text.Append(c);
        }

        internal void Add(StyledText other)
        {
            foreach (var (part, style) in other.Pieces) Add(part, style);
        }

        private void Prepare(int count, LetterStyle style)
        {
            if (count > Clip.MaxText - text.Length) throw new InvalidDataException(Words.LongText);
            if (previous.Equals(style)) return;
            Flush();
            previous = style;
        }

        private void Flush()
        {
            if (text.Length <= offset) return;
            if (pieces.Count >= MaxPieces) throw new InvalidDataException(Words.TooManyStyles);
            pieces.Add((text.ToString(offset, text.Length - offset), previous));
            offset = text.Length;
        }

        internal StyledText Build()
        {
            Flush();
            return new(text.ToString(), pieces.ToArray());
        }
    }

    internal Entry Encode(string source)
    {
        if (!Styled) return new Entry(Clip.FromText(Text, source));
        var html = TextFormats.Html(Encoding.UTF8.GetBytes(RenderHtml()));
        if (html == null) throw new InvalidDataException(Words.LargeRich);
        byte[]? rtf = RenderRtf() is string data ? Encoding.ASCII.GetBytes(data) : null;
        if (rtf != null && rtf.Length + html.Length > TextFormats.Limit) rtf = null;
        return Entry.FromText(Text, source, html, rtf);
    }

    // Empty runs exist only in this temporary layout. Record their positions
    // outside the markup, so no text from a copied page can act as a marker.
    internal static (string Html, string Rtf) RenderDocument(IReadOnlyList<StyledText?> blocks,
        List<int> htmlImages, List<int> rtfImages, bool separate = true)
    {
        var runs = new List<(string, LetterStyle)>();
        foreach (var block in blocks)
        {
            if (separate && runs.Count > 0) runs.Add(("\r\n", default));
            if (block == null) runs.Add(("", default));
            else runs.AddRange(block.Pieces);
            if (runs.Count > MaxPieces) throw new InvalidDataException(Words.StyleCount);
        }
        var layout = new StyledText("", runs.ToArray());
        string html = layout.RenderHtml(htmlImages);
        if (Encoding.UTF8.GetByteCount(html) > TextFormats.Limit || layout.RenderRtf(rtfImages) is not string rtf)
            throw new InvalidDataException(Words.LargeStyles);
        return (html, rtf);
    }

    private string RenderHtml(List<int>? images = null)
    {
        var html = new StringBuilder("<span style=\"white-space:pre-wrap\">");
        foreach (var (part, style) in Pieces)
        {
            if (part.Length == 0 && images != null) { images.Add(html.Length); continue; }
            bool span = !style.Equals(default);
            if (span)
            {
                html.Append("<span style=\"");
                if (style.Bold) html.Append("font-weight:bold;");
                if (style.Italic) html.Append("font-style:italic;");
                if (style.Underline || style.Strike)
                    html.Append("text-decoration:").Append(style.Underline ? "underline" : "")
                        .Append(style.Strike ? " line-through" : "").Append(';');
                if (style.Face != TypefaceKind.Default) html.Append("font-family:'").Append(LetterStyle.Font(style.Face)).Append("';");
                if (style.HalfPoints != 0) html.Append("font-size:").Append((style.HalfPoints / 2.0).ToString(CultureInfo.InvariantCulture)).Append("pt;");
                if (style.Ink is int ink) html.Append("color:#").Append(ink.ToString("X6")).Append(';');
                if (style.Paper is int paper) html.Append("background-color:#").Append(paper.ToString("X6")).Append(';');
                html.Append("\">");
            }
            html.Append(part.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
                .Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "<br>"));
            if (span) html.Append("</span>");
            if (html.Length > TextFormats.Limit) break;
        }
        return html.Append("</span>").ToString();
    }

    private string? RenderRtf(List<int>? images = null)
    {
        var colors = Pieces.SelectMany(p => new[] { p.Style.Ink, p.Style.Paper }).Where(c => c.HasValue)
            .Select(c => c!.Value).Distinct().Select((c, i) => (c, id: i + 1)).ToDictionary(p => p.c, p => p.id);
        if (colors.Count > 512) return null;
        var doc = new StringBuilder(@"{\rtf1\ansi\ansicpg1252\deff0\uc1{\fonttbl");
        foreach (TypefaceKind face in Enum.GetValues(typeof(TypefaceKind)))
            doc.Append(@"{\f").Append((int)face).Append(@"\fnil ").Append(LetterStyle.Font(face)).Append(";}");
        doc.Append(@"}{\colortbl;");
        foreach (var color in colors.OrderBy(p => p.Value).Select(p => p.Key))
            doc.Append(@"\red").Append(color >> 16).Append(@"\green").Append(color >> 8 & 255).Append(@"\blue").Append(color & 255).Append(';');
        doc.Append('}');
        foreach (var (part, style) in Pieces)
        {
            if (part.Length == 0 && images != null) { images.Add(doc.Length); continue; }
            doc.Append(@"{\plain");
            if (style.Bold) doc.Append(@"\b");
            if (style.Italic) doc.Append(@"\i");
            if (style.Underline) doc.Append(@"\ul");
            if (style.Strike) doc.Append(@"\strike");
            if (style.Face != TypefaceKind.Default) doc.Append(@"\f").Append((int)style.Face);
            if (style.HalfPoints != 0) doc.Append(@"\fs").Append(style.HalfPoints);
            if (style.Ink is int ink) doc.Append(@"\cf").Append(colors[ink]);
            if (style.Paper is int paper) doc.Append(@"\highlight").Append(colors[paper]);
            doc.Append(' ');
            foreach (char c in part.Replace("\r\n", "\n"))
            {
                if (c is '\n' or '\r') doc.Append(@"\line ");
                else if (c == '\t') doc.Append(@"\tab ");
                else if (c is '\\' or '{' or '}') doc.Append('\\').Append(c);
                else if (c is >= ' ' and <= '~') doc.Append(c);
                else doc.Append(@"\u").Append(unchecked((short)c).ToString(CultureInfo.InvariantCulture)).Append('?');
                if (doc.Length >= TextFormats.Limit) return null;
            }
            doc.Append('}');
        }
        return doc.Append("}\0").ToString();
    }
}
