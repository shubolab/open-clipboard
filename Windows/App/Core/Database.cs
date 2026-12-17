using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace OpenClipboard.Core;

internal sealed class DatabaseFailure(string format, int code) : IOException(string.Format(format, code))
{
    // sqlite.org/rescode.html. The primary code occupies the low byte.
    internal bool Damage => (code & 0xff) is 11 or 26; // SQLITE_CORRUPT, SQLITE_NOTADB
}

// Windows supplies SQLite. All calls for a connection run on the same worker.
internal sealed partial class Database : IDisposable
{
    private IntPtr handle;

    public Database(string file)
    {
        int code = sqlite3_open16(file, out handle);
        if (code != 0)
        {
            Dispose();
            throw new DatabaseFailure(Words.DbOpen, code);
        }
        sqlite3_busy_timeout(handle, 2500);
    }

    public Statement Prepare(string sql, params object[] values)
    {
        var command = new Statement(this, sql);
        try
        {
            command.Bind(values);
            return command;
        }
        catch
        {
            command.Dispose();
            throw;
        }
    }

    public void Execute(string sql, params object[] values)
    {
        using var command = Prepare(sql, values);
        while (command.Read()) { }
    }

    public long LastId => sqlite3_last_insert_rowid(handle);

    public void Transaction(Action body)
    {
        Execute("BEGIN IMMEDIATE");
        try
        {
            body();
            Execute("COMMIT");
        }
        catch
        {
            Execute("ROLLBACK");
            throw;
        }
    }

    public void Dispose()
    {
        if (handle != IntPtr.Zero) sqlite3_close_v2(handle);
        GC.KeepAlive(progress);
        readLease?.Dispose();
        handle = IntPtr.Zero;
    }

    private static void Check(int code)
    {
        if (code != 0) throw new DatabaseFailure(Words.DbError, code);
    }

    internal sealed partial class Statement : IDisposable
    {
        private IntPtr stmt;

        public Statement(Database db, string sql)
        {
            var bytes = Encoding.UTF8.GetBytes(sql);
            Check(sqlite3_prepare_v2(db.handle, bytes, bytes.Length, out stmt, IntPtr.Zero));
        }

        public void Bind(object[] values)
        {
            for (int i = 0; i < values.Length; ++i)
            {
                int index = i + 1;
                Check(values[i] switch
                {
                    long n => sqlite3_bind_int64(stmt, index, n),
                    int n => sqlite3_bind_int64(stmt, index, n),
                    double real => sqlite3_bind_double(stmt, index, real),
                    string text => BindText(index, text),
                    byte[] data => sqlite3_bind_blob(stmt, index, data, data.Length, new IntPtr(-1)),
                    null => sqlite3_bind_null(stmt, index),
                    _ => throw new ArgumentException(nameof(values))
                });
            }
        }

        private int BindText(int index, string value)
        {
            if (value.IndexOf('\0') >= 0) throw new InvalidDataException();
            // Keep a non-null pointer even for an empty string.
            var bytes = Utf8.GetBytes(value + '\0');
            return sqlite3_bind_text(stmt, index, bytes, bytes.Length - 1, new IntPtr(-1));
        }

        public bool Read()
        {
            int code = sqlite3_step(stmt);
            if (code == 100) return true;
            if (code == 101) return false;
            throw new DatabaseFailure(Words.DbReadWrite, code);
        }

        internal void ExecutePair(long first, long second)
        {
            Check(sqlite3_bind_int64(stmt, 1, first));
            Check(sqlite3_bind_int64(stmt, 2, second));
            while (Read()) { }
            Check(sqlite3_reset(stmt));
        }

        public long Number(int column) => sqlite3_column_int64(stmt, column);

        public byte[] Bytes(int column)
        {
            IntPtr data = sqlite3_column_blob(stmt, column);
            int size = sqlite3_column_bytes(stmt, column);
            if (size <= 0 || size > 32 * 1024 * 1024) throw new InvalidDataException();
            var copy = new byte[size];
            Marshal.Copy(data, copy, 0, size);
            return copy;
        }

        public void Dispose()
        {
            if (stmt != IntPtr.Zero) sqlite3_finalize(stmt);
            stmt = IntPtr.Zero;
        }
    }

    private const string Library = "winsqlite3.dll";
    [DllImport(Library, CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int sqlite3_open16(string file, out IntPtr db);
    [DllImport(Library)] private static extern int sqlite3_close_v2(IntPtr db);
    [DllImport(Library)] private static extern int sqlite3_busy_timeout(IntPtr db, int milliseconds);
    [DllImport(Library)] private static extern int sqlite3_prepare_v2(IntPtr db, byte[] query, int len, out IntPtr stmt, IntPtr tail);
    [DllImport(Library)] private static extern int sqlite3_step(IntPtr stmt);
    [DllImport(Library)] private static extern int sqlite3_reset(IntPtr stmt);
    [DllImport(Library)] private static extern int sqlite3_finalize(IntPtr stmt);
    [DllImport(Library)] private static extern int sqlite3_bind_int64(IntPtr stmt, int index, long value);
    [DllImport(Library)] private static extern int sqlite3_bind_double(IntPtr stmt, int index, double value);
    [DllImport(Library)] private static extern int sqlite3_bind_text(IntPtr stmt, int index, byte[] data, int len, IntPtr destructor);
    [DllImport(Library)] private static extern int sqlite3_bind_blob(IntPtr stmt, int index, byte[] data, int len, IntPtr destructor);
    [DllImport(Library)] private static extern int sqlite3_bind_null(IntPtr stmt, int index);
    [DllImport(Library)] private static extern long sqlite3_column_int64(IntPtr stmt, int column);
    [DllImport(Library)] private static extern IntPtr sqlite3_column_blob(IntPtr stmt, int column);
    [DllImport(Library)] private static extern int sqlite3_column_bytes(IntPtr stmt, int column);
    [DllImport(Library)] private static extern long sqlite3_last_insert_rowid(IntPtr db);
}
