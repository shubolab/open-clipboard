using System;
using System.Collections.Generic;

namespace OpenClipboard.UI;

// Offsets refer to the full text. The preview never becomes the clipboard
// payload. Prefer a line break, and don't split CRLF or surrogate pairs.
internal sealed class TextSections
{
    internal const int Size = 16 * 1024;
    private readonly int[] starts;
    private readonly string text;
    private readonly string[]? lines;
    public int Count => starts.Length - 1;
    public int Start(int section) => starts[section];

    public TextSections(string[] items)
    {
        lines = items;
        text = string.Join("\r\n", items);
        starts = new int[items.Length + 1];
        for (int i = 1; i < items.Length; i++) starts[i] = starts[i - 1] + items[i - 1].Length + 2;
        starts[items.Length] = text.Length;
    }

    public string Text => text;

    public TextSections(string text, bool paginate)
    {
        this.text = text;
        var points = new List<int> { 0 };
        if (paginate)
        {
            int from = 0;
            while (from + Size < text.Length)
            {
                int next = from + Size;
                int newline = text.LastIndexOf('\n', next - 1, Size / 2);
                if (newline >= 0) next = newline + 1;
                // A previous boundary may have moved back by just one code
                // unit. Avoid a last page containing only a trailing CRLF.
                if (text.Length - next <= 256 && string.IsNullOrWhiteSpace(text.Substring(next)))
                    next = from + Size / 2;
                if (char.IsLowSurrogate(text[next]) || text[next - 1] == '\r' && text[next] == '\n') next--;
                points.Add(next);
                from = next;
            }
        }
        points.Add(text.Length);
        starts = points.ToArray();
    }

    public int SectionAt(int offset)
    {
        int hit = Array.BinarySearch(starts, offset);
        return Math.Min(Count - 1, Math.Max(0, hit >= 0 ? hit : ~hit - 1));
    }

    public string Slice(int section, int through = 0)
    {
        if (lines != null) return lines[section];
        int last = Math.Min(text.Length, Math.Max(starts[section + 1], through));
        if (last > 0 && last < text.Length && (char.IsLowSurrogate(text[last]) ||
            text[last - 1] == '\r' && text[last] == '\n')) last++;
        return text.Substring(starts[section], last - starts[section]);
    }
}
