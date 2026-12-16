using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using OpenClipboard.Core;
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace OpenClipboard.Platform;

// This path runs before single-instance activation and never opens the
// history database, subscribes to clipboard updates or creates a window.
internal static class PdfWorker
{
    [DllImport("user32.dll")] private static extern uint GetDpiForSystem();

    internal static int Run()
    {
        if (!Console.IsInputRedirected || !Console.IsOutputRedirected) return 2;
        try { return Task.Run(Decode).GetAwaiter().GetResult(); }
        catch (Exception) { return 3; }
    }

    private static async Task<int> Decode()
    {
        using var reader = new BinaryReader(Console.OpenStandardInput());
        int index = reader.ReadInt32();
        int length = reader.ReadInt32();
        if (index < 0 || length is < 8 or > PdfData.Limit) return 2;
        var bytes = reader.ReadBytes(length);
        if (bytes.Length != length || !PdfData.Header(bytes)) return 2;
        using var input = new MemoryStream(bytes, false);
        using var source = input.AsRandomAccessStream();
        var pdf = await PdfDocument.LoadFromStreamAsync(source);
        if (index >= pdf.PageCount || pdf.PageCount > int.MaxValue) return 2;
        using var page = pdf.GetPage((uint)index);
        var size = page.Size;
        var (width, height) = PdfRenderer.Destination(size.Width, size.Height, GetDpiForSystem());
        var options = new PdfPageRenderOptions
        {
            DestinationWidth = width, DestinationHeight = height,
            BitmapEncoderId = BitmapEncoder.PngEncoderId
        };
        using var output = new InMemoryRandomAccessStream();
        await page.RenderToStreamAsync(output, options);
        if (output.Size is < 8 or > ArtworkProcess.MaxFrame) return 2;
        output.Seek(0);
        using var encoded = output.AsStreamForRead();
        using var writer = new BinaryWriter(Console.OpenStandardOutput());
        writer.Write((int)pdf.PageCount);
        writer.Write((int)output.Size);
        writer.Flush();
        encoded.CopyTo(writer.BaseStream);
        return 0;
    }
}
