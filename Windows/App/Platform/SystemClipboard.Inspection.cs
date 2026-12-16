using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

internal sealed class ClipboardIndex(uint sequence, string source, ClipFormat[] formats)
{
    public uint Sequence { get; } = sequence;
    public string Source { get; } = source;
    public ClipFormat[] Formats { get; } = formats;
}

internal static partial class SystemClipboard
{
    private static void Inspectable(bool reading)
    {
        if (IsClipboardFormatAvailable(Private) || IsClipboardFormatAvailable(Ignore))
            throw new InvalidOperationException(Words.PrivateMarker);
        // Enumeration never forces the source to render a data object.
        if (reading && IsClipboardFormatAvailable(HistoryFlag))
        {
            var flag = ReadBytes(HistoryFlag, 64);
            if (flag == null || flag.Length < 4 || BitConverter.ToUInt32(flag, 0) == 0)
                throw new InvalidOperationException(Words.HistoryBlocked);
        }
    }

    private static void CheckRules(Preferences preferences, ClipboardIndex index, FormatPreview? preview = null)
    {
        // Manual previews do not enter the capture queue. Honor source and
        // clipboard-type exclusions before asking for a representation.
        if (index.Formats.Length == 0) return;
        if (preferences.IsExcluded(index.Source))
            throw new InvalidOperationException(index.Source == "" ? Words.UnknownClipboard : Words.ExcludedClipboard);
        var input = new CaptureInput(index.Source, index.Formats.Select(f => f.Name).ToArray());
        if (preview != null)
        {
            if (preview.Format.Files) input.Paths = preview.Text?.Split(["\r\n"], StringSplitOptions.RemoveEmptyEntries) ?? [];
            else input.Text = preview.Text;
        }
        try
        {
            if (preferences.Rules.Any(r => r.Matches(input, input.Paths)))
                throw new InvalidOperationException(Words.PrivateMatch);
        }
        catch (RegexMatchTimeoutException)
        {
            throw new InvalidOperationException(Words.PrivateTimeout);
        }
    }

    internal static ClipboardIndex Inspect(Preferences preferences, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ClipboardIndex index;
        Open(IntPtr.Zero);
        try
        {
            token.ThrowIfCancellationRequested();
            Inspectable(false);
            index = new ClipboardIndex(Sequence, ProcessName(GetClipboardOwner()), Formats());
        }
        finally { CloseClipboard(); }
        CheckRules(preferences, index);
        token.ThrowIfCancellationRequested();
        return index;
    }

    internal static FormatPreview InspectFormat(Preferences preferences, ClipboardIndex index, ClipFormat format,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!index.Formats.Contains(format)) throw new InvalidOperationException(Words.ReselectFormat);
        if (!format.Memory) throw new InvalidOperationException(Words.NotMemory);
        CheckRules(preferences, index);
        byte[] bytes;
        ulong size;
        Open(IntPtr.Zero);
        try
        {
            token.ThrowIfCancellationRequested();
            if (Sequence != index.Sequence || !IsClipboardFormatAvailable(format.Id)) throw new ClipboardChangedException();
            Inspectable(true);
            token.ThrowIfCancellationRequested();
            var handle = GetClipboardData(format.Id);
            if (handle == IntPtr.Zero) throw new InvalidDataException(Words.NotProvided);
            (size, bytes) = ReadPrefix(handle, format);
            if (Sequence != index.Sequence) throw new ClipboardChangedException();
        }
        finally { CloseClipboard(); }
        token.ThrowIfCancellationRequested();
        var preview = FormatPreview.Create(format, bytes, size, token);
        // Decoding an XML value must not hide a rule that matched the
        // original text. Do not retain either excerpt when access fails.
        if (preview.Structured && format.Text && preferences.Rules.Any(r => r.Enabled))
            CheckRules(preferences, index, FormatPreview.Create(format, bytes, size, token, parseList: false));
        CheckRules(preferences, index, preview);
        token.ThrowIfCancellationRequested();
        return preview;
    }

    private static (ulong Size, byte[] Bytes) ReadPrefix(IntPtr handle, ClipFormat format)
    {
        ulong size = GlobalSize(handle).ToUInt64();
        if (size == 0) throw new InvalidDataException(Words.NoFormatBytes);
        int limit = (format.Image || format.Pdf || format.Plist || format.Color) && size > (ulong)format.Limit
            ? FormatPreview.HexLimit : format.Limit;
        var prefix = new byte[(int)Math.Min((ulong)limit, size)];
        IntPtr pointer = GlobalLock(handle);
        if (pointer == IntPtr.Zero) throw new Win32Exception();
        try
        {
            Marshal.Copy(pointer, prefix, 0, prefix.Length);
            // Inspect only a short signature on the clipboard. Copy more
            // bytes solely for a bounded property list, parse after unlock.
            if (format.DetectList && size > (ulong)prefix.Length && size <= PropertyList.Limit && PropertyList.Signature(prefix))
            {
                prefix = new byte[(int)size];
                Marshal.Copy(pointer, prefix, 0, prefix.Length);
            }
        }
        finally { GlobalUnlock(handle); }
        return (size, prefix);
    }

    internal static ClipFormat[] Describe(Dictionary<uint, byte[]> data) =>
        data.Keys.Select(id => new ClipFormat(id, id switch
        {
            UnicodeText => "CF_UNICODETEXT",
            DropFiles => "CF_HDROP",
            Dib => "CF_DIB", 17 => "CF_DIBV5",
            _ when id == PngMime => "image/png",
            _ when id == Html => "HTML Format",
            _ when id == Rtf => "Rich Text Format",
            _ when id == Png => "PNG",
            _ when Array.Find(PdfFormats, type => type.Id == id) is ClipFormat pdf => pdf.Name,
            _ when Array.Find(VectorFormats, type => type.Id == id) is ClipFormat vector => vector.Name,
            _ => throw new InvalidDataException(Words.UnknownHistoryFormat)
        })).ToArray();
}
