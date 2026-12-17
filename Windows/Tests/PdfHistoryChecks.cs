using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using ComData = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckPdfHistory(string root, bool fixture)
    {
        var bytes = SamplePdf();
        var settings = new Preferences();
        var input = new CaptureInput("reader", [PdfData.Mime]) { Pdf = (PdfData.Mime, [.. bytes, 0, 0]) };
        var entry = input.Filter(settings).Entries.Single();
        var item = entry.Item;
        Check(input.Size == bytes.Length + 2 && item.Kind == Kind.Pdf && item.KindName == "PDF" && !item.Editable &&
            item.Binary && item.Attached && item.Cost == bytes.Length && entry.Pdf!.SequenceEqual(bytes) &&
            entry.Image == null && item.Paths.Length == 0 && item.Thumbnail == null, "capture complete PDF without reading pages");
        Check(!PdfData.Complete(bytes.Take(bytes.Length - 2).ToArray()) && !PdfData.Complete(Pixels()), "reject truncated PDF");
        Check(new CaptureInput("reader", ["PDF"]) { Pdf = ("PDF", Pixels()) }.Filter(settings).Entries.Length == 0,
            "spoofed clipboard PDF skipped");
        Check(input.Filter(new() { Files = false }).Entries.Length == 0 && input.Filter(new() { Paused = true }).Entries.Length == 0 &&
            input.Filter(new() { Exclusions = "reader" }).Entries.Length == 0, "PDF capture policy");
        Check(input.Filter(new() { Images = false }).Entries.Length == 1, "PDF is not a bitmap");
        var exclude = RuleSuggestion.For(item).Single(r => r.Id == "Pdf");
        Check(exclude.Preselect && input.Filter(new() { Rules = [exclude.Rule] }).Match == exclude.Rule.Id,
            "exclude the whole raw PDF family");
        input.Text = "user-selected text";
        Check(input.Filter(settings).Entries.Single().Item.Text == input.Text, "text still takes precedence");
        input.Text = null;
        var big = new CaptureInput("reader", ["PDF"]) { Pdf = ("PDF", [.. bytes, .. Enumerable.Repeat((byte)32, 1048576)]) };
        Check(big.Filter(new() { ItemMiB = 1 }).Entries.Length == 0 && big.Filter(settings).Entries.Length == 1, "per-clip size cap");
        Fails<InvalidDataException>(() => Entry.FromPdf(bytes, "reader", "Some.Other.Object"), "format allowlist");
        Fails<InvalidDataException>(() => Entry.FromPdf(new byte[PdfData.HistoryLimit + 1], "reader", PdfData.Mime), "PDF history cap");
        var serialized = item.Serialize();
        Check(serialized[1] == (int)Kind.Text && serialized.Length < 400 && !Encoding.ASCII.GetString(serialized).Contains("Alpine light"),
            "v1 header is a small, backwards-readable format name");
        var restored = Clip.Deserialize(serialized, 1, DateTime.UtcNow.Ticks, false);
        Check(restored.MatchesPdf(bytes) && restored.WithColors(HexRecognition.Off).Kind == Kind.Pdf &&
            !restored.MatchesImage(bytes), "recognize PDF metadata after reload");
        Check(new SmartRule(RuleField.Kind, "文件").Matches(item, DateTime.Today) &&
            new SmartRule(RuleField.Extension, "*.PDF").Matches(item, DateTime.Today) &&
            !new SmartRule(RuleField.Kind, "文本").Matches(item, DateTime.Today), "files and PDF extension smart groups");
        var budget = new Capacity([restored.With(pinned: true)]);
        Check(budget.Total == bytes.Length && budget.Images == bytes.Length && budget.Text == 0 &&
            budget.Protected == bytes.Length && budget.ProtectedText == 0, "binary budget includes pinned PDF bytes");
        string path = Path.Combine(root, "reader");
        long id;
        using (var h = new History(path))
        {
            UseClassicGroupRules(h);
            id = h.Accept(input.Filter(settings)).Single().Id;
            h.Rename(id, "山海手记");
            h.Pin(id);
            var repeated = h.Add(Entry.FromPdf(bytes, "another", "PDF"));
            Check(repeated.Id == id && repeated.Pinned && repeated.Title == "山海手记" && h.Items.Length == 1,
                "same document in different formats deduplicates without losing pinned title");
            Fails<InvalidDataException>(() => h.Add(new Entry(item, Pixels())), "no attachment substitution");
            Fails<InvalidDataException>(() => h.Add(new Entry(item)), "no missing attachment");
            var removed = h.Delete(id);
            Check(h.Items.Length == 0 && removed.Pdf!.SequenceEqual(bytes), "delete retains undo bytes");
            h.Restore(removed);
        }
        var database = File.ReadAllBytes(Path.Combine(path, "history.sqlite"));
        Check(!Encoding.ASCII.GetString(database).Contains("Alpine light"), "PDF encrypted at rest");
        using var history = new History(path);
        var doc = history.Items.Single();
        Check(doc.Id == id && doc.Kind == Kind.Pdf && doc.Text == "PDF" && history.GetSelection([id], true).Pdf!.SequenceEqual(bytes),
            "plain-text preference cannot replace PDF bytes with a name");
        var saved = Path.Combine(root, Exports.Name(doc));
        Exports.Save(history.Get(id), saved, false);
        Check(saved.EndsWith("山海手记.pdf") && File.ReadAllBytes(saved).SequenceEqual(bytes), "export original PDF with title");
        Fails<InvalidOperationException>(() => Exports.Save(history.Get(id), saved + ".png", false), "refuse false PDF extension");
        Fails<InvalidDataException>(() => Exports.Save(new Entry(doc, Pixels()), saved, true), "recheck bytes before replacing");
        Check(File.ReadAllBytes(saved).SequenceEqual(bytes), "failed save preserved existing PDF");
        var formats = new StoredFormats(history.Get(id));
        Check(formats.Formats.Length == 1 && formats.Formats.Single().Name == "PDF" &&
            formats.Read(formats.Formats[0]).PdfBytes!.SequenceEqual(bytes), "inspector retained PDF representation");
        using var raw = new MemoryStream();
        formats.Export(raw);
        Check(Encoding.UTF8.GetString(raw.ToArray()).Replace("\\/", "/").Contains(Convert.ToBase64String(bytes)), "raw JSON bytes");
        using var backup = new MemoryStream();
        history.WriteArchive(backup);
        Check(backup.ToArray()[6] == 4 && !Encoding.ASCII.GetString(backup.ToArray()).Contains("Tidal charts"),
            "v4 only for encrypted PDF backup");
        backup.Position = 0;
        var archive = ArchiveFile.Read(backup);
        using var clean = new History(Path.Combine(root, "clean"));
        Check(clean.ImportArchive(archive).Added == 1 && clean.Items.Single().Title == "山海手记" &&
            clean.Get(clean.Items.Single().Id).Pdf!.SequenceEqual(bytes), "restore encrypted PDF archive");
        using var output = new MemoryStream();
        PasteNow.Export(history.Groups, history.Items, null, c => history.Get(c.Id)).Write(output);
        Check(Encoding.UTF8.GetString(output.ToArray()).Contains("\"baseUniformType\":\"com.adobe.pdf\""), "Apple PDF type");
        if (fixture)
        {
            Directory.CreateDirectory(".build/previews");
            File.WriteAllBytes(".build/previews/portable-pdf.json", output.ToArray());
        }
        output.Position = 0;
        var portable = PasteNow.Read(output);
        Check(portable.Skipped == 0 && portable.Entries.Single().Pdf!.SequenceEqual(bytes) &&
            portable.Entries.Single().Item.Digest == doc.Digest, "PDF portable round trip");
        var source = new System.Windows.DataObject();
        source.SetData(PdfData.Mime, new MemoryStream(bytes), false);
        Check(SystemClipboard.CanImportDrop((ComData)source), "PDF-only drop advertised");
        var drop = SystemClipboard.ImportDrop((ComData)source, "reader", settings);
        Check(drop.Filter(settings).Entries.Single().Pdf!.SequenceEqual(bytes), "raw PDF dragged from another application");
        Fails<InvalidOperationException>(() => SystemClipboard.ImportDrop((ComData)source, "reader", new() { Files = false }),
            "disabled native PDF drop");
    }

    private static void CheckPdfClipboard(IntPtr owner)
    {
        var bytes = SamplePdf();
        foreach (var name in PdfData.Names)
        {
            uint id = SystemClipboard.RegisterClipboardFormat(name);
            uint seq = SystemClipboard.WriteFormats(owner, new Dictionary<uint, byte[]> { [id] = bytes }, SystemClipboard.Sequence);
            var input = SystemClipboard.Read(seq, new(), IntPtr.Zero).Entries.Single();
            Check(input.Item.Kind == Kind.Pdf && input.Item.Text == name && input.Pdf!.SequenceEqual(bytes),
                "native capture " + name);
            Check(SystemClipboard.Read(seq, new() { Files = false }, IntPtr.Zero).Entries.Length == 0, "disabled native capture " + name);
            var policy = new Preferences { Rules = [new(ExclusionField.Format, Comparison.Exact, name)] };
            Check(SystemClipboard.Read(seq, policy, IntPtr.Zero).Entries.Length == 0, "excluded native PDF " + name);
            SystemClipboard.Write(owner, input, seq, true);
            var index = SystemClipboard.Inspect(new());
            Check(index.Formats.All(f => f.Pdf) && index.Formats.Any(f => f.Name == name) &&
                index.Formats.Any(f => f.Name == PdfData.Mime) && index.Formats.Any(f => f.Name == PdfData.Native),
                "native aliases with no file or text fabrication");
            foreach (var format in index.Formats)
            {
                var raw = SystemClipboard.InspectFormat(new(), index, format).PdfBytes!;
                Check(PdfData.FromClipboard(raw).SequenceEqual(bytes), "pasted PDF matches exact source for " + format.Name);
            }
        }
    }
}
