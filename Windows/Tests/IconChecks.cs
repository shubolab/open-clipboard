using System;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static byte[] IconBytes(params byte[][] frames)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)frames.Length);
        int start = 6 + 16 * frames.Length;
        foreach (var bytes in frames)
        {
            var (w, h) = Pictures.Dimensions(bytes);
            writer.Write((byte)(w % 256));
            writer.Write((byte)(h % 256));
            writer.Write((ushort)0);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write(bytes.Length);
            writer.Write(start);
            start += bytes.Length;
        }
        foreach (var bytes in frames) writer.Write(bytes);
        return buffer.ToArray();
    }

    private static void CheckIcons()
    {
        var ico = IconBytes(Pixels(), AlphaSample());
        var large = IconImage.Select(ico);
        Check(large.Width == 3 && large.Height == 2 && AlphaMatches(large.Decode(ico)),
            "largest PNG-backed icon wins regardless of numeric order");
        var again = IconBytes(AlphaSample(), Pixels());
        Check(AlphaMatches(Pictures.Decode(Raster.ToPng(again, RasterKind.Ico))), "stable largest frame and alpha");
        var png = Pictures.AsPng(new TransformedBitmap(Pictures.Decode(Pixels()), new ScaleTransform(128, 256)));
        var full = IconBytes(Pixels(), png);
        Check(Raster.Dimensions(full) == (256, 256) && Raster.Decode(full, RasterKind.Ico).PixelWidth == 256,
            "ICO encodes 256 with a zero directory value");
        var classic = new byte[22 + 40 + 8 + 4];
        classic[2] = classic[4] = classic[7] = classic[10] = 1;
        classic[6] = 2;
        classic[12] = 32;
        classic[14] = 52;
        classic[18] = 22;
        classic[22] = 40;
        classic[26] = classic[30] = 2;
        classic[34] = 1;
        classic[36] = 32;
        classic[64] = classic[65] = classic[66] = classic[69] = 255;
        var converted = Raster.Decode(classic, RasterKind.Ico);
        Check(converted.PixelWidth == 2 && converted.PixelHeight == 1 && converted.IsFrozen, "classic DIB-backed ICO");
        foreach (int index in new[] { 2, 4, 6, 9, 10, 12, 18, 21, 22, 34, 37 })
        {
            var broken = ico.ToArray();
            broken[index] = 255;
            Fails<InvalidDataException>(() => IconImage.Select(broken), "invalid icon entry at " + index);
        }
        Fails<InvalidDataException>(() => IconImage.Select(ico.Take(ico.Length - 1).ToArray()), "truncated ICO");
        var cursor = ico.ToArray();
        cursor[2] = 2;
        Check(Raster.Identify(cursor) == RasterKind.Unknown, "never treat cursors as icons");
        foreach (var name in Raster.IconNames)
        {
            var input = new CaptureInput("ink", [name]);
            foreach (string type in new[] { Raster.IconType, "public.image" })
            {
                var rule = new Exclusion(ExclusionField.Format, Comparison.Exact, type, pasteNowKind: "pasteboardType");
                rule.Validate();
                Check(rule.Matches(input, []), "portable icon filter " + type + " on " + name);
            }
        }
    }
}
