using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading.Tasks;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

internal enum DragPart { Original, Dib, DibV5, Svg }

// OLE transfer object. Only advertise formats that can be provided completely.
// The FileGroupDescriptorW/FileContents pair exposes in-memory PNG, SVG and PDF files to the
// Windows shell without depositing plaintext temporary files on the machine.
[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
internal sealed class DragData : IDataObject, IDisposable
{
    internal delegate byte[] Read(Clip attachment, DragPart part, int page = 0);
    private const int BadFormat = unchecked((int)0x80040064), BadMedium = unchecked((int)0x80040069),
        NotImplemented = unchecked((int)0x80004001), NoAdvise = unchecked((int)0x80040003);
    private static readonly uint Descriptor = SystemClipboard.RegisterClipboardFormat("FileGroupDescriptorW");
    private static readonly uint Contents = SystemClipboard.RegisterClipboardFormat("FileContents");
    private static readonly uint Preferred = SystemClipboard.RegisterClipboardFormat("Preferred DropEffect");
    private static readonly uint Png = SystemClipboard.RegisterClipboardFormat("PNG");
    private readonly Dictionary<(uint Format, int Index), Func<byte[]>> parts = [];
    private Func<bool>? current;
    private DragData(Func<bool> valid) => current = valid;
    internal bool Invalidated { get; private set; }
    internal bool Delivered { get; private set; }

    // Register the drag with OLE while the initiating mouse move is still
    // being handled. A queued selection read must not consume the later
    // mouse-up event. Only an actual native format request needs its result.
    private Task<DragData>? preparing;
    private int timeout;
    internal static DragData PendingText(Task<DragData> data, Func<bool> valid, int timeoutMs = 1200) =>
        new(valid) { preparing = data, timeout = timeoutMs };

    private bool Ready()
    {
        if (preparing is not { } data) return !Invalidated && current != null;
        try
        {
            if (current != null && current() && data.Wait(timeout) && current != null && current() && preparing == data)
            {
                preparing = null;
                using var prepared = data.GetAwaiter().GetResult();
                foreach (var pair in prepared.parts) parts.Add(pair.Key, pair.Value);
                return true;
            }
        }
        catch (Exception) { /* Never propagate a failed history read into a foreign OLE caller. */ }
        Invalidated = true;
        Dispose();
        return false;
    }

    internal static bool Supports(Clip[] selected) => selected.Length is > 0 and <= 10000 &&
        (selected.All(c => c.Editable) && selected.Sum(c => (long)c.Text.Length + 2) - 2 <= TextOutput.MaxBytes ||
         Clip.CanTransferFiles(selected) ||
         selected.All(c => c.Binary) && selected.Sum(c => Math.Max(1, c.ImageCount)) <= 10000);

    internal static DragData Prepare(History history, Clip[] selected, bool plain, Func<bool> valid,
        Read readAttachment)
    {
        var items = history.Items.ToDictionary(c => c.Id);
        if (selected.Any(c => !items.TryGetValue(c.Id, out var item) || c.Digest != item.Digest))
            throw new InvalidOperationException(Words.SelectionChanged);
        if (plain && selected.Any(c => c.NeedsBookmarkIndex)) selected = selected.Select(history.PlainSource).ToArray();
        return FromSnapshot(selected, plain, valid, readAttachment, () =>
        {
            var (value, document) = history.PrepareOutput(selected.Select(c => c.Id).ToArray(), false, false, default);
            return document == null ? SystemClipboard.NativeFormats(value!) : SystemClipboard.DocumentFormats(document);
        });
    }

    // A first drag can cross the entire list before the I/O queue runs.
    // Enter OLE immediately for formats known from immutable row metadata.
    // Only the original rich formats have to be discovered on the worker.
    internal static DragData FromSnapshot(Clip[] selected, bool plain, Func<bool> valid,
        Read readAttachment, Func<Dictionary<uint, byte[]>>? rich = null)
    {
        if (!Supports(selected)) throw new InvalidOperationException(Words.DragTypes);
        if (selected.Select(c => c.Id).Distinct().Count() != selected.Length)
            throw new InvalidOperationException(Words.SelectionChanged);
        var result = new DragData(valid);
        if (selected[0].Editable && !plain && selected.Any(c => c.HasFormatting))
        {
            var formats = rich?.Invoke() ?? throw new InvalidOperationException(Words.CannotReadFormat);
            foreach (var pair in formats)
                result.parts.Add((pair.Key, -1), () => pair.Value);
        }
        else if (selected[0].Editable)
        {
            string combined = plain ? TextOutput.CombinePlain(selected) : TextOutput.Combine(selected, c => c.Text);
            var text = new Lazy<byte[]>(() => SystemClipboard.UnicodeBytes(combined));
            result.parts.Add((13, -1), () => text.Value);
            if (!plain && selected.Length == 1 && SystemClipboard.TransferColor(selected[0]) is { } color)
                result.parts.Add((color.Format, -1), () => color.Data);
        }
        else if (selected[0].Kind == Kind.Files)
        {
            var paths = selected.SelectMany(c => c.Paths).ToArray();
            if (paths.Any(s => !Exports.ValidPath(s))) throw new InvalidDataException(Words.InvalidFileSelection);
            var drop = SystemClipboard.FileList(paths);
            result.parts.Add((15, -1), () => drop);
        }
        else
        {
            var files = selected.SelectMany(item => Enumerable.Range(0, Math.Max(1, item.ImageCount))
                .Select(page => (Clip: item, Page: page))).ToArray();
            var descriptors = new Lazy<byte[]>(() => FileDescriptors(files));
            result.parts.Add((Descriptor, -1), () => descriptors.Value);
            for (int i = 0; i < files.Length; i++)
            {
                var (file, page) = files[i];
                result.parts.Add((Contents, i), () => readAttachment(file, file.Vector ? DragPart.Svg : DragPart.Original, page));
            }
            if (files.Length == 1 && selected[0].Kind == Kind.Pdf)
            {
                foreach (uint format in SystemClipboard.PdfOutputFormats(selected[0], true))
                    result.parts.Add((format, -1), () => readAttachment(selected[0], DragPart.Original));
            }
            else if (files.Length == 1)
            {
                if (selected[0].Vector)
                    foreach (uint format in SystemClipboard.VectorOutputFormats(selected[0], true))
                        result.parts.Add((format, -1), () => readAttachment(selected[0], DragPart.Svg));
                result.parts.Add((Png, -1), () => readAttachment(selected[0], DragPart.Original));
                if (SystemClipboard.PngMime != 0)
                    result.parts.Add((SystemClipboard.PngMime, -1), () => readAttachment(selected[0], DragPart.Original));
                result.parts.Add((17, -1), () => readAttachment(selected[0], DragPart.DibV5));
                result.parts.Add((8, -1), () => readAttachment(selected[0], DragPart.Dib));
            }
        }
        // Only offer COPY even if the source and target are on the same drive.
        result.parts.Add((Preferred, -1), () => BitConverter.GetBytes(1));
        return result;
    }

    internal static byte[] ReadAttachment(History history, Clip expected, DragPart part, int page = 0)
    {
        var entry = history.Get(expected.Id);
        if (expected.IsImageGroup && entry.Item.Digest == expected.Digest && part == DragPart.Original)
            return entry.PictureBytes(page);
        if (page != 0 || expected.IsImageGroup) throw new InvalidOperationException(Words.DragChanged);
        var bytes = entry.Image ?? entry.Pdf;
        if (bytes == null || entry.Item.Digest != expected.Digest || bytes.Length != expected.Cost ||
            entry.Item.Kind != expected.Kind || part != DragPart.Original && entry.Image == null)
            throw new InvalidOperationException(Words.DragChanged);
        return part switch
        {
            DragPart.Svg => entry.Vector?.Original ?? throw VectorImage.Invalid(),
            DragPart.Dib => Pictures.AsDib(bytes),
            DragPart.DibV5 => Pictures.AsDibV5(Pictures.Decode(bytes)),
            _ => bytes
        };
    }

    private static byte[] FileDescriptors((Clip Clip, int Page)[] files)
    {
        const int descriptorSize = 592; // FILEDESCRIPTORW, including 260 UTF-16 filename characters.
        byte[] values = new byte[4 + descriptorSize * files.Length];
        BitConverter.GetBytes(files.Length).CopyTo(values, 0);
        for (int i = 0; i < files.Length; ++i)
        {
            int at = 4 + i * descriptorSize;
            var (file, page) = files[i];
            string name = "Open Clipboard " + file.CopiedUtc.ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)
                + "-" + (i + 1).ToString("D2", CultureInfo.InvariantCulture) + Exports.Suffix(file);
            BitConverter.GetBytes(0x80000044u).CopyTo(values, at); // FD_UNICODE | FD_FILESIZE | FD_ATTRIBUTES
            BitConverter.GetBytes(0x80).CopyTo(values, at + 36); // FILE_ATTRIBUTE_NORMAL
            BitConverter.GetBytes(file.IsImageGroup ? file.FrameSize(page) : Exports.FileBytes(file)).CopyTo(values, at + 68);
            Encoding.Unicode.GetBytes(name).CopyTo(values, at + 72);
        }
        return values;
    }

    private static TYMED Media(uint id) => id == Contents ? TYMED.TYMED_ISTREAM | TYMED.TYMED_HGLOBAL : TYMED.TYMED_HGLOBAL;
    private (uint, int) Key(FORMATETC fmt)
    {
        uint id = unchecked((ushort)fmt.cfFormat);
        int index = fmt.lindex;
        if (id == Contents && index == -1 && parts.ContainsKey((Contents, 0)) && !parts.ContainsKey((Contents, 1))) index = 0;
        return (id, index);
    }

    public int QueryGetData(ref FORMATETC format)
    {
        if (format.dwAspect != DVASPECT.DVASPECT_CONTENT || !Ready()) return BadFormat;
        var key = Key(format);
        if (!parts.ContainsKey(key)) return BadFormat;
        return (format.tymed & Media(key.Item1)) != 0 ? 0 : BadMedium;
    }

    public void GetData(ref FORMATETC format, out STGMEDIUM medium)
    {
        medium = default;
        int status = QueryGetData(ref format);
        if (status < 0) throw new COMException(Words.UnsupportedFormat, status);
        try
        {
            if (current == null || !current()) throw new InvalidOperationException();
            var key = Key(format);
            var bytes = parts[key]();
            if (key.Item1 == Contents && (format.tymed & TYMED.TYMED_ISTREAM) != 0)
            {
                medium.unionmember = SHCreateMemStream(bytes, (uint)bytes.Length);
                if (medium.unionmember == IntPtr.Zero) throw new OutOfMemoryException();
                medium.tymed = TYMED.TYMED_ISTREAM;
            }
            else
            {
                medium.unionmember = SystemClipboard.GlobalBytes(bytes);
                medium.tymed = TYMED.TYMED_HGLOBAL;
            }
            if (key.Item1 != Preferred && key.Item1 != Descriptor) Delivered = true;
        }
        catch (Exception)
        {
            Invalidated = true;
            throw new COMException(Words.ChangedOrMissing, BadFormat);
        }
    }

    public IEnumFORMATETC EnumFormatEtc(DATADIR direction)
    {
        if (direction != DATADIR.DATADIR_GET) throw new COMException(Words.ReadOnly, NotImplemented);
        if (!Ready()) return new FormatIterator([], 0);
        return new FormatIterator(parts.Keys.Select(k => new FORMATETC
        {
            cfFormat = unchecked((short)k.Format), dwAspect = DVASPECT.DVASPECT_CONTENT,
            lindex = k.Index, tymed = Media(k.Format)
        }).ToArray(), 0);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class FormatIterator(FORMATETC[] values, int start) : IEnumFORMATETC
    {
        private int index = start;
        public int Next(int count, FORMATETC[] target, int[] fetched)
        {
            if (count < 0 || target == null || count > target.Length) return unchecked((int)0x80070057);
            int n = Math.Min(count, values.Length - index);
            Array.Copy(values, index, target, 0, n);
            index += n;
            if (fetched?.Length > 0) fetched[0] = n;
            return n == count ? 0 : 1;
        }
        public int Skip(int count)
        {
            if (count < 0) return unchecked((int)0x80070057);
            int n = Math.Min(count, values.Length - index);
            index += n;
            return n == count ? 0 : 1;
        }
        public int Reset() { index = 0; return 0; }
        public void Clone(out IEnumFORMATETC clone) => clone = new FormatIterator(values, index);
    }

    public int GetCanonicalFormatEtc(ref FORMATETC input, out FORMATETC output)
    { output = input; output.ptd = IntPtr.Zero; return 0x00040130; }
    public void GetDataHere(ref FORMATETC format, ref STGMEDIUM medium) => throw new COMException(Words.ReadOnly, NotImplemented);
    public void SetData(ref FORMATETC format, ref STGMEDIUM medium, bool release) => throw new COMException(Words.ReadOnly, NotImplemented);
    public int DAdvise(ref FORMATETC format, ADVF flags, IAdviseSink sink, out int link) { link = 0; return NoAdvise; }
    public void DUnadvise(int link) => throw new COMException("", NoAdvise);
    public int EnumDAdvise(out IEnumSTATDATA enumerator) { enumerator = null!; return NoAdvise; }
    public void Dispose()
    {
        current = null;
        parts.Clear();
        if (preparing is not { } data) return;
        preparing = null;
        _ = data.ContinueWith(finished =>
        {
            if (finished.Status == TaskStatus.RanToCompletion) finished.Result.Dispose();
            else _ = finished.Exception;
        }, TaskScheduler.Default);
    }

    [DllImport("shlwapi.dll", ExactSpelling = true)]
    private static extern IntPtr SHCreateMemStream(byte[] bytes, uint size);
}
