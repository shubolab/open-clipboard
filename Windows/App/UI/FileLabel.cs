using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace OpenClipboard.UI;

// Work on the recorded path only. No FileInfo or shell lookup, including on hover.
internal static class FileLabel
{
    // A bounded search is important for very long paths and recycled grid tiles.
    // Keep extensions on names and the right edge on folders. A search hit takes
    // precedence when it would be outside the visible range.
    internal static string Trim(string value, string[] terms, int limit, bool tail, Func<string, bool>? fits = null)
    {
        if (value.Length <= limit && (fits == null || fits(value))) return value;
        var (match, length) = Results.Match(value, terms, 0, false);
        int dot = tail ? -1 : value.LastIndexOf('.');
        int extension = dot > 0 && value.Length - dot <= 12 ? value.Length - dot : 0;
        string Cut(int count)
        {
            if (!tail && count > extension + 1 && extension != 0 && (match < 0 || match >= dot || match + length <= count - extension))
            {
                var stem = Slice(value, 0, count - extension);
                if (match < 0 || match + length < stem.Length)
                    stem = stem.TrimEnd(' ', '.', '·', '(', '（', '[', '【', '-', '_');
                return stem + "…" + value.Substring(dot);
            }

            int left = tail ? value.Length - count : 0;
            if (match >= 0 && (match < left || match + length > left + count))
                left = Math.Max(0, Math.Min(match - Math.Max(0, count - length) / 3, value.Length - count));
            int right = left + count;
            if (tail && count >= 8)
            {
                // Prefer a complete component if the cut falls just before a
                // separator. Keep the search hit and at least 2/3 of the line.
                int margin = count / 3;
                if (left > 0 && right == value.Length)
                    for (int i = left; i <= left + margin; ++i)
                        if (value[i] is '/' or '\\' && (match < 0 || match >= i)) { left = i; break; }
                if (right < value.Length)
                    for (int i = right; i >= right - margin; --i)
                        if (value[i] is '/' or '\\' && i >= match + length) { right = i; break; }
            }
            return (left == 0 ? "" : "…") + Slice(value, left, right - left) + (right == value.Length ? "" : "…");
        }

        int low = 1, high = Math.Min(value.Length - 1, limit);
        if (fits == null) return Cut(high);
        string best = "…";
        while (low <= high)
        {
            int count = (low + high) / 2;
            string candidate = Cut(count);
            if (fits(candidate)) { best = candidate; low = count + 1; }
            else high = count - 1;
        }
        return best;
    }

    private static string Slice(string text, int start, int length)
    {
        if (length > 0 && char.IsLowSurrogate(text[start])) { start++; length--; }
        if (length > 0 && char.IsHighSurrogate(text[start + length - 1])) length--;
        return text.Substring(start, length);
    }

    internal static TextBlock Tip(string value) => new()
    {
        Text = value, TextWrapping = TextWrapping.Wrap, MaxWidth = 440,
        MaxHeight = 360, TextTrimming = TextTrimming.CharacterEllipsis
    };
}

public sealed partial class CaptionBlock
{
    // The history card reserves a fixed number of lines for files. Database
    // text cells, drag labels and the title editor keep their inline captions.
    public bool HistoryCard { get; set; }

    private bool RenderFile(Row row)
    {
        if (!HistoryCard || row.Targets is not { Files: true, Count: > 0 } files) return false;
        ToolTip = FileLabel.Tip(files.Path);
        double width = ActualWidth - 3;
        if (width < 12) return true;
        var font = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var mode = TextOptions.GetTextFormattingMode(this);
        bool Fits(string text) => new FormattedText(text, CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight, font, FontSize, Brushes.Black, null, mode, dpi).WidthIncludingTrailingWhitespace <= width;
        AppendMatches(FileLabel.Trim(files.Name, row.Terms, 384, false, Fits), row.Terms);
        if (TextWrapping == TextWrapping.NoWrap) return true;
        if (files.Folder != "")
        {
            Inlines.Add(new LineBreak());
            AppendMatches(FileLabel.Trim(files.Folder, row.Terms, 384, true, Fits), row.Terms, secondary: true);
        }
        return true;
    }
}
