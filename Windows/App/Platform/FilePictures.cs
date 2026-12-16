using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

// These conversions are opt-in on every use. Path-list copy, preview,
// capture, rendering the menu and importing records never call Read.
internal static class FilePictures
{
    internal const int MaxFile = 16 * 1024 * 1024, MaxEdge = 1600, MaxPixels = 16_000_000;

    internal static bool Embeds(OutputFormat? format) =>
        format is OutputFormat.FilePictures or OutputFormat.SnapshotPictures;

    internal static bool Supports(Clip[] rows, bool saved)
    {
        int count = 0;
        bool files = false;
        foreach (var clip in rows)
        {
            if (clip.Editable) continue;
            if (clip.Kind == Kind.Image) { ++count; continue; }
            if (clip.Kind != Kind.Files || clip.FileCount > PictureDocument.MaxImages - count) return false;
            count += clip.FileCount;
            files = true;
            if (saved)
            {
                if (clip.FileImages.Length != clip.FileCount) return false;
            }
            else if (clip.Text.Length > 262 * clip.FileCount ||
                clip.Paths.Any(p => FilePreview.Identify(p) != FileContent.Image)) return false;
        }
        return files && count <= PictureDocument.MaxImages;
    }

    internal static Dictionary<Clip, Entry[]> Read(History history, Clip[] selected, bool saved, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Supports(selected, saved))
            throw new InvalidOperationException(saved ? Words.MissingSnapshots : Words.LocalImageLimit);
        var results = new Dictionary<Clip, Entry[]>();
        long bytes = selected.Where(c => c.Kind == Kind.Image).Sum(c => (long)c.Cost);
        long pixels = selected.Where(c => c.Kind == Kind.Image).Sum(c => (long)c.Width * c.Height);
        int number = 0;
        foreach (var clip in selected)
        {
            if (clip.Kind != Kind.Files) continue;
            var paths = clip.Paths;
            var pictures = results[clip] = new Entry[paths.Length];
            for (int i = 0; i < paths.Length; ++i)
            {
                token.ThrowIfCancellationRequested();
                ++number;
                try
                {
                    bool vector = FileSnapshot.Vector(paths[i]);
                    byte[] data = saved ? history.GetSnapshot(clip, i, token).Bytes :
                        LocalFile.Read(paths[i], vector ? SvgDocument.Limit : MaxFile, false, token).Bytes;
                    token.ThrowIfCancellationRequested();
                    byte[] png;
                    if (vector)
                    {
                        var picture = ArtworkProcess.ReadVector(data, token);
                        pixels += (long)picture.PixelWidth * picture.PixelHeight;
                        if (pixels > PictureDocument.MaxPixels) throw BatchTooLarge();
                        png = Pictures.AsPng(picture);
                    }
                    else
                    {
                        var kind = Raster.Identify(data);
                        if (!Matches(paths[i], kind)) throw new InvalidDataException();
                        var (width, height) = Raster.Dimensions(data);
                        if (kind == RasterKind.Tiff && TiffPages.Count(data) != 1)
                            throw new InvalidOperationException(string.Format(Words.MultiPageTiff, number));
                        if ((long)width * height > MaxPixels || Animated(data, kind))
                            throw new InvalidDataException();
                        pixels += (long)width * height;
                        if (pixels > PictureDocument.MaxPixels) throw BatchTooLarge();
                        // Re-encode pixels, not file metadata or trailing bytes.
                        png = Pictures.AsPng(Raster.Decode(data, kind, MaxEdge));
                    }
                    token.ThrowIfCancellationRequested();
                    bytes += png.Length;
                    if (bytes > PictureDocument.MaxBytes) throw BatchTooLarge();
                    pictures[i] = new Entry(Clip.FromImage(png, clip.Source), png);
                }
                catch (Exception error) when (error is IOException or InvalidDataException or SecurityException or
                    UnauthorizedAccessException or FormatException or NotSupportedException or ArgumentException or
                    COMException or OverflowException or System.Security.Cryptography.CryptographicException)
                {
                    token.ThrowIfCancellationRequested();
                    string source = saved ? Words.SnapshotUnavailable : Words.ImageUnavailable;
                    string limit = FileSnapshot.Vector(paths[i]) ? Words.SimpleSvgOnly :
                        Words.SingleFrameOnly;
                    throw new InvalidOperationException(string.Format(Words.FileAt, number, source, limit));
                }
            }
        }
        return results;
    }

    private static InvalidOperationException BatchTooLarge() =>
        new(Words.CombinedImagesLimit);

    private static bool Matches(string path, RasterKind kind) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => kind == RasterKind.Png, ".jpg" or ".jpeg" => kind == RasterKind.Jpeg,
        ".gif" => kind == RasterKind.Gif, ".bmp" => kind == RasterKind.Bmp,
        ".ico" => kind == RasterKind.Ico, ".tif" or ".tiff" => kind == RasterKind.Tiff,
        _ => false
    };

    private static bool Animated(byte[] data, RasterKind kind)
    {
        if (kind == RasterKind.Gif)
        {
            using var stream = new MemoryStream(data, false);
            return new GifBitmapDecoder(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile,
                BitmapCacheOption.None).Frames.Count != 1;
        }
        if (kind != RasterKind.Png) return false;
        // WIC ignores APNG. The acTL control chunk must precede IDAT.
        for (int i = 8; i <= data.Length - 12;)
        {
            int length = data[i] << 24 | data[i + 1] << 16 | data[i + 2] << 8 | data[i + 3];
            if (length < 0 || length > data.Length - i - 12) throw new InvalidDataException();
            int tag = BitConverter.ToInt32(data, i + 4);
            if (tag == 0x4C546361) return true;  // acTL
            if (tag == 0x54414449) return false; // IDAT
            i += 12 + length;
        }
        throw new InvalidDataException();
    }
}
