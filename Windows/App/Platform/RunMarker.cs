using System;
using System.IO;
using System.Runtime.InteropServices;
using FILETIME = System.Runtime.InteropServices.ComTypes.FILETIME;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace OpenClipboard.Platform;

// A live instance owns the file exclusively. A terminated process leaves
// exactly an identifier, never a timestamp, path or clipboard payload.
internal sealed class RunMarker : IDisposable
{
    internal const string Name = "session.ocmark";
    private const string Prefix = "OCWIN01\n";
    private const int Length = 40;
    private readonly FileStream file;
    internal bool Interrupted { get; }

    private RunMarker(FileStream stream, bool interrupted)
    {
        file = stream;
        Interrupted = interrupted;
    }

    internal static RunMarker? Begin(string directory)
    {
        FileStream? stream = null;
        SafeFileHandle? handle = null;
        try
        {
            // OPEN_ALWAYS reports collisions without a separate existence
            // check. Refuse links and foreign data before writing anything.
            handle = CreateFile(Path.Combine(directory, Name), 0xC0010000 /* read, write, delete */, FileShare.None,
                IntPtr.Zero, FileMode.OpenOrCreate, 0x00200000 /* OPEN_REPARSE_POINT */, IntPtr.Zero);
            int status = Marshal.GetLastWin32Error();
            if (handle.IsInvalid || status is not (0 or 183) || !GetFileInformationByHandle(handle, out var info) ||
                info.Links != 1 || (info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint |
                FileAttributes.Offline | FileAttributes.ReadOnly)) != 0) return null;
            stream = new FileStream(handle, FileAccess.ReadWrite);
            bool interrupted = status == 183; // ERROR_ALREADY_EXISTS
            if (interrupted)
            {
                if (stream.Length != Length) return null;
                var old = new byte[Length];
                if (stream.Read(old, 0, old.Length) != old.Length) return null;
                var text = Encoding.ASCII.GetString(old);
                if (!text.StartsWith(Prefix, StringComparison.Ordinal) ||
                    !Guid.TryParseExact(text.Substring(Prefix.Length), "N", out _)) return null;
                stream.Position = 0;
            }
            var bytes = Encoding.ASCII.GetBytes(Prefix + Guid.NewGuid().ToString("N"));
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush();
            var result = new RunMarker(stream, interrupted);
            stream = null;
            handle = null;
            return result;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException
            or ArgumentException or NotSupportedException)
        {
            return null; // Optional hint only. A failed marker must not prevent startup.
        }
        finally
        {
            stream?.Dispose();
            handle?.Dispose();
        }
    }

    internal void Complete()
    {
        // Delete on close using the same handle we validated, never a fresh
        // lookup of a path that could have been replaced in the meantime.
        int remove = 1;
        SetFileInformationByHandle(file.SafeFileHandle, 4 /* FileDispositionInfo */, ref remove, sizeof(int));
    }

    public void Dispose() => file.Dispose();

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInfo
    {
        public FileAttributes Attributes;
        public FILETIME Created, Accessed, Written;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, IntPtr security,
        FileMode mode, uint flags, IntPtr template);
    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInfo info);
    [DllImport("kernel32.dll")]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int kind, ref int data, int count);
}
