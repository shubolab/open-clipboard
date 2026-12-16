using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace OpenClipboard.Core;

// A single history identity and a single protected attachment. Preserve order
// and repeated pictures. Keep just the first thumbnail in the history index.
internal sealed class ImageGroup
{
    internal const string Format = "application/x-openclipboard-png-set";
    private const uint Signature = 0x3147434F; // OCG1
    internal const int Limit = PictureDocument.MaxImages;
    private readonly byte[] data;
    private readonly (int Offset, int Length)[] parts;
    internal int Count => parts.Length;
    internal int[] Lengths => parts.Select(p => p.Length).ToArray();

    private ImageGroup(byte[] bytes)
    {
        data = bytes;
        if (bytes.Length is < 8 or > Clip.MaxImage || BitConverter.ToUInt32(bytes, 0) != Signature) throw Invalid();
        int count = BitConverter.ToInt32(bytes, 4);
        if (count is < 2 or > Limit) throw Invalid();
        parts = new (int, int)[count];
        int next = 8;
        for (int n = 0; n < count; ++n)
        {
            if (next > bytes.Length - 4) throw Invalid();
            int length = BitConverter.ToInt32(bytes, next);
            next += 4;
            if (length < 45 || length > bytes.Length - next || BitConverter.ToUInt32(bytes, next) != 0x474E5089 ||
                BitConverter.ToUInt32(bytes, next + 4) != 0x0A1A0A0D ||
                BitConverter.ToUInt32(bytes, next + length - 8) != 0x444E4549 ||
                BitConverter.ToUInt32(bytes, next + length - 4) != 0x826042ae) throw Invalid();
            parts[n] = (next, length);
            next += length;
        }
        if (next != bytes.Length) throw Invalid();
    }

    internal byte[] Read(int index)
    {
        if ((uint)index >= Count) throw Invalid();
        var (offset, length) = parts[index];
        var result = new byte[length];
        Buffer.BlockCopy(data, offset, result, 0, length);
        return result;
    }

    // Untrusted clipboard/import data is validated in full once, before a
    // row is inserted. Subsequent reads check the protected catalog digest.
    internal static ImageGroup Parse(byte[] bytes, CancellationToken token)
    {
        var group = new ImageGroup(bytes);
        long pixels = 0;
        for (int n = 0; n < group.Count; ++n)
        {
            token.ThrowIfCancellationRequested();
            var image = group.Read(n);
            var (width, height) = Pictures.Dimensions(image);
            pixels += (long)width * height;
            if (pixels > PictureDocument.MaxPixels) throw TooLarge();
            _ = Pictures.Decode(image, 240);
        }
        return group;
    }

    internal static ImageGroup Verified(Clip clip, byte[]? bytes)
    {
        if (bytes == null || !clip.MatchesGroup(bytes)) throw Invalid();
        var group = new ImageGroup(bytes);
        if (group.Count != clip.ImageCount || group.parts.Where((p, i) => p.Length != clip.FrameSize(i)).Any())
            throw Invalid();
        return group;
    }

    internal static Entry Create(IEnumerable<byte[]> frames, string source, CancellationToken token = default)
    {
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        writer.Write(Signature);
        writer.Write(0);
        int count = 0;
        foreach (byte[] image in frames)
        {
            token.ThrowIfCancellationRequested();
            if (++count > Limit || output.Length + image.Length + 4 > Clip.MaxImage) throw TooLarge();
            writer.Write(image.Length);
            writer.Write(image);
        }
        if (count < 2) throw Invalid();
        output.Position = 4;
        writer.Write(count);
        var bytes = output.ToArray();
        return new Entry(Clip.FromGroup(bytes, source, token), bytes);
    }

    internal Entry Replace(int index, byte[] image, string source)
    {
        if ((uint)index >= Count) throw Invalid();
        return Create(Enumerable.Range(0, Count).Select(i => i == index ? image : Read(i)), source);
    }

    internal static InvalidDataException TooLarge() => new(Words.ImageGroupLimit);
    internal static InvalidDataException Invalid() => new(Words.ImageGroupInvalid);
}

internal sealed partial class Clip
{
    private const string GroupPrefix = "Images1:";
    // The shell requests all virtual file sizes before deciding whether it
    // needs any of the pictures. Persist the bounded table with the hash.
    private int[]? imageSizes;
    internal bool IsImageGroup => imageSizes != null;
    internal int ImageCount => Kind == Kind.Image ? imageSizes?.Length ?? 1 : 0;
    internal int FrameSize(int page) => imageSizes?[page] ?? Cost;
    internal int PngBytes => imageSizes?.Sum() ?? Cost;

    private static string GroupDigest(int[] sizes, byte[] data) =>
        GroupPrefix + string.Join(",", sizes.Select(n => n.ToString(CultureInfo.InvariantCulture))) + ":" + Fingerprint(Kind.Image, data);

    internal static Clip FromGroup(byte[] bytes, string source, CancellationToken token = default)
    {
        var group = ImageGroup.Parse(bytes, token);
        var clip = FromImage(group.Read(0), source);
        clip.Text = ImageGroup.Format;
        clip.imageSizes = group.Lengths;
        clip.Digest = GroupDigest(clip.imageSizes, bytes);
        clip.Cost = bytes.Length;
        return clip;
    }

    internal bool MatchesGroup(byte[] bytes) =>
        imageSizes != null && bytes.Length == Cost && GroupDigest(imageSizes, bytes) == Digest;

    private void RestoreGroup(int thumbnailLength)
    {
        if (!Digest.StartsWith(GroupPrefix, StringComparison.Ordinal)) return;
        if (Digest.Length > 64 + ImageGroup.Limit * 9) throw ImageGroup.Invalid();
        var parts = Digest.Split(':');
        if (Kind != Kind.Text || Text != ImageGroup.Format || parts.Length != 4 || parts[2] != "Image" ||
            parts[3].Length != 44 || Width <= 0 || Height <= 0 ||
            (long)Width * Height > 24000000 || thumbnailLength <= 0) throw ImageGroup.Invalid();
        var lengths = parts[1].Split(',');
        if (lengths.Length is < 2 or > ImageGroup.Limit) throw ImageGroup.Invalid();
        imageSizes = new int[lengths.Length];
        for (int i = 0; i < lengths.Length; ++i)
            if (!int.TryParse(lengths[i], NumberStyles.None, CultureInfo.InvariantCulture, out imageSizes[i]) ||
                imageSizes[i] is < 45 or > MaxImage) throw ImageGroup.Invalid();
        if (PngBytes + 8 + lengths.Length * 4 != Cost) throw ImageGroup.Invalid();
        Kind = Kind.Image;
    }
}
