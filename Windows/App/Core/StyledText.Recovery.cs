using System;
using System.IO;
using System.Text;

namespace OpenClipboard.Core;

internal sealed partial class StyledText
{
    // Call only when there is no plain representation. Preserve a native
    // alternative only if it describes the text offered for search and rules.
    internal static (string Text, byte[]? Html, byte[]? Rtf)? Recover(byte[]? html, byte[]? rtf)
    {
        static string? Extract(Func<StyledText> read)
        {
            try
            {
                var value = read().WindowsLines().Text;
                if (string.IsNullOrWhiteSpace(value) || value.IndexOfAny(['\0', '\uFFFD']) >= 0) return null;
                new UTF8Encoding(false, true).GetByteCount(value);
                return value;
            }
            catch (Exception e) when (e is ArgumentException or InvalidDataException or OverflowException) { return null; }
        }

        byte[]? markup = TextFormats.NormalizeHtml(html);
        byte[]? rich = TextFormats.NormalizeRtf(rtf);
        string? page = TextFormats.Fragment(markup) is { } selection
            ? Extract(() => ParseHtml(new UTF8Encoding(false, true).GetString(selection), recover: true)) : null;
        string? document = rich == null ? null : Extract(() => ParseRtf(rich, strict: true));
        if (page != null) return (page, markup, document == page ? rich : null);
        return document == null ? null : (document, null, rich);
    }

    // Pending separators avoid appending a newline for the final closing
    // block. Explicit BRs, table cells and spaces inside PRE are intentional.
    private sealed class HtmlLayout(Builder output)
    {
        private bool space, block, start = true;
        internal bool Preserve { get; set; }
        private int cells;

        internal void Tag(string name, bool closing, LetterStyle style)
        {
            if (name == "tr") cells = 0;
            if (name is "td" or "th" && !closing && cells++ > 0)
            {
                space = block = false;
                output.Add('\t', style);
                start = true;
            }
            if (name == "br" && !closing)
            {
                Break(style);
                return;
            }
            if (name is "address" or "article" or "aside" or "blockquote" or "dd" or "div" or "dl" or "dt" or
                "figcaption" or "figure" or "footer" or "form" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or
                "header" or "hr" or "li" or "main" or "nav" or "ol" or "p" or "pre" or "section" or "table" or
                "tr" or "ul")
            {
                space = false;
                if (!start) block = true;
            }
        }

        private void Break(LetterStyle style)
        {
            space = block = false;
            output.Add("\r\n", style);
            start = true;
        }

        internal void Add(char c, LetterStyle style)
        {
            if (!Preserve && c is ' ' or '\n' or '\r' or '\t' or '\f')
            {
                space = !start && !block;
                return;
            }
            if (block) Break(style);
            else if (space) output.Add(' ', style);
            space = false;
            start = c is '\r' or '\n';
            output.Add(c, style);
        }
    }
}
