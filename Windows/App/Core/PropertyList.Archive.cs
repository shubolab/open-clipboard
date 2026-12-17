using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace OpenClipboard.Core;

internal static partial class PropertyList
{
    internal const int ArchiveLimit = 32 * 1024 * 1024;

    // ClipboardCore's Codable payload. Retain Data only inside this bounded
    // reader. No object substitution, keyed unarchiving or URL resolution.
    internal static Dictionary<string, byte[]>[] ClipboardItems(byte[] data, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (data.Length is 0 or > ArchiveLimit) throw Invalid();
        var budget = new Budget(token, color: false, archive: true);
        object root = new BinaryReader(data, budget).Read();
        if (budget.Cut) throw Invalid();
        static T Field<T>(object obj, string name)
        {
            if (obj is not SortedDictionary<string, object> map ||
                !map.TryGetValue(name, out var value) || value is not T field) throw Invalid();
            return field;
        }
        var items = Field<List<object>>(root, "items");
        if (items.Count is 0 or > 1024) throw Invalid();
        var result = new Dictionary<string, byte[]>[items.Count];
        for (int index = 0; index < result.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var representations = Field<List<object>>(items[index], "representations");
            if (representations.Count is 0 or > 128) throw Invalid();
            var formats = result[index] = new(StringComparer.Ordinal);
            foreach (var representation in representations)
            {
                string type = Field<string>(representation, "type");
                if (type.Length is 0 or > 512 || type.Any(char.IsControl) || Utf8.GetByteCount(type) > 512 ||
                    Field<Scalar>(representation, "data").Payload is not { } bytes) throw Invalid();
                if (formats.TryGetValue(type, out var old) && !old.SequenceEqual(bytes)) throw Invalid();
                formats[type] = bytes;
            }
        }
        return result;
    }
}
