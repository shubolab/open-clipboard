using System;
using System.Linq;
using OpenClipboard.Core;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckBatch(string path)
    {
        long first, second, third;
        using (var history = new History(path))
        {
            third = history.Add(Text("https://example.test/path")).Id;
            second = history.Add(Entry.FromText("二 🌿", "chrome", FormattedHtml("<i>二 🌿</i>"), null)).Id;
            first = history.Add(Text("one\r\nnew line ")).Id;
            history.Pin(first);
            var batch = history.GetSelection([first, second, third]);
            Check(batch.Item.Text == "one\r\nnew line \r\n二 🌿\r\nhttps://example.test/path" &&
                batch.Item.HasFormatting, "join selected text in supplied order without rewriting whitespace");
            var parts = StyledText.Read(batch);
            Check(parts.Pieces.Count == 3 && parts.Pieces[1].Style.Italic && parts.Pieces[1].Text == "二 🌿",
                "selection retains supported inline formats and no style leaks between records");
            var simple = history.GetSelection([first, second, third], plain: true);
            Check(simple.Item.Text == batch.Item.Text && !simple.Item.HasFormatting, "explicit plain batch keeps identical visible text");
            Check(history.GetSelection([second]).Item.HasFormatting, "single rich selection keeps formatting");
            var plain = history.GetSelection([second], plain: true);
            Check(!plain.Item.HasFormatting && plain.Attachment == null && plain.Item.Text == "二 🌿",
                "explicit plain single item skips native data and preserves its Unicode text");
            Fails<OperationCanceledException>(() => history.GetSelection([first, second], token: new(true)),
                "cancel a pending rich selection without reading attachments");
            var a = history.Add(new Entry(Clip.FromFiles([@"C:\one.txt", @"C:\二.txt"], "explorer"))).Id;
            var b = history.Add(new Entry(Clip.FromFiles([@"D:\three.txt"], "explorer"))).Id;
            var files = history.GetSelection([a, b]);
            Check(files.Item.Paths.SequenceEqual(new[] { @"C:\one.txt", @"C:\二.txt", @"D:\three.txt" }),
                "flatten file lists in display order");
            var png = Pixels();
            var picture = history.Add(new Entry(Clip.FromImage(png, "paint"), png)).Id;
            Fails<InvalidOperationException>(() => history.GetSelection([a, first]), "no partial file and text mix");
            Fails<InvalidOperationException>(() => history.GetSelection([picture, second]), "no dropped images");
            Fails<InvalidOperationException>(() => history.GetSelection([a, b, long.MaxValue]), "no stale selection");
            Fails<InvalidOperationException>(() => history.GetSelection([a, a]), "unique selection");
            var wide = history.Add(Text(new string('x', Clip.MaxText))).Id;
            var large = history.GetSelection([wide, second, third]);
            Check(!large.Item.HasFormatting && large.Item.Text == new string('x', Clip.MaxText) +
                "\r\n二 🌿\r\nhttps://example.test/path" && history.Get(second).Item.HasFormatting,
                "large rich batch falls back to complete Unicode without touching original");
            Fails<System.IO.InvalidDataException>(() => large.Item.Serialize(), "transient batch cannot become one stored record");
            var widePlain = history.GetSelection([second, wide], true);
            Check(widePlain.Item.Text == "二 🌿\r\n" + new string('x', Clip.MaxText), "explicit plain text above draft limit");
            var mixed = new[] { first, second, third }.Select(i => history.Get(i).Item).ToArray();
            int length = System.Text.Encoding.UTF8.GetByteCount(batch.Item.Text);
            Check(TextOutput.Combine(mixed, c => c.Text, limit: length) == batch.Item.Text, "exact UTF-8 cap");
            Fails<InvalidOperationException>(() => TextOutput.Combine(mixed, c => c.Text, limit: length - 1),
                "UTF-8 counts CRLF and supplementary characters");
            using (var cancel = new System.Threading.CancellationTokenSource())
                Fails<OperationCanceledException>(() => TextOutput.Combine(mixed, c =>
                {
                    if (c.Id == third) cancel.Cancel();
                    return c.Text;
                }, cancel.Token), "cancellation before final buffer");

            var many = history.Add(new Entry(Clip.FromFiles(Enumerable.Range(0, Clip.MaxFiles).Select(n => @"C:\" + n).ToArray(), "explorer"))).Id;
            Fails<InvalidOperationException>(() => history.GetSelection([many, a]), "bound file count");
            var order = history.Items.Select(c => c.Id).ToArray();
            Fails<InvalidOperationException>(() => history.Used(first, long.MaxValue), "rollback stale batch");
            Fails<InvalidOperationException>(() => history.Used(first, first), "repeated use requires a unique selection");
            Check(order.SequenceEqual(history.Items.Select(c => c.Id)), "stale batch leaves previous order intact");
            var oldItems = history.Items;
            Check(history.Settings.KeepOrder, "new library keeps copy order on reuse");
            history.Used(first, second, third);
            Check(history.Items.SequenceEqual(oldItems), "preserve every timestamp and position on reuse");
            var sample = history.Add(new Entry(Text("sample").Item.With(sample: true, time: DateTime.UtcNow.AddMinutes(-10))));
            history.Used(sample.Id, first);
            var promoted = history.Items.Single(c => c.Id == sample.Id);
            Check(!promoted.Sample && promoted.CopiedUtc == sample.CopiedUtc && history.Items.Last() == promoted,
                "a used sample becomes permanent without moving to the front");
            history.Delete(sample.Id);
            var settings = history.Settings.Clone();
            settings.KeepOrder = false;
            history.Save(settings);
            history.Used(first, second, third);
            Check(history.Items.Length == order.Length && history.Items[0].Pinned, "no merged history entry and no lost pins");
        }
        using var reloaded = new History(path);
        Check(!reloaded.Settings.KeepOrder, "move reused option survives restart");
        using var legacy = new System.IO.MemoryStream(System.Text.Encoding.UTF8.GetBytes("{\"Limit\":300,\"PlainText\":true}"));
        var previous = (Preferences)new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(Preferences)).ReadObject(legacy);
        previous.Validate();
        Check(previous.PlainText && !previous.KeepOrder, "missing preference retains old Windows order");
        Check(reloaded.Items.Take(3).Select(c => c.Id).SequenceEqual(new[] { first, second, third }),
            "reload keeps batch order");
        Check(reloaded.Get(second).Item.HasFormatting && reloaded.Get(second).Attachment != null, "batch retains originals");
    }
}
