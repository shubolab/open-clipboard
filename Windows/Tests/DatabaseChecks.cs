using System;
using System.Linq;
using OpenClipboard.Core;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckDatabaseSearch()
    {
        var collection = new ClipGroup("笔记");
        ClipGroup[] groups = [.. ClipGroup.Defaults(), collection];
        var now = DateTime.UtcNow;
        Clip[] entries =
        [
            Clip.FromText("CAFÉ ｍｉｌｋ", "notepad").With(12, now, true, title: "早上", groups: [collection.Key], hidden: true),
            Clip.FromText("milk cafe", "Chrome").With(112, now.AddSeconds(2)),
            Clip.FromText("🐦e\u0301", "notepad").With(23, now.AddSeconds(1))
        ];
        DatabaseRow[] Find(string query, SearchBy by = SearchBy.Number, string key = "All") =>
            DatabaseQuery.Find(entries, groups, key, query, by);
        Check(Find("").Select(r => r.Id).SequenceEqual([112L, 23, 12]), "database includes hidden rows in reverse chronological order");
        Check(Find("12").Length == 2 && Find("#12").Single().Id == 12 && Find("Id:12").Single().Id == 12 &&
            Find("id:12x").Length == 0, "partial ID, exact ID and malformed number");
        Check(Find("cafe milk", SearchBy.Phrase).Single().Id == 12 && Find("早上", SearchBy.Phrase).Length == 0,
            "database phrase ignores case, width and accents without matching titles");
        Check(Find("milk 早上 记事本", SearchBy.Content).Single().Groups == "置顶  ·  笔记" &&
            Find("milk cafe", SearchBy.Content).Length == 2, "all search terms may match metadata or body");
        Check(Find("", key: collection.Key).Single().Id == 12 && Find("", key: DatabaseQuery.Hidden).Single().Id == 12,
            "filter by membership and hidden state");
        var length = DatabaseQuery.Find(entries, groups, "All", "", SearchBy.Number, Column.Length, false);
        Check(length[0].Length == 2 && length[0].Id == 23, "sort by text elements not UTF-16 bytes");
        Check(DatabaseQuery.Find(entries, groups, "All", "", SearchBy.Number, Column.Id).Select(c => c.Id)
            .SequenceEqual([112L, 23, 12]), "numeric sorting");
    }
}
