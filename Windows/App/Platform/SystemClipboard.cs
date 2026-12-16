using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

internal sealed class ClipboardChangedException() : InvalidOperationException("剪贴板刚刚更新，请重新选择。");

internal static class SystemClipboard
{
    private const uint UnicodeText = 13, DropFiles = 15, Dib = 8;
    private static readonly uint Png = RegisterClipboardFormat("PNG");
    private static readonly uint Html = RegisterClipboardFormat("HTML Format");
    private static readonly uint Rtf = RegisterClipboardFormat("Rich Text Format");
    private static readonly uint Private = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
    private static readonly uint HistoryFlag = RegisterClipboardFormat("CanIncludeInClipboardHistory");
    private static readonly uint Ignore = RegisterClipboardFormat("Clipboard Viewer Ignore");

    public static uint Sequence => GetClipboardSequenceNumber();
    public static bool OwnedBy(IntPtr handle) => handle != IntPtr.Zero && GetClipboardOwner() == handle;

    public static Entry? Read(uint sequence, Preferences preferences, IntPtr ownWindow)
    {
        if (preferences.Paused) return null;
        byte[]? bitmap = null, html = null, rtf = null;
        string? plain = null;
        bool packed = false;
        string process;
        Open(IntPtr.Zero);
        try
        {
            if (Sequence != sequence || IsClipboardFormatAvailable(Private) || IsClipboardFormatAvailable(Ignore))
                return null;
            if (IsClipboardFormatAvailable(HistoryFlag))
            {
                var flag = ReadBytes(HistoryFlag, 64);
                if (flag == null || flag.Length < 4 || BitConverter.ToUInt32(flag, 0) == 0) return null;
            }
            IntPtr owner = GetClipboardOwner();
            if (ownWindow != IntPtr.Zero && owner == ownWindow) return null;
            process = ProcessName(owner);
            if (preferences.IsExcluded(process)) return null;
            if (IsClipboardFormatAvailable(DropFiles))
            {
                if (!preferences.Files) return null;
                return new Entry(Clip.FromFiles(ReadFiles(), process));
            }
            if (IsClipboardFormatAvailable(UnicodeText))
            {
                byte[]? bytes = ReadBytes(UnicodeText, (Clip.MaxText + 16) * 2);
                if (bytes == null) return null;
                string text = Encoding.Unicode.GetString(bytes);
                int end = text.IndexOf('\0');
                if (end >= 0) text = text.Substring(0, end);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    plain = text;
                    html = OptionalTextFormat(Html);
                    rtf = OptionalTextFormat(Rtf);
                }
            }
            if (plain == null && preferences.Images)
            {
                if (IsClipboardFormatAvailable(Png))
                    bitmap = ReadBytes(Png, Clip.MaxImage);
                if (bitmap == null && IsClipboardFormatAvailable(Dib))
                {
                    bitmap = ReadBytes(Dib, 96 * 1024 * 1024);
                    packed = true;
                }
            }
        }
        finally { CloseClipboard(); }

        // Release the system clipboard before hashing or converting images.
        if (plain != null) return Entry.FromText(plain, process, html, rtf);
        if (bitmap == null) return null;
        var png = packed ? Pictures.DibToPng(bitmap) : bitmap;
        return new Entry(Clip.FromImage(png, process), png);
    }

    private static byte[]? OptionalTextFormat(uint format)
    {
        if (format == 0 || !IsClipboardFormatAvailable(format)) return null;
        try { return ReadBytes(format, TextFormats.Limit + 16); }
        catch (Exception error) when (error is InvalidDataException or Win32Exception) { return null; }
    }

    public static string ProcessName(IntPtr window)
    {
        if (window == IntPtr.Zero) return "";
        GetWindowThreadProcessId(window, out uint pid);
        if (pid == 0) return "";
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return process.ProcessName;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return "";
        }
    }

    private static byte[]? ReadBytes(uint format, int maximum)
    {
        var handle = GetClipboardData(format);
        if (handle == IntPtr.Zero) return null;
        ulong size = GlobalSize(handle).ToUInt64();
        if (size == 0 || size > (ulong)maximum) throw new InvalidDataException("内容过大或格式不受支持。");
        IntPtr data = GlobalLock(handle);
        if (data == IntPtr.Zero) throw new Win32Exception();
        try
        {
            var bytes = new byte[(int)size];
            Marshal.Copy(data, bytes, 0, bytes.Length);
            return bytes;
        }
        finally { GlobalUnlock(handle); }
    }

    private static string[] ReadFiles()
    {
        var data = GetClipboardData(DropFiles);
        uint count = DragQueryFile(data, uint.MaxValue, null, 0);
        if (count is 0 or > 512) throw new InvalidDataException("文件列表过长或为空。");
        var paths = new string[count];
        long total = 0;
        for (uint i = 0; i < count; i++)
        {
            uint size = DragQueryFile(data, i, null, 0);
            total += size;
            if (size is 0 or > 32768 || total > Clip.MaxText) throw new InvalidDataException();
            var path = new StringBuilder((int)size + 1);
            if (DragQueryFile(data, i, path, size + 1) != size) throw new InvalidDataException();
            paths[i] = path.ToString();
        }
        return paths;
    }

    public static uint Write(IntPtr window, Entry entry, uint sequence, bool asText = false, Func<bool>? cancelled = null)
    {
        var item = entry.Item;
        var formats = new Dictionary<uint, byte[]>();
        if (entry.Image != null)
        {
            formats[Png] = entry.Image;
            formats[Dib] = Pictures.AsDib(entry.Image);
        }
        else if (item.Kind == Kind.Files && !asText)
        {
            byte[] names = Encoding.Unicode.GetBytes(string.Join("\0", item.Paths) + "\0\0");
            var drop = new byte[20 + names.Length];
            drop[0] = 20;
            drop[16] = 1; // DROPFILES.fWide
            names.CopyTo(drop, 20);
            formats[DropFiles] = drop;
        }
        else
        {
            if (item.HasFormatting && !asText && entry.Attachment != null)
            {
                var (html, rtf) = TextFormats.Unpack(entry.Attachment);
                if (html != null && Html != 0) formats[Html] = html;
                if (rtf != null && Rtf != 0) formats[Rtf] = rtf;
            }
            formats[UnicodeText] = Encoding.Unicode.GetBytes(item.Text + "\0");
        }
        return WriteFormats(window, formats, sequence, cancelled);
    }

    internal static uint WriteText(IntPtr window, string text, uint sequence, Func<bool> cancelled)
    {
        if (string.IsNullOrEmpty(text) || text.IndexOf('\0') >= 0) throw new InvalidDataException("转换结果无效。");
        var formats = new Dictionary<uint, byte[]> { [UnicodeText] = Encoding.Unicode.GetBytes(text + "\0") };
        return WriteFormats(window, formats, sequence, cancelled);
    }

    internal static uint WriteFormats(IntPtr window, Dictionary<uint, byte[]> formats, uint sequence, Func<bool>? cancelled = null)
    {
        if (window == IntPtr.Zero || formats.Count == 0) throw new ArgumentException();
        var buffers = new List<(uint Format, IntPtr Handle)>();
        try
        {
            // Allocate everything before replacing the clipboard. Windows owns each
            // handle only after its corresponding SetClipboardData call succeeds.
            foreach (var format in formats)
            {
                var data = format.Value;
                IntPtr handle = GlobalAlloc(0x0042, new UIntPtr((uint)data.Length));
                if (handle == IntPtr.Zero) throw new OutOfMemoryException();
                buffers.Add((format.Key, handle));
                IntPtr pointer = GlobalLock(handle);
                if (pointer == IntPtr.Zero) throw new Win32Exception();
                try { Marshal.Copy(data, 0, pointer, data.Length); }
                finally { GlobalUnlock(handle); }
            }
            Open(window);
            try
            {
                if (cancelled?.Invoke() == true) throw new OperationCanceledException();
                if (sequence != Sequence) throw new ClipboardChangedException();
                if (!EmptyClipboard()) throw new Win32Exception();
                for (int i = 0; i < buffers.Count; i++)
                {
                    var buffer = buffers[i];
                    if (SetClipboardData(buffer.Format, buffer.Handle) == IntPtr.Zero) throw new Win32Exception();
                    buffers[i] = default;
                }
            }
            finally { CloseClipboard(); }
            // Closing can synthesize additional formats, changing the sequence.
            uint written = Sequence;
            if (GetClipboardOwner() != window) throw new ClipboardChangedException();
            return written;
        }
        finally
        {
            foreach (var buffer in buffers)
                if (buffer.Handle != IntPtr.Zero) GlobalFree(buffer.Handle);
        }
    }

    private static void Open(IntPtr owner)
    {
        for (int delay = 5; delay <= 80; delay *= 2)
        {
            if (OpenClipboard(owner)) return;
            Thread.Sleep(delay);
        }
        throw new IOException("剪贴板暂时被占用，请重试。");
    }

    [DllImport("user32")] private static extern IntPtr GetClipboardOwner();
    [DllImport("user32")] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32")] private static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32")] private static extern bool OpenClipboard(IntPtr window);
    [DllImport("user32")] private static extern bool CloseClipboard();
    [DllImport("user32", SetLastError = true)] private static extern bool EmptyClipboard();
    [DllImport("user32", SetLastError = true)] private static extern IntPtr SetClipboardData(uint format, IntPtr handle);
    [DllImport("user32")] internal static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32", CharSet = CharSet.Unicode)] internal static extern uint RegisterClipboardFormat(string format);
    [DllImport("shell32", CharSet = CharSet.Unicode)] private static extern uint DragQueryFile(IntPtr drop, uint index, StringBuilder? path, uint count);
    [DllImport("kernel32")] private static extern UIntPtr GlobalSize(IntPtr memory);
    [DllImport("kernel32")] private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
    [DllImport("kernel32")] private static extern IntPtr GlobalFree(IntPtr memory);
    [DllImport("kernel32", SetLastError = true)] private static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32")] private static extern bool GlobalUnlock(IntPtr memory);
}
