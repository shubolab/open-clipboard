using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace OpenClipboard.Platform;

// Only resolve clipboard paths on a worker on request or for opted-in
// Explorer captures. Skip links, mount points, remote drives and placeholders.
internal static class LocalFile
{
    private static readonly Regex Device = new(
        @"\A(?:CON|CONIN\$|CONOUT\$|PRN|AUX|NUL|(?:COM|LPT)[0-9¹²³]) *(?:\.|\z)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool Candidate(string path)
    {
        if (path.Length is < 4 or >= 260 || path[0] is not (>= 'A' and <= 'Z' or >= 'a' and <= 'z') ||
            path[1] != ':' || path[2] != '\\' || path.IndexOfAny(['/', ':', '<', '>', '"', '|', '*', '?'], 2) >= 0)
            return false;
        foreach (char c in path) if (char.IsControl(c)) return false;
        foreach (string part in path.Substring(3).Split('\\'))
            if (part.Length == 0 || part[part.Length - 1] is '.' or ' ' || Device.IsMatch(part)) return false;
        return true;
    }

    private const uint OpenReparsePoint = 0x00200000, OpenNoRecall = 0x00100000;
    private const uint Directory = 0x10, ReparsePoint = 0x400, Offline = 0x1000,
        RecallOnOpen = 0x40000, RecallOnDataAccess = 0x400000;
    private const uint Blocked = ReparsePoint | Offline | RecallOnOpen | RecallOnDataAccess;
    private static InvalidDataException NotLocal() => new(Words.LocalOnly);

    // Verify the local path and its parents without reading the file.
    internal static void Confirm(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Candidate(path)) throw NotLocal();
        var device = new StringBuilder(512);
        if (QueryDosDevice(path.Substring(0, 2), device, device.Capacity) == 0 ||
            !device.ToString().StartsWith(@"\Device\HarddiskVolume", StringComparison.OrdinalIgnoreCase) ||
            GetDriveType(path.Substring(0, 3)) != 3) throw NotLocal();

        // Inspect parents in order, before passing any child to the system.
        for (int i = 3; ; ++i)
        {
            if (i != path.Length && path[i] != '\\') continue;
            token.ThrowIfCancellationRequested();
            uint flags = (uint)File.GetAttributes(path.Substring(0, i));
            if ((flags & Blocked) != 0) throw NotLocal();
            if (i == path.Length)
            {
                if ((flags & Directory) != 0) throw new InvalidDataException(Words.NoFolders);
                break;
            }
        }
    }

    public static (byte[] Bytes, long Size) Read(string path, int limit, bool prefix, CancellationToken token)
    {
        Confirm(path, token);
        using var handle = CreateFile(path, 0x80000000 /* GENERIC_READ */, FileShare.Read | FileShare.Delete,
            IntPtr.Zero, FileMode.Open, OpenReparsePoint | OpenNoRecall, IntPtr.Zero);
        if (handle.IsInvalid) throw new IOException(Words.FileUnreadable);
        var resolved = new StringBuilder(512);
        if (!GetFileInformationByHandleEx(handle, 9 /* FileAttributeTagInfo */, out var info, 8) ||
            (info.Attributes & (Blocked | Directory)) != 0 || GetFileType(handle) != 1 ||
            GetFinalPathNameByHandle(handle, resolved, resolved.Capacity, 0) == 0 ||
            !string.Equals(resolved.ToString(), @"\\?\" + path, StringComparison.OrdinalIgnoreCase))
            throw NotLocal();
        using var stream = new FileStream(handle, FileAccess.Read);
        long size = stream.Length;
        if (!prefix && size > limit)
        {
            string maximum = limit < 1048576 ? $"{limit / 1024} KiB" : $"{limit / 1048576} MiB";
            throw new InvalidDataException(string.Format(Words.FilePreviewLimit, maximum));
        }
        var bytes = new byte[(int)Math.Min(size, limit)];
        for (int index = 0; index < bytes.Length;)
        {
            token.ThrowIfCancellationRequested();
            int count = stream.Read(bytes, index, Math.Min(65536, bytes.Length - index));
            if (count == 0) throw new EndOfStreamException();
            index += count;
        }
        return (bytes, size);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AttributeTag { public uint Attributes, ReparseTag; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint QueryDosDevice(string name, StringBuilder target, int count);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetDriveType(string root);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, IntPtr security,
        FileMode mode, uint flags, IntPtr template);
    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, out AttributeTag data, int count);
    [DllImport("kernel32.dll")]
    private static extern uint GetFileType(SafeFileHandle handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, int count, uint flags);
}
