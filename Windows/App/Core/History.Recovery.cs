using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Security.Cryptography;

namespace OpenClipboard.Core;

internal sealed partial class History
{
    // Isolation is local to this open database. No repair writes are required
    // for an unreadable row. A subsequent launch tries the original bytes again.
    internal int Unavailable { get; private set; }

    // Only payload decoding belongs inside this filter. Keep SQLite operations,
    // privacy preferences and group definitions outside it.
    private static bool UnreadableRow(Exception error) =>
        error is CryptographicException or InvalidDataException or EndOfStreamException or
            SerializationException or System.Xml.XmlException or ArgumentException or FormatException or OverflowException;

    private void ReadLibrary(bool hasPreferences)
    {
        var unavailable = new HashSet<long>();
        using (var rows = db.Prepare("SELECT id, copied, pinned, info, IFNULL(length(image),-1) FROM history " +
            "ORDER BY copied DESC, id DESC"))
        {
            while (rows.Read())
            {
                long id = rows.Number(0), ticks = rows.Number(1), pin = rows.Number(2), size = rows.Number(4);
                try
                {
                    if (id <= 0 || pin is not (0 or 1)) throw new InvalidDataException();
                    var clip = Clip.Deserialize(Unprotect(rows.Bytes(3)), id, ticks, pin == 1).WithColors(Settings.HexMode);
                    // Keep cold startup independent of the size of the image
                    // collection. Authenticate full attachments on demand.
                    if (clip.Attached ? size is <= 0 or > 32 * 1024 * 1024 : size != -1)
                        throw new InvalidDataException();
                    items.Add(clip);
                }
                catch (Exception error) when (UnreadableRow(error)) { unavailable.Add(id); }
            }
        }
        ReadAnnotations(unavailable);
        PrepareFileImages(unavailable);
        // Recapturing an isolated record can leave two valid rows when the
        // first one becomes readable again. Keep protected memberships first,
        // then the newest copy. Never overwrite either row to resolve a tie.
        var seen = new Dictionary<string, Clip>(StringComparer.Ordinal);
        foreach (var clip in items)
        {
            if (unavailable.Contains(clip.Id)) continue;
            if (seen.TryGetValue(clip.Digest, out var other))
            {
                if (Priority(clip) <= Priority(other)) { unavailable.Add(clip.Id); continue; }
                unavailable.Add(other.Id);
            }
            seen[clip.Digest] = clip;
        }
        if (unavailable.Count == 0) return;
        items.RemoveAll(clip => unavailable.Contains(clip.Id));
        // On a legacy installation without preferences, do not silently
        // resume capture under defaults when nothing can be decrypted.
        if (!hasPreferences && items.Count == 0) throw new CryptographicException();
        Unavailable = unavailable.Count;

        static int Priority(Clip clip) => clip.Hidden ? 2 : clip.Protected ? 1 : 0;
    }
}
