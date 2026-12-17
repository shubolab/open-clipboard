using System;
using System.Globalization;
using System.Text;
using System.Threading;

namespace OpenClipboard.Core;

internal static partial class MacArchive
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    // Mirror the folded prefix plus overlapping chunks read by HistoryStore.
    // Stop at Unicode scalar boundaries even for an emoji crossing a page.
    private static string Fold(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormKD).ToLowerInvariant();
        var result = new StringBuilder(decomposed.Length);
        foreach (char c in decomposed)
            if (char.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) result.Append(c);
        return result.ToString().Normalize(NormalizationForm.FormC);
    }

    private static int Boundary(byte[] bytes, int end)
    {
        if (end >= bytes.Length) return bytes.Length;
        while (end > 0 && (bytes[end] & 0xc0) == 0x80) --end;
        return end;
    }

    private static (string Excerpt, string Prefix) SearchFields(Database db, long id, string text, CancellationToken token)
    {
        const int first = 131072, limit = 262144, overlap = 49152;
        if (text.Length < 1024) return (text, Fold(text));
        byte[] data = Utf8.GetBytes(text);
        string excerpt = Utf8.GetString(data, 0, Boundary(data, 4096));
        token.ThrowIfCancellationRequested();
        byte[] folded = Utf8.GetBytes(Fold(text));
        int after = Boundary(folded, first), part = 0;
        var prefix = Utf8.GetString(folded, 0, after);
        while (after < folded.Length)
        {
            token.ThrowIfCancellationRequested();
            int start = Boundary(folded, after - overlap);
            int next = Boundary(folded, start + limit);
            db.Execute("INSERT INTO clip_search_overflow VALUES (?,?,?)", id, part++, Utf8.GetString(folded, start, next - start));
            after = next;
        }
        return (excerpt, prefix);
    }
}
