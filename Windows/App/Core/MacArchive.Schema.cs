using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace OpenClipboard.Core;

internal static partial class MacArchive
{
    // HistoryStore.importArchive v3 rebuilds local indexes, layout and
    // fingerprints from the payload. Omit caches rather than cloning a live DB.
    private static void CreateSchema(Database db)
    {
        db.Execute("PRAGMA trusted_schema=OFF");
        db.Execute("PRAGMA temp_store=MEMORY");
        db.Execute("PRAGMA locking_mode=EXCLUSIVE");
        db.Execute("PRAGMA journal_mode=MEMORY");
        db.Execute("PRAGMA application_id=0x4f434c50");
        db.Execute("PRAGMA user_version=3");
        db.Execute("""
            CREATE TABLE clips (
                id INTEGER PRIMARY KEY, kind TEXT NOT NULL, title TEXT NOT NULL, excerpt TEXT,
                search_text TEXT NOT NULL, search_metadata TEXT NOT NULL, source_app TEXT, source_bundle TEXT,
                created_at REAL NOT NULL, pinned INTEGER NOT NULL, custom_title INTEGER NOT NULL
            )
            """);
        db.Execute("CREATE TABLE clip_payloads (clip_id INTEGER PRIMARY KEY, data BLOB NOT NULL)");
        db.Execute("CREATE TABLE lists (id INTEGER PRIMARY KEY, name TEXT NOT NULL, rule BLOB, position INTEGER, sort_mode INTEGER)");
        db.Execute("CREATE TABLE memberships (list_id INTEGER, entry_id INTEGER, position INTEGER, PRIMARY KEY(list_id,entry_id))");
        db.Execute("CREATE TABLE hidden_from_history (clip_id INTEGER PRIMARY KEY)");
        db.Execute("CREATE TABLE pinned_collection_state (id INTEGER PRIMARY KEY, sort_mode INTEGER)");
        db.Execute("CREATE TABLE pinned_order (clip_id INTEGER PRIMARY KEY, position INTEGER)");
        db.Execute("CREATE TABLE clip_pastenow_types (clip_id INTEGER PRIMARY KEY,primary_type TEXT,secondary_type TEXT,imported INTEGER,file_image_checked INTEGER)");
        db.Execute("CREATE TABLE clip_pastenow_fields (clip_id INTEGER PRIMARY KEY,body_mode INTEGER,is_file_url INTEGER,body TEXT,imported INTEGER)");
        db.Execute("CREATE TABLE clip_search_overflow (clip_id INTEGER,part INTEGER,text TEXT,PRIMARY KEY(clip_id,part))");
    }

    private static void Positions(Database db, ClipGroup group, Clip[] items, long? list, CancellationToken token)
    {
        long position = items.Length;
        if (list == null)
            db.Execute("INSERT INTO pinned_collection_state VALUES (1,?)", group.Order.Length > 0 ? 1 : 0);
        using var insert = db.Prepare(list is long id ?
            "INSERT INTO memberships(list_id,entry_id,position) VALUES (" + id.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",?,?)" :
            "INSERT INTO pinned_order(clip_id,position) VALUES (?,?)");
        foreach (var clip in group.Arrange(items.Where(c => group.Matches(c, DateTime.Today))))
        {
            token.ThrowIfCancellationRequested();
            insert.ExecutePair(clip.Id, position--);
        }
    }
}
