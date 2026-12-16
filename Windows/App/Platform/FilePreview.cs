using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

internal enum FileContent { Path, Text, Image, Pdf }

internal sealed class FilePreview
{
    internal const int TextLimit = 65536;
    private static readonly SemaphoreSlim Readers = new(2);
    public string? Text { get; private set; }
    public TiffPages? Tiff { get; private set; }
    public byte[]? PdfBytes { get; private set; }
    public BitmapSource? Image { get; private set; }
    public long Size { get; private set; }
    public string Description { get; private set; } = "";

    public static FileContent Identify(string path)
    {
        if (!LocalFile.Candidate(path)) return FileContent.Path;
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".pdf" => FileContent.Pdf,
            ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".svg" or ".tif" or ".tiff" or ".ico" => FileContent.Image,
            ".txt" or ".md" or ".markdown" or ".log" or ".csv" or ".tsv" or ".ini" or ".toml" or ".json" or
            ".yaml" or ".yml" or ".xml" or ".html" or ".htm" or ".css" or ".sql" or ".c" or ".h" or ".cpp" or
            ".cs" or ".java" or ".js" or ".ts" or ".jsx" or ".tsx" or ".go" or ".rs" or ".py" or ".rb" or
            ".sh" or ".ps1" or ".swift" or ".xaml" or ".diff" or ".patch" => FileContent.Text,
            _ => FileContent.Path
        };
    }

    public static async Task<FilePreview> Load(string path, CancellationToken token)
    {
        await Readers.WaitAsync(token).ConfigureAwait(false);
        try { return await Task.Run(() => Read(path, token), token).ConfigureAwait(false); }
        finally { Readers.Release(); }
    }

    internal static FilePreview Read(string path, CancellationToken token)
    {
        var kind = Identify(path);
        if (kind == FileContent.Path) throw new InvalidDataException(Words.PathDisplayOnly);
        bool text = kind == FileContent.Text;
        bool vector = FileSnapshot.Vector(path);
        int limit = text ? TextLimit : kind == FileContent.Pdf ? PdfData.Limit : vector ? SvgDocument.Limit : Clip.MaxImage;
        var (data, size) = LocalFile.Read(path, limit, text, token);
        token.ThrowIfCancellationRequested();
        var result = new FilePreview { Size = size };
        if (size == 0) throw new InvalidDataException(Words.EmptyFile);
        if (kind == FileContent.Pdf)
        {
            if (!PdfData.Header(data)) throw new InvalidDataException(Words.UnknownPdf);
            result.PdfBytes = data;
            result.Description = "PDF";
        }
        else if (text)
        {
            bool prefix = size > data.Length;
            Encoding encoding = data.Length >= 2 && data[0] == 255 && data[1] == 254 ? new UnicodeEncoding(false, true, true) :
                data.Length >= 2 && data[0] == 254 && data[1] == 255 ? new UnicodeEncoding(true, true, true) : new UTF8Encoding(false, true);
            try { result.Text = FormatPreview.Decode(data, 0, data.Length, encoding, prefix).TrimStart('\uFEFF'); }
            catch (DecoderFallbackException) { throw new InvalidDataException(Words.TextEncodings); }
            if (result.Text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
                throw new InvalidDataException(Words.BinaryFile);
            result.Description = encoding.WebName.ToUpperInvariant() + (prefix ? Words.FileExcerpt : "");
        }
        else
        {
            return RenderImage(data, token, vector);
        }
        return result;
    }

    internal static FilePreview RenderImage(byte[] data, CancellationToken token, bool vector)
    {
        token.ThrowIfCancellationRequested();
        if (vector)
        {
            var scene = SvgDocument.Parse(data);
            return new FilePreview
            {
                Size = data.Length,
                Image = ArtworkProcess.ReadVector(data, token),
                Description = $"SVG  ·  {scene.Width:0.##} × {scene.Height:0.##}"
            };
        }
        string type = FileSnapshot.Identify(data);
        if (type == "TIFF" && TiffPages.Multiple(data) is { } tiff)
            return new FilePreview { Size = data.Length, Tiff = tiff, Description = string.Format(Words.TiffPages, tiff.Length) };
        if (type == "GIF") type += Words.FirstFrame;
        var (width, height) = Raster.Dimensions(data);
        token.ThrowIfCancellationRequested();
        var image = Raster.Decode(data, Raster.Identify(data), 1600);
        if (width != height && (image.PixelWidth > image.PixelHeight) != (width > height) &&
            image.PixelWidth != image.PixelHeight) (width, height) = (height, width);
        return new FilePreview
        {
            Size = data.Length,
            Image = image,
            Description = $"{type}  ·  {width} × {height}"
        };
    }
}
