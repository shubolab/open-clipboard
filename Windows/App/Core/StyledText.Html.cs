using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;

namespace OpenClipboard.Core;

internal sealed partial class StyledText
{
    // Read the copied fragment as tokens. No browser, stylesheet, URL, image,
    // XML resolver, document deserializer or event handler is involved.
    private static StyledText ParseHtml(string fragment, BookmarkProbe? bookmarks = null, bool recover = false,
        EmbeddedPictures? pictures = null)
    {
        var output = new Builder();
        var layout = recover ? new HtmlLayout(output) : null;
        var open = new Stack<(string Tag, LetterStyle Style, bool Hidden, bool Preserve)>();
        bool hidden = false, preserve = false;
        LetterStyle style = default;
        int cursor = 0, count = 0;
        while (cursor < fragment.Length)
        {
            int start = fragment.IndexOf('<', cursor);
            if (start == -1) start = fragment.Length;
            if (!hidden && start > cursor)
            {
                if (layout != null) layout.Preserve = preserve;
                Literal(output, fragment.Substring(cursor, start - cursor), style, layout);
            }
            if (start == fragment.Length) break;
            if (++count > 65536) throw new InvalidDataException();
            if (string.CompareOrdinal(fragment, start, "<!--", 0, 4) == 0)
            {
                int close = fragment.IndexOf("-->", start + 4, StringComparison.Ordinal);
                if (close == -1) throw new InvalidDataException();
                cursor = close + 3;
                continue;
            }
            int end = start + 1;
            char quote = '\0';
            for (; end < fragment.Length; end++)
            {
                char c = fragment[end];
                if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
                if (c == '>') break;
                if (c is '\'' or '"') quote = c;
            }
            if (end == fragment.Length) throw new InvalidDataException();
            cursor = end + 1;
            string tag = fragment.Substring(start + 1, end - start - 1).Trim();
            if (tag.Length == 0 || tag[0] is '!' or '?') continue;
            bool closing = tag[0] == '/';
            int from = closing ? 1 : 0, pos = from;
            while (pos < tag.Length && !char.IsWhiteSpace(tag[pos]) && tag[pos] != '/') pos++;
            string name = tag.Substring(from, pos - from).ToLowerInvariant();
            if (bookmarks != null)
            {
                if (name == "a")
                {
                    if (closing) bookmarks.End(output.Length);
                    else bookmarks.Start(output.Length, ReadAttributes(tag, pos));
                }
                else if (name is "script" or "style" or "template" or "noscript" or "head" or "iframe" or
                    "object" or "svg" or "math" or "img" or "input" or "base" or "embed" or "area")
                    throw new InvalidDataException();
            }
            if (closing)
            {
                if (!hidden) layout?.Tag(name, closing, style);
                if (open.Count != 0 && open.Peek().Tag == name)
                    (_, style, hidden, preserve) = open.Pop();
                continue;
            }
            if (name is "script" or "style")
            {
                // Raw text elements can contain literal angle brackets. Only
                // their own complete closing tag ends the suppressed region.
                string endTag = "</" + name;
                while (true)
                {
                    int close = fragment.IndexOf(endTag, cursor, StringComparison.OrdinalIgnoreCase);
                    if (close < 0) throw new InvalidDataException();
                    cursor = close + endTag.Length;
                    while (cursor < fragment.Length && char.IsWhiteSpace(fragment[cursor])) ++cursor;
                    if (cursor < fragment.Length && fragment[cursor] == '>') { ++cursor; break; }
                }
                continue;
            }
            var previous = (name, style, hidden, preserve);
            if (pictures != null && !hidden && name is "picture" or "source" or "video" or "audio" or
                "canvas" or "embed" or "input" or "object" or "iframe" or "svg" or "math")
                throw ImageGroup.Invalid();
            hidden |= name is "template" or "noscript" or "head" or "iframe" or "object" or "svg" or "math";
            preserve |= name == "pre";
            switch (name)
            {
                case "h1": case "h2": case "h3": case "h4": case "h5": case "h6":
                    style.HalfPoints = 46 - (name[1] - '1') * 5;
                    style.Bold = true;
                    break;
                case "b": case "strong": style.Bold = true; break;
                case "i": case "em": case "cite": style.Italic = true; break;
                case "u": case "ins": style.Underline = true; break;
                case "del": case "s": case "strike": style.Strike = true; break;
                case "pre": case "code": case "kbd": case "samp": style.Face = TypefaceKind.Mono; break;
                case "mark": style.Paper = 0xFFF09A; break;
            }
            if (!hidden) Attributes(tag, pos, ref style, ref hidden, ref preserve);
            if (hidden && bookmarks != null) throw new InvalidDataException();
            if (!hidden)
            {
                if (name == "img") pictures?.Image(ReadAttributes(tag, pos), output.Length);
                layout?.Tag(name, closing, style);
                if (layout == null && name == "br") output.Add("\r\n", style);
            }
            if (tag[tag.Length - 1] == '/' || name is "br" or "img" or "meta" or "link" or "hr" or "base" or "input" or
                "col" or "wbr" or "area" or "embed" or "param" or "source" or "track")
            {
                (_, style, hidden, preserve) = previous;
                continue;
            }
            if (open.Count >= 96) throw new InvalidDataException();
            open.Push(previous);
        }
        if (recover && hidden) throw new InvalidDataException();
        return output.Build();
    }

    private static void Literal(Builder output, string text, LetterStyle style, HtmlLayout? layout)
    {
        void Add(char value)
        {
            if (layout != null) layout.Add(value, style);
            else output.Add(value, style);
        }
        if (layout == null && text.IndexOf('&') < 0) { output.Add(text, style); return; }
        // Bound entity look-ahead even for long runs of malformed ampersands.
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '&')
            {
                int last = text.IndexOf(';', i, Math.Min(32, text.Length - i));
                if (last > i && text.IndexOf('&', i + 1, last - i) < 0)
                {
                    foreach (char c in WebUtility.HtmlDecode(text.Substring(i, last - i + 1))) Add(c);
                    i = last;
                    continue;
                }
            }
            Add(text[i]);
        }
    }

    private static IEnumerable<(string Key, string Value)> ReadAttributes(string tag, int cursor)
    {
        while (cursor < tag.Length)
        {
            while (cursor < tag.Length && (char.IsWhiteSpace(tag[cursor]) || tag[cursor] == '/')) cursor++;
            int from = cursor;
            while (cursor < tag.Length && !char.IsWhiteSpace(tag[cursor]) && tag[cursor] != '=') cursor++;
            string key = tag.Substring(from, cursor - from).ToLowerInvariant();
            while (cursor < tag.Length && char.IsWhiteSpace(tag[cursor])) cursor++;
            if (cursor == tag.Length || tag[cursor] != '=')
            {
                if (key == "hidden") yield return (key, "");
                continue;
            }
            cursor++;
            while (cursor < tag.Length && char.IsWhiteSpace(tag[cursor])) cursor++;
            if (cursor == tag.Length) break;
            char quote = tag[cursor] is '\'' or '"' ? tag[cursor++] : '\0';
            from = cursor;
            while (cursor < tag.Length && (quote == '\0' ? !char.IsWhiteSpace(tag[cursor]) : tag[cursor] != quote)) cursor++;
            string value = tag.Substring(from, cursor - from);
            if (quote != '\0') cursor++;
            yield return (key, value);
        }
    }

    private static void Attributes(string tag, int cursor, ref LetterStyle style, ref bool hidden, ref bool preserve)
    {
        foreach (var (key, value) in ReadAttributes(tag, cursor))
        {
            if (key == "hidden") hidden = true;
            else if (key == "face") style.Face = LetterStyle.Family(value.Split(',')[0]);
            else if (key == "color" && Color(value.ToLowerInvariant()) is int rgb) style.Ink = rgb;
            else if (key == "style" && value.Length <= 16384)
                ApplyRules(WebUtility.HtmlDecode(value), ref style, ref hidden, ref preserve);
        }
    }

    private static void ApplyRules(string rules, ref LetterStyle style, ref bool hidden, ref bool preserve)
    {
        foreach (var part in rules.ToLowerInvariant().Split(';'))
        {
            int colon = part.IndexOf(':');
            if (colon < 1) continue;
            string value = part.Substring(colon + 1).Replace("!important", "").Trim();
            switch (part.Substring(0, colon).Trim())
            {
                case "display" when value == "none":
                case "visibility" when value is "hidden" or "collapse":
                case "mso-hide" when value == "all":
                    hidden = true;
                    break;
                case "white-space":
                    preserve = value is "pre" or "pre-wrap" or "break-spaces";
                    break;
                case "font-weight":
                    style.Bold = value is "bold" or "bolder" || (int.TryParse(value, out int weight) && weight >= 600);
                    break;
                case "font-style": style.Italic = value is "italic" or "oblique"; break;
                case "text-decoration": case "text-decoration-line":
                    style.Underline = value.Contains("underline");
                    style.Strike = value.Contains("line-through");
                    break;
                case "font-family": style.Face = LetterStyle.Family(value.Split(',')[0]); break;
                case "font-size":
                    if (value.Length < 3 || !(value.EndsWith("px", StringComparison.Ordinal) || value.EndsWith("pt", StringComparison.Ordinal))) break;
                    if (double.TryParse(value.Substring(0, value.Length - 2), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture,
                        out double size) && size > 0 && size < 10000)
                        style.HalfPoints = LetterStyle.ClampSize((int)Math.Round(size * (value[value.Length - 1] == 'x' ? 1.5 : 2)));
                    break;
                case "color": if (Color(value) is int ink) style.Ink = ink; break;
                case "background": case "background-color": if (Color(value) is int paper) style.Paper = paper; break;
            }
        }
    }

    private static int? Color(string value)
    {
        if (value.StartsWith("#", StringComparison.Ordinal) && value.Length is 4 or 7 &&
            int.TryParse(value.Substring(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int rgb))
            return value.Length == 7 ? rgb : ((rgb & 0xF00) << 8 | (rgb & 0xF0) << 4 | rgb & 0xF) * 17;
        if (value.StartsWith("rgb(", StringComparison.Ordinal) && value.EndsWith(")", StringComparison.Ordinal))
        {
            var parts = value.Substring(4, value.Length - 5).Split(',');
            if (parts.Length == 3 && byte.TryParse(parts[0], out byte r) && byte.TryParse(parts[1], out byte g) && byte.TryParse(parts[2], out byte b))
                return r << 16 | g << 8 | b;
        }
        return value switch
        {
            "black" => 0, "white" => 0xFFFFFF, "red" => 0xFF0000, "blue" => 0x0000FF, "green" => 0x008000,
            "purple" => 0x800080, "yellow" => 0xFFFF00, "orange" => 0xFFA500, "teal" => 0x008080,
            "silver" => 0xC0C0C0, "gray" or "grey" => 0x808080, "navy" => 0x000080, _ => null
        };
    }
}
