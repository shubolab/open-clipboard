using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using OpenClipboard.Core;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckArchive(string path)
    {
        var group = new ClipGroup("相册资料");
        var smart = new ClipGroup("工作资料", [new SmartRule(RuleField.Source, "notepad, chrome"),
            new SmartRule(RuleField.Kind, "图片")], true);
        const string secret = "隐私🙂-never-plaintext-in-backup";
        var png = Pixels();
        var html = FormattedHtml("<em>标题</em>");
        var rich = Entry.FromText("标题", "chrome", html, Encoding.ASCII.GetBytes(@"{\rtf1 plain}"));
        using var source = new History(Path.Combine(path, "source"));
        source.SaveGroup(group);
        source.SaveGroup(smart);
        source.MoveGroup(group.Key, 0);
        source.DeleteGroup("Today");
        var first = source.Add(new Entry(Clip.FromText(secret, "notepad")), group.Key);
        var second = source.Add(rich, group.Key);
        var third = source.Add(new Entry(Clip.FromImage(png, "paint"), png), group.Key);
        var file = source.Add(new Entry(Clip.FromFiles([@"C:\例子\一.txt", @"D:\图.png"], "explorer")));
        source.Rename(first.Id, "本地标题");
        source.SetMembership([third.Id, second.Id], "Pinned");
        source.SetOrder("Pinned", [second.Id, third.Id]);
        source.SetOrder(group.Key, [third.Id, first.Id, second.Id]);
        source.Remove([first.Id], true);
        source.Save(new Preferences { Paused = true, Exclusions = "sensitive-app", AutoPaste = false });
        byte[] Export()
        {
            using var stream = new MemoryStream();
            source.WriteArchive(stream);
            return stream.ToArray();
        }
        ArchiveFile Read(byte[] data)
        {
            using var stream = new MemoryStream(data, false);
            return ArchiveFile.Read(stream);
        }
        var bytes = Export();
        Check(!Encoding.UTF8.GetString(bytes).Contains(secret) && !Encoding.UTF8.GetString(bytes).Contains(group.Name) &&
            !Encoding.Unicode.GetString(bytes).Contains("本地标题"), "encrypted archive contents and names");
        var fresh = Export();
        Check(!bytes.SequenceEqual(fresh), "independent archives");
        var imported = Read(bytes);
        Check(imported.Entries.Length == 4 && imported.Groups[0].Name == group.Name &&
            imported.Entries.Single(c => c.Item.Id == first.Id).Item.Hidden, "archive counts and hidden state");
        Check(imported.Entries.Single(c => c.Item.Id == file.Id).Item.Paths.SequenceEqual(file.Paths), "file references only");
        using (var clean = new History(Path.Combine(path, "clean")))
        {
            Fails<OperationCanceledException>(() => clean.ImportArchive(imported, new CancellationToken(true)), "cancel archive import");
            Check(clean.Items.Length == 0, "cancel leaves library intact");
            var result = clean.ImportArchive(imported);
            Check(result.Added == 4 && result.Merged == 0 && clean.Groups[0].Key == group.Key && !clean.Groups.Any(g => g.Key == "Today"),
                "new library reproduces tab plan");
            Check(!clean.Settings.Paused && clean.Settings.AutoPaste && clean.Settings.Exclusions != "sensitive-app", "preferences excluded from backups");
            Check(clean.Groups.Last().Matches(first, DateTime.Now) && clean.Groups.Last().Matches(third, DateTime.Now), "smart rule roundtrip");
            Check(clean.Get(clean.Items.Single(c => c.Kind == Kind.Image).Id).Image!.SequenceEqual(png), "lossless PNG");
            Check(clean.Get(clean.Items.Single(c => c.HasFormatting).Id).Attachment!.SequenceEqual(rich.Attachment!), "native rich attachment");
            Check(clean.ImportArchive(imported).Merged == 4 && clean.Items.Length == 4, "repeat import merges all");
        }
        using (var existing = new History(Path.Combine(path, "existing")))
        {
            var conflict = new ClipGroup(group.Name);
            existing.SaveGroup(conflict);
            existing.Add(Text("unrelated"));
            var local = existing.Add(new Entry(Clip.FromText(secret, "local").With(time: first.CopiedUtc.AddDays(-1))), conflict.Key);
            existing.Rename(local.Id, "不能覆盖");
            var result = existing.ImportArchive(imported);
            var merged = existing.Get(local.Id).Item;
            Check(result.Added == 3 && result.Merged == 1 && existing.Items.Length == 5 && merged.Title == "不能覆盖" &&
                merged.Source == "notepad" && merged.Groups.Length == 2 && !merged.Hidden, "newer source plus local title and visible status");
            Check(existing.Groups.Single(g => g.Key == group.Key).Name == "相册资料 (2)", "same-name distinct groups remain independent");
            Check(existing.ImportArchive(imported).Merged == 4 && existing.Groups.Count(g => g.Name.StartsWith("相册资料")) == 2,
                "idempotent name conflict resolution");
        }
        using (var reopened = new History(Path.Combine(path, "existing")))
        {
            Kind[] Order(string key)
            {
                var g = reopened.Groups.Single(c => c.Key == key);
                return g.Arrange(reopened.Items.Where(c => g.Matches(c, DateTime.Now))).Select(c => c.Kind).ToArray();
            }
            Check(Order(group.Key).SequenceEqual([Kind.Image, Kind.Text, Kind.Text]) &&
                Order("Pinned").SequenceEqual([Kind.Text, Kind.Image]), "manual orders remap to new IDs and persist");
        }
        foreach (var malformed in new[] { Array.Empty<byte>(), bytes.Take(27).ToArray(), bytes.Take(bytes.Length - 5).ToArray(),
            bytes.Concat(new byte[] { 0 }).ToArray(), Encoding.UTF8.GetBytes("OCWIN-no") })
            Fails<InvalidDataException>(() => Read(malformed), "bad signature, truncation or trailing data");
        foreach (int offset in new[] { 6, 10, 23, bytes.Length / 2, bytes.Length - 2 })
        {
            byte[] copy = bytes.ToArray();
            copy[offset] ^= 0x64;
            Fails<InvalidDataException>(() => Read(copy), "version, nonce, frame length and ciphertext integrity");
        }
        int End(byte[] b, int pos) => pos + 4 + BitConverter.ToInt32(b, pos);
        int head = End(bytes, 23), one = End(bytes, head), two = End(bytes, one);
        var swapped = bytes.Take(head).Concat(bytes.Skip(one).Take(two - one)).Concat(bytes.Skip(head).Take(one - head))
            .Concat(bytes.Skip(two)).ToArray();
        Fails<InvalidDataException>(() => Read(swapped), "detect frame reordering");
        Fails<InvalidDataException>(() => Read(fresh.Take(End(fresh, 23)).Concat(bytes.Skip(head)).ToArray()), "detect cross-backup frame splicing");
        using var limited = new History(Path.Combine(path, "limited"));
        limited.Save(new Preferences { Limit = 100 });
        limited.AddSamples(Enumerable.Range(0, 100).Select(i => Text("item" + i)));
        Fails<InvalidOperationException>(() => limited.ImportArchive(imported), "quota failure cannot trim local records");
        Check(limited.Items.Length == 100 && limited.Groups.Length == 9 && !limited.Items.Any(c => c.Pinned), "rollback groups and clips together");
    }
}
