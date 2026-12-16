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
    public override string ToString() => $"已导入 {Total:N0} 条 · 新增 {Added:N0} 条，合并 {Merged:N0} 条";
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
        throw new InvalidDataException(limit == MaxBytes ? "请选择不超过 16 MiB 的 UTF-8 文本文件。"
            : $"文件超过当前 {itemMiB} MiB 上限。请拆分文件，或在「设置 → 隐私」中调高单条大小上限。");
    }

    internal void CheckSize(int itemMiB) => CheckSize(bytes, itemMiB);

    internal static TextLines Read(string path, CancellationToken token = default, int itemMiB = 0)
    {
        token.ThrowIfCancellationRequested();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!stream.CanSeek) throw new InvalidDataException("请选择可读取的 UTF-8 文本文件。");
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
                if (++count > 10000) throw new InvalidDataException("文件超过 10,000 个非空行，请分批导入。");
                if (!seen.Add(value)) continue;
                try { lines.Add(Clip.FromText(value, "Open Clipboard")); }
                catch (InvalidDataException error) { throw new InvalidDataException($"第 {number} 行不受支持。{error.Message}"); }
            }
        }
        catch (DecoderFallbackException) { throw new InvalidDataException("文件包含无效的 UTF-8 文本，请转换编码后重试。"); }
        if (lines.Count == 0) throw new InvalidDataException("文件中没有可导入的非空行。");
        return new TextLines(lines, count, bytes);
    }
}

internal sealed partial class History
{
    private void CheckImportCapacity(List<Clip> list)
    {
        if (OverBudget(list))
            throw new InvalidOperationException("内容超过本机容量，未导入任何记录。");
        if (list.Count(c => !c.Protected) > Math.Max(Settings.Limit, items.Count(c => !c.Protected)))
            throw new InvalidOperationException("超出普通历史上限，请先调高上限或导入普通分组。");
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
