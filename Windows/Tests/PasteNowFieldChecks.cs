using System;
using System.IO;
using System.Linq;
using System.Text;
using OpenClipboard.Core;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckPasteNowFields(string path)
    {
        const string type = "com.example.raw.special";
        const string body = "short excerpt";
        static PasteNow.Incoming Read(string json) =>
            PasteNow.Read(new MemoryStream(Encoding.UTF8.GetBytes(json)));

        string json = MacExample().Replace("\"text\":\"short excerpt\"", "\"text\":\"short excerpt\",\"secondaryUniformType\":\"" + type + "\"");
        var data = Read(json);
        Clip Named(Clip[] rows) => rows.Single(c => c.Title == "备忘");
        var note = Named(data.Entries.Select(e => e.Item).ToArray());
        var picture = data.Entries.Single(e => e.Item.Kind == Kind.Image).Item;
        var color = data.Entries.Single(e => e.Item.Kind == Kind.Color).Item;
        Check(PasteNowFields.Body(note) == body && note.Text.StartsWith("OC-WIN-621-设计") &&
            PasteNowFields.Types(note) == ("public.utf8-plain-text", type), "native match subject independent of payload");
        Check(PasteNowFields.Body(picture) == null && PasteNowFields.Types(picture) == ("public.image", (string?)null),
            "no inferred secondary for a declared primary");
        Check(color.Portable is { UseText: true, Alternate: null } && PasteNowFields.Body(color) == color.Text,
            "reuse body when its text is equal");
        Check(PasteNowFields.Types(note.With(title: "方案", hidden: true)).Secondary == type &&
            PasteNowFields.Body(note.With(sample: true)) == body, "non-content changes preserve the imported fields");
        Check(note.HistoryBytes > note.Cost && new Capacity([note]).ProtectedText == note.HistoryBytes &&
            new Capacity([picture]).Images == picture.HistoryBytes, "retained subjects count against capacity");
        Check(PasteNowFields.Import(note, "bad type", type, "a\0hidden").Alternate == "a" &&
            !PasteNowFields.ValidType("a\u200Fb") && !PasteNowFields.ValidType(new string('字', 171)) &&
            PasteNowFields.ValidType(new string('a', 512)) && !PasteNowFields.ValidType(""), "bounded subjects and type identifiers");
        Fails<InvalidDataException>(() => new PasteNowFields("public.text", null, true, body), "ambiguous body mode");
        Fails<InvalidDataException>(() => new PasteNowFields("public.text", null, false, new string('a', Clip.MaxText + 1)),
            "limit the alternate body before persisting");
        Check(PasteNowFields.Types(Clip.FromText("#123ABC", "code")) == ("public.text", "com.apple.cocoa.pasteboard.color") &&
            PasteNowFields.Types(Clip.FromText("https://example.com/", "chrome")).Primary == "public.url" &&
            PasteNowFields.Types(Clip.FromText("example.txt", "code")).Primary == "public.text", "native portable classification");
        var files = Clip.FromFiles([@"Z:\sample.HEIC", @"\\server\share\image.png"], "explorer");
        Check(PasteNowFields.Body(files) == @"Z:\sample.HEIC" && PasteNowFields.Types(files) == ("public.file-url", "public.heic"),
            "first path only without inspecting disk");
        var newer = Read(json.Replace("\"timestamp\":42.125,", "\"timestamp\":44,")
            .Replace("\"removedFromAll\":true,\"listName\":\"设计\",\"sortOrder\":2", "\"text\":\"new excerpt\",\"removedFromAll\":true,\"listName\":\"设计\",\"sortOrder\":2")
            .Replace("\"checksum\":\"open-clipboard-2\",\"baseUniformType\":\"public.utf8-plain-text\",\"timestamp\":44,",
                "\"checksum\":\"open-clipboard-2\",\"baseUniformType\":\"public.utf8-plain-text\",\"timestamp\":45,"));
        byte[] archive;
        using (var db = new History(path))
        {
            db.ImportPasteNow(data);
            db.ImportPasteNow(data);
            Check(PasteNowFields.Body(Named(db.Items)) == body, "matching metadata survives identical import");
            using var stream = new MemoryStream();
            db.WriteArchive(stream);
            archive = stream.ToArray();
            Check(archive[6] == 5 && !Encoding.UTF8.GetString(archive).Contains(type), "encrypted v5 portable annotations");
        }
        var unpacked = ArchiveFile.Read(new MemoryStream(archive));
        Check(PasteNowFields.Body(Named(unpacked.Entries.Select(e => e.Item).ToArray())) == body &&
            PasteNowFields.Body(unpacked.Entries.Single(e => e.Item.Kind == Kind.Image).Item) == null &&
            unpacked.Entries.Single(e => e.Item.Kind == Kind.Color).Item.Portable!.UseText, "archive restores all subject modes");
        using (var copy = new History(Path.Combine(path, "copy")))
        {
            copy.ImportArchive(unpacked);
            Check(PasteNowFields.Types(Named(copy.Items)).Secondary == type, "native fields retained on archive merge");
        }
        using (var db = new History(path))
        {
            Check(PasteNowFields.Body(Named(db.Items)) == body && PasteNowFields.Types(Named(db.Items)).Secondary == type,
                "annotations read back from disk");
            using var stream = new MemoryStream();
            var export = PasteNow.Export(db.Groups, db.Items, null, c => db.Get(c.Id));
            Check(export.AlternateBodies == 1, "disclose distinct native subjects once per record on export");
            export.Write(stream);
            stream.Position = 0;
            var again = PasteNow.Read(stream);
            var output = Named(again.Entries.Select(e => e.Item).ToArray());
            Check(output.Text == note.Text && PasteNowFields.Body(output) == body && PasteNowFields.Types(output).Secondary == type,
                "portable round trip retains the distinct body and both types");
            Check(again.Entries.Single(e => e.Item.Text.StartsWith("file://")).Item.Kind == Kind.Text,
                "foreign references still copy out only as text");
            db.ImportPasteNow(newer);
            Check(PasteNowFields.Body(Named(db.Items)) == "new excerpt", "newer matching data wins");
            db.Edit(Named(db.Items).Id, "edited content");
            Check(Named(db.Items).Portable == null, "editing discards obsolete imported fields");
            db.Add(Text(color.Text));
        }
        using var reopened = new History(path);
        Check(Named(reopened.Items).Portable == null && PasteNowFields.Body(Named(reopened.Items)) == "edited content" &&
            reopened.Items.Single(c => c.Text == color.Text).Portable == null, "edited and recaptured rows forget old match subjects");
    }
}
