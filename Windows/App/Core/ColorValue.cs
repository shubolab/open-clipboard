using System;
using System.Globalization;
using System.IO;

namespace OpenClipboard.Core;

// Clipboard and CSS values put alpha last. WPF's hexadecimal converter
// puts it first, so never give it the unconverted string.
internal readonly struct ColorValue(byte red, byte green, byte blue, byte alpha, bool explicitAlpha)
{
    internal byte Red { get; } = red;
    internal byte Green { get; } = green;
    internal byte Blue { get; } = blue;
    internal byte Alpha { get; } = alpha;
    internal bool HasAlpha { get; } = explicitAlpha;
    internal int PackedRgb => (Red << 16) | (Green << 8) | Blue;
    internal string Hex => "#" + PackedRgb.ToString("X6", CultureInfo.InvariantCulture) +
        (HasAlpha ? Alpha.ToString("X2", CultureInfo.InvariantCulture) : "");
    internal string Functional => HasAlpha
        ? FormattableString.Invariant($"rgba({Red}, {Green}, {Blue}, {Alpha / 255d:0.###})")
        : FormattableString.Invariant($"rgb({Red}, {Green}, {Blue})");

    internal static ColorValue FromText(string text) => Read(text) ?? throw new InvalidDataException(Words.BadColor);

    internal static ColorValue? Read(string text)
    {
        string code = text.Trim();
        bool prefix = code.Length > 0 && code[0] == '#';
        int offset = prefix ? 1 : 0;
        int digits = code.Length - offset;
        if (digits != 6 && (!prefix || digits is not (3 or 4 or 8))) return null;
        for (int i = offset; i < code.Length; ++i)
            if (!Uri.IsHexDigit(code[i])) return null;
        int width = digits < 6 ? 1 : 2;
        byte Part(int i)
        {
            int first = offset + i * width;
            int high = Uri.FromHex(code[first]);
            return (byte)(high * 16 + (width == 1 ? high : Uri.FromHex(code[first + 1])));
        }
        bool alpha = digits is 4 or 8;
        return new ColorValue(Part(0), Part(1), Part(2), alpha ? Part(3) : (byte)255, alpha);
    }

    // Preserve the v1 text fingerprint of previously unsupported #RGBA and
    // #RRGGBBAA strings. A display preference must not create a second clip.
    internal static bool AlphaText(string text)
    {
        if (text.Length < 5) return false;
        string trimmed = text.Trim();
        return trimmed.Length is 5 or 9 && trimmed[0] == '#' && Read(trimmed) is { HasAlpha: true };
    }
}
