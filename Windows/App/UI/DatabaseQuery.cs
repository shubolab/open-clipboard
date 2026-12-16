using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

internal enum SearchBy { Number, Phrase, Content }
internal enum Column { Id, Text, Copied, Length, Groups }

internal sealed class DatabaseRow
{
    public Clip Clip { get; }
    public Row Row { get; }
    public long Id => Clip.Id;
    public int Length => count ??= Clip.Binary ? 0 : new StringInfo(Clip.Text).LengthInTextElements;
    private int? count;
    public string Groups { get; }
    public string Time => Clip.CopiedUtc.ToLocalTime().ToString("yyyy-MM-dd  HH:mm:ss");
    public string Info => $"{Row.Meta}\n{Size(Clip.TotalBytes)}  ·  {Time}";
    internal static string Size(long bytes) => bytes < 1024 ? $"{bytes:N0} B" : bytes < 1048576 ?
        $"{bytes / 1024d:0.#} KiB" : $"{bytes / 1048576d:0.##} MiB";

    internal DatabaseRow(Clip item, string[] terms, DateTime now, IReadOnlyDictionary<string, string> names)
    {
        Clip = item;
        Row = new Row(item, terms, now);
        var labels = item.Groups.Where(names.ContainsKey).Select(key => names[key]);
        if (item.Pinned) labels = new[] { names["Pinned"] }.Concat(labels);
        Groups = string.Join("  ·  ", labels);
    }
}

internal static class DatabaseQuery
{
    internal static DatabaseRow[] Find(Clip[] clips, ClipGroup[] groups, string key, string query, SearchBy by,
        Column column = Column.Copied, bool descending = true, CancellationToken token = default, bool demo = false)
    {
        var names = groups.ToDictionary(g => g.Key, g => g.Label);
        var group = groups.FirstOrDefault(g => g.Key == key);
        var now = DateTime.Now;
        string term = query.Trim();
        if (by == SearchBy.Number && ClipLink.Parse(term) is { } link)
        {
            if (link.Demo != demo) return [];
            term = link.Query;
        }
        bool exact = term.StartsWith("#", StringComparison.Ordinal) || term.StartsWith("id:", StringComparison.OrdinalIgnoreCase);
        long id = 0;
        if (exact && by == SearchBy.Number &&
            (!long.TryParse(term.Substring(term[0] == '#' ? 1 : 3).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out id) || id < 1))
            return [];
        string[] terms = term.Length == 0 || by == SearchBy.Number ? [] :
            by == SearchBy.Phrase ? [term] : Results.Terms(term);
        bool Matches(Clip clip)
        {
            token.ThrowIfCancellationRequested();
            if (key == Hidden ? !clip.Hidden : group == null || !group.Matches(clip, now)) return false;
            if (term.Length == 0) return true;
            return by switch
            {
                SearchBy.Number => exact ? clip.Id == id : clip.Id.ToString(CultureInfo.InvariantCulture).Contains(term),
                SearchBy.Phrase => SmartRule.Index(clip.Text, term) >= 0,
                _ => Results.Matches(clip, terms)
            };
        }
        var rows = clips.Where(Matches).Select(c => new DatabaseRow(c, terms, now, names));
        IOrderedEnumerable<DatabaseRow> Sort<T>(Func<DatabaseRow, T> selector) =>
            descending ? rows.OrderByDescending(selector) : rows.OrderBy(selector);
        var sorted = column switch
        {
            Column.Text => Sort(r => r.Clip.Text),
            Column.Copied => Sort(r => r.Clip.CopiedUtc),
            Column.Length => Sort(r => { token.ThrowIfCancellationRequested(); return r.Length; }),
            Column.Groups => Sort(r => r.Groups),
            _ => Sort(r => r.Id)
        };
        return sorted.ThenByDescending(r => r.Id).ToArray();
    }

    // Not a persisted group. User group IDs are generated as hex strings.
    internal const string Hidden = ":hidden";
}
