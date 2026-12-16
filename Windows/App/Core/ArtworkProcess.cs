using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace OpenClipboard.Core;

// PDF, SVG and TIFF workers receive only a bounded document through an anonymous
// pipe. Never pass a filename, a URL, or a clipboard reference to the worker.
internal static class ArtworkProcess
{
    internal const int Edge = 1600;
    internal const int MaxFrame = Edge * Edge * 4 + 65536;
    private static readonly SemaphoreSlim Slots = new(2);

    private enum Worker { PDF, SVG, TIFF, TiffGroup }

    internal static Entry ReadTiffGroup(byte[] bytes, string source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int count = TiffPages.Count(bytes);
        if (count is < 2 or > ImageGroup.Limit || bytes.Length > Clip.MaxImage) throw ImageGroup.TooLarge();
        Slots.Wait(token);
        try
        {
            var (pages, group) = Receive(bytes, 0, Worker.TiffGroup, token);
            if (pages != count) throw ImageGroup.Invalid();
            var clip = Clip.FromGroup(group, source, token);
            if (clip.ImageCount != count) throw ImageGroup.Invalid();
            return new Entry(clip, group);
        }
        finally { Slots.Release(); }
    }

    internal static async Task<(int Pages, BitmapSource Picture)> ReadPage(byte[] bytes, int page, CancellationToken token,
        bool tiff = false)
    {
        if (tiff && (page is < 0 or >= TiffPages.MaxPages || bytes.Length is < 8 or > FormatPreview.ImageLimit))
            throw new InvalidDataException(Words.InvalidTiff);
        await Slots.WaitAsync(token).ConfigureAwait(false);
        try { return await Task.Run(() => Run(bytes, page, tiff ? Worker.TIFF : Worker.PDF, token), token).ConfigureAwait(false); }
        finally { Slots.Release(); }
    }

    // File and format previews already run on background workers.
    internal static BitmapSource ReadVector(byte[] bytes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (bytes.Length is 0 or > SvgDocument.Limit) throw SvgDocument.Invalid();
        Slots.Wait(token);
        try { return Run(bytes, 0, Worker.SVG, token).Picture; }
        finally { Slots.Release(); }
    }

    private static (int Pages, BitmapSource Picture) Run(byte[] bytes, int page, Worker kind, CancellationToken token)
    {
        var (pages, png) = Receive(bytes, page, kind, token);
        return (pages, Pictures.Decode(png));
    }

    private static (int Pages, byte[] Bytes) Receive(byte[] bytes, int page, Worker kind, CancellationToken token)
    {
        bool svg = kind == Worker.SVG;
        bool group = kind == Worker.TiffGroup;
        string mode = kind switch { Worker.SVG => "--svg-image", Worker.TIFF => "--tiff-page",
            Worker.TiffGroup => "--tiff-images", _ => "--pdf-page" };
        var file = typeof(ArtworkProcess).Assembly.Location;
        using var child = new Process
        {
            StartInfo = new ProcessStartInfo(file, mode)
            {
                WorkingDirectory = Path.GetDirectoryName(file), UseShellExecute = false,
                CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true
            }
        };
        void Stop()
        {
            try { if (!child.HasExited) child.Kill(); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        token.ThrowIfCancellationRequested();
        if (!child.Start()) throw new InvalidDataException(string.Format(Words.CannotPreview, kind));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(svg ? 5 : 12));
        using var cancel = timeout.Token.Register(Stop);
        try
        {
            using (var input = new BinaryWriter(child.StandardInput.BaseStream, Encoding.UTF8, true))
            {
                input.Write(page);
                input.Write(bytes.Length);
                input.Write(bytes);
                input.Flush();
            }
            using var reader = new BinaryReader(child.StandardOutput.BaseStream);
            int pages = reader.ReadInt32();
            int length = reader.ReadInt32();
            if (pages <= page || svg && pages != 1 || kind == Worker.TIFF && pages > TiffPages.MaxPages ||
                group && pages is < 2 or > ImageGroup.Limit || length < 8 || length > (group ? Clip.MaxImage : MaxFrame))
                throw new InvalidDataException($"Invalid {kind} frame header {pages} pages, {length} bytes.");
            byte[] png = reader.ReadBytes(length);
            if (!child.WaitForExit(3000)) throw new InvalidDataException($"{kind} worker did not exit.");
            if (png.Length != length || child.ExitCode != 0)
                throw new InvalidDataException($"{kind} worker status {child.ExitCode}, frame {png.Length}/{length}.");
            token.ThrowIfCancellationRequested();
            if (group) return (pages, png);
            var (width, height) = Pictures.Dimensions(png);
            if (width > Edge || height > Edge) throw new InvalidDataException($"Invalid frame bounds {width} x {height}.");
            return (pages, png);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or
            ArgumentException or NotSupportedException)
        {
            token.ThrowIfCancellationRequested();
            throw new InvalidDataException(timeout.IsCancellationRequested ? string.Format(Words.RenderTimeout, kind) :
                svg ? Words.InvalidSvg :
                group ? Words.GroupTiffError :
                kind == Worker.TIFF ? Words.TiffRenderError :
                Words.PdfRenderError, e);
        }
        finally { Stop(); }
    }
}
