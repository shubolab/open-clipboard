using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace OpenClipboard.Core;

internal readonly struct ImportCounts(int added, int merged)
{
    public int Added { get; } = added;
    public int Merged { get; } = merged;
    public int Total => Added + Merged;
    public override string ToString() => string.Format(Words.ImportTotals, Total, Added, Merged);
}

// Materialize a bounded, immutable set before confirmation. Never reopen the
// selected path after the user has reviewed the contents.
internal sealed class TextLines
{
    public const int MaxBytes = 16 * 1024 * 1024;
    public int DuplicateCount { get; }
    public Clip[] Items { get; }

    private readonly long bytes;
    private TextLines(List<Clip> lines, int count, long bytes)
    {
        this.bytes = bytes;
        Items = lines.ToArray();
        DuplicateCount = count - Items.Length;
    }

    private static void CheckSize(long length, int itemMiB)
    {
        const int MiB = 1024 * 1024;
        int limit = itemMiB > 0 && itemMiB < MaxBytes / MiB ? itemMiB * MiB : MaxBytes;
        if (length <= limit) return;
        throw new InvalidDataException(limit == MaxBytes ? Words.TextImportLimit
            : string.Format(Words.SplitFile, itemMiB));
    }

    internal void CheckSize(int itemMiB)
    {
        CheckSize(bytes, itemMiB);
        if (itemMiB > 0 && Items.Any(c => c.Cost > itemMiB * 1024L * 1024L))
            throw new InvalidDataException(Words.TextLimit);
    }

    internal static TextLines Read(string path, CancellationToken token = default, int itemMiB = 0)
    {
        token.ThrowIfCancellationRequested();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!stream.CanSeek) throw new InvalidDataException(Words.ReadableTextFile);
        long bytes = stream.Length;
        CheckSize(bytes, itemMiB);
        // Do not let StreamReader silently accept a UTF-16/32 BOM or replace
        // invalid bytes. Empty lines and repeated lines consume no extra rows.
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), false);
        var lines = new List<Clip>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int count = 0, number = 0;
        try
        {
            if (reader.Peek() == '\uFEFF') reader.Read();
            while (reader.ReadLine() is string value)
            {
                token.ThrowIfCancellationRequested();
                number++;
                if (string.IsNullOrWhiteSpace(value)) continue;
                if (++count > 10000) throw new InvalidDataException(Words.TooManyLines);
                if (!seen.Add(value)) continue;
                try
                {
                    if (itemMiB > 0 && value.Length * 2L > itemMiB * 1024L * 1024L)
                        throw new InvalidDataException(Words.TextLimit);
                    lines.Add(Clip.FromPlainText(value, "Open Clipboard"));
                }
                catch (InvalidDataException error) { throw new InvalidDataException(string.Format(Words.UnsupportedLine, number, error.Message)); }
            }
        }
        catch (DecoderFallbackException) { throw new InvalidDataException(Words.BadUtf8); }
        if (lines.Count == 0) throw new InvalidDataException(Words.NoLines);
        return new TextLines(lines, count, bytes);
    }
}

internal sealed partial class History
{
    private void CheckImportCapacity(List<Clip> list)
    {
        if (OverBudget(list))
            throw new InvalidOperationException(Words.ImportTooLarge);
        if (list.Count(c => !c.Protected) > Math.Max(Settings.Limit, items.Count(c => !c.Protected)))
            throw new InvalidOperationException(Words.MoreHistory);
    }

    public ImportCounts ImportLines(TextLines input, string key, CancellationToken token = default)
    {
        // The user can lower the limit from the other window before confirming.
        input.CheckSize(Settings.ItemMiB);
        var group = RequireGroup(key);
        var indices = items.Select((item, index) => (item.Digest, index)).ToDictionary(x => x.Digest, x => x.index);
        int added = 0;
        var now = DateTime.UtcNow;
        Change(list =>
        {
            for (int n = 0; n < input.Items.Length; n++)
            {
                token.ThrowIfCancellationRequested();
                var line = input.Items[n];
                bool exists = indices.TryGetValue(line.Digest, out int index);
                var clip = line.With(time: now.AddTicks(-n));
                if (exists)
                {
                    var current = list[index];
                    clip = clip.With(id: current.Id, pinned: current.Pinned, groups: current.Groups, title: current.Title);
                }
                if (group.CanAdd) clip = Membership(clip, group, true);
                if (exists) Replace(list, list[index], clip, index);
                else { Insert(list, clip, null); added++; }
            }
            CheckImportCapacity(list);
            token.ThrowIfCancellationRequested();
        });
        return new ImportCounts(added, input.Items.Length - added);
    }
}
