using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

// A caption is already a bounded title and excerpt. Only visible search
// results need pixel measurements. Never measure the whole clipboard value.
internal static class CaptionLayout
{
    internal const int MaxTerms = 16, MaxHighlights = 32;

    internal static IEnumerable<(int Start, int Length)> Marks(string text, string[] terms)
    {
        if (terms.Length == 0) yield break;
        if (terms.Length > MaxTerms) terms = terms.Take(MaxTerms).ToArray();
        int next = 0;
        for (int i = 0; i < MaxHighlights && next < text.Length; ++i)
        {
            var (start, length) = Results.Match(text, terms, next, false);
            if (start < next || length == 0) break;
            int end = start + length;
            while (start > next && !SafeBreak(text, start)) --start;
            while (end < text.Length && !SafeBreak(text, end)) ++end;
            yield return (start, end - start);
            next = end;
        }
    }

    internal static StyledText Fit(TextBlock label, StyledText source, string[] words)
    {
        if (words.Length == 0 || label.ActualWidth < 16 || source.Text.Length == 0) return source;
        double width = label.ActualWidth - 3;
        var type = new Typeface(label.FontFamily, label.FontStyle, label.FontWeight, label.FontStretch);
        var mode = TextOptions.GetTextFormattingMode(label);
        double dpi = VisualTreeHelper.GetDpi(label).PixelsPerDip;
        FormattedText Shape(StyledText value)
        {
            var shaped = new FormattedText(value.Text, CultureInfo.CurrentUICulture, label.FlowDirection,
                type, label.FontSize, Brushes.Black, null, mode, dpi);
            int start = 0;
            foreach (var (part, style) in value.Pieces)
            {
                if (style.Bold) shaped.SetFontWeight(FontWeights.Bold, start, part.Length);
                if (style.Italic) shaped.SetFontStyle(FontStyles.Italic, start, part.Length);
                if (style.Face != TypefaceKind.Default)
                    shaped.SetFontFamily(LetterStyle.DisplayFont(style.Face), start, part.Length);
                start += part.Length;
            }
            if (label.TextWrapping != TextWrapping.NoWrap)
            {
                shaped.MaxTextWidth = width;
                shaped.Trimming = TextTrimming.None;
                shaped.LineHeight = label.LineHeight;
            }
            return shaped;
        }
        bool Fits(StyledText value)
        {
            var shaped = Shape(value);
            return label.TextWrapping == TextWrapping.NoWrap ? shaped.WidthIncludingTrailingWhitespace <= width :
                shaped.Height <= label.MaxHeight && shaped.Width <= width;
        }
        bool Intact(StyledText value)
        {
            if (label.TextWrapping == TextWrapping.NoWrap) return true;
            var (start, length) = Results.Match(value.Text, words, 0, false);
            if (start < 0 || length is < 2 or > 12) return true;
            var box = Shape(value).BuildHighlightGeometry(new Point(), start, length);
            return box == null || box.Bounds.Height < 1.5 * label.LineHeight;
        }
        return Select(source, words, Fits, Intact);
    }

    internal static StyledText Select(StyledText source, string[] words, Func<StyledText, bool> fits,
        Func<StyledText, bool>? intact = null)
    {
        string text = source.Text;
        var hits = words.Take(MaxTerms).Select(word => (Start: Results.Index(text, word), Word: word))
            .Where(hit => hit.Start >= 0 && hit.Start < text.Length && hit.Word.Length != 0)
            .Select(hit => (hit.Start, Length: SmartRule.MatchedLength(text, hit.Start, hit.Word)))
            .OrderBy(hit => hit.Start).ThenByDescending(hit => hit.Length).ToArray();
        if (hits.Length == 0 || fits(source)) return source;
        var boundaries = StringInfo.ParseCombiningCharacters(text).Where(i => SafeBreak(text, i))
            .Concat([text.Length]).ToArray();
        int Boundary(int offset, bool up)
        {
            int index = Array.BinarySearch(boundaries, Math.Min(offset, text.Length));
            return index >= 0 ? index : up ? ~index : ~index - 1;
        }
        int count = boundaries.Length - 1;
        var anchors = hits.Select(hit => (Start: Boundary(hit.Start, false), End: Boundary(hit.Start + hit.Length, true))).ToArray();

        // Start with the first occurrence of each term. Grow each piece of
        // context, coalescing overlaps, until all available lines are used.
        StyledText Excerpt(int take, int extra, int shift = 0)
        {
            var output = new StyledText.Builder();
            int left = -1, right = 0, first = -1, last = -1;
            void Flush()
            {
                if (left < 0) return;
                // A nearby clause or URL component is usually easier to
                // recognise than a one-character tail or leading punctuation.
                if (left > 0)
                {
                    int stop = Math.Min(first, left + 4);
                    for (int i = left; i < stop; ++i)
                    {
                        char c = text[boundaries[i]];
                        if (c is '/' or '\\') { left = i; break; }
                        if ("，、；。！？· ,;!?".Contains(c)) { left = i + 1; break; }
                    }
                    while (left < first && "，、；。！？· ,;!?".Contains(text[boundaries[left]])) ++left;
                }
                if (right < count)
                    while (right > last && "，、；· ,;".Contains(text[boundaries[right - 1]])) --right;
                int a = boundaries[left], b = boundaries[right];
                if (a > 0 && text[a] != '…') output.Add("…");
                output.Add(source.Slice(a, b - a));
            }
            for (int i = 0; i < take; ++i)
            {
                var (start, end) = anchors[i];
                int a = Math.Max(0, Math.Min(start - extra / 3, count - (end - start) - extra));
                int b = Math.Min(count, a + (end - start) + extra);
                a = Math.Min(start, a + shift);
                if (left < 0 || a > right)
                {
                    Flush();
                    left = a;
                    first = start;
                    last = end;
                }
                right = Math.Max(right, b);
                last = Math.Max(last, end);
            }
            Flush();
            if (right < count && text[boundaries[right] - 1] != '…') output.Add("…");
            return output.Build();
        }

        int keep = anchors.Length;
        StyledText best = Excerpt(keep, 0);
        while (!fits(best))
        {
            // When a single word exceeds the entire card, let WPF trim its
            // end. Keeping the complete word here allows it to be highlighted.
            if (keep == 1) return best;
            best = Excerpt(--keep, 0);
        }
        int lo = 1, hi = count;
        while (lo <= hi)
        {
            int middle = (lo + hi) / 2;
            var candidate = Excerpt(keep, middle);
            if (fits(candidate)) { best = candidate; lo = middle + 1; }
            else hi = middle - 1;
        }
        if (intact != null && !intact(best))
        {
            for (int shift = 1; shift <= 5; ++shift)
            {
                var alternative = Excerpt(keep, hi, shift);
                if (alternative.Text != best.Text && fits(alternative) && intact(alternative)) return alternative;
            }
        }
        return best;
    }

    // StringInfo on .NET Framework handles surrogate pairs and combining
    // marks, but predates joined emoji, skin tones and regional indicators.
    internal static bool SafeBreak(string text, int i)
    {
        if (i == 0 || i == text.Length) return true;
        if (text[i] is '\u200D' or '\uFE0F' or '\uFE0E' || text[i - 1] == '\u200D' || char.IsLowSurrogate(text[i])) return false;
        if (CharUnicodeInfo.GetUnicodeCategory(text, i) is UnicodeCategory.NonSpacingMark or
            UnicodeCategory.EnclosingMark or UnicodeCategory.SpacingCombiningMark) return false;
        if (!char.IsSurrogatePair(text, i)) return true;
        int scalar = char.ConvertToUtf32(text, i);
        if (scalar is >= 0x1F3FB and <= 0x1F3FF) return false;
        if (scalar is < 0x1F1E6 or > 0x1F1FF) return true;
        int flags = 0;
        for (int j = i - 2; j >= 0 && char.IsSurrogatePair(text, j) &&
            char.ConvertToUtf32(text, j) is >= 0x1F1E6 and <= 0x1F1FF; j -= 2) ++flags;
        return flags % 2 == 0;
    }
}
