using System;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;

namespace OpenClipboard.Core;

[DataContract]
internal sealed class RuleHit
{
    [DataMember] public string Id { get; private set; }
    [DataMember] public long Count { get; private set; }
    [DataMember] public long LastUtc { get; private set; }

    public RuleHit(string id, long count, DateTime utc)
    {
        Id = id;
        Count = count;
        LastUtc = utc.Ticks;
    }
}

[DataContract]
internal sealed class Usage
{
    [DataMember] public long Added { get; private set; }
    [DataMember] public long Copies { get; private set; }
    [DataMember] public long Pastes { get; private set; }

    [DataMember(EmitDefaultValue = false)] private RuleHit[]? hits;
    public RuleHit[] Hits => hits ?? [];

    public Usage With(long added = 0, long copies = 0, long pastes = 0) =>
        new() { Added = Added + added, Copies = Copies + copies, Pastes = Pastes + pastes, hits = hits };

    public Usage Hit(string id)
    {
        long count = Hits.FirstOrDefault(h => h.Id == id)?.Count ?? 0;
        var next = With();
        next.hits = [.. Hits.Where(h => h.Id != id), new RuleHit(id, count + 1, DateTime.UtcNow)];
        return next;
    }

    public Usage Retain(Exclusion[] rules)
    {
        if (Hits.Length == 0) return this;
        var retained = Hits.Where(h => rules.Any(r => r.Id == h.Id)).ToArray();
        if (retained.Length == Hits.Length) return this;
        var next = With();
        next.hits = retained;
        return next;
    }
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
            db.Execute("DELETE FROM file_images");
            db.Execute("DELETE FROM annotations");
            db.Execute("DELETE FROM library");
            db.Execute("DELETE FROM totals");
        });
        items = [];
        Unavailable = 0;
        Groups = defaults;
        Usage = new Usage();
    }
}
