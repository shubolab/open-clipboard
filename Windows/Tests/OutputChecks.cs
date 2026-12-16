using System;
using System.IO;
using System.Linq;
using System.Threading;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckColorModes(string path)
    {
        const string bare = " \t6AbE4F  ";
        var codes = new[] { "ABC", "abcd", "g01234", "00112233", "AＢCE01", "##FFee33", "ab cd ef", "🧭", "ff00aa\n00ff22" };
        Check(codes.All(s => Text(s).Item.WithColors(HexRecognition.IncludeBare).Kind == Kind.Text),
            "only a whole six digit ASCII hex token is a bare color");
        var invalid = new Preferences { HexMode = (HexRecognition)33 };
        invalid.Validate();
        Check(invalid.HexMode == HexRecognition.WithHash, "future color mode falls back to original behavior");
        var color = new SmartRule(RuleField.Kind, "颜色");
        using var archive = new MemoryStream();
        long id;
        using (var history = new History(path))
        {
            var text = history.Add(Text(bare));
            id = text.Id;
            var hash = history.Add(Text("#e1A"));
            Check(text.Kind == Kind.Text && hash.Kind == Kind.Color, "old profiles accept only prefixed colors");
            history.SetMembership([id], "Pinned");
            history.Rename(id, "草地");
            var next = history.Settings.Clone();
            next.HexMode = HexRecognition.IncludeBare;
            history.Save(next);
            var sample = history.Get(id).Item;
            Check(sample.Kind == Kind.Color && sample.Pinned && sample.Title == "草地" && sample.Text == bare &&
                text.Kind == Kind.Text && sample.Digest == text.Digest && color.Matches(sample, DateTime.Today),
                "recognition changes old rows without changing identity or old snapshots");
            Check(TextOutput.Format([sample, hash], OutputFormat.Hex) == "#6ABE4F\r\n#EE11AA" &&
                TextOutput.Format([sample], OutputFormat.Rgb) == "rgb(106, 190, 79)" &&
                history.GetSelection([id]).Item.Text == bare && history.GetSelection([id], true).Item.Text == bare,
                "explicit normalization only, ordinary and plain copy retain exact whitespace and case");
            var recopy = history.Add(new Entry(Clip.FromText(bare, "notepad")));
            Check(recopy.Id == id && recopy.Kind == Kind.Color && recopy.Title == "草地" && history.Items.Length == 2,
                "recapture a bare color without duplicates");
            var plain = history.Add(Text("not a color"));
            Check(history.Edit(plain.Id, "000000").Kind == Kind.Color && history.Get(plain.Id).Item.Kind == Kind.Color,
                "edit to a bare black color");
            var rich = Entry.FromText("ffeeCC", "chrome", FormattedHtml("<b>ffeeCC</b>"), null);
            var marked = history.Add(rich);
            Check(marked.HasFormatting && marked.Kind == Kind.Color &&
                history.Get(marked.Id).Attachment!.SequenceEqual(rich.Attachment!), "formatting of a hex selection remains intact");
            var bookmark = Entry.FromText("ABCDEF", "chrome", FormattedHtml("<a href='https://example.org/'>ABCDEF</a>"), null);
            Check(history.Add(bookmark).Kind == Kind.Link, "linked hex labels retain their destination");
            history.WriteArchive(archive);
        }
        archive.Position = 0;
        var restored = ArchiveFile.Read(archive);
        Check(restored.Entries.Single(e => e.Item.Id == id).Item.Kind == Kind.Text &&
            restored.Entries.Single(e => e.Item.Id == id).Item.Text == bare, "backup retains original body classification");
        using var store = new History(path);
        Check(store.Settings.HexMode == HexRecognition.IncludeBare && store.Get(id).Item.Kind == Kind.Color,
            "persist detection preference and apply on startup");
        var removed = store.DeleteMany([id]);
        var disabled = store.Settings.Clone();
        disabled.HexMode = HexRecognition.Off;
        store.Save(disabled);
        store.RestoreMany(removed);
        Check(store.Items.All(c => c.Kind != Kind.Color) && store.Get(id).Item.Pinned &&
            store.Add(Text("#e1A")).Kind == Kind.Text && store.Add(Text("#abcdef")).Kind == Kind.Text,
            "disable affects metadata, new captures, duplicates and undo together");
        var reset = store.Settings.Clone();
        reset.HexMode = HexRecognition.WithHash;
        store.Save(reset);
        Check(store.Items.Count(c => c.Kind == Kind.Color) == 2 && store.Get(id).Item.Kind == Kind.Text,
            "restore legacy prefixed colors without changing storage");
    }

    private static void CheckOutputs()
    {
        Clip[] notes = [Text("  设计  \r\n\r\n开发\n").Item, Text("  测试 \r部署\u2028🧭").Item];
        string numbered = TextOutput.Format(notes, OutputFormat.Numbered);
        Check(numbered == "1. 设计\r\n3. 开发\r\n4. 测试\r\n5. 部署\r\n6. 🧭\r\n",
            "count empty lines, CRLF once, continue numbering between records");
        Check(TextOutput.Format(notes, OutputFormat.Dash) == "- 设计\r\n- 开发\r\n- 测试\r\n- 部署\r\n- 🧭\r\n",
            "dash text conversion");
        Check(TextOutput.Format([notes[0]], OutputFormat.Star) == "* 设计\r\n* 开发\r\n", "star text conversion");
        Clip[] markers = [Text("  - 设计 - 开发 \r\n\r\n3. 记录\n* 参考\n- [x] 完成\r\n100. 年份\r\n+ 文案").Item];
        Check(!TextOutput.Marked(notes) && TextOutput.Marked(markers), "contextual list styles");
        Check(TextOutput.Format(markers, OutputFormat.RemoveMarkers) ==
            "设计 - 开发\r\n\r\n记录\r\n参考\r\n[x] 完成\r\n100. 年份\r\n+ 文案\r\n", "only supported leading markers");
        Fails<InvalidOperationException>(() => TextOutput.Format(notes, OutputFormat.Numbered, limit: 6), "no partial UTF8 output");
        var canceled = new CancellationToken(true);
        Fails<OperationCanceledException>(() => TextOutput.Format(notes, OutputFormat.Numbered, canceled), "cancel formatting");
        Fails<OperationCanceledException>(() => TextOutput.Marked(notes, canceled), "cancel detection");
        var titled = Text("https://example.org/a(b)").Item.With(title: "工作 [a_b]!");
        var pair = Text("https://example.org/1\r\nhttps://example.org/2").Item;
        Check(pair.Kind == Kind.Link && TextOutput.Links(pair.Text).Length == 2, "multiple web addresses recognized");
        Check(TextOutput.Format([titled, pair], OutputFormat.Markdown) ==
            "[工作 \\[a\\_b\\]\\!](https://example.org/a%28b%29)\r\n" +
            "[https://example.org/1](https://example.org/1)\r\n[https://example.org/2](https://example.org/2)",
            "markdown title and destination escaping, per-address fallback");
        Check(TextOutput.Links("https://example.org/\r\nfile:///test").Length == 0 &&
            TextOutput.Links(string.Join("\n", Enumerable.Repeat("https://example.org", 129))).Length == 0,
            "mixed or incomplete URL groups are never actionable");
        Fails<InvalidOperationException>(() => TextOutput.Format([titled, notes[0]], OutputFormat.Markdown), "invalid markdown inputs cancel batch");
        var a = Clip.FromFiles([@"C:\docs\one.txt", @"C:\docs\two.pdf"], "explorer");
        var b = Clip.FromFiles([@"C:\docs\two.pdf"], "explorer");
        Check(TextOutput.Format([b, a], OutputFormat.Paths) == b.Text + "\r\n" + a.Text, "path list keeps duplicates");
        Fails<InvalidOperationException>(() => TextOutput.Format([a, notes[0]], OutputFormat.Paths), "all paths required");
        Check(TextOutput.Format([Text("#aB0").Item], OutputFormat.Hex) == "#AABB00" &&
            TextOutput.Format([Text("#7164E8").Item], OutputFormat.Rgb) == "rgb(113, 100, 232)", "hex and RGB conversion");
        Check(notes[0].Text == "  设计  \r\n\r\n开发\n" && titled.Title == "工作 [a_b]!", "formatting preserves snapshots");
    }

    private static void CheckExports(string folder)
    {
        var entry = new Entry(Text("笔记\r\n🎨 结尾  ").Item.With(title: "不能含有*或/"));
        var path = Path.Combine(folder, Exports.Name(entry.Item));
        Check(!Path.GetFileName(path).Contains("*") && Path.GetDirectoryName(path) == folder, "safe filename");
        Exports.Save(entry, path, false);
        Check(File.ReadAllText(path) == entry.Item.Text, "full utf8 export");
        Fails<IOException>(() => Exports.Save(Text("different"), path, false), "do not overwrite a new file");
        Fails<InvalidOperationException>(() => Exports.WriteFile(path, true, stream =>
        {
            stream.WriteByte(5);
            throw new InvalidOperationException();
        }), "partial export fails");
        Check(File.ReadAllText(path) == entry.Item.Text && !Directory.GetFiles(folder, "*.tmp").Any(), "failed export leaves original intact");
        Exports.Save(Text("replacement"), path, true);
        Check(File.ReadAllText(path) == "replacement", "replace confirmed file");
        Fails<InvalidOperationException>(() => Exports.Save(entry, path + ".exe", false), "only data extensions");
        byte[] png = Pixels();
        string photo = Path.Combine(folder, "photo.png");
        Exports.Save(new Entry(Clip.FromImage(png, "app"), png), photo, false);
        Check(File.ReadAllBytes(photo).SequenceEqual(png), "export original png without thumbnail loss");
        Check(Exports.ValidPath(@"C:\two words\图片.jpg") && !Exports.ValidPath(@"\\.\device") &&
            !Exports.ValidPath("\"arg\"") && !Exports.ValidPath("unqualified"), "reveal only absolute file paths");
    }
}
