using System;
using System.Text;

namespace OpenClipboard.Core;

// Edits deliberately require exact matches. Display search can fold accents
// and character widths, which is unsuitable for overwriting UTF-16 ranges.
internal static class TextEdits
{
    public static (int Start, int Length) Find(string text, string needle, int origin, bool previous)
    {
        if (needle.Length == 0 || text.Length < needle.Length) return (-1, 0);
        int index;
        if (previous)
        {
            int end = Math.Min(text.Length, Math.Max(0, origin + 1));
            index = end == 0 ? -1 : text.LastIndexOf(needle, end - 1, StringComparison.Ordinal);
            if (index < 0) index = text.LastIndexOf(needle, StringComparison.Ordinal);
        }
        else
        {
            index = text.IndexOf(needle, Math.Min(text.Length, Math.Max(origin, 0)), StringComparison.Ordinal);
            if (index < 0) index = text.IndexOf(needle, StringComparison.Ordinal);
        }
        return (index, index < 0 ? 0 : needle.Length);
    }

    public static (string Text, int Count) ReplaceAll(string text, string find, string replacement, int limit = Clip.MaxText)
    {
        if (find.Length == 0 || find == replacement) return (text, 0);
        int position = 0, count = 0;
        var result = new StringBuilder(Math.Min(text.Length, limit));
        while (position < text.Length)
        {
            int index = text.IndexOf(find, position, StringComparison.Ordinal);
            if (index < 0) break;
            if ((long)result.Length + index - position + replacement.Length > limit)
                return (text, -1);
            result.Append(text, position, index - position).Append(replacement);
            position = index + find.Length;
            count++;
        }
        if (count == 0) return (text, 0);
        if ((long)result.Length + text.Length - position > limit) return (text, -1);
        return (result.Append(text, position, text.Length - position).ToString(), count);
    }
}
