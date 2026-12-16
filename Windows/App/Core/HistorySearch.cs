using System;
using System.Linq;
using static OpenClipboard.Core.SmartRule;

namespace OpenClipboard.Core;

// The live search field and the saved keyword condition must agree on
// splitting, source aliases, link annotations and Unicode comparisons.
internal static class HistorySearch
{
    internal static string[] Terms(string query) =>
        query.Split([' ', '\t', '\r', '\n', '\u3000'], StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray();

    internal static bool Matches(Clip c, string[] terms)
    {
        (string Zh, string En)? names = null;
        foreach (var term in terms)
        {
            if (c.Text.Length <= 1024 && Index(c.Text, term) >= 0) continue;
            if (Index(c.Source, term) >= 0 || Index(c.ChineseKind, term) >= 0 || Index(c.EnglishKind, term) >= 0 ||
                Index(c.Title, term) >= 0) continue;
            if (c.Bookmarks.Length != 0 && c.Bookmarks.Any(link =>
                Index(link.Title, term) >= 0 || Index(link.Address, term) >= 0 || Index(link.Description, term) >= 0)) continue;
            names ??= SourceNames(c.Source);
            var (zh, en) = names.Value;
            if (zh != c.Source && Index(zh, term) >= 0 || en != zh && en != c.Source && Index(en, term) >= 0) continue;
            if (c.Text.Length <= 1024 || Index(c.Text, term) < 0) return false;
        }
        return true;
    }
}
