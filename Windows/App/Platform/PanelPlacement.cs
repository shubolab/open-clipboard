using System;
using System.Drawing;
using System.Linq;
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

    internal static bool ResizeComplete(int message, ref bool resizing)
    {
        if (message == 0x0214) resizing = true; // WM_SIZING, only on interactive resizes.
        if (message != 0x0232 || !resizing) return false; // WM_EXITSIZEMOVE
        resizing = false;
        return true;
    }

    internal static Rectangle Beside(Rectangle area, Size size, Rectangle owner, int index)
    {
        var rect = Calculate(area, size, Point.Empty, false);
        int cascade = Math.Max(0, index) % 7 * 24;
        int left = area.Left + Gap, right = area.Right - rect.Width - Gap;
        bool placeRight = area.Right - owner.Right >= owner.Left - area.Left;
        int x = placeRight ? Math.Min(right, owner.Right + Gap) - cascade
            : Math.Max(left, owner.Left - Gap - rect.Width) + cascade;
        rect.X = Math.Max(left, Math.Min(right, x));
        int min = area.Top + Gap, max = area.Bottom - Gap - rect.Height;
        int y = Math.Min(max, Math.Max(min, owner.Top));
        rect.Y = Math.Max(min, Math.Min(max, max - y >= cascade ? y + cascade : y - cascade));
        return rect;
    }

    private static double Scale(Rectangle area)
    {
        var monitor = MonitorFromPoint(new Point(area.Left, area.Top), 2);
        return GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 && dpi > 0 ? dpi / 96.0 : 1;
    }

    public static WindowLayout InspectorFrame(IntPtr hwnd, WindowLayout layout)
    {
        if (!GetWindowRect(hwnd, out var rect)) return layout;
        var screen = Screen.FromHandle(hwnd);
        var area = screen.WorkingArea;
        double scale = Scale(area);
        return layout.WithInspector(screen.DeviceName, (rect.Left - area.Left) / scale, (rect.Top - area.Top) / scale,
            (rect.Right - rect.Left) / scale, (rect.Bottom - rect.Top) / scale);
    }

    public static void PlaceInspector(IntPtr hwnd, WindowLayout layout)
    {
        var saved = Screen.AllScreens.FirstOrDefault(s => s.DeviceName == layout.InspectorDevice);
        var area = (saved ?? Screen.FromPoint(Cursor.Position)).WorkingArea;
        double scale = Scale(area);
        int Pixels(double value) => (int)Math.Round(value * scale);
        var bounds = layout.InspectorBounds;
        var size = new Size(Pixels(bounds?.Width ?? 1000), Pixels(bounds?.Height ?? 622));
        var rect = Calculate(area, size, Point.Empty, false);
        if (saved != null && bounds is { } frame)
        {
            rect.X = Math.Max(area.Left + Gap, Math.Min(area.Left + Pixels(frame.X), area.Right - rect.Width - Gap));
            rect.Y = Math.Max(area.Top + Gap, Math.Min(area.Top + Pixels(frame.Y), area.Bottom - rect.Height - Gap));
        }
        SetWindowPos(hwnd, IntPtr.Zero, rect.X, rect.Y, rect.Width, rect.Height, 0x14);
    }

    public static void PlacePreview(IntPtr window, IntPtr origin, WindowLayout layout, int index)
    {
        if (origin == IntPtr.Zero || !GetWindowRect(origin, out var owner)) return;
        var area = Screen.FromHandle(origin).WorkingArea;
        var scale = Scale(area);
        var (width, height) = layout.PreviewSize;
        var size = new Size((int)Math.Round(width * scale), (int)Math.Round(height * scale));
        var rect = Beside(area, size, Rectangle.FromLTRB(owner.Left, owner.Top, owner.Right, owner.Bottom), index);
        SetWindowPos(window, IntPtr.Zero, rect.X, rect.Y, rect.Width, rect.Height, 0x14);
    }

    internal static WindowLayout Remember(IntPtr hwnd, WindowLayout layout, bool standalone)
    {
        if (!GetWindowRect(hwnd, out var rect)) return layout;
        var screen = Screen.FromHandle(hwnd);
        var area = screen.WorkingArea;
        double scale = Scale(area);
        return layout.Moved(screen.DeviceName, standalone, (rect.Left - area.Left) / scale, (rect.Top - area.Top) / scale);
    }

    internal static Rectangle Place(Rectangle bounds, Rectangle area, Size size, Point cursor, PanelAnchor mode,
        (double X, double Y)? saved, double scale, Point? trayPoint = null)
    {
        var rect = Calculate(area, size, cursor, mode == PanelAnchor.Pointer);
        int x = rect.X, y = rect.Y;
        if (mode == PanelAnchor.Previous && saved is { } previous)
        {
            x = area.Left + (int)Math.Round(previous.X * scale);
            y = area.Top + (int)Math.Round(previous.Y * scale);
        }
        else if (mode == PanelAnchor.Taskbar)
        {
            // A click inside the overflow flyout is a better anchor than
            // the corner. For hotkeys the normal fallback is the tray edge.
            if (trayPoint is Point position && area.Contains(position)) return Calculate(area, size, position, true);
            bool vertical = area.Width < bounds.Width && area.Height == bounds.Height;
            bool left = vertical && area.Left > bounds.Left;
            bool top = !vertical && area.Top > bounds.Top;
            x = left ? area.Left + Gap : area.Right - rect.Width - Gap;
            y = top ? area.Top + Gap : area.Bottom - rect.Height - Gap;
            if (trayPoint is Point icon && bounds.Contains(icon))
            {
                if (vertical) y = icon.Y;
                else x = icon.X;
            }
        }
        rect.X = Math.Max(area.Left + Gap, Math.Min(x, area.Right - Gap - rect.Width));
        rect.Y = Math.Max(area.Top + Gap, Math.Min(y, area.Bottom - Gap - rect.Height));
        return rect;
    }

    public static void Apply(IntPtr panel, IntPtr target, WindowLayout layout, bool standalone, PanelAnchor mode,
        Point? trayPoint = null)
    {
        var cursor = Cursor.Position;
        var screen = mode == PanelAnchor.Taskbar && trayPoint != null ? Screen.FromPoint(trayPoint.Value) :
            target != IntPtr.Zero && mode != PanelAnchor.Pointer ? Screen.FromHandle(target) : Screen.FromPoint(cursor);
        var area = screen.WorkingArea;
        double scale = Scale(area);
        var (width, height) = layout.Desired(screen.DeviceName, standalone, area.Height / scale);
        var requested = new Size((int)Math.Round(width * scale), (int)Math.Round(height * scale));
        var rect = Place(screen.Bounds, area, requested, cursor, mode, layout.Position(screen.DeviceName, standalone), scale, trayPoint);
        SetWindowPos(panel, IntPtr.Zero, rect.X, rect.Y, rect.Width, rect.Height, 0x14);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32")] private static extern IntPtr MonitorFromPoint(Point point, uint flags);
    [DllImport("shcore")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
    [DllImport("user32")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
}
