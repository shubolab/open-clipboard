using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace OpenClipboard.Core;

// A bounded data format, deliberately independent of the live SQLite schema.
// DPAPI associated entropy binds each block to the archive nonce and position.
// The encrypted manifest fixes the block count, so removal, reordering or
// splicing a block from another backup fails before we offer an import.
internal sealed class ArchiveFile
{
    private const int MaxEntries = 100000, MaxGroups = 2048, MaxFrame = 16 * 1024 * 1024;
    // Long plain records can use three UTF-8 bytes per UTF-16 code unit.
    // Leave room for the bounded alternate text, memberships and DPAPI.
    private const int LongFrame = 3 * Clip.MaxCapturedText + 3 * 1024 * 1024;
    private const long MaxFile = 256L * 1024 * 1024;
    private static string Invalid => Words.ArchiveInvalid;
    private enum Revision : byte { Initial = 1, Snapshots, Hints, Pdf, Portable, Vectors, VectorImages, ExtendedImages, ImageGroups, LongText, MultipleKinds }
    private static readonly byte[] Signature = Encoding.ASCII.GetBytes("OCWIN\x1a");
    private static readonly UTF8Encoding Utf8 = new(false, true);
    public ClipGroup[] Groups { get; }
    public Entry[] Entries { get; }
    public DateTime CreatedUtc { get; }

    private ArchiveFile(ClipGroup[] groups, Entry[] entries, DateTime created)
    {
        Groups = groups;
        Entries = entries;
        CreatedUtc = created;
    }

    private static InvalidDataException Bad() => new(Invalid);

    private static int Count(BinaryReader input, int limit)
    {
        int count = input.ReadInt32();
        return count >= 0 && count <= limit ? count : throw Bad();
    }

    private static byte[] Bytes(BinaryReader input, int count)
    {
        if (input.BaseStream.Length - input.BaseStream.Position < count) throw Bad();
        var bytes = input.ReadBytes(count);
        return bytes.Length == count ? bytes : throw Bad();
    }

    private static void Put(BinaryWriter writer, string value, int limit)
    {
        if (value.Length > limit) throw new InvalidDataException(Words.ArchiveFieldTooLong);
        var bytes = Utf8.GetBytes(value);
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    private static string ReadString(BinaryReader input, int limit)
    {
        string text = Utf8.GetString(Bytes(input, Count(input, 3 * limit)));
        return text.Length <= limit && !text.Contains('\0') ? text : throw Bad();
    }

    private static void Pack(BinaryWriter output, byte[] salt, int index, Action<BinaryWriter> write, int limit = MaxFrame)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Utf8, true);
        write(writer);
        writer.Flush();
        if (stream.Length > limit - 1024) throw new InvalidDataException(Words.ArchiveBlockTooLarge);
        var encrypted = ProtectedData.Protect(stream.ToArray(), [.. salt, .. BitConverter.GetBytes(index)], DataProtectionScope.CurrentUser);
        if (encrypted.Length > limit || output.BaseStream.Position + encrypted.Length + 4 > MaxFile)
            throw new InvalidDataException(Words.ArchiveTooLarge);
        output.Write(encrypted.Length);
        output.Write(encrypted);
    }

    private static T Unpack<T>(BinaryReader input, byte[] salt, int index, Func<BinaryReader, T> read, int limit = MaxFrame)
    {
        var encrypted = Bytes(input, Count(input, limit));
        var plain = ProtectedData.Unprotect(encrypted, [.. salt, .. BitConverter.GetBytes(index)], DataProtectionScope.CurrentUser);
        using var stream = new MemoryStream(plain, false);
        using var reader = new BinaryReader(stream, Utf8);
        var item = read(reader);
        if (stream.Position != stream.Length) throw Bad();
        return item;
    }

    internal static void Write(Stream output, ClipGroup[] groups, Clip[] items,
        Func<Clip, Entry> load, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (items.Length > MaxEntries || groups.Length > MaxGroups)
            throw new InvalidDataException(Words.ArchiveLimits);
        if (items.Sum(c => (long)(c.Thumbnail?.Length ?? 0)) > 96L * 1024 * 1024)
            throw new InvalidDataException(Words.ArchiveThumbnails);
        using var file = new BinaryWriter(output, Utf8, true);
        byte[] salt = Guid.NewGuid().ToByteArray();
        var images = items.Select(SnapshotVersion).DefaultIfEmpty(Revision.Initial).Max();
        bool multipleKinds = groups.Any(g => g.Rules.Any(r => r.MultipleKinds));
        bool longText = multipleKinds || items.Any(item => item.LongText);
        bool grouped = items.Any(item => item.IsImageGroup);
        bool extended = images >= Revision.ExtendedImages;
        bool nativeVector = items.Any(item => item.Vector);
        bool vectors = longText || grouped || nativeVector || images >= Revision.Vectors;
        bool portable = vectors || items.Any(c => c.Portable != null) || groups.Any(g => g.Rules.Any(r => r.NeedsPortableArchive));
        bool documents = portable || items.Any(c => c.Kind == Kind.Pdf);
        bool hints = documents || items.Any(c => c.SuggestedFormats.Length != 0);
        bool snapshots = hints || items.Any(c => c.FileImages.Length != 0);
        if (items.Sum(c => (long)c.SnapshotBytes) > History.SnapshotBudget) throw FileSnapshot.Invalid();
        var revision = multipleKinds ? Revision.MultipleKinds : longText ? Revision.LongText : grouped ? Revision.ImageGroups :
            extended ? Revision.ExtendedImages : nativeVector ? Revision.VectorImages : vectors ? Revision.Vectors :
            portable ? Revision.Portable : documents ? Revision.Pdf :
            hints ? Revision.Hints : snapshots ? Revision.Snapshots : Revision.Initial;
        salt = [.. Signature, (byte)revision, .. salt];
        file.Write(salt);
        Pack(file, salt, 0, writer =>
        {
            writer.Write(DateTime.UtcNow.Ticks);
            writer.Write(items.Length);
            writer.Write(groups.Length);
            foreach (var group in groups)
            {
                token.ThrowIfCancellationRequested();
                Put(writer, group.Key, 64);
                Put(writer, group.Name, 40);
                writer.Write(group.Any);
                writer.Write(group.Rules.Length);
                foreach (var rule in group.Rules)
                {
                    writer.Write((byte)rule.Field);
                    Put(writer, rule.Value, SmartRule.ValueLimit(rule.Field));
                }
                // Remove deleted IDs and place not-yet-ranked members exactly
                // where they appear in the list at the instant of export.
                long[] order = !group.CanAdd || group.Order.Length == 0 ? [] :
                    group.Arrange(items.Where(c => group.Matches(c, DateTime.Today))).Select(c => c.Id).ToArray();
                writer.Write(order.Length);
                foreach (long id in order) writer.Write(id);
            }
        });
        int index = 0;
        foreach (var item in items)
        {
            token.ThrowIfCancellationRequested();
            Pack(file, salt, ++index, writer =>
            {
                writer.Write(item.Id);
                writer.Write(item.CopiedUtc.Ticks);
                writer.Write((byte)item.ArchiveKind);
                writer.Write(item.Pinned);
                writer.Write(item.Hidden);
                writer.Write(item.Sample);
                Put(writer, item.Title, 120);
                Put(writer, item.Source, 1024);
                Put(writer, item.Text, item.Kind == Kind.Files ? Clip.MaxPathText : item.LongText ? Clip.MaxCapturedText : Clip.MaxText);
                writer.Write(item.Groups.Length);
                foreach (string key in item.Groups) Put(writer, key, 64);
                byte[]? attachment = item.Attached ? load(item).Attachment : null;
                if (item.Attached && attachment == null)
                    throw new InvalidDataException(Words.ArchiveAttachment);
                if (item.Kind == Kind.Pdf && !item.MatchesPdf(attachment!)) throw PdfData.Invalid();
                if (item.Vector) item.VerifiedVector(attachment!);
                if (item.IsImageGroup) ImageGroup.Verified(item, attachment);
                writer.Write(attachment?.Length ?? 0);
                if (attachment != null) writer.Write(attachment);
                if (snapshots && item.Kind == Kind.Files)
                {
                    var images = item.FileImages.Length == 0 ? [] : load(item).Snapshots;
                    if (images.Length != item.FileImages.Length) throw FileSnapshot.Invalid();
                    writer.Write(images.Length);
                    for (int n = 0; n < images.Length; ++n)
                    {
                        token.ThrowIfCancellationRequested();
                        var image = images[n];
                        if (image.Slot.Index != item.FileImages[n].Index || image.Bytes.Length != item.FileImages[n].Size)
                            throw FileSnapshot.Invalid();
                        writer.Write(image.Slot.Index);
                        writer.Write(image.Bytes.Length);
                        writer.Write(image.Bytes);
                    }
                }
                if (hints)
                {
                    var names = FormatHints.Validate(item.SuggestedFormats);
                    writer.Write(names.Length);
                    foreach (string name in names) Put(writer, name, FormatHints.MaxLength);
                }
                if (portable)
                {
                    writer.Write(item.Portable != null);
                    if (item.Portable is { } fields)
                    {
                        Put(writer, fields.Primary, 512);
                        Put(writer, fields.Secondary ?? "", 512);
                        writer.Write((byte)(fields.UseText ? 1 : fields.Alternate != null ? 2 : 0));
                        if (fields.Alternate != null) Put(writer, fields.Alternate, Clip.MaxText);
                    }
                }
            }, item.LongText ? LongFrame : MaxFrame);
        }
        token.ThrowIfCancellationRequested();
    }

    private static Revision SnapshotVersion(Clip item)
    {
        if (item.FileImages.Length == 0) return Revision.Initial;
        var paths = item.Paths;
        var revision = Revision.Snapshots;
        foreach (var slot in item.FileImages)
        {
            string path = paths[slot.Index];
            if (FileSnapshot.Extended(path)) return Revision.ExtendedImages;
            if (FileSnapshot.Vector(path)) revision = Revision.Vectors;
        }
        return revision;
    }

    internal static ArchiveFile Read(Stream stream, CancellationToken token = default)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            if (!stream.CanSeek || stream.Length > MaxFile) throw Bad();
            using var file = new BinaryReader(stream, Utf8, true);
            if (!Bytes(file, Signature.Length).SequenceEqual(Signature)) throw Bad();
            var revision = (Revision)file.ReadByte();
            if (revision < Revision.Initial || revision > Revision.MultipleKinds) throw Bad();
            bool portable = revision >= Revision.Portable;
            byte[] salt = [.. Signature, (byte)revision, .. Bytes(file, 16)];
            var (created, count, groups) = Unpack(file, salt, 0, input =>
            {
                var date = new DateTime(input.ReadInt64(), DateTimeKind.Utc);
                int size = Count(input, MaxEntries);
                var definitions = new ClipGroup[Count(input, MaxGroups)];
                for (int i = 0; i < definitions.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var key = ReadString(input, 64);
                    var name = ReadString(input, 40);
                    bool any = input.ReadBoolean();
                    var rules = new SmartRule[Count(input, 32)];
                    for (int r = 0; r < rules.Length; r++)
                    {
                        var field = (RuleField)input.ReadByte();
                        rules[r] = new SmartRule(field, ReadString(input, portable ? SmartRule.ValueLimit(field) : 1024));
                        if (!portable && rules[r].NeedsPortableArchive) throw Bad();
                        if (revision < Revision.MultipleKinds && rules[r].MultipleKinds) throw Bad();
                    }
                    var order = new long[Count(input, size)];
                    for (int j = 0; j < order.Length; j++) order[j] = input.ReadInt64();
                    var group = new ClipGroup(name, rules, any, key, order);
                    if (!group.CanAdd && order.Length > 0 || order.Length != order.Distinct().Count() ||
                        key.Any(char.IsControl)) throw Bad();
                    definitions[i] = group;
                }
                History.ValidateGroups(definitions);
                return (date, size, definitions);
            });
            var regular = new HashSet<string>(groups.Where(g => g.Regular).Select(g => g.Key));
            var entries = new Entry[count];
            var digests = new HashSet<string>();
            var ids = new Dictionary<long, Clip>();
            long text = 0, images = 0, thumbnails = 0, fileImages = 0;
            for (int index = 0; index < count; index++)
            {
                token.ThrowIfCancellationRequested();
                var entry = Unpack(file, salt, index + 1, block => ReadEntry(block, regular, revision, token),
                    revision >= Revision.LongText ? LongFrame : MaxFrame);
                var item = entry.Item;
                if (ids.ContainsKey(item.Id) || !digests.Add(item.Digest)) throw Bad();
                if (item.Binary) images += item.HistoryBytes;
                else text += item.HistoryBytes;
                thumbnails += item.Thumbnail?.Length ?? 0;
                fileImages += item.SnapshotBytes;
                if (images > History.ImageBudget || text > History.TextBudget ||
                    fileImages > History.SnapshotBudget || thumbnails > 96L * 1024 * 1024)
                    throw new InvalidDataException(Words.ArchiveCapacity);
                ids.Add(item.Id, item);
                entries[index] = entry;
            }
            if (stream.Position != stream.Length) throw Bad();
            foreach (var group in groups)
                foreach (var id in group.Order)
                    if (!ids.TryGetValue(id, out var item) || !group.Matches(item, DateTime.Today)) throw Bad();
            return new ArchiveFile(groups, entries, created);
        }
        catch (Exception error) when (error is CryptographicException or EndOfStreamException or ArgumentException or FormatException or NotSupportedException)
        {
            throw Bad();
        }
    }

    private static Entry ReadEntry(BinaryReader reader, HashSet<string> regular, Revision revision, CancellationToken token)
    {
        bool documents = revision >= Revision.Pdf;
        long id = reader.ReadInt64();
        var date = new DateTime(reader.ReadInt64(), DateTimeKind.Utc);
        Kind kind = (Kind)reader.ReadByte();
        bool pinned = reader.ReadBoolean(), hidden = reader.ReadBoolean(), sample = reader.ReadBoolean();
        string title = ReadString(reader, 120);
        string source = ReadString(reader, 1024);
        string text = ReadString(reader, kind == Kind.Files ? Clip.MaxPathText :
            kind == Kind.Text && revision >= Revision.LongText ? Clip.MaxCapturedText : Clip.MaxText);
        var keys = new string[Count(reader, regular.Count)];
        for (int k = 0; k < keys.Length; k++) keys[k] = ReadString(reader, 64);
        if (id <= 0 || title.Any(char.IsControl) || source.Any(char.IsControl) ||
            hidden && keys.Length == 0 || keys.Any(key => !regular.Contains(key)) || keys.Distinct().Count() != keys.Length)
            throw Bad();
        int length = Count(reader, kind == Kind.Image ? Clip.MaxImage :
            documents && kind == Kind.Pdf ? PdfData.HistoryLimit : TextFormats.Limit + 5);
        var data = length == 0 ? null : Bytes(reader, length);
        // Recompute identity, cost, classification, dimensions and thumbnails
        // from primary data. No executables, SQL, or CLR type names in files.
        Clip clip;
        if (kind == Kind.Image && data != null && text.Length == 0)
            clip = Clip.FromImage(data, source);
        else if (kind == Kind.Image && data != null && revision >= Revision.ImageGroups && text == ImageGroup.Format)
            clip = Clip.FromGroup(data, source, token);
        else if (kind == Kind.Image && data != null && revision >= Revision.VectorImages && SvgDocument.Format(text) != null)
            clip = Clip.FromVector(VectorImage.Decode(data), source, text);
        else if (documents && kind == Kind.Pdf && data != null)
            clip = Clip.FromPdf(data, source, text);
        else if (kind == Kind.Files && data == null)
            clip = Clip.FromFiles(text.Split(["\r\n"], Clip.MaxFiles + 1, StringSplitOptions.None), source);
        else if (kind is Kind.Text or Kind.Color or Kind.Link)
        {
            if (data != null)
            {
                var (html, rtf) = TextFormats.Unpack(data);
                if (TextFormats.Pack(html, rtf) is not byte[] normalized || !data.SequenceEqual(normalized)) throw Bad();
            }
            clip = data == null ? Clip.FromPlainText(text, source) : Clip.FromText(text, source, data);
        }
        else throw Bad();
        FileSnapshot[] files = [];
        if (revision >= Revision.Snapshots && kind == Kind.Files)
        {
            var paths = clip.Paths;
            files = new FileSnapshot[Count(reader, paths.Length)];
            int remaining = FileSnapshot.MaxBatch;
            for (int i = 0; i < files.Length; ++i)
            {
                token.ThrowIfCancellationRequested();
                int index = Count(reader, paths.Length - 1);
                if (i > 0 && index <= files[i - 1].Slot.Index) throw Bad();
                bool vector = FileSnapshot.Vector(paths[index]);
                if (vector && revision < Revision.Vectors ||
                    FileSnapshot.Extended(paths[index]) && revision < Revision.ExtendedImages) throw Bad();
                var raw = Bytes(reader, Count(reader, Math.Min(remaining, vector ? SvgDocument.Limit : FileSnapshot.MaxImage)));
                remaining -= raw.Length;
                files[i] = new FileSnapshot(index, paths[index], raw);
            }
        }
        if (revision >= Revision.Hints)
        {
            string[] names = new string[Count(reader, FormatHints.Limit)];
            for (int i = 0; i < names.Length; ++i) names[i] = ReadString(reader, FormatHints.MaxLength);
            if (names.Length != 0) clip = clip.With(suggestedFormats: FormatHints.Validate(names));
        }
        if (revision >= Revision.Portable && reader.ReadBoolean())
        {
            string primary = ReadString(reader, 512);
            string secondary = ReadString(reader, 512);
            byte mode = reader.ReadByte();
            if (mode > 2) throw Bad();
            var fields = new PasteNowFields(primary, secondary.Length == 0 ? null : secondary,
                mode == 1, mode == 2 ? ReadString(reader, Clip.MaxText) : null);
            clip = clip.With(portable: fields);
        }
        return new Entry(clip.With(id, date, pinned, sample, title, keys, hidden), data, files);
    }
}
