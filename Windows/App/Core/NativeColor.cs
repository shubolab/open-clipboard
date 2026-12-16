using System;
using System.Threading;

namespace OpenClipboard.Core;

internal static class NativeColor
{
    internal const string Apple = "com.apple.cocoa.pasteboard.color";
    internal const string Gtk = "application/x-color";
    internal const int Limit = 65536;
    internal static bool Known(string name) => name.Equals(Apple, StringComparison.OrdinalIgnoreCase) ||
        name.Equals(Gtk, StringComparison.OrdinalIgnoreCase);

    // Expanding an 8-bit component to both bytes is multiplication by 257.
    internal static byte[] Encode(ColorValue color) =>
        [color.Red, color.Red, color.Green, color.Green, color.Blue, color.Blue, color.Alpha, color.Alpha];

    internal static ColorValue? Read(string name, byte[] data, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (name.Equals(Apple, StringComparison.OrdinalIgnoreCase)) return PropertyList.ReadColor(data, token);
        // The GTK selection contains four native-endian UInt16 components.
        // Windows x64 uses little endian. Round each component to 8 bits.
        // https://sources.debian.org/src/gtk%2B2.0/2.24.33-2%2Bdeb11u1/gtk/gtkcolorsel.c
        if (!name.Equals(Gtk, StringComparison.OrdinalIgnoreCase) || data.Length != 8) return null;
        byte Part(int offset) => (byte)((BitConverter.ToUInt16(data, offset) + 128) / 257);
        byte alpha = Part(6);
        return new ColorValue(Part(0), Part(2), Part(4), alpha, alpha != 255);
    }
}
