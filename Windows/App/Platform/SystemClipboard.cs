using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

internal sealed class ClipboardChangedException() : InvalidOperationException(Words.ReselectClipboard);

internal static partial class SystemClipboard
{
    private const uint UnicodeText = 13, DropFiles = 15, Dib = 8;
    private static readonly uint Png = RegisterClipboardFormat("PNG");
    internal static readonly uint PngMime = RegisterClipboardFormat("image/png");
    private static readonly uint Html = RegisterClipboardFormat("HTML Format");
    private static readonly uint Rtf = RegisterClipboardFormat("Rich Text Format");
    private static readonly ClipFormat[] PdfFormats = Array.ConvertAll(PdfData.Names,
        name => new ClipFormat(RegisterClipboardFormat(name), name));
    private static readonly uint[] PrivateFormats = Array.ConvertAll(PrivacyMarkers.Names, RegisterClipboardFormat);
    private static readonly uint HistoryFlag = RegisterClipboardFormat(PrivacyMarkers.HistoryFlag);

    private static bool MarkedPrivate(Func<uint, bool> available)
    {
        foreach (uint id in PrivateFormats)
            if (id != 0 && available(id)) return true;
        return false;
    }

    public static uint Sequence => GetClipboardSequenceNumber();
    public static bool OwnedBy(IntPtr handle) => handle != IntPtr.Zero && GetClipboardOwner() == handle;

    public static CaptureResult Read(uint sequence, Preferences preferences, IntPtr ownWindow, bool captureFiles = false) =>
        Read(sequence, preferences, ownWindow, out _, captureFiles);

    internal static CaptureResult Read(uint sequence, Preferences preferences, IntPtr ownWindow, out uint sourcePid, bool captureFiles)
    {
        sourcePid = 0;
        if (preferences.Paused) return new(Words.CaptureStopped, []);
        CaptureInput input;
        byte[]? fileList = null;
        uint explorer = 0;
        Open(IntPtr.Zero);
        try
        {
            if (Sequence != sequence) return new(Words.ClipboardChanged, []);
            if (MarkedPrivate(IsClipboardFormatAvailable))
                return new(Words.SourceOptOut, []);
            if (IsClipboardFormatAvailable(HistoryFlag))
            {
                var flag = ReadBytes(HistoryFlag, 64);
                if (flag == null || flag.Length < 4 || BitConverter.ToUInt32(flag, 0) == 0)
                    return new(Words.HistoryOptOut, []);
            }
            IntPtr owner = GetClipboardOwner();
            if (ownWindow != IntPtr.Zero && owner == ownWindow) return new(Words.OwnClipboard, []);
            string process = ProcessName(owner, out sourcePid);
            if (preferences.IsExcluded(process))
                return new(process == "" ? Words.UnknownSource : Words.ExcludedSource, []);
            input = new CaptureInput(process, FormatNames());
            if (IsClipboardFormatAvailable(DropFiles))
            {
                if (!preferences.Files) return new(Words.NoFiles, input.Formats);
                fileList = ReadFileList();
                if (captureFiles && preferences.FileImages && preferences.Images &&
                    process.Equals("explorer", StringComparison.OrdinalIgnoreCase))
                    explorer = sourcePid;
            }
            else if (WebKitType(IsClipboardFormatAvailable) is > 0 and var list)
            {
                // The common text/URL alternative can be only the first
                // bookmark. Never fall through to it if the list is broken.
                input.LinkList = (ReadUrls(list), true);
            }
            else if (ReferenceType(IsClipboardFormatAvailable) is { } reference)
            {
                if (reference != AppleLink && !preferences.Files) return new(Words.NoFiles, input.Formats);
                input.Reference = ReadReference(reference, IsClipboardFormatAvailable, OptionalBytes);
            }
            else
            {
                bool plain = IsClipboardFormatAvailable(UnicodeText);
                bool blank = false;
                if (plain)
                {
                    byte[]? bytes;
                    try { bytes = ReadBytes(UnicodeText, (Clip.MaxCapturedText + 16) * 2); }
                    catch (InvalidDataException) { return new(Words.SkippedText, input.Formats); }
                    if (bytes == null) return new(Words.ReadTextError, input.Formats);
                    string text = Encoding.Unicode.GetString(bytes);
                    int end = text.IndexOf('\0');
                    if (end >= 0) text = text.Substring(0, end);
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        input.Text = text;
                        (input.Html, input.HtmlFragment, input.Rtf, _) =
                            ReadStyles(IsClipboardFormatAvailable, OptionalTextFormat);
                    }
                    else blank = BlankCompanion(text, bytes, 2);
                }
                if (input.Text == null && IsClipboardFormatAvailable(WebUrl))
                {
                    byte[]? bytes = ReadBytes(WebUrl, 2 * 8192 + 64);
                    if (bytes != null)
                    {
                        string address = DragString(bytes, true);
                        if (Bookmark.ValidAddress(address))
                        {
                            input.Text = address;
                            input.Html = OptionalTextFormat(Html);
                        }
                    }
                }
                if (input.Text == null && Array.Find(PdfFormats, f => f.Id != 0 && IsClipboardFormatAvailable(f.Id)) is ClipFormat pdf)
                {
                    if (!preferences.Files) return new(Words.NoFiles, input.Formats);
                    byte[]? bytes = ReadBytes(pdf.Id, PdfReadLimit(preferences));
                    if (bytes == null) return new(Words.ReadPdfError, input.Formats);
                    input.Pdf = (pdf.Name, bytes);
                }
                if (input.Text == null && input.Pdf == null && OffersImage(IsClipboardFormatAvailable))
                {
                    if (!preferences.Images) return new(Words.NoImages, input.Formats);
                    ReadImageBytes(input, IsClipboardFormatAvailable, (id, limit) =>
                    {
                        try { return ReadBytes(id, limit); }
                        catch (Exception e) when (e is InvalidDataException or Win32Exception) { return null; }
                    });
                }
                else if (!plain && input.Text == null && input.Pdf == null && !IsClipboardFormatAvailable(WebUrl))
                {
                    if (IsClipboardFormatAvailable(UriList))
                        input.LinkList = (ReadUrls(UriList), false);
                    else if (!OffersTextAlternative(IsClipboardFormatAvailable) && OfferedColor(IsClipboardFormatAvailable) is { } color)
                    {
                        try { input.ColorData = (color.Name, ReadBytes(color.Id, color.Limit) ?? []); }
                        catch (InvalidDataException) { return new(Words.BadColor, input.Formats); }
                    }
                    else input.Alternative = ReadTextAlternative(IsClipboardFormatAvailable, OptionalTextFormat);
                }
                else if (blank && input.Text == null && input.Pdf == null && !IsClipboardFormatAvailable(WebUrl) &&
                    !IsClipboardFormatAvailable(UriList) && preferences.Images)
                    input.Alternative = ReadTextAlternative(IsClipboardFormatAvailable, OptionalTextFormat, picturesOnly: true);
            }
        }
        finally { CloseClipboard(); }

        // User-supplied patterns and image decoders must never hold the system clipboard lock.
        if (fileList != null) input.Paths = UnpackPaths(fileList);
        var accepted = input.Filter(preferences);
        return explorer != 0 && accepted.Entries.Length > 0 && FileCapture.Explorer(explorer)
            ? FileCapture.AddSnapshots(accepted, preferences) : accepted;
    }

    private static string[] FormatNames() => Array.ConvertAll(Formats(), f => f.Name);

    private static int PdfReadLimit(Preferences prefs) => 64 + (prefs.ItemMiB <= 0 ? PdfData.HistoryLimit :
        Math.Min(PdfData.HistoryLimit / 1048576, prefs.ItemMiB) * 1048576);

    private static ClipFormat[] Formats()
    {
        var result = new List<ClipFormat>();
        uint id = 0;
        while ((id = EnumClipboardFormats(id)) != 0)
        {
            if (result.Count >= 512) throw new InvalidDataException(Words.TooManyFormats);
            result.Add(new ClipFormat(id, FormatName(id)));
        }
        return result.ToArray();
    }

    private static string FormatName(uint id)
    {
        string? name = id switch
        {
            1 => "CF_TEXT", 2 => "CF_BITMAP", 3 => "CF_METAFILEPICT", 6 => "CF_TIFF", 7 => "CF_OEMTEXT",
            Dib => "CF_DIB", 9 => "CF_PALETTE", UnicodeText => "CF_UNICODETEXT",
            14 => "CF_ENHMETAFILE", DropFiles => "CF_HDROP", 16 => "CF_LOCALE", 17 => "CF_DIBV5",
            _ => null
        };
        if (name == null && id >= 0xC000)
        {
            var buffer = new StringBuilder(256);
            if (GetClipboardFormatName(id, buffer, buffer.Capacity) == 0)
                throw new InvalidDataException(Words.BadClipboardFormat);
            name = buffer.ToString();
        }
        return name ?? "CF_" + id;
    }

    private static byte[]? OptionalTextFormat(uint format)
    {
        if (format == 0 || !IsClipboardFormatAvailable(format)) return null;
        return OptionalBytes(format, TextFormats.Limit + 16);
    }

    private static byte[]? OptionalBytes(uint format, int limit)
    {
        try { return ReadBytes(format, limit); }
        catch (Exception error) when (error is InvalidDataException or Win32Exception) { return null; }
    }

    public static string ProcessName(IntPtr window) => ProcessName(window, out _);

    private static string ProcessName(IntPtr window, out uint pid)
    {
        pid = 0;
        if (window == IntPtr.Zero) return "";
        GetWindowThreadProcessId(window, out pid);
        if (pid == 0) return "";
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return process.ProcessName;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return "";
        }
    }

    private static byte[] ReadUrls(uint format)
    {
        try { return ReadBytes(format, BrowserLinks.Limit) ?? []; }
        catch (Exception e) when (e is InvalidDataException or Win32Exception) { return []; }
    }

    private static byte[]? ReadBytes(uint format, int maximum)
    {
        var handle = GetClipboardData(format);
        if (handle == IntPtr.Zero) return null;
        ulong size = GlobalSize(handle).ToUInt64();
        if (size == 0 || size > (ulong)maximum) throw new InvalidDataException(Words.InvalidData);
        IntPtr data = GlobalLock(handle);
        if (data == IntPtr.Zero) throw new Win32Exception();
        try
        {
            var bytes = new byte[(int)size];
            Marshal.Copy(data, bytes, 0, bytes.Length);
            return bytes;
        }
        finally { GlobalUnlock(handle); }
    }

    // A single bounded copy while the clipboard is open. Repeated indexed
    // DragQueryFile calls rescan a variable-width list from its start.
    private const int MaxDropBytes = 2 * Clip.MaxPathText + 4096;
    private static byte[] ReadFileList() => ReadBytes(DropFiles, MaxDropBytes) ??
        throw new InvalidDataException(Words.BadFileList);

    public static uint Write(IntPtr window, Entry entry, uint sequence, bool asText = false, Func<bool>? cancelled = null)
    {
        var formats = NativeFormats(entry, asText, includeDib: true, includePdfAliases: true);
        if (!asText && TransferColor(entry.Item) is { } color) formats[color.Format] = color.Data;
        return WriteFormats(window, formats, sequence, cancelled);
    }

    internal static uint WriteSelection(IntPtr owner, History history, long[] ids, uint sequence,
        bool plain, bool editor, Func<bool> cancelled, CancellationToken token, OutputFormat? format = null,
        bool richEditor = false)
    {
        if (format is OutputFormat output && !FilePictures.Embeds(output))
            return WriteText(owner, history.ConvertSelection(ids, output, token), sequence, cancelled);
        var (value, document) = history.PrepareOutput(ids, plain, editor, token,
            format == null ? null : selected => FilePictures.Read(history, selected,
                format == OutputFormat.SnapshotPictures, token), richEditor);
        if (document == null) return Write(owner, value!, sequence, plain, cancelled);
        return WriteFormats(owner, DocumentFormats(document), sequence, cancelled);
    }

    internal static uint WriteInline(IntPtr owner, InlineDocument content, uint sequence, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (content.OnlyPictures && content.Count == 1)
        {
            var bytes = content.Images[0].Png;
            var image = new Entry(Clip.FromImage(bytes, "Open Clipboard"), bytes);
            return Write(owner, image, sequence, cancelled: () => token.IsCancellationRequested);
        }
        var document = PictureDocument.FromInline(content, token);
        return WriteFormats(owner, DocumentFormats(document), sequence, () => token.IsCancellationRequested);
    }

    internal static Dictionary<uint, byte[]> DocumentFormats(PictureDocument document)
    {
        if (Html == 0 || Rtf == 0) throw new InvalidOperationException(Words.CannotCreateRich);
        return new Dictionary<uint, byte[]>
        {
            [Html] = document.Html, [Rtf] = document.Rtf, [UnicodeText] = UnicodeBytes(document.Text)
        };
    }

    internal static IEnumerable<uint> PdfOutputFormats(Clip item, bool aliases)
    {
        var original = Array.Find(PdfFormats, type => type.Id != 0 && type.Name == item.Text);
        if (item.Kind != Kind.Pdf || original == null) throw PdfData.Invalid();
        yield return original.Id;
        if (!aliases) yield break;
        foreach (var type in PdfFormats)
            if (type.Id != 0 && type.Id != original.Id && type.Name is PdfData.Native or PdfData.Mime)
                yield return type.Id;
    }

    internal static Dictionary<uint, byte[]> NativeFormats(Entry entry, bool asText = false, bool includeDib = false,
        bool includePdfAliases = false)
    {
        var item = entry.Item;
        if (item.IsImageGroup) return DocumentFormats(PictureDocument.Create([item], _ => entry, default));
        var formats = new Dictionary<uint, byte[]>();
        if (item.Kind == Kind.Pdf)
        {
            if (entry.Pdf == null || !item.MatchesPdf(entry.Pdf)) throw PdfData.Invalid();
            foreach (uint type in PdfOutputFormats(item, includePdfAliases)) formats[type] = entry.Pdf;
        }
        else if (entry.Image != null)
        {
            if (entry.Vector is { } vector)
                foreach (uint id in VectorOutputFormats(item, includeDib)) formats[id] = vector.Original;
            formats[Png] = entry.Image;
            if (includeDib)
            {
                if (PngMime != 0) formats[PngMime] = entry.Image;
                var picture = Pictures.Decode(entry.Image);
                bool alpha = Pictures.HasAlpha(picture);
                if (alpha) formats[17] = Pictures.AsDibV5(picture);
                // For very large alpha pictures let Windows synthesize the
                // legacy bitmap instead of allocating two full raw copies.
                if (!alpha || (long)picture.PixelWidth * picture.PixelHeight <= 8388608)
                    formats[Dib] = Pictures.AsDib(picture);
            }
        }
        // Plain text only strips text styles. File lists always remain
        // CF_HDROP unless the user explicitly requests OutputFormat.Paths.
        else if (item.Kind == Kind.Files)
        {
            formats[DropFiles] = FileList(item.Paths);
        }
        else
        {
            if (item.HasFormatting && !asText && entry.Attachment != null)
            {
                var (html, rtf) = TextFormats.Unpack(entry.Attachment);
                if (html != null && Html != 0) formats[Html] = html;
                if (rtf != null && Rtf != 0) formats[Rtf] = rtf;
            }
            formats[UnicodeText] = UnicodeBytes(asText ? TextOutput.Plain(item) : item.Text);
        }
        return formats;
    }

    internal static byte[] FileList(string[] paths)
    {
        byte[] names = Encoding.Unicode.GetBytes(string.Join("\0", paths) + "\0\0");
        var drop = new byte[20 + names.Length];
        drop[0] = 20;
        drop[16] = 1; // DROPFILES.fWide
        names.CopyTo(drop, 20);
        return drop;
    }

    // The caller owns the movable buffer until it has been transferred to
    // Windows or an OLE storage medium.
    internal static IntPtr GlobalBytes(byte[] data)
    {
        IntPtr handle = GlobalAlloc(0x0042, new UIntPtr((uint)data.Length));
        if (handle == IntPtr.Zero) throw new OutOfMemoryException();
        try
        {
            IntPtr pointer = GlobalLock(handle);
            if (pointer == IntPtr.Zero) throw new Win32Exception();
            try { Marshal.Copy(data, 0, pointer, data.Length); }
            finally { GlobalUnlock(handle); }
            return handle;
        }
        catch { GlobalFree(handle); throw; }
    }

    // The extra pair of zero bytes terminates CF_UNICODETEXT. Appending a
    // NUL to a large managed string would allocate a second full-size copy.
    internal static byte[] UnicodeBytes(string text)
    {
        var bytes = new byte[checked(2 * (text.Length + 1))];
        Encoding.Unicode.GetBytes(text, 0, text.Length, bytes, 0);
        return bytes;
    }

    internal static uint WriteText(IntPtr window, string text, uint sequence, Func<bool> cancelled)
    {
        if (string.IsNullOrEmpty(text) || text.IndexOf('\0') >= 0) throw new InvalidDataException(Words.BadConversion);
        var formats = new Dictionary<uint, byte[]> { [UnicodeText] = UnicodeBytes(text) };
        return WriteFormats(window, formats, sequence, cancelled);
    }

    internal static uint WriteFormats(IntPtr window, Dictionary<uint, byte[]> formats, uint sequence, Func<bool>? cancelled = null)
    {
        if (window == IntPtr.Zero || formats.Count == 0) throw new ArgumentException();
        var buffers = new List<(uint Format, IntPtr Handle)>();
        try
        {
            // Allocate everything before replacing the clipboard. Windows owns each
            // handle only after its corresponding SetClipboardData call succeeds.
            foreach (var format in formats) buffers.Add((format.Key, GlobalBytes(format.Value)));
            Open(window);
            try
            {
                if (cancelled?.Invoke() == true) throw new OperationCanceledException();
                if (sequence != Sequence) throw new ClipboardChangedException();
                if (!EmptyClipboard()) throw new Win32Exception();
                for (int i = 0; i < buffers.Count; i++)
                {
                    var buffer = buffers[i];
                    if (SetClipboardData(buffer.Format, buffer.Handle) == IntPtr.Zero) throw new Win32Exception();
                    buffers[i] = default;
                }
            }
            finally { CloseClipboard(); }
            // Closing can synthesize additional formats, changing the sequence.
            uint written = Sequence;
            if (GetClipboardOwner() != window) throw new ClipboardChangedException();
            return written;
        }
        finally
        {
            foreach (var buffer in buffers)
                if (buffer.Handle != IntPtr.Zero) GlobalFree(buffer.Handle);
        }
    }

    internal static void Clear(IntPtr owner, uint sequence, System.Threading.CancellationToken token)
    {
        if (owner == IntPtr.Zero) throw new ArgumentException();
        Open(owner);
        try
        {
            token.ThrowIfCancellationRequested();
            if (sequence != Sequence) throw new InvalidOperationException(Words.KeptClipboard);
            if (!EmptyClipboard()) throw new InvalidOperationException(Words.FailedClear);
        }
        finally { CloseClipboard(); }
    }

    private static void Open(IntPtr owner)
    {
        for (int delay = 5; delay <= 80; delay *= 2)
        {
            if (OpenClipboard(owner)) return;
            Thread.Sleep(delay);
        }
        throw new IOException(Words.BusyClipboard);
    }

    [DllImport("user32")] private static extern uint EnumClipboardFormats(uint current);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetClipboardFormatName(uint format, StringBuilder name, int size);
    [DllImport("user32")] private static extern IntPtr GetClipboardOwner();
    [DllImport("user32")] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32")] private static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32")] private static extern bool OpenClipboard(IntPtr window);
    [DllImport("user32")] private static extern bool CloseClipboard();
    [DllImport("user32", SetLastError = true)] private static extern bool EmptyClipboard();
    [DllImport("user32", SetLastError = true)] private static extern IntPtr SetClipboardData(uint format, IntPtr handle);
    [DllImport("user32")] internal static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32", CharSet = CharSet.Unicode)] internal static extern uint RegisterClipboardFormat(string format);
    [DllImport("kernel32")] private static extern UIntPtr GlobalSize(IntPtr memory);
    [DllImport("kernel32")] private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
    [DllImport("kernel32")] private static extern IntPtr GlobalFree(IntPtr memory);
    [DllImport("kernel32", SetLastError = true)] private static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32")] private static extern bool GlobalUnlock(IntPtr memory);
}
