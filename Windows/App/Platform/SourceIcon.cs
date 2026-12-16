using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace OpenClipboard.Platform;

// Only the name and PID observed while reading an accepted clipboard item
// reach this worker. In particular, never resolve a path from an import,
// title, file selection, process preference or stored source string.
internal static class SourceIcon
{
    internal static BitmapSource? Read(string name, uint pid)
    {
        if (pid is 0 or > int.MaxValue || !Core.ProcessNames.Valid(name)) return null;
        IntPtr icon = IntPtr.Zero;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            if (!string.Equals(process.ProcessName, name, StringComparison.OrdinalIgnoreCase)) return null;
            string? file = process.MainModule?.FileName;
            if (file == null || !file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Path.GetFileNameWithoutExtension(file), name, StringComparison.OrdinalIgnoreCase)) return null;
            LocalFile.Confirm(file, default);
            if (ExtractIconEx(file, 0, out icon, IntPtr.Zero, 1) != 1 || icon == IntPtr.Zero) return null;
            var image = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            if (image.PixelWidth is < 1 or > 128 || image.PixelHeight is < 1 or > 128 || !image.CanFreeze) return null;
            image.Freeze();
            return image;
        }
        catch (Exception error) when (error is Win32Exception or ArgumentException or InvalidOperationException or
            IOException or InvalidDataException or NotSupportedException or SecurityException or UnauthorizedAccessException or
            COMException or FormatException or OverflowException)
        {
            // A process may have exited or be inaccessible. The generic kind
            // symbol remains visible and the capture itself always succeeds.
            return null;
        }
        finally { if (icon != IntPtr.Zero) DestroyIcon(icon); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string path, int index, out IntPtr large, IntPtr small, uint count);
    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);
}
