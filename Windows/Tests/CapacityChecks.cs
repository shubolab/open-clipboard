using System;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using OpenClipboard.Core;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckCapacity(string path)
    {
        using var old = new MemoryStream(Encoding.UTF8.GetBytes("{\"Limit\":2000}"));
        var legacy = (Preferences)new DataContractJsonSerializer(typeof(Preferences)).ReadObject(old);
        legacy.Validate();
        Check(legacy.HistoryMiB == 0 && legacy.HistoryBytes == History.TextBudget + History.ImageBudget,
            "upgrading imposes no new aggregate ceiling");
        var bad = new Preferences { HistoryMiB = 9999, Limit = -1 };
        bad.Validate();
        Check(bad.HistoryMiB == 0 && bad.Limit == 300, "ignore invalid caps");
        long grouped, pinned, small;
        var custom = new Preferences { HistoryMiB = 1, Limit = 3 };
        var group = new ClipGroup("不自动清理");
        using (var history = new History(path))
        {
            Check(history.Settings.HistoryMiB == 128, "new histories use 128 MiB combined");
            history.SaveGroup(group);
            grouped = history.Add(Text(new string('存', 98304)), group.Key).Id;
            pinned = history.Add(Text(new string('留', 32768)), "Pinned").Id;
            small = history.Add(Text("一条普通记录")).Id;
            var large = Text(new string('大', 400000));
            long oversized = history.Add(large).Id;
            var originals = history.Items;
            var capacity = new Capacity(originals);
            Check(capacity.Protected == 262144 && capacity.Text == 1062144 + originals.Last(c => c.Id == small).Cost &&
                capacity.Images == 0 && capacity.Ordinary == 2, "correct allocation across grouped and pinned");
            Check(capacity.Evictions(originals, custom).Single().Id == oversized, "oversize newest never evicts older entries");
            history.Rename(small, "审核期间发生变化");
            Fails<InvalidOperationException>(() => history.Save(custom, originals), "stale settings confirmation");
            Check(history.Items.Length == 4 && history.Settings.HistoryMiB == 128, "no changes when stale");
            history.Save(custom, history.Items);
            Check(history.Items.Length == 3 && history.Get(small).Item.Title == "审核期间发生变化", "commit matches preview");
            var counts = history.Usage;
            var kept = history.Items;
            Fails<InvalidOperationException>(() => history.Add(large), "one oversized manual save is rejected");
            Fails<InvalidOperationException>(() => history.Add(large, group.Key), "group cannot silently exceed budget");
            Fails<InvalidOperationException>(() => history.Edit(small, large.Item.Text), "editing respects aggregate budget");
            var copy = new CaptureInput("writer", ["CF_UNICODETEXT"]) { Text = large.Item.Text }.Filter(custom);
            Fails<InvalidOperationException>(() => history.Accept(copy), "insufficient room even after eviction");
            Check(history.Items.SequenceEqual(kept) && history.Usage == counts, "no partial rows or usage increments");
        }
        using (var store = new History(path))
        {
            Check(store.Settings.HistoryMiB == 1 && store.Settings.Limit == 3 && store.Items.Length == 3 &&
                store.Get(grouped).Item.Protected && store.Get(pinned).Item.Pinned, "reopen persisted limits after failure");
            var first = store.Add(Text("同一批 A"));
            var second = store.Add(Text("同一批 B"));
            var third = store.Add(Text("同一批 C"));
            Check(store.Items.Length == 5 && store.Items.All(c => c.Id != small), "custom ordinary count excludes protected");
            var last = store.Add(Text(new string('满', 393216)));
            Check(store.Items.Single(c => !c.Protected) == last && new Capacity(store.Items).Total == Capacity.MiB,
                "exact byte boundary allowed");
            var file = Path.Combine(path, "over.txt");
            File.WriteAllText(file, "再添加一条", new UTF8Encoding(false));
            Fails<InvalidOperationException>(() => store.ImportLines(TextLines.Read(file), group.Key), "no partial import at capacity");
            Check(store.Items.Length == 3 && store.Items.Contains(last), "failed import did not evict any row");
            store.Save(new Preferences { HistoryMiB = 0 });
            var more = store.Add(Text("再添加一条"));
            Check(store.Items.Contains(last) && store.Items.Contains(more), "disable custom ceiling without disabling type limits");

            var time = DateTime.UtcNow;
            var same = new[] { first.With(time: time), third.With(time: time), second.With(time: time) };
            var deleted = new Capacity(same).Evictions(same, new Preferences { Limit = 2 });
            Check(deleted.Single().Id == first.Id, "ties use newest id deterministically");
            Clip[] protectedOnly = Enumerable.Range(0, 25).Select(i => last.With(id: i + 1, pinned: true)).ToArray();
            Fails<InvalidOperationException>(() => new Capacity(protectedOnly).Evictions(protectedOnly, custom),
                "never evict protected data to reach requested limit");
            Clip[] textOnly = Enumerable.Range(0, 33).Select(i => last.With(id: i + 1, pinned: true)).ToArray();
            Fails<InvalidOperationException>(() => new Capacity(textOnly).Evictions(textOnly, legacy),
                "separate text and image quotas survive disabling aggregate ceiling");
            var image = Clip.FromImage(Pixels(), "studio").With(id: 99, time: time);
            var text = last.With(id: 100, time: time.AddMinutes(-1));
            var lens = new[] { image, text, store.Get(pinned).Item, store.Get(grouped).Item };
            Check(new Capacity(lens).Evictions(lens, custom).Single().Id == text.Id,
                "text and bitmap compete in chronological order");
        }
    }
}
