using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

internal static class PanelPlacement
{
    private const int Gap = 12;

    // All monitor and cursor coordinates are device pixels, including negative
    // origins on displays to the left of the primary screen.
    internal static Rectangle Calculate(Rectangle work, Size size, Point cursor, bool nearPointer)
    {
        int width = Math.Min(size.Width, Math.Max(1, work.Width - Gap * 2));
        int height = Math.Min(size.Height, Math.Max(1, work.Height - Gap * 2));
        int x = work.Left + (work.Width - width) / 2;
        int y = work.Top + (work.Height - height) / 2;
        if (nearPointer)
        {
            x = cursor.X + Gap;
            if (x + width > work.Right - Gap) x = cursor.X - width - Gap;
            y = cursor.Y + Gap;
            if (y + height > work.Bottom - Gap) y = cursor.Y - height - Gap;
        }
        x = Math.Max(work.Left + Gap, Math.Min(work.Right - Gap - width, x));
        y = Math.Max(work.Top + Gap, Math.Min(work.Bottom - Gap - height, y));
        return new Rectangle(x, y, width, height);
    }

    public static string Device(IntPtr panel) => Screen.FromHandle(panel).DeviceName;

    public static void Apply(IntPtr panel, IntPtr target, WindowLayout layout, bool standalone, bool nearPointer, bool keepPosition)
    {
        var cursor = Cursor.Position;
        var screen = target != IntPtr.Zero && !nearPointer ? Screen.FromHandle(target) : Screen.FromPoint(cursor);
        var area = screen.WorkingArea;
        if (keepPosition && GetWindowRect(panel, out var old) &&
            area.Contains(Rectangle.FromLTRB(old.Left, old.Top, old.Right, old.Bottom))) return;
        var monitor = MonitorFromPoint(new Point(area.Left, area.Top), 2);
        double scale = GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1;
        var (width, height) = layout.Desired(screen.DeviceName, standalone, area.Height / scale);
        var requested = new Size((int)Math.Round(width * scale), (int)Math.Round(height * scale));
        var rect = Calculate(area, requested, cursor, nearPointer);
        SetWindowPos(panel, IntPtr.Zero, rect.X, rect.Y, rect.Width, rect.Height, 0x14);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32")] private static extern IntPtr MonitorFromPoint(Point point, uint flags);
    [DllImport("shcore")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
    [DllImport("user32")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
}
