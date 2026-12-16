using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Threading;

namespace OpenClipboard.Core;

// Store the original and a separately usable PNG under the same DPAPI
// protection. No hidden XML in PNG metadata and no decoding on startup.
internal sealed class VectorImage(byte[] original, byte[] png)
{
    internal byte[] Original { get; } = original;
    internal byte[] Png { get; } = png;

    internal static Entry Capture(byte[] bytes, string source, string format, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var document = SvgDocument.FromClipboard(bytes);
        SvgDocument.Parse(document);
        var image = ArtworkProcess.ReadVector(document, token);
        token.ThrowIfCancellationRequested();
        return new VectorImage(document, Pictures.AsPng(image)).AsEntry(source, format);
    }

    internal Entry AsEntry(string source, string format)
    {
        var clip = Clip.FromVector(this, source, format);
        return new Entry(clip, [.. BitConverter.GetBytes(Original.Length), .. Original, .. Png]);
    }

    internal static VectorImage Decode(byte[] data)
    {
        if (data.Length < 16 || data.Length > Clip.MaxImage) throw Invalid();
        int length = BitConverter.ToInt32(data, 0);
        if (length is <= 0 or > SvgDocument.Limit || length > data.Length - 12) throw Invalid();
        var original = new byte[length];
        var png = new byte[data.Length - 4 - length];
        Buffer.BlockCopy(data, 4, original, 0, original.Length);
        Buffer.BlockCopy(data, 4 + length, png, 0, png.Length);
        SvgDocument.Parse(original);
        if (Raster.Identify(png) != RasterKind.Png) throw Invalid();
        return new VectorImage(original, png);
    }

    internal static InvalidDataException Invalid() => new(Words.IncompleteSvg);
}

internal sealed partial class Clip
{
    private const string VectorPrefix = "Svg1:";
    internal int VectorSize { get; private set; }
    internal bool Vector => VectorSize > 0;
    internal int AttachmentCost => Cost + (Vector ? 4 + VectorSize : 0);

    internal static Clip FromVector(VectorImage image, string source, string format)
    {
        var clip = FromImage(image.Png, source);
        clip.VectorSize = image.Original.Length;
        if (clip.AttachmentCost > MaxImage || clip.Width > ArtworkProcess.Edge || clip.Height > ArtworkProcess.Edge)
            throw VectorImage.Invalid();
        clip.Text = SvgDocument.Format(format) ?? throw VectorImage.Invalid();
        clip.Digest = VectorDigest(image, clip.Digest);
        return clip;
    }

    private static string VectorDigest(VectorImage image, string pngDigest)
    {
        using var sha = SHA256.Create();
        return VectorPrefix + image.Original.Length.ToString(CultureInfo.InvariantCulture) + ":" +
            Convert.ToBase64String(sha.ComputeHash(image.Original)) + ":" + pngDigest;
    }

    internal VectorImage VerifiedVector(byte[] data)
    {
        if (!Vector || data.Length != AttachmentCost) throw VectorImage.Invalid();
        var pair = VectorImage.Decode(data);
        if (pair.Original.Length != VectorSize || VectorDigest(pair, Fingerprint(Kind.Image, pair.Png)) != Digest)
            throw VectorImage.Invalid();
        return pair;
    }

    private void RestoreVector(int thumbnailLength)
    {
        if (Kind != Kind.Text || !Digest.StartsWith(VectorPrefix, StringComparison.Ordinal)) return;
        string[] parts = Digest.Split(':');
        if (parts.Length != 5 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int size) ||
            size is <= 0 or > SvgDocument.Limit || parts[2].Length != 44 || parts[3] != "Image" || parts[4].Length != 44 ||
            Width is <= 0 or > ArtworkProcess.Edge || Height is <= 0 or > ArtworkProcess.Edge ||
            thumbnailLength <= 0 || SvgDocument.Format(Text) != Text || Cost > MaxImage - size - 4) throw VectorImage.Invalid();
        VectorSize = size;
        Kind = Kind.Image;
    }
}
