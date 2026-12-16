using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

// A history entry contains just the representations we retained, not all
// alternate or synthesized formats the original owner may have advertised.
internal sealed class StoredFormats
{
    private readonly Dictionary<ClipFormat, byte[]> native;
    private readonly bool multiple;
    private readonly long id;
    private readonly string digest;
    public ClipFormat[] Formats { get; }
    public bool Matches(Clip item) => item.Id == id && item.Digest == digest;
    public long SizeOf(ClipFormat format) => native[format].LongLength;

    public StoredFormats(Entry entry)
    {
        if (entry.Item.Attached && entry.Attachment == null)
            throw new InvalidOperationException(Words.AttachmentGone);
        id = entry.Item.Id;
        digest = entry.Item.Digest;
        if (entry.Group is { } group)
        {
            multiple = true;
            uint png = SystemClipboard.RegisterClipboardFormat("PNG");
            Formats = Enumerable.Range(1, group.Count).Select(i => new ClipFormat(png, "PNG", i)).ToArray();
            native = new();
            for (int i = 0; i < group.Count; ++i) native.Add(Formats[i], group.Read(i));
        }
        else
        {
            var formats = SystemClipboard.NativeFormats(entry);
            Formats = SystemClipboard.Describe(formats);
            native = Formats.ToDictionary(format => format, format => formats[format.Id]);
        }
    }

    public FormatPreview Read(ClipFormat format, CancellationToken token = default)
    {
        if (!Formats.Contains(format)) throw new InvalidOperationException(Words.SelectFormat);
        return FormatPreview.Create(format, native[format], token: token);
    }

    public void Export(Stream stream, CancellationToken token = default)
    {
        // Full chunks end on Base64 triplets. Bound both the writer's
        // intermediate buffer and cancellation latency on large captures.
        const int chunk = 24 * 1024;
        token.ThrowIfCancellationRequested();
        using var json = JsonReaderWriterFactory.CreateJsonWriter(stream, new UTF8Encoding(false, true), ownsStream: false);
        json.WriteStartElement("root");
        json.WriteAttributeString("type", "array");
        foreach (var format in Formats)
        {
            token.ThrowIfCancellationRequested();
            // Match the Mac raw export shape: one array per pasteboard item.
            if (multiple)
            {
                json.WriteStartElement("item");
                json.WriteAttributeString("type", "array");
            }
            json.WriteStartElement("item");
            json.WriteAttributeString("type", "object");
            json.WriteElementString("type", format.Name);
            json.WriteStartElement("data");
            var bytes = native[format];
            for (int offset = 0; offset < bytes.Length; offset += chunk)
            {
                token.ThrowIfCancellationRequested();
                json.WriteBase64(bytes, offset, Math.Min(chunk, bytes.Length - offset));
            }
            json.WriteEndElement();
            json.WriteEndElement();
            if (multiple) json.WriteEndElement();
        }
        json.WriteEndElement();
        json.Flush();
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
        if (Cost > 36L * 1024 * 1024) throw new InvalidDataException(Words.DropPreviewLimit);
        data.Add(format, part);
    }

    public FormatPreview Read(ClipFormat format, CancellationToken token = default)
    {
        if (!data.TryGetValue(format, out var part)) throw new InvalidOperationException(Words.ReselectFormat);
        return FormatPreview.Create(format, part.Bytes, part.Size, token);
    }
}
