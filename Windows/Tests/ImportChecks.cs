using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using OpenClipboard.Core;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckTextImports(string path)
    {
        using var history = new History(path);
        string file = Path.Combine(path, "list.txt");
        var group = new ClipGroup("书签");
        history.SaveGroup(group);
        var entry = history.Add(Text("第一条"), "Pinned");
        history.Rename(entry.Id, "原来的说明");
        File.WriteAllText(file, "第一条\r\n \r\n  原样\t🐦  \n第一条\nhttps://example.org/\n#FFbb12\r", new UTF8Encoding(true));
        var batch = TextLines.Read(file);
        Check(batch.DuplicateCount == 1 && batch.Items.Length == 4 && batch.Items[1].Text == "  原样\t🐦  ",
            "ignore blank lines and BOM and preserve original whitespace");
        File.WriteAllText(file, "later modification");
        var result = history.ImportLines(batch, group.Key);
        Check(result.Added == 3 && result.Merged == 1 && history.Items.Select(c => c.Text).SequenceEqual(batch.Items.Select(c => c.Text)),
            "import exactly the previewed lines in file order");
        Check(history.Items.All(c => c.Groups.Contains(group.Key)) && history.Items[0].Pinned &&
            history.Items[0].Title == "原来的说明" && history.Items[2].Kind == Kind.Link && history.Items[3].Kind == Kind.Color,
            "title, pin and classification");
        var merged = history.ImportLines(batch, "Pinned");
        Check(merged.Merged == 4 && history.Items.Length == 4 && history.Items.All(c => c.Pinned), "merge with pins");
        Fails<InvalidOperationException>(() => history.ImportLines(batch, "missing"), "deleted destination");
        File.WriteAllBytes(file, [0x66, 0xFF]);
        Fails<InvalidDataException>(() => TextLines.Read(file), "strict UTF-8");
        File.WriteAllText(file, "UTF16", Encoding.Unicode);
        Fails<InvalidDataException>(() => TextLines.Read(file), "do not auto-detect UTF-16");
        foreach (var bad in new[] { "\n\r\n   \n", "a\0b", new string('a', Clip.MaxCapturedText + 1), string.Concat(Enumerable.Repeat("a\n", 10001)) })
        {
            File.WriteAllText(file, bad);
            Fails<InvalidDataException>(() => TextLines.Read(file), "reject unsupported text batch before writing");
        }
        string longLine = new string('a', Clip.MaxText + 1);
        File.WriteAllText(file, longLine + "\n第二行");
        var wide = TextLines.Read(file);
        Check(wide.Items.Length == 2 && wide.Items[0].Text == longLine, "import a plain line above the rich draft cap");
        Fails<InvalidDataException>(() => TextLines.Read(file, itemMiB: 1), "per-row UTF-16 limit as well as file bytes");
        Fails<InvalidDataException>(() => wide.CheckSize(1), "recheck row limit on confirm");
        using (var stream = File.Create(file)) stream.SetLength(TextLines.MaxBytes + 1);
        Fails<InvalidDataException>(() => TextLines.Read(file), "bounded read");
        Fails<InvalidDataException>(() => TextLines.Read(file, itemMiB: 0), "unlimited custom setting keeps hard cap");
        Fails<OperationCanceledException>(() => TextLines.Read(file + ".absent", new CancellationToken(true)), "cancel before opening");
        string exact = string.Concat(Enumerable.Repeat(new string('t', 1023) + "\n", 1024));
        File.WriteAllText(file, exact, new UTF8Encoding(false));
        Check(TextLines.Read(file, itemMiB: 1).Items.Length == 1, "one MiB inclusive, before removing duplicates");
        File.AppendAllText(file, " ");
        Fails<InvalidDataException>(() => TextLines.Read(file, itemMiB: 1), "measure input bytes including blank lines");
        var reviewed = TextLines.Read(file, itemMiB: 2);
        Check(TextLines.Read(file, itemMiB: 0).Items.Length == 1, "custom limit off accepts file over one MiB");
        history.Save(new Preferences { ItemMiB = 1 });
        Fails<InvalidDataException>(() => history.ImportLines(reviewed, group.Key), "enforce current limit at confirmation");
        Check(history.Items.Length == 4, "change of size setting leaves existing group intact");
        File.WriteAllLines(file, Enumerable.Range(1, 101).Select(i => "记录 " + i));
        history.Save(new Preferences { Limit = 100 });
        var tooMany = TextLines.Read(file);
        Fails<InvalidOperationException>(() => history.ImportLines(tooMany, "All"), "no silent trimming during import");
        Fails<OperationCanceledException>(() => history.ImportLines(tooMany, "Pinned", new CancellationToken(true)), "cancel import");
        Check(history.Items.Length == 4 && history.Items.All(c => c.Pinned), "rollback import");
        history.ImportLines(tooMany, group.Key);
        Check(history.Items.Length == 105 && history.Items[0].Text == "记录 1", "protected import over ordinary count");
    }
}
