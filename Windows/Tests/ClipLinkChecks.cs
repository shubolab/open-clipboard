using System;
using System.Linq;
using System.Threading;
using OpenClipboard.Core;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckClipLinks(string path)
    {
        var link = new ClipLink(11, false);
        Check(link.Address == "openclipboard://clip/11" && link.Query == "id:11" &&
            ClipLink.Parse("OPENCLIPBOARD://CLIP/011")?.Id == 11, "Mac clip link grammar and invariant formatting");
        var sample = new ClipLink(11, true);
        Check(ClipLink.FromArguments(["--open-link", sample.Address]) is { Id: 11, Demo: true } &&
            ClipLink.FromArguments(["--open-link", link.Address, "--demo"]) == null &&
            ClipLink.FromArguments(["--open-link"]) == null && ClipLink.FromArguments([link.Address]) == null,
            "only a dedicated single-operand activation");
        foreach (var invalid in new[] { "", "0", "-1", " 1", "1 ", "1+", "+1", "1.2", "一", "１２", "1?q", "2#hash",
            "%32", @"\share", @"../1", "1/", "9223372036854775808", "1\n", "1\0", "1\" --background" })
            Check(ClipLink.Parse("openclipboard://clip/" + invalid) == null, "strict positive ID: " + invalid.Length);
        foreach (string address in new[] { "http://clip/1", "openclipboard://clip:30/1", "openclipboard://user@clip/1",
            "openclipboard:clip/1", "openclipboard://demo/0", " openclipboard://clip/1", "openclipboard://clip//1" })
            Check(ClipLink.Parse(address) == null, "reject noncanonical authorities and schemes");
        Check(ClipLink.Parse(new ClipLink(long.MaxValue, false).Address)?.Id == long.MaxValue, "full positive SQLite row range");
        Fails<InvalidOperationException>(() => new ClipLink(0, false), "transient rows cannot be linked");

        var groups = ClipGroup.Defaults();
        var all = groups.Single(c => c.Key == Filter.All);
        var now = DateTime.Now;
        var image = Clip.FromImage(Pixels(), "snip").With(11, groups: ["private"], hidden: true);
        Clip[] items = [Text("id:11 " + link.Address).Item.With(111), image];
        Check(Results.Find(items, all, "id:11", now).Single() is { Clip.Id: 11, Terms.Length: 0 } &&
            Results.Find(items, all, "ID:011", now).Single().Clip == image, "exact history ID finds a hidden row, not a literal match");
        Check(Results.Find(items, all, link.Address, now).Single().Clip == image &&
            Results.Find(items, all, sample.Address, now).Length == 0 &&
            Results.Find(items, all, sample.Address, now, demo: true).Single().Clip == image &&
            Results.Find(items, all, link.Address, now, demo: true).Length == 0, "link lookup respects the active store");
        Check(Results.Find(items, Filter.Text, "id:11", now).Length == 0 &&
            Results.Find(items, all, "id:11 openclipboard", now).Single().Clip.Id == 111, "typed filters respect groups and multi-term searches");
        Check(Results.Query(items, all, [link.Query], now, default).Single().Id == 11,
            "quick lookup agrees with main results");
        Check(DatabaseQuery.Find(items, groups, Filter.All, link.Address, SearchBy.Number).Single().Id == 11 &&
            DatabaseQuery.Find(items, groups, Filter.All, sample.Address, SearchBy.Number).Length == 0 &&
            DatabaseQuery.Find(items, groups, Filter.All, sample.Address, SearchBy.Number, demo: true).Single().Id == 11,
            "database number mode accepts full links in matching space only");
        Check(TextOutput.Format([image], OutputFormat.RecordLink) == link.Address &&
            TextOutput.Format([Clip.FromFiles([@"C:\private\name.txt"], "user").With(11)], OutputFormat.RecordLink) == link.Address,
            "link contains only ID for images and files");
        Fails<InvalidOperationException>(() => TextOutput.Format(items, OutputFormat.RecordLink), "no ambiguous multi-item links");
        using (var memory = History.Demo([]))
        {
            var id = memory.Add(Text("temporary")).Id;
            Check(memory.ConvertSelection([id], OutputFormat.RecordLink, default) == new ClipLink(id, true).Address, "demo link is separate");
        }
        long persisted;
        using (var store = new History(path))
        {
            persisted = store.Add(Text("first")).Id;
            store.Edit(persisted, "second");
            Check(store.ConvertSelection([persisted], OutputFormat.RecordLink, default) == new ClipLink(persisted, false).Address,
                "an edit preserves the link");
        }
        using (var store = new History(path))
        {
            var address = store.ConvertSelection([persisted], OutputFormat.RecordLink, default);
            Check(Results.Find(store.Items, all, address, now).Single().Clip.Text == "second", "link after restart");
            store.Reset();
            store.Add(Text("other"));
            Check(!Results.Find(store.Items, all, address, now).Any(), "old link never selects a replacement after reset");
        }
    }
}
