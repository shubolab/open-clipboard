using System;
using System.IO;
using System.Linq;
using System.Text;

namespace OpenClipboard.Core;

// Recovery is an explicit database switch. Do not rename, delete or open the
// old database while publishing its replacement, even on a second recovery.
internal sealed class DamagedHistory : IOException
{
    private readonly HistoryLocation original;
    private readonly (long Size, long Modified)[] snapshot;

    internal string FilePath => original.FilePath;

    internal DamagedHistory(HistoryLocation location, Exception? cause = null)
        : base(Words.HistoryDamaged, cause)
    {
        original = location;
        snapshot = location.Snapshot();
    }

    internal History StartFresh() => original.Replace(snapshot);
}

internal sealed class HistoryLocation
{
    private const string DefaultFile = "history.sqlite", Pointer = "active-history-name";
    private const string Prefix = "history-recovered-", Suffix = ".sqlite";
    private static readonly string[] Siblings = ["", "-journal", "-wal", "-shm"];
    private static readonly byte[] Header = Encoding.ASCII.GetBytes("SQLite format 3\0");
    private readonly string folder;

    internal string FilePath { get; }
    internal bool Existing { get; }
    internal bool Replacement { get; }

    private HistoryLocation(string folder, string name, bool existing)
    {
        this.folder = folder;
        FilePath = Path.Combine(folder, name);
        Existing = existing;
        Replacement = name != DefaultFile;
    }

    private static bool RegularFile(string path)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) { return false; }
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
            throw new InvalidDataException(Words.HistoryPointerInvalid);
        return true;
    }

    internal static HistoryLocation Active(string directory)
    {
        string folder = Directory.CreateDirectory(directory).FullName;
        string pointer = Path.Combine(folder, Pointer);
        string name = DefaultFile;
        if (RegularFile(pointer))
        {
            // Accept a single local file name, never a path or an alternate
            // stream. Inspect at most 81 bytes even if the pointer is huge.
            using var input = new BinaryReader(File.OpenRead(pointer));
            byte[] bytes = input.ReadBytes(81);
            if (bytes.Length > 80 || bytes.Any(b => b > 127)) throw new InvalidDataException(Words.HistoryPointerInvalid);
            name = Encoding.ASCII.GetString(bytes);
            if (name.Length != Prefix.Length + 36 + Suffix.Length || !name.StartsWith(Prefix, StringComparison.Ordinal) ||
                !name.EndsWith(Suffix, StringComparison.Ordinal) ||
                !Guid.TryParseExact(name.Substring(Prefix.Length, 36), "D", out _))
                throw new InvalidDataException(Words.HistoryPointerInvalid);
        }
        string file = Path.Combine(folder, name);
        bool found = RegularFile(file);
        if (!found && name != DefaultFile) throw new InvalidDataException(Words.HistoryPointerInvalid);
        foreach (var suffix in Siblings.Skip(1))
            if (RegularFile(file + suffix) && !found) throw new InvalidDataException(Words.HistoryPointerInvalid);
        return new HistoryLocation(folder, name, found);
    }

    internal Database Open()
    {
        if (!Existing) return new Database(FilePath);
        try
        {
            // Guard against a missing, empty or unrelated file before a
            // write-capable connection could create tables or discard logs.
            using var stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new BinaryReader(stream);
            if (stream.Length < 100 || !reader.ReadBytes(Header.Length).SequenceEqual(Header))
                throw new DamagedHistory(this);
            return new Database(FilePath);
        }
        catch (DatabaseFailure error) when (error.Damage) { throw new DamagedHistory(this, error); }
    }

    internal (long Size, long Modified)[] Snapshot() => Siblings.Select(suffix =>
    {
        string path = FilePath + suffix;
        if (!RegularFile(path)) return (-1L, 0L);
        var info = new FileInfo(path);
        return (info.Length, info.LastWriteTimeUtc.Ticks);
    }).ToArray();

    internal History Replace((long Size, long Modified)[] snapshot)
    {
        void CheckOriginal()
        {
            var current = Active(folder);
            if (!current.Existing || current.FilePath != FilePath || !snapshot.SequenceEqual(current.Snapshot()))
                throw new IOException(Words.HistoryChanged);
        }
        CheckOriginal();
        string name = Prefix + Guid.NewGuid().ToString("D") + Suffix;
        string fresh = Path.Combine(folder, name);
        string pointer = Path.Combine(folder, Pointer);
        string temp = fresh + ".tmp";
        using (new FileStream(fresh, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        History? replacement = null;
        bool staged = false;
        try
        {
            replacement = new History(new HistoryLocation(folder, name, false));
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                staged = true;
                byte[] bytes = Encoding.ASCII.GetBytes(name);
                output.Write(bytes, 0, bytes.Length);
                output.Flush(true);
            }
            CheckOriginal();
            if (Replacement) File.Replace(temp, pointer, null);
            else File.Move(temp, pointer);
            return replacement;
        }
        catch
        {
            replacement?.Dispose();
            if (staged) Discard(temp);
            // Preserve a complete empty database if the publication failed
            // ambiguously. It may already be the one named by the pointer.
            try
            {
                if (Active(folder).FilePath == FilePath) Discard(fresh);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }

        static void Discard(string owned)
        {
            try { File.Delete(owned); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
