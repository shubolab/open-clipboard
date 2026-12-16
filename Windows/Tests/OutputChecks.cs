using System;
using System.IO;
using System.Linq;
using System.Threading;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.Tests;

internal static partial class Program
{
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
