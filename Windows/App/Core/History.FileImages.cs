using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace OpenClipboard.Core;

internal sealed partial class History
{
    internal const long SnapshotBudget = 64L * 1024 * 1024;

    private void PrepareFileImages(HashSet<long> unavailable)
    {
        db.Execute("CREATE TABLE IF NOT EXISTS file_images (id INTEGER NOT NULL, slot INTEGER NOT NULL," +
            " size INTEGER NOT NULL, data BLOB NOT NULL, PRIMARY KEY(id,slot))");
        // Cover the startup query so scanning the catalog never needs a blob page.
        db.Execute("CREATE INDEX IF NOT EXISTS file_image_index ON file_images(id,slot,size)");
        db.Execute("CREATE TRIGGER IF NOT EXISTS remove_file_images AFTER DELETE ON history BEGIN" +
            " DELETE FROM file_images WHERE id=OLD.id; END");
        using var rows = db.Prepare("SELECT id, slot, size FROM file_images ORDER BY id, slot");
        var index = new Dictionary<long, List<FileSlot>>();
        var known = new HashSet<long>(items.Select(c => c.Id));
        while (rows.Read())
        {
            long id = rows.Number(0), slot = rows.Number(1), size = rows.Number(2);
            if (unavailable.Contains(id) || !known.Contains(id)) continue;
            if (slot is < 0 or >= Clip.MaxFiles || size is <= 0 or > FileSnapshot.MaxImage)
            {
                unavailable.Add(id);
                continue;
            }
            if (!index.TryGetValue(id, out var files)) index.Add(id, files = []);
            files.Add(new FileSlot((int)slot, (int)size));
        }
        if (index.Count == 0) return;
        long total = 0;
        for (int n = 0; n < items.Count; ++n)
        {
            var clip = items[n];
            if (unavailable.Contains(clip.Id) || !index.TryGetValue(clip.Id, out var slots)) continue;
            long bytes = slots.Sum(slot => (long)slot.Size);
            if (slots[slots.Count - 1].Index >= clip.FileCount || bytes > FileSnapshot.MaxBatch || total + bytes > SnapshotBudget)
            {
                unavailable.Add(clip.Id);
                continue;
            }
            total += bytes;
            items[n] = clip.WithImages(slots.ToArray());
        }
    }

    // Bind the encrypted payload to its path list, database row and position.
    private static byte[] FileEntropy(Clip clip, FileSlot slot) =>
        [.. Encoding.UTF8.GetBytes(clip.Digest), .. BitConverter.GetBytes(clip.Id),
            .. BitConverter.GetBytes(slot.Index), .. BitConverter.GetBytes(slot.Size)];

    private void StoreImages(Clip clip, FileSnapshot[]? images)
    {
        if (clip.FileImages.Length != (images?.Length ?? 0)) throw FileSnapshot.Invalid();
        if (images == null || images.Length == 0) return;
        foreach (var image in images)
        {
            var slot = image.Slot;
            var data = ProtectedData.Protect(image.Bytes, FileEntropy(clip, slot), DataProtectionScope.CurrentUser);
            db.Execute("INSERT INTO file_images(id, slot, size, data) VALUES(?,?,?,?)", clip.Id, slot.Index, slot.Size, data);
        }
    }

    private void ReplaceImages(Clip clip, FileSnapshot[] images)
    {
        db.Execute("DELETE FROM file_images WHERE id=?", clip.Id);
        StoreImages(clip, images);
    }

    private FileSnapshot ReadImage(Clip clip, FileSlot slot, string path)
    {
        using var row = db.Prepare("SELECT data FROM file_images WHERE id=? AND slot=? AND size=? AND length(data)<=?",
            clip.Id, slot.Index, slot.Size, slot.Size + 4096);
        if (!row.Read()) throw FileSnapshot.Invalid();
        var bytes = ProtectedData.Unprotect(row.Bytes(0), FileEntropy(clip, slot), DataProtectionScope.CurrentUser);
        if (bytes.Length != slot.Size) throw FileSnapshot.Invalid();
        return new FileSnapshot(slot.Index, path, bytes);
    }

    private Clip CurrentFiles(Clip expected)
    {
        var current = Find(items, expected.Id);
        if (current.Digest != expected.Digest || current.FileImages != expected.FileImages)
            throw new InvalidOperationException(Words.SnapshotUpdated);
        return current;
    }

    internal FileSnapshot GetSnapshot(Clip expected, int index, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var clip = CurrentFiles(expected);
        foreach (var slot in clip.FileImages)
        {
            if (slot.Index != index) continue;
            var snapshot = ReadImage(clip, slot, clip.Paths[index]);
            token.ThrowIfCancellationRequested();
            return snapshot;
        }
        throw FileSnapshot.Invalid();
    }

    internal Entry GetFull(Clip expected) => FullEntry(CurrentFiles(expected));

    // Normal copy/drag never uses this path. Undo and backup must include all
    // retained images, even when the originals have subsequently disappeared.
    private Entry FullEntry(Clip clip) => ReadFiles(clip, deleting: false);

    private Entry ReadFiles(Clip clip, bool deleting)
    {
        if (clip.FileImages.Length == 0) return LoadAttachment(clip);
        var paths = clip.Paths;
        var images = new List<FileSnapshot>();
        foreach (var slot in clip.FileImages)
        {
            try { images.Add(ReadImage(clip, slot, paths[slot.Index])); }
            catch (Exception error) when (deleting && error is CryptographicException or InvalidDataException)
            {
                // A damaged optional image must not trap an otherwise deletable
                // path. Preserve all readable slots for undo. Backups fail closed.
            }
        }
        return new Entry(clip.WithImages([]), snapshots: images.ToArray());
    }
}
