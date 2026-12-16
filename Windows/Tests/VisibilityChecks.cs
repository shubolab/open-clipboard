using System;
using System.Linq;
using OpenClipboard.Core;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckVisibility(string folder)
    {
        var march = new DateTime(2024, 3, 31, 10, 15, 0, DateTimeKind.Local).ToUniversalTime();
        var prefs = new Preferences { Retention = -1 };
        Check(prefs.Cutoff(march).ToLocalTime() == new DateTime(2024, 2, 29, 10, 15, 0), "month clamps to local leap day");
        prefs.Retention = 30;
        Check((march - prefs.Cutoff(march)).TotalHours == 720, "days count elapsed hours");
        var group = new ClipGroup("资料库");
        long grouped, plain, favorite, edge;
        DateTime now = DateTime.UtcNow;
        Entry Old(string text) => new(Text(text).Item.With(time: now.AddDays(-32)));
        using (var history = new History(folder))
        {
            Check(history.Settings.Retention == 30 && history.Settings.Limit == 2000, "first run defaults");
            history.SaveGroup(group);
            grouped = history.Add(Old("归档文字"), group.Key).Id;
            plain = history.Add(Old("第一条")).Id;
            favorite = history.Add(Old("置顶"), "Pinned").Id;
            edge = history.Add(new Entry(Text("临界").Item.With(time: now.AddDays(-30)))).Id;
            var removal = history.Remove([plain, grouped], true);
            Check(removal.Hidden.SequenceEqual([grouped]) && removal.Deleted.Single().Item.Id == plain, "home separates removal by membership");
            var hidden = history.Get(grouped).Item;
            Check(hidden.Hidden && Results.Find([hidden], "All", " ", now).Length == 0 &&
                Results.Find([hidden], "All", "归档", now).Length == 1 && Results.Find([hidden], group, "", now).Length == 1,
                "hidden from unsearched home only");
            history.Rename(grouped, "新标题");
            Check(history.Undo(removal) == 2 && history.Get(grouped).Item.Title == "新标题" &&
                !history.Get(grouped).Item.Hidden && history.Get(plain).Item.Text == "第一条", "mixed undo preserves newer edits");
            history.Remove([grouped], true);
            Check(!history.Add(Old("归档文字")).Hidden, "recopy reveals");
            Check(history.Prune(now) && !history.Prune(now) && history.Get(grouped).Item.Hidden &&
                !history.Get(favorite).Item.Hidden && history.Items.Length == 3 && history.Get(edge).Item.Id == edge, "expiry boundary and protection");
            history.Save(new Preferences { Retention = 0 });
        }
        using (var history = new History(folder))
        {
            Check(history.Get(grouped).Item.Hidden && history.Get(edge).Item.Id == edge && !history.Prune(now.AddYears(1)),
                "no expiry when disabled, hidden persisted");
            var gone = history.Delete(grouped);
            history.Restore(gone);
            Check(history.Get(grouped).Item.Hidden, "undo full deletion preserves hidden flag");
            history.Reveal([grouped]);
            history.Clear();
            Check(history.Items.Length == 2 && history.Get(grouped).Item.Hidden && !history.Get(favorite).Item.Hidden,
                "clear hides group members and preserves pins");
            history.DeleteGroup(group.Key);
            Check(!history.Get(grouped).Item.Hidden, "last membership removal unhides");
            history.Save(new Preferences { Retention = 1 });
            Check(history.Items.Length == 1 && history.Items.Single().Pinned, "tightening retention immediately cleans ordinary records");
        }
    }
}
