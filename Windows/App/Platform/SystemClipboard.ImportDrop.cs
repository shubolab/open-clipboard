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
    private static readonly uint Jpeg = RegisterClipboardFormat("JFIF");
    private static readonly uint PngMime = RegisterClipboardFormat("image/png");
    private static readonly uint JpegMime = RegisterClipboardFormat("image/jpeg");
    private static readonly uint WebUrl = RegisterClipboardFormat("UniformResourceLocatorW");
    private static readonly uint Internal = RegisterClipboardFormat("OpenClipboard.InternalMove");

    // Do not request any payload while hovering. A drop is accepted only as
    // a copy. Private markers and the source process are checked before reads.
    internal static bool CanImportDrop(IDataObject source)
    {
        try
        {
            if (Offers(source, Private) || Offers(source, Ignore) || Offers(source, Internal)) return false;
            return Offers(source, DropFiles) || Offers(source, UnicodeText) || Offers(source, WebUrl) ||
                Offers(source, Png) || Offers(source, PngMime) || Offers(source, Jpeg) || Offers(source, JpegMime) ||
                Offers(source, Dib) || Offers(source, 17) || Offers(source, 1) || PdfFormats.Any(f => Offers(source, f.Id));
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
            if (medium.tymed != TYMED.TYMED_HGLOBAL || medium.unionmember == IntPtr.Zero) throw new InvalidDataException("拖入格式无法读取。");
            var handle = medium.unionmember;
            ulong size = GlobalSize(handle).ToUInt64();
            if (size == 0 || size > (ulong)limit) throw new InvalidDataException("拖入的数据超过该格式的大小上限。");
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

    private static string[] DragFormats(IDataObject source)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var iterator = source.EnumFormatEtc(DATADIR.DATADIR_GET);
        if (iterator == null) throw new InvalidDataException("无法读取来源格式。");
        var next = new FORMATETC[1];
        for (int i = 0; ; i++)
        {
            int status = iterator.Next(1, next, new int[1]);
            if (status == 1) break;
            if (status != 0) throw new InvalidDataException("无法读取来源格式。");
            uint id = unchecked((ushort)next[0].cfFormat);
            if (next[0].ptd != IntPtr.Zero) Marshal.FreeCoTaskMem(next[0].ptd);
            if (i >= 512 || id == 0) throw new InvalidDataException("拖入格式过多或无效。");
            if (id == Private || id == Ignore || id == Internal)
                throw new InvalidOperationException("来源应用要求跳过。");
            names.Add(FormatName(id));
        }
        if (names.Count == 0) throw new InvalidDataException("没有可读取的格式。");
        return names.ToArray();
    }

    internal static string[] UnpackPaths(byte[] bytes)
    {
        if (bytes.Length < 22) throw new InvalidDataException("文件列表不完整。");
        int start = BitConverter.ToInt32(bytes, 0);
        if (start < 20 || start >= bytes.Length) throw new InvalidDataException("文件列表偏移无效。");
        bool wide = BitConverter.ToUInt32(bytes, 16) != 0;
        var encoding = wide ? new UnicodeEncoding(false, false, true) : Encoding.Default;
        int size = bytes.Length - start;
        if (wide) size -= size % 2;
        string text = encoding.GetString(bytes, start, size);
        int end = text.IndexOf("\0\0", StringComparison.Ordinal);
        if (end <= 0) throw new InvalidDataException("文件列表为空或未结束。");
        var result = text.Substring(0, end).Split(['\0'], 513);
        if (result.Length > 512 || result.Any(s => s.Length is 0 or > 32768 || !Exports.ValidPath(s)) ||
            result.Sum(s => (long)s.Length) + 2 * (result.Length - 1) > Clip.MaxText)
            throw new InvalidDataException("请拖入最多 512 个有效的 Windows 文件路径。");
        return result;
    }

    private static string DragString(byte[] bytes, bool wide)
    {
        var codec = wide ? new UnicodeEncoding(false, false, true) : Encoding.Default;
        var text = codec.GetString(bytes, 0, wide ? bytes.Length & ~1 : bytes.Length);
        int end = text.IndexOf('\0');
        if (end >= 0) text = text.Substring(0, end);
        if (text.Length > Clip.MaxText) throw new InvalidDataException("拖入的文字超过 524,288 个字符。");
        return text;
    }

    // Copy eagerly because the COM object is only valid during Drop. The
    // caller queues plain managed bytes, never the provider, WPF objects,
    // virtual shell items, file handles or references to remote content.
    internal static CaptureInput ImportDrop(IDataObject source, string process, Preferences settings)
    {
        if (settings.IsExcluded(process))
            throw new InvalidOperationException(process == "" ? "无法确认来源应用。" : "已排除来源应用。");
        if (!CanImportDrop(source)) throw new InvalidOperationException("不支持的拖放内容，或来源应用要求跳过。");
        var names = DragFormats(source);
        byte[]? flag = DropBytes(source, HistoryFlag, 64);
        if (flag != null && (flag.Length < 4 || BitConverter.ToUInt32(flag, 0) == 0) ||
            flag == null && names.Contains("CanIncludeInClipboardHistory", StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("来源应用不允许加入历史。");

        byte[]? Optional(uint id, int max)
        {
            try { return DropBytes(source, id, max); }
            catch (Exception error) when (error is COMException or InvalidDataException or Win32Exception) { return null; }
        }
        var input = new CaptureInput(process, names);
        if (Offers(source, DropFiles))
        {
            if (!settings.Files) throw new InvalidOperationException("未开启文件记录。");
            input.Paths = UnpackPaths(DropBytes(source, DropFiles, 2 * Clip.MaxText + 4096)!);
            return input;
        }
        var unicode = DropBytes(source, UnicodeText, Clip.MaxText * 2 + 64) ??
            DropBytes(source, WebUrl, Clip.MaxText * 2 + 64);
        if (unicode != null) input.Text = DragString(unicode, true);
        if (!string.IsNullOrWhiteSpace(input.Text))
        {
            input.Html = Optional(Html, TextFormats.Limit + 16);
            input.Rtf = Optional(Rtf, TextFormats.Limit + 16);
            return input;
        }
        input.Text = null;
        if (Array.Find(PdfFormats, f => Offers(source, f.Id)) is ClipFormat pdf)
        {
            if (!settings.Files) throw new InvalidOperationException("未开启文件记录。");
            input.Pdf = (pdf.Name, DropBytes(source, pdf.Id, PdfReadLimit(settings)) ?? throw PdfData.Invalid());
            return input;
        }
        if (Offers(source, Png) || Offers(source, PngMime) || Offers(source, Jpeg) || Offers(source, JpegMime) ||
            Offers(source, Dib) || Offers(source, 17))
        {
            if (!settings.Images) throw new InvalidOperationException("未开启图片记录。");
            input.Bitmap = Optional(Png, Clip.MaxImage) ?? Optional(PngMime, Clip.MaxImage);
            if (input.Bitmap != null)
            {
                if (!input.Bitmap.Take(8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
                    throw new InvalidDataException("PNG 数据无效。");
                return input;
            }
            input.Bitmap = Optional(Jpeg, Clip.MaxImage) ?? Optional(JpegMime, Clip.MaxImage);
            if (input.Bitmap != null)
            {
                if (input.Bitmap.Length < 3 || input.Bitmap[0] != 255 || input.Bitmap[1] != 216 || input.Bitmap[2] != 255)
                    throw new InvalidDataException("JPEG 数据无效。");
                input.Jpeg = true;
                return input;
            }
            input.Bitmap = Optional(Dib, 96 * 1024 * 1024) ?? Optional(17, 96 * 1024 * 1024);
            if (input.Bitmap == null) throw new InvalidDataException("图片太大或无法读取。");
            input.PackedDib = true;
            return input;
        }
        if (DropBytes(source, 1, Clip.MaxText * 2 + 64) is byte[] ansi) input.Text = DragString(ansi, false);
        return input;
    }
}
