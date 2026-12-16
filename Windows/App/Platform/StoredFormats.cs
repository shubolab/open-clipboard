using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

// A history entry contains just the representations we retained, not all
// alternate or synthesized formats the original owner may have advertised.
internal sealed class StoredFormats
{
    private readonly Dictionary<uint, byte[]> native;
    public ClipFormat[] Formats { get; }

    public StoredFormats(Entry entry)
    {
        if ((entry.Item.HasFormatting || entry.Item.Kind == Kind.Image) && entry.Attachment == null)
            throw new InvalidOperationException("记录的附件已不可用。");
        native = SystemClipboard.NativeFormats(entry);
        Formats = SystemClipboard.Describe(native);
    }

    public FormatPreview Read(ClipFormat format)
    {
        if (!Formats.Contains(format)) throw new InvalidOperationException("请选择当前记录的格式。");
        return FormatPreview.Create(format, native[format.Id]);
    }

    [DataContract]
    private sealed class Value
    {
        [DataMember(Order = 1)] public string type = "";
        [DataMember(Order = 2)] public string data = "";
    }

    public void Export(Stream stream, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var list = Formats.Select(format => new Value
        {
            type = format.Name, data = Convert.ToBase64String(native[format.Id])
        }).ToArray();
        token.ThrowIfCancellationRequested();
        new DataContractJsonSerializer(typeof(Value[])).WriteObject(stream, list);
        token.ThrowIfCancellationRequested();
    }
}

// Drag data is only guaranteed for the duration of Drop. Copy bounded native
// prefixes now, and decode only the requested one later, outside the UI thread.
internal sealed class DroppedFormats
{
    private readonly Dictionary<ClipFormat, (ulong Size, byte[] Bytes)> data = [];
    public ClipFormat[] Formats => data.Keys.ToArray();
    public long Cost { get; private set; }

    internal void Add(ClipFormat format, (ulong Size, byte[] Bytes) part)
    {
        Cost += part.Bytes.Length;
        if (Cost > 36L * 1024 * 1024) throw new InvalidDataException("拖入内容超过预览容量。");
        data.Add(format, part);
    }

    public FormatPreview Read(ClipFormat format)
    {
        if (!data.TryGetValue(format, out var part)) throw new InvalidOperationException("请重新选择格式。");
        return FormatPreview.Create(format, part.Bytes, part.Size);
    }
}
