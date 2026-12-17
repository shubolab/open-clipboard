using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Media.Imaging;

namespace OpenClipboard.Core;

internal sealed class ClipFormat(uint id, string name, int page = 0)
{
    public uint Id { get; } = id;
    public string Name { get; } = name;
    public string DisplayName => page > 0 ? $"{page:D2}  ·  {Name}" : Name;
    public string Code => $"0x{Id:X4}";
    internal RasterKind RasterType { get; } = id switch
    {
        8 or 17 => RasterKind.Dib, 6 => RasterKind.Tiff,
        >= 0xc000 and <= 0xffff => Raster.Named(name), _ => RasterKind.Unknown
    };
    public bool Vector { get; } = id is >= 0xc000 and <= 0xffff && SvgDocument.Format(name) != null;
    private bool GenericImage { get; } = id is >= 0xc000 and <= 0xffff &&
        name.Equals(Raster.ImageType, StringComparison.OrdinalIgnoreCase);
    public bool Image => Vector || GenericImage || RasterType != RasterKind.Unknown;

    // A generic public.image can carry any supported encoded bitmap. Only
    // accept DIB for native IDs, and require concrete labels to match.
    internal RasterKind ResolveRaster(byte[] bytes)
    {
        if (RasterType == RasterKind.Dib) return RasterType;
        var actual = Raster.Identify(bytes);
        return GenericImage || actual == RasterType ? actual : RasterKind.Unknown;
    }
    public bool Pdf => Id is >= 0xc000 and <= 0xffff && PdfData.Format(Name) != null;
    public bool Files => Id == 15;
    internal bool Color { get; } = id is >= 0xc000 and <= 0xffff && NativeColor.Known(name);
    internal bool Plist { get; } = id is >= 0xc000 and <= 0xffff &&
        Array.Exists(PropertyList.Names, n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
    internal bool DetectList => !Files && !Image && !Pdf && !Url && !Color &&
        (Id is 1 or 7 or 13 || Id is >= 0xc000 and <= 0xffff && (!Text || Plain));
    public bool Url => Id is >= 0xc000 and <= 0xffff &&
        (Name is "UniformResourceLocator" or "UniformResourceLocatorW" or "text/uri-list" ||
            Name.Equals(PasteboardReference.Link, StringComparison.OrdinalIgnoreCase));
    internal bool ReferenceText => Id is >= 0xc000 and <= 0xffff && (Name.Equals(BrowserLinks.Title,
        StringComparison.OrdinalIgnoreCase) || Name.Equals(PasteboardReference.File, StringComparison.OrdinalIgnoreCase));
    internal bool Plain { get; } = id is >= 0xc000 and <= 0xffff && TextRepresentations.Matches(TextRepresentations.Plain, name);
    internal bool Rtf { get; } = id is >= 0xc000 and <= 0xffff &&
        (name.Equals("Rich Text Format", StringComparison.OrdinalIgnoreCase) || TextRepresentations.Matches(TextRepresentations.Rtf, name));
    internal bool Html { get; } = id is >= 0xc000 and <= 0xffff &&
        (name.Equals("HTML Format", StringComparison.OrdinalIgnoreCase) || TextRepresentations.Matches(TextRepresentations.Html, name));
    public bool Text => Id is 1 or 7 or 13 || Plain || Rtf || Html || Url || ReferenceText;
    // Only these predefined IDs and registered clipboard formats carry
    // HGLOBAL data. Never treat a bitmap, GDI object or private handle as bytes.
    public bool Memory => Id is 1 or 4 or 5 or 6 or 7 or 8 or 10 or 11 or 12 or 13 or 15 or 16 or 17 or >= 0xc000 and <= 0xffff;
    public string Icon => Image ? "Image" : Files ? "Files" : Pdf ? "Pdf" : Url ? "Link" : Color ? "Color" : Text ? "Text" : "Database";
    public string Category => Pdf ? "PDF" : Vector ? "SVG" : Image ? Words.Picture : Files ? Words.FileList : Id == 16 ? Words.Locale :
        Url ? Words.Url : Html ? "HTML" : Rtf ? "RTF" :
        Text ? Words.Text : Color ? Words.Color : Plist ? Words.Plist : Memory ? Words.Binary : Words.SystemObject;
    public string Label => Category + "  ·  " + Code;
    public int Limit => Pdf ? PdfData.Limit : Vector ? SvgDocument.Limit + 64 : Image ? FormatPreview.ImageLimit :
        Color ? NativeColor.Limit : Plist ? PropertyList.Limit : Files || Text ? FormatPreview.TextLimit : FormatPreview.HexLimit;
}

internal sealed class FormatPreview
{
    public const int TextLimit = 48000, HexLimit = 4096, ImageLimit = 32 * 1024 * 1024;
    public ClipFormat Format { get; }
    public ulong Size { get; }
    public string Hex { get; }
    public string? Text { get; }
    public BitmapSource? Picture { get; }
    public string? WebAddress { get; private set; }
    public string[] FilePaths { get; private set; } = [];
    internal TiffPages? Tiff { get; private set; }
    internal bool Paged => PdfBytes != null || Tiff != null;
    public byte[]? PdfBytes { get; private set; }
    public string? Note { get; }
    public bool HexOnly => Picture == null && Text == null && !Paged;
    internal bool Structured { get; private set; }
    internal ColorValue? Swatch { get; private set; }

    private FormatPreview(ClipFormat format, ulong size, byte[] bytes, string? text, BitmapSource? picture, string? note)
    {
        Format = format;
        Size = size;
        Hex = Dump(bytes);
        Text = text;
        Picture = picture;
        Note = note;
    }

    public static FormatPreview Create(ClipFormat format, byte[] data, ulong? allocation = null,
        CancellationToken token = default, bool parseList = true)
    {
        token.ThrowIfCancellationRequested();
        ulong size = allocation ?? (ulong)data.Length;
        string? text = null, note = null, address = null;
        string[] files = [];
        BitmapSource? picture = null;
        if (size == 0 || data.Length == 0) throw new InvalidDataException(Words.NoData);
        if (format.Color)
        {
            if (size != (ulong)data.Length || NativeColor.Read(format.Name, data, token) is not ColorValue color)
                return new FormatPreview(format, size, data, null, null, Words.BadColor);
            return new FormatPreview(format, size, data, color.Hex, null, color.Functional) { Swatch = color };
        }
        if (parseList && (format.Plist || format.DetectList && PropertyList.Signature(data)))
        {
            bool binary = PropertyList.Binary(data);
            bool large = size > PropertyList.Limit;
            if (!large && size == (ulong)data.Length && PropertyList.Preview(data, token) is { } contents)
                return new FormatPreview(format, size, data, contents, null, binary ? Words.BinaryList : Words.XmlList)
                    { Structured = true };
            if (!format.Text || binary)
                return new FormatPreview(format, size, data, null, null, large
                    ? Words.PlistTooLarge : Words.PlistError);
        }
        if (format.Pdf)
        {
            if (size > PdfData.Limit) note = Words.PdfTooLarge;
            else if (size != (ulong)data.Length || !PdfData.Header(data)) note = Words.UnknownPdfExcerpt;
            return new FormatPreview(format, size, data, null, null, note) { PdfBytes = note == null ? data : null };
        }
        if (format.Vector)
        {
            if (size > (ulong)format.Limit || size != (ulong)data.Length) note = Words.SvgTooLarge;
            else
            {
                try
                {
                    var bytes = SvgDocument.FromClipboard(data);
                    var svg = SvgDocument.Parse(bytes);
                    picture = ArtworkProcess.ReadVector(bytes, token);
                    note = string.Format(Words.SvgDimensions, svg.Width, svg.Height);
                }
                catch (InvalidDataException) { note = Words.SvgError; }
            }
            return new FormatPreview(format, size, data, null, picture, note);
        }
        if (format.Image)
        {
            if (size > ImageLimit || size != (ulong)data.Length) note = Words.PictureTooLarge;
            else
            {
                try
                {
                    byte[] bytes = data;
                    var kind = format.ResolveRaster(bytes);
                    if (kind == RasterKind.Unknown) throw new InvalidDataException();
                    if (format.Id is 8 or 17)
                    {
                        if (bytes.Length < 40) throw new InvalidDataException();
                        CheckPixels(BitConverter.ToInt32(bytes, 4), Math.Abs((long)BitConverter.ToInt32(bytes, 8)));
                        bytes = Pictures.DibToPng(bytes);
                    }
                    if (kind == RasterKind.Tiff && TiffPages.Multiple(bytes) is { } tiff)
                        return new FormatPreview(format, size, data, null, null, "TIFF") { Tiff = tiff };
                    var (width, height) = Raster.Dimensions(bytes);
                    CheckPixels(width, height);
                    picture = Raster.Decode(bytes, kind, 1600);
                    if (width != height && (picture.PixelWidth > picture.PixelHeight) != (width > height) &&
                        picture.PixelWidth != picture.PixelHeight) (width, height) = (height, width);
                    note = string.Format(Words.ImageDimensions, width, height) + (Math.Max(width, height) > 1600 ? Words.SmallerPreview : "");
                }
                catch (Exception e) when (e is InvalidDataException or NotSupportedException or FileFormatException or
                    ArgumentException or COMException or OverflowException)
                {
                    note = Words.BadPicture;
                }
            }
        }
        else if (format.Files || format.Text)
        {
            int limit = Math.Min(data.Length, TextLimit);
            if (size > (ulong)limit) note = Words.FirstBytes;
            if (format.Files) text = Paths(data, limit, out files);
            else
            {
                Encoding codec = format.Id switch
                {
                    13 => Encoding.Unicode,
                    1 => Encoding.Default,
                    7 => Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage),
                    _ when format.Plain || format.ReferenceText => TextRepresentations.Codec(format.Name, data, preview: true),
                    _ when format.Rtf => Encoding.Default,
                    _ => format.Name switch
                    {
                        "UniformResourceLocatorW" => Encoding.Unicode,
                        "UniformResourceLocator" => Encoding.Default,
                        _ => Encoding.UTF8
                    }
                };
                text = Decode(data, 0, limit, codec, size > (ulong)limit);
                int end = text.IndexOf('\0');
                bool oneValue = end < 0 || text.TrimEnd('\0').Length == end;
                if (end >= 0) text = text.Substring(0, end);
                text = text.TrimStart('\uFEFF');
                if (format.Url && oneValue && size == (ulong)limit)
                {
                    string url = format.Name == "text/uri-list" ? text.TrimEnd('\r', '\n') : text;
                    if (url.IndexOf('\uFFFD') < 0 && Bookmark.ValidAddress(url)) address = url;
                }
            }
            if (string.IsNullOrEmpty(text)) text = null;
        }
        else if (format.Id == 16 && data.Length >= 4)
        {
            int locale = BitConverter.ToInt32(data, 0);
            try { text = CultureInfo.GetCultureInfo(locale).DisplayName + $"  ·  0x{locale:X4}"; }
            catch (ArgumentException) { }
        }
        return new FormatPreview(format, size, data, text, picture, note)
        {
            FilePaths = size == (ulong)data.Length && size <= TextLimit ? files : [],
            WebAddress = address
        };
    }

    private static void CheckPixels(long width, long height)
    {
        if (width <= 0 || height <= 0 || width > 32768 || height > 32768 || width * height > 16000000)
            throw new InvalidDataException();
    }

    internal static string Decode(byte[] input, int start, int count, Encoding codec, bool truncated)
    {
        var decoder = codec.GetDecoder();
        var chars = new char[codec.GetMaxCharCount(count)];
        // When the prefix ends mid-codepoint, discard the incomplete tail.
        int written = decoder.GetChars(input, start, count, chars, 0, !truncated);
        if (written > 0 && char.IsHighSurrogate(chars[written - 1])) written--;
        return new string(chars, 0, written);
    }

    private static string? Paths(byte[] input, int limit, out string[] files)
    {
        files = [];
        if (limit < 20) return null;
        int offset = BitConverter.ToInt32(input, 0);
        if (offset < 20 || offset >= limit) return null;
        bool wide = BitConverter.ToInt32(input, 16) != 0;
        var paths = Decode(input, offset, limit - offset, wide ? Encoding.Unicode : Encoding.Default, true);
        int end = paths.IndexOf("\0\0", StringComparison.Ordinal);
        if (end >= 0)
        {
            paths = paths.Substring(0, end);
            // A text excerpt or ambiguous path must never become a file action.
            // Split the native double-NUL list before translating it for display.
            if (end > 0 && (!wide || offset % 2 == 0) && paths.IndexOfAny(['\r', '\n', '\uFFFD']) < 0)
                files = paths.Split('\0');
        }
        return paths.TrimEnd('\0').Replace("\0", "\r\n");
    }

    private static string Dump(byte[] bytes)
    {
        int limit = Math.Min(bytes.Length, HexLimit);
        var result = new StringBuilder();
        for (int index = 0; index < limit; index += 16)
        {
            if (index > 0) result.Append("\r\n");
            result.Append(index.ToString("X4", CultureInfo.InvariantCulture)).Append("  ");
            for (int k = 0; k < 16; k++)
            {
                if (k == 8) result.Append(' ');
                result.Append(index + k < limit ? bytes[index + k].ToString("X2", CultureInfo.InvariantCulture) : "  ").Append(' ');
            }
            result.Append(' ');
            for (int k = index; k < Math.Min(index + 16, limit); k++)
                result.Append(bytes[k] is >= 32 and <= 126 ? (char)bytes[k] : '.');
        }
        return result.ToString();
    }
}
