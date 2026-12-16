using System.IO;
using System.Runtime.Serialization;

namespace OpenClipboard.Core;

[DataContract]
internal sealed class Usage
{
    [DataMember] public long Added { get; private set; }
    [DataMember] public long Copies { get; private set; }
    [DataMember] public long Pastes { get; private set; }

    public Usage With(long added = 0, long copies = 0, long pastes = 0) =>
        new() { Added = Added + added, Copies = Copies + copies, Pastes = Pastes + pastes };
}

internal sealed partial class History
{
    private string? databasePath;
    public Usage Usage { get; private set; } = new();

    private void PrepareUsage(string? file)
    {
        databasePath = file;
        db.Execute("CREATE TABLE IF NOT EXISTS totals (id INTEGER PRIMARY KEY, data BLOB NOT NULL)");
        using var query = db.Prepare("SELECT data FROM totals WHERE id=1");
        if (query.Read()) Usage = Decode<Usage>(query.Bytes(0));
    }

    private void SaveCounts(Usage next) =>
        db.Execute("INSERT OR REPLACE INTO totals(id, data) VALUES (1, ?)", Encode(next));

    public void RecordUse(bool pasted)
    {
        var next = pasted ? Usage.With(pastes: 1) : Usage.With(copies: 1);
        SaveCounts(next);
        Usage = next;
    }

    public (Usage Counts, long Size, string? Path) Inspect()
    {
        long bytes = 0;
        if (databasePath != null)
        {
            foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
            {
                var info = new FileInfo(databasePath + suffix);
                if (info.Exists) bytes += info.Length;
            }
        }
        return (Usage, bytes, databasePath);
    }

    public void Reset()
    {
        var defaults = ClipGroup.Defaults();
        db.Transaction(() =>
        {
            // Do not reset the autoincrement sequence. A stale row ID from a
            // previous view must never be reassigned to newly captured data.
            db.Execute("DELETE FROM history");
            db.Execute("DELETE FROM annotations");
            db.Execute("DELETE FROM library");
            db.Execute("DELETE FROM totals");
        });
        items = [];
        Groups = defaults;
        Usage = new Usage();
    }
}
