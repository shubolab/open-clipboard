using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

internal static partial class SystemClipboard
{
    private static readonly uint WebUrl = RegisterClipboardFormat("UniformResourceLocatorW");
    private static readonly uint Internal = RegisterClipboardFormat("OpenClipboard.InternalMove");

    // Do not request any payload while hovering. A drop is accepted only as
    // a copy. Private markers and the source process are checked before reads.
    internal static bool CanImportDrop(IDataObject source)
    {
        try
        {
            if (MarkedPrivate(id => Offers(source, id)) || Offers(source, Internal)) return false;
            return Offers(source, DropFiles) || Offers(source, UnicodeText) || Offers(source, WebUrl) ||
                OffersImage(id => Offers(source, id)) || Offers(source, 1) || PdfFormats.Any(f => Offers(source, f.Id)) ||
                OffersTextAlternative(id => Offers(source, id)) || WebKitType(id => Offers(source, id)) != 0 || Offers(source, UriList) ||
                ReferenceType(id => Offers(source, id)) != null ||
                OfferedColor(id => Offers(source, id)) != null;
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or ArgumentException) { return false; }
    }

    private static byte[]? DropBytes(IDataObject source, uint id, int limit)
    {
        if (!Offers(source, id)) return null;
        var request = Request(id);
        source.GetData(ref request, out var medium);
        try
        {
            if (medium.tymed != TYMED.TYMED_HGLOBAL || medium.unionmember == IntPtr.Zero) throw new InvalidDataException(Words.UnreadableDrop);
            var handle = medium.unionmember;
            ulong size = GlobalSize(handle).ToUInt64();
            if (size == 0 || size > (ulong)limit) throw new InvalidDataException(Words.LargeDrop);
            IntPtr start = GlobalLock(handle);
            if (start == IntPtr.Zero) throw new Win32Exception();
            try
            {
                byte[] bytes = new byte[(int)size];
                Marshal.Copy(start, bytes, 0, bytes.Length);
                return bytes;
            }
            finally { GlobalUnlock(handle); }
        }
        finally { ReleaseStgMedium(ref medium); }
    }

    private static string[] DragFormats(IDataObject source, bool inspecting = false)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var iterator = source.EnumFormatEtc(DATADIR.DATADIR_GET);
        if (iterator == null) throw new InvalidDataException(Words.SourceFormatError);
        var next = new FORMATETC[1];
        for (int i = 0; ; i++)
        {
            int status = iterator.Next(1, next, new int[1]);
            if (status == 1) break;
            if (status != 0) throw new InvalidDataException(Words.SourceFormatError);
            uint id = unchecked((ushort)next[0].cfFormat);
            if (next[0].ptd != IntPtr.Zero) Marshal.FreeCoTaskMem(next[0].ptd);
            if (i >= 512 || id == 0) throw new InvalidDataException(Words.BadDropFormats);
            if (Array.IndexOf(PrivateFormats, id) >= 0 || id == Internal || inspecting && id == HistoryFlag)
                throw new InvalidOperationException(inspecting ? Words.PrivateSource : Words.AppSkip);
            names.Add(FormatName(id));
        }
        if (names.Count == 0) throw new InvalidDataException(Words.NoFormats);
        return names.ToArray();
    }

    internal static string[] UnpackPaths(byte[] bytes)
    {
        if (bytes.Length < 22 || bytes.Length > MaxDropBytes) throw new InvalidDataException(Words.BadPaths);
        int start = BitConverter.ToInt32(bytes, 0);
        if (start < 20 || start >= bytes.Length) throw new InvalidDataException(Words.InvalidOffset);
        bool wide = BitConverter.ToUInt32(bytes, 16) != 0;
        if (wide && start % 2 != 0) throw new InvalidDataException(Words.InvalidOffset);
        // Do not decode padding after the terminating double NUL. Some
        // providers round the allocation up to a multiple of the block size.
        int stride = wide ? 2 : 1, end = start, count = 1;
        bool Zero(int index) => bytes[index] == 0 && (!wide || bytes[index + 1] == 0);
        for (; end <= bytes.Length - 2 * stride; end += stride)
        {
            if (!Zero(end)) continue;
            if (Zero(end + stride)) break;
            if (++count > Clip.MaxFiles) throw new InvalidDataException(Words.TooManyFiles);
        }
        if (end == start || end > bytes.Length - 2 * stride) throw new InvalidDataException(Words.EmptyFileList);
        var encoding = wide ? new UnicodeEncoding(false, false, true) : Encoding.Default;
        string text;
        try { text = encoding.GetString(bytes, start, end - start); }
        catch (DecoderFallbackException) { throw new InvalidDataException(Words.PathEncoding); }
        if (text.Length + count - 1 > Clip.MaxPathText)
            throw new InvalidDataException(Words.LargePaths);
        var result = text.Split('\0');
        if (result.Length != count || result.Any(s => s.Length is 0 or > 32768 || !Exports.ValidPath(s)))
            throw new InvalidDataException(Words.InvalidPath);
        return result;
    }

    private static string DragString(byte[] bytes, bool wide)
    {
        var codec = wide ? new UnicodeEncoding(false, false, true) : Encoding.Default;
        var text = codec.GetString(bytes, 0, wide ? bytes.Length & ~1 : bytes.Length);
        int end = text.IndexOf('\0');
        if (end >= 0) text = text.Substring(0, end);
        if (text.Length > Clip.MaxCapturedText) throw new InvalidDataException(Words.DroppedTextLimit);
        return text;
    }

    // Copy eagerly because the COM object is only valid during Drop. The
    // caller queues plain managed bytes, never the provider, WPF objects,
    // virtual shell items, file handles or references to remote content.
    internal static CaptureInput ImportDrop(IDataObject source, string process, Preferences settings)
    {
        if (settings.IsExcluded(process))
            throw new InvalidOperationException(process == "" ? Words.CannotIdentify : Words.AppExcluded);
        if (!CanImportDrop(source)) throw new InvalidOperationException(Words.RejectedDrop);
        var names = DragFormats(source);
        byte[]? flag = DropBytes(source, HistoryFlag, 64);
        if (flag != null && (flag.Length < 4 || BitConverter.ToUInt32(flag, 0) == 0) ||
            flag == null && names.Contains(PrivacyMarkers.HistoryFlag, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException(Words.AppOptOut);

        byte[]? Optional(uint id, int max)
        {
            try { return DropBytes(source, id, max); }
            catch (Exception error) when (error is COMException or InvalidDataException or Win32Exception) { return null; }
        }
        var input = new CaptureInput(process, names);
        if (Offers(source, DropFiles))
        {
            if (!settings.Files) throw new InvalidOperationException(Words.FileRecordingOff);
            input.Paths = UnpackPaths(DropBytes(source, DropFiles, MaxDropBytes)!);
            return input;
        }
        uint links = WebKitType(id => Offers(source, id));
        if (links != 0)
        {
            input.LinkList = (Optional(links, BrowserLinks.Limit) ?? [], true);
            return input;
        }
        if (ReferenceType(id => Offers(source, id)) is { } reference)
        {
            if (reference != AppleLink && !settings.Files) throw new InvalidOperationException(Words.FileRecordingOff);
            input.Reference = ReadReference(reference, id => Offers(source, id), Optional);
            return input;
        }
        var unicode = DropBytes(source, UnicodeText, Clip.MaxCapturedText * 2 + 64) ??
            DropBytes(source, WebUrl, Clip.MaxText * 2 + 64);
        if (unicode != null) input.Text = DragString(unicode, true);
        if (!string.IsNullOrWhiteSpace(input.Text))
        {
            (input.Html, input.HtmlFragment, input.Rtf, _) =
                ReadStyles(id => Offers(source, id), id => Optional(id, TextFormats.Limit + 16));
            return input;
        }
        bool blank = unicode != null && BlankCompanion(input.Text!, unicode, 2);
        input.Text = null;
        if (Array.Find(PdfFormats, f => Offers(source, f.Id)) is ClipFormat pdf)
        {
            if (!settings.Files) throw new InvalidOperationException(Words.FileRecordingOff);
            input.Pdf = (pdf.Name, DropBytes(source, pdf.Id, PdfReadLimit(settings)) ?? throw PdfData.Invalid());
            return input;
        }
        if (OffersImage(id => Offers(source, id)))
        {
            if (!settings.Images) throw new InvalidOperationException(Words.ImageRecordingOff);
            ReadImageBytes(input, id => Offers(source, id), Optional);
            return input;
        }
        if (DropBytes(source, 1, Clip.MaxCapturedText * 2 + 64) is byte[] ansi)
        {
            input.Text = DragString(ansi, false);
            blank = (unicode == null || blank) && BlankCompanion(input.Text, ansi, 1);
        }
        else if (unicode == null && Offers(source, UriList))
            input.LinkList = (Optional(UriList, BrowserLinks.Limit) ?? [], false);
        else if (unicode == null && !OffersTextAlternative(id => Offers(source, id)) &&
            OfferedColor(id => Offers(source, id)) is { } color)
            input.ColorData = (color.Name, Optional(color.Id, color.Limit) ?? []);
        else if (unicode == null)
            input.Alternative = ReadTextAlternative(id => Offers(source, id), id => Optional(id, TextFormats.Limit + 16),
                advertised: names);
        if (blank && settings.Images && !Offers(source, WebUrl) && !Offers(source, UriList))
        {
            input.Text = null;
            input.Alternative = ReadTextAlternative(id => Offers(source, id), id => Optional(id, TextFormats.Limit + 16), picturesOnly: true);
        }
        return input;
    }
}
