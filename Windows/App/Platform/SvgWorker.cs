using System;
using System.IO;
using System.Windows.Interop;
using System.Windows.Media;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

// Code that constructs WPF geometry from document data lives only here
// and in SvgDrawing. The main process only ever displays a raster image.
internal static class SvgWorker
{
    internal static int Run()
    {
        if (!Console.IsInputRedirected || !Console.IsOutputRedirected) return 2;
        try
        {
            using var reader = new BinaryReader(Console.OpenStandardInput());
            int page = reader.ReadInt32(), size = reader.ReadInt32();
            if (page != 0 || size is <= 0 or > SvgDocument.Limit) return 2;
            var bytes = reader.ReadBytes(size);
            if (bytes.Length != size) return 2;
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            var image = new SvgDrawing(SvgDocument.Parse(bytes)).Render(ArtworkProcess.Edge);
            byte[] png = Pictures.AsPng(image);
            if (png.Length is < 8 or > ArtworkProcess.MaxFrame) return 2;
            using var output = new BinaryWriter(Console.OpenStandardOutput());
            output.Write(1);
            output.Write(png.Length);
            output.Write(png);
            return 0;
        }
        catch (Exception) { return 3; }
    }
}
