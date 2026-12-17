using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace OpenClipboard.Core;

internal sealed partial class Database
{
    private FileStream? readLease;
    private Progress? progress;
    private Database() { }

    // SQLite immutable must refer to a file that cannot change during the
    // read. Hold a deny-write/deny-delete lease through sqlite3_close_v2,
    // reject live sidecars and never run migrations or recovery on imports.
    internal static Database OpenMac(string file, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string path = Path.GetFullPath(file);
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.IndexOf(':', 2) >= 0 ||
            new DriveInfo(Path.GetPathRoot(path)).DriveType == DriveType.Network)
            throw new InvalidDataException(Words.MacArchiveLimit);
        var db = new Database();
        try
        {
            var lease = db.readLease = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (lease.Length > 512L * 1024 * 1024 || File.Exists(path + "-wal") ||
                File.Exists(path + "-journal") || File.Exists(path + "-shm"))
                throw new InvalidDataException(Words.MacArchiveLimit);
            using (var header = new BinaryReader(lease, Encoding.UTF8, true))
            {
                if (lease.Length < 512 || Encoding.ASCII.GetString(header.ReadBytes(16)) != "SQLite format 3\0")
                    throw new InvalidDataException(Words.BadMacArchive);
                int page = header.ReadByte() * 256 + header.ReadByte();
                if (page == 1) page = 65536;
                if (page < 512 || (page & (page - 1)) != 0 || lease.Length % page != 0)
                    throw new InvalidDataException(Words.BadMacArchive);
            }
            // Build the URI one segment at a time. A literal %23 or '#' in
            // the Windows filename must never name a different file.
            var uri = new StringBuilder("file:///").Append(path, 0, 2);
            foreach (var segment in path.Substring(3).Split('\\'))
                uri.Append('/').Append(Uri.EscapeDataString(segment));
            uri.Append("?mode=ro&immutable=1\0");
            const int readOnly = 1, openUri = 0x40, privateCache = 0x40000;
            Check(sqlite3_open_v2(Encoding.UTF8.GetBytes(uri.ToString()), out db.handle,
                readOnly | openUri | privateCache, IntPtr.Zero));
            int remaining = 50000;
            db.progress = _ => token.IsCancellationRequested || --remaining < 0 ? 1 : 0;
            sqlite3_progress_handler(db.handle, 1000, db.progress, IntPtr.Zero);
            sqlite3_limit(db.handle, 0, PropertyList.ArchiveLimit + 65536); // row/blob length
            sqlite3_limit(db.handle, 1, 65536); // SQL
            sqlite3_limit(db.handle, 2, 128);   // columns
            sqlite3_limit(db.handle, 3, 32);    // expression depth
            sqlite3_limit(db.handle, 7, 0);     // attached databases
            db.Execute("PRAGMA trusted_schema=OFF");
            db.Execute("PRAGMA query_only=ON");
            db.Execute("PRAGMA temp_store=MEMORY");
            db.Execute("PRAGMA mmap_size=0");
            db.Execute("PRAGMA cache_size=-2048");
            db.Execute("BEGIN");
            using var app = db.Prepare("PRAGMA application_id");
            using var version = db.Prepare("PRAGMA user_version");
            if (!app.Read() || app.Number(0) != 0x4f434c50 || !version.Read() || version.Number(0) is < 1 or > 3)
                throw new InvalidDataException(Words.BadMacArchive);
            token.ThrowIfCancellationRequested();
            return db;
        }
        catch
        {
            db.Dispose();
            token.ThrowIfCancellationRequested();
            throw;
        }
    }

    internal sealed partial class Statement
    {
        private static readonly UTF8Encoding Utf8 = new(false, true);
        internal bool Missing(int column) => sqlite3_column_type(stmt, column) == 5;
        internal long Integer(int column) => sqlite3_column_type(stmt, column) == 1
            ? Number(column) : throw new InvalidDataException(Words.BadMacArchive);
        internal bool Flag(int column) => Integer(column) switch
        {
            0 => false, 1 => true, _ => throw new InvalidDataException(Words.BadMacArchive)
        };
        internal double Real(int column) => sqlite3_column_type(stmt, column) is 1 or 2
            ? sqlite3_column_double(stmt, column) : throw new InvalidDataException(Words.BadMacArchive);

        internal string String(int column, int limit, bool optional = false)
        {
            if (optional && Missing(column)) return "";
            if (sqlite3_column_type(stmt, column) != 3) throw new InvalidDataException(Words.BadMacArchive);
            var pointer = sqlite3_column_text(stmt, column);
            int count = sqlite3_column_bytes(stmt, column);
            if (count < 0 || count > limit || pointer == IntPtr.Zero) throw new InvalidDataException(Words.BadMacArchive);
            var data = new byte[count];
            Marshal.Copy(pointer, data, 0, count);
            var value = Utf8.GetString(data);
            if (value.IndexOf('\0') >= 0) throw new InvalidDataException(Words.BadMacArchive);
            return value;
        }

        internal byte[] Blob(int column, int limit)
        {
            if (sqlite3_column_type(stmt, column) != 4 || sqlite3_column_bytes(stmt, column) > limit)
                throw new InvalidDataException(Words.BadMacArchive);
            return Bytes(column);
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Progress(IntPtr context);
    [DllImport(Library)] private static extern int sqlite3_open_v2(byte[] file, out IntPtr db, int flags, IntPtr vfs);
    [DllImport(Library)] private static extern void sqlite3_progress_handler(IntPtr db, int interval, Progress callback, IntPtr context);
    [DllImport(Library)] private static extern int sqlite3_limit(IntPtr db, int category, int limit);
    [DllImport(Library)] private static extern int sqlite3_column_type(IntPtr stmt, int column);
    [DllImport(Library)] private static extern double sqlite3_column_double(IntPtr stmt, int column);
    [DllImport(Library)] private static extern IntPtr sqlite3_column_text(IntPtr stmt, int column);
}
