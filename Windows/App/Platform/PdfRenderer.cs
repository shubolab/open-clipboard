using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

internal sealed class PdfFrame(int page, int pages, BitmapSource picture)
{
    public int Page { get; } = page;
    public int Pages { get; } = pages;
    public BitmapSource Picture { get; } = picture;
}

// Decode just one page in a short-lived copy of this executable. No PDF
// filenames, paths or content are passed in arguments or written to disk.
// A hung decoder cannot block history, paste, or the next selected page.
internal static class PdfRenderer
{
    internal const int Limit = 16 * 1024 * 1024, Edge = 1600;
    internal const int MaxFrame = Edge * Edge * 4 + 65536;
    private static readonly SemaphoreSlim Slots = new(2);
    internal static bool Header(byte[] bytes) => bytes.Length is >= 8 and <= Limit &&
        bytes[0] == '%' && bytes[1] == 'P' && bytes[2] == 'D' && bytes[3] == 'F' && bytes[4] == '-';

    // PdfPageRenderOptions takes DIPs, but the bitmap and the clipboard
    // limits are physical pixels. Round the longest side down first.
    internal static (uint Width, uint Height) Destination(double width, double height, uint dpi)
    {
        if (!(width > 0 && height > 0) || double.IsInfinity(width) || double.IsInfinity(height))
            throw new InvalidDataException("PDF 页面尺寸无效。");
        double span = Math.Max(1, Math.Floor(Edge * 96d / Math.Max(96u, dpi)));
        uint Dimension(double side) => (uint)Math.Max(1, Math.Round(side / Math.Max(width, height) * span));
        return (Dimension(width), Dimension(height));
    }

    internal static async Task<PdfFrame> Render(byte[] bytes, int page, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (bytes.Length > Limit) throw new InvalidDataException("PDF 超过 16 MiB 预览上限。");
        if (page < 0 || !Header(bytes)) throw new InvalidDataException("无法识别 PDF 文件。");
        await Slots.WaitAsync(token).ConfigureAwait(false);
        try { return await Task.Run(() => ReadPage(bytes, page, token), token).ConfigureAwait(false); }
        finally { Slots.Release(); }
    }

    private static PdfFrame ReadPage(byte[] bytes, int page, CancellationToken token)
    {
        var file = typeof(PdfRenderer).Assembly.Location;
        using var child = new Process
        {
            StartInfo = new ProcessStartInfo(file, "--pdf-page")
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
        if (!child.Start()) throw new InvalidOperationException("无法启动 PDF 预览。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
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
            if (pages <= page || length is < 8 or > MaxFrame)
                throw new InvalidDataException($"Invalid PDF frame header {pages} pages, {length} bytes.");
            byte[] png = reader.ReadBytes(length);
            if (!child.WaitForExit(3000)) throw new InvalidDataException("PDF worker did not exit.");
            if (png.Length != length || child.ExitCode != 0)
                throw new InvalidDataException($"PDF worker status {child.ExitCode}, frame {png.Length}/{length}.");
            token.ThrowIfCancellationRequested();
            var (width, height) = Pictures.Dimensions(png);
            if (width > Edge || height > Edge) throw new InvalidDataException($"Invalid frame bounds {width} x {height}.");
            return new PdfFrame(page, pages, Pictures.Decode(png));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or
            ArgumentException or NotSupportedException)
        {
            token.ThrowIfCancellationRequested();
            throw new InvalidDataException(timeout.IsCancellationRequested ? "PDF 渲染超时，请重试。" :
                "无法显示此页，PDF 可能已加密、损坏或不受支持。", e);
        }
        finally { Stop(); }
    }
}
