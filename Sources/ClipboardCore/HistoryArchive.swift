import CSQLite
import Foundation
#if canImport(Darwin)
import Darwin
#else
import Glibc
#endif

/// Source clips processed by a committed archive import, before any later retention cleanup.
public struct ArchiveImportSummary: Equatable, Sendable {
    public fileprivate(set) var addedCount = 0
    /// Existing payloads, whether their metadata changed, stayed the same or a pending deletion was undone.
    public fileprivate(set) var mergedCount = 0
    public var clipCount: Int { addedCount + mergedCount }
}

extension HistoryStore {
    /// Counts clips in the installed archive, including clips hidden from history.
    @discardableResult
    public func exportArchive(to destination: URL) throws -> Int {
        try ensureSeparateFromDatabase(destination)
        let staging = destination.deletingLastPathComponent().appendingPathComponent(".clipboard-\(UUID().uuidString).sqlite")
        defer { try? FileManager.default.removeItem(at: staging) }
        let (snapshot, inactiveIDs, pendingHistoryHides) = try synchronized {
            try quarantineUnreadablePayloads()
            let inactiveIDs = try inactivePayloadIDsForArchive()
            let pendingHistoryHides = try pendingHistoryHidesForExport()
            let snapshot = try SQLiteConnection(url: url, writable: false)
            try snapshot.execute("BEGIN")
            _ = try snapshot.scalar("SELECT count(*) FROM sqlite_master")
            return (snapshot, inactiveIDs, pendingHistoryHides)
        }
        let count = try Self.writeBackup(from: snapshot, to: staging, excluding: inactiveIDs, hiding: pendingHistoryHides)
        try Self.installExport(stagedAt: staging, destination: destination)
        return count
    }

    @discardableResult
    public func importArchive(from source: URL) throws -> ArchiveImportSummary {
        try ensureSeparateFromDatabase(source)
        let archive = try SQLiteConnection(url: source, writable: false)
        try archive.execute("PRAGMA trusted_schema = OFF; PRAGMA query_only = ON; BEGIN")
        guard try archive.scalar("PRAGMA application_id") == Self.applicationID,
              let version = try archive.scalar("PRAGMA user_version"), (1...Self.schemaVersion).contains(version) else {
            throw HistoryStoreError.invalidArchive
        }
        return try transaction {
            let (clipIDs, summary) = try importClips(from: archive)
            try importPinnedOrder(from: archive, clipIDs: clipIDs)
            let (listIDs, needsPasteNowFields, needsPasteNowTypes) = try importLists(from: archive, version: version)
            let memberships = try archive.statement("SELECT list_id, entry_id FROM memberships ORDER BY list_id, position, entry_id")
            while try memberships.next() {
                guard let listID = listIDs[memberships.integer(0)], let entryID = clipIDs[memberships.integer(1)] else {
                    throw HistoryStoreError.invalidArchive
                }
                try setMembership(true, entryID: entryID, listID: listID)
            }
            if needsPasteNowFields { try backfillPasteNowFields() }
            if needsPasteNowTypes { try backfillPasteNowTypes() }
            return summary
        }
    }

    private func importPinnedOrder(from archive: SQLiteConnection, clipIDs: [Int64: Int64]) throws {
        let tableCount = try archive.scalar("""
            SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name IN ('pinned_collection_state', 'pinned_order')
            """)
        guard tableCount != 0 else { return }
        guard tableCount == 2 else { throw HistoryStoreError.invalidArchive }
        let state = try archive.statement("""
            SELECT id, sort_mode, typeof(id) = 'integer' AND typeof(sort_mode) = 'integer'
            FROM pinned_collection_state
            """)
        guard try state.next() else { return }
        guard state.integer(0) == 1, state.integer(2) == 1,
              let sortMode = ClipListSortMode(rawValue: state.integer(1)), try !state.next() else {
            throw HistoryStoreError.invalidArchive
        }
        guard sortMode == .manual else { return }

        let invalidPosition = try archive.scalar("""
            SELECT 1 FROM pinned_order p LEFT JOIN clips c ON c.id = p.clip_id
            WHERE typeof(p.clip_id) != 'integer' OR typeof(p.position) != 'integer'
                OR c.id IS NULL OR coalesce(c.pinned, 0) = 0 LIMIT 1
            """)
        guard invalidPosition == nil else { throw HistoryStoreError.invalidArchive }
        let sourcePins = try archive.statement("""
            SELECT c.id FROM clips c LEFT JOIN pinned_order p ON p.clip_id = c.id
            WHERE c.pinned != 0
            ORDER BY p.position IS NULL, p.position DESC, c.created_at DESC, c.id DESC
            """)
        var seenSourceIDs: Set<Int64> = []
        var seenDestinationIDs: Set<Int64> = []
        var orderedIDs: [Int64] = []
        while try sourcePins.next() {
            let sourceID = sourcePins.integer(0)
            guard seenSourceIDs.insert(sourceID).inserted, let id = clipIDs[sourceID] else {
                throw HistoryStoreError.invalidArchive
            }
            if seenDestinationIDs.insert(id).inserted { orderedIDs.append(id) }
        }
        try applyImportedPinnedOrder(orderedIDs)
    }

    func ensureSeparateFromDatabase(_ candidate: URL) throws {
        let resolved = candidate.standardizedFileURL.resolvingSymlinksInPath()
        let databasePath = url.resolvingSymlinksInPath().path
        let target = Self.fileAttributes(at: resolved)
        for suffix in ["", "-wal", "-shm", "-journal"] {
            let file = URL(fileURLWithPath: databasePath + suffix)
            if resolved == file { throw HistoryStoreError.archiveIsActiveDatabase }
            if let target, let active = Self.fileAttributes(at: file),
               target.st_dev == active.st_dev, target.st_ino == active.st_ino {
                throw HistoryStoreError.archiveIsActiveDatabase
            }
        }
    }

    private static func fileAttributes(at url: URL) -> stat? {
        url.withUnsafeFileSystemRepresentation { path in
            guard let path else { return nil }
            var metadata = stat()
            return stat(path, &metadata) == 0 ? metadata : nil
        }
    }

    static func installExport(stagedAt staging: URL, destination: URL) throws {
        try staging.withUnsafeFileSystemRepresentation { sourcePath in
            try destination.withUnsafeFileSystemRepresentation { destinationPath in
                guard let sourcePath, let destinationPath else { throw CocoaError(.fileWriteInvalidFileName) }
                #if canImport(Darwin)
                let result = Darwin.rename(sourcePath, destinationPath)
                #else
                let result = Glibc.rename(sourcePath, destinationPath)
                #endif
                let error = errno
                if result != 0 { throw POSIXError(POSIXErrorCode(rawValue: error) ?? .EIO) }
            }
        }
    }

    func pendingHistoryHidesForExport() throws -> [Int64] {
        let rows = try connection.statement(Self.pendingHistoryHideIDs)
        var ids: [Int64] = []
        while try rows.next() { ids.append(rows.integer(0)) }
        return ids
    }

    private static func writeBackup(from snapshot: SQLiteConnection, to staging: URL, excluding inactiveIDs: [Int64],
                                    hiding pendingHistoryHides: [Int64]) throws -> Int {
        try Self.createPrivateFileIfNeeded(staging)
        let output = try SQLiteConnection(url: staging, writable: true)
        guard let backup = sqlite3_backup_init(output.handle, "main", snapshot.handle, "main") else {
            throw output.error(sqlite3_errcode(output.handle))
        }
        let status = sqlite3_backup_step(backup, -1)
        try output.check(sqlite3_backup_finish(backup))
        guard status == SQLITE_DONE else { throw output.error(status) }
        try output.execute("PRAGMA journal_mode = DELETE; PRAGMA foreign_keys = ON")
        try output.execute("DROP TABLE IF EXISTS history_usage_statistics")
        if !inactiveIDs.isEmpty || !pendingHistoryHides.isEmpty {
            try output.execute("BEGIN")
            for id in inactiveIDs { try output.run("DELETE FROM clips WHERE id = ?", [.integer(id)]) }
            for id in pendingHistoryHides {
                try output.run("INSERT OR IGNORE INTO hidden_from_history(clip_id) SELECT id FROM clips WHERE id = ?",
                               [.integer(id)])
            }
            try output.execute("COMMIT")
        }
        try output.execute("VACUUM")
        // Concurrent captures can change the live database while the backup runs.
        return Int(try output.scalar("SELECT count(*) FROM clips") ?? 0)
    }

    private func importClips(from archive: SQLiteConnection) throws -> ([Int64: Int64], ArchiveImportSummary) {
        let hasPasteNowFields = try archive.scalar("SELECT 1 FROM sqlite_master WHERE name = 'clip_pastenow_fields' AND type = 'table'") == 1
        let pasteNowColumns = hasPasteNowFields ? "f.body_mode, f.is_file_url, f.body, f.imported" : "NULL, NULL, NULL, NULL"
        let pasteNowJoin = hasPasteNowFields
            ? "LEFT JOIN clip_pastenow_fields f ON f.clip_id = c.id AND f.imported = 1" : ""
        let hasPasteNowTypes = try archive.scalar("SELECT 1 FROM sqlite_master WHERE name = 'clip_pastenow_types' AND type = 'table'") == 1
        let typeColumns = hasPasteNowTypes ? "t.primary_type, t.secondary_type, t.imported" : "NULL, NULL, NULL"
        let typeJoin = hasPasteNowTypes
            ? "LEFT JOIN clip_pastenow_types t ON t.clip_id = c.id" : ""
        let hasFileImageCheck = try archive.scalar("""
            SELECT 1 FROM pragma_table_info('clip_pastenow_types') WHERE name = 'file_image_checked'
            """) == 1
        let fileImageChecked = hasPasteNowTypes && hasFileImageCheck ? "t.file_image_checked" : "0"
        let hasHistoryVisibility = try archive.scalar("SELECT 1 FROM sqlite_master WHERE name = 'hidden_from_history' AND type = 'table'") == 1
        let historyVisibility = hasHistoryVisibility
            ? "EXISTS (SELECT 1 FROM hidden_from_history h WHERE h.clip_id = c.id)" : "0"
        let hasSearchOverflow = try archive.scalar("SELECT 1 FROM sqlite_master WHERE name = 'clip_search_overflow' AND type = 'table'") == 1
        let hasPendingOverflow = try archive.scalar("SELECT 1 FROM sqlite_master WHERE name = 'clip_search_overflow_pending' AND type = 'table'") == 1
        let searchOverflow = hasSearchOverflow
            ? "EXISTS (SELECT 1 FROM clip_search_overflow o WHERE o.clip_id = c.id)" : "0"
        let pendingOverflow = hasPendingOverflow
            ? "EXISTS (SELECT 1 FROM clip_search_overflow_pending o WHERE o.clip_id = c.id)" : "0"
        let hasExclusionTypes = try archive.scalar("SELECT 1 FROM sqlite_master WHERE name = 'clip_exclusion_types' AND type = 'table'") == 1
        let exclusionJoin = hasExclusionTypes ? "LEFT JOIN clip_exclusion_types x ON x.clip_id = c.id" : ""
        // Reject malformed metadata without copying unbounded archive values into memory.
        let exclusionData = hasExclusionTypes ? """
            CASE WHEN x.clip_id IS NULL THEN NULL
                 WHEN typeof(x.identifiers) = 'blob' AND length(x.identifiers) BETWEEN 1 AND \(Self.maximumExclusionDataBytes)
                 THEN x.identifiers ELSE X'' END
            """ : "NULL"
        let clips = try archive.statement("""
            SELECT c.id, c.kind, c.title, c.excerpt, c.search_text, c.search_metadata IS NOT NULL, c.source_app, c.source_bundle,
                c.created_at, c.pinned, c.custom_title, p.data, \(pasteNowColumns), \(typeColumns), \(historyVisibility),
                \(searchOverflow), \(pendingOverflow), \(fileImageChecked), \(exclusionData)
            FROM clips c LEFT JOIN clip_payloads p ON p.clip_id = c.id \(pasteNowJoin) \(typeJoin) \(exclusionJoin)
            ORDER BY c.created_at, c.id
            """)
        var ids: [Int64: Int64] = [:]
        var summary = ArchiveImportSummary()
        var newHiddenIDs: [Int64] = []
        var newPinnedIDs: [Int64] = []
        while try clips.next() {
            guard let rawKind = clips.text(1), let kind = ClipKind(rawValue: rawKind), let title = clips.text(2),
                  let search = clips.text(4), clips.integer(5) != 0, let encoded = clips.blob(11) else {
                throw HistoryStoreError.invalidArchive
            }
            let payload = try Self.decodePayload(encoded)
            guard !payload.items.isEmpty, payload.items.allSatisfy({ !$0.representations.isEmpty }) else {
                throw HistoryStoreError.invalidArchive
            }
            let fingerprint = Self.fingerprint(payload)
            let sourceID = clips.integer(0)
            let createdAt = clips.real(8)
            let pinned = clips.integer(9) != 0
            let hasCustomTitle = clips.integer(10) != 0
            let excerpt = clips.text(3)
            let sourceApp = clips.text(6)
            let sourceBundleID = clips.text(7)
            let pasteNowFields = try Self.archivedPasteNowFields(clips, excerpt: excerpt)
            let pasteNowTypes = try Self.archivedPasteNowTypes(clips)
            let exclusionTypes = clips.blob(23)
            if let exclusionTypes { _ = try Self.decodeExclusionTypes(exclusionTypes) }
            func fields(title: String, excerpt: String?, search: String) -> [SQLiteValue] {
                // Rebuild the title/source boundary from the merged values. Archives
                // may contain stale folded metadata from an older title.
                let metadata = Self.metadata(title: title, sourceApp: sourceApp, bundleID: sourceBundleID)
                return [.text(rawKind), .text(title), .textOrNull(excerpt), .text(search), .text(metadata),
                 .textOrNull(sourceApp), .textOrNull(sourceBundleID), .real(createdAt)]
            }
            func updateMatchFields(id: Int64, excerpt: String?) throws {
                if let pasteNowFields {
                    try savePasteNowFields(body: pasteNowFields.body, isFileURL: pasteNowFields.isFileURL, id: id)
                } else {
                    try indexPasteNowFields(for: payload, excerpt: excerpt, id: id)
                }
            }
            func updateMatchTypes(id: Int64) throws {
                if let pasteNowTypes {
                    try savePasteNowTypes(pasteNowTypes.types, id: id, imported: pasteNowTypes.imported,
                                           fileImageChecked: pasteNowTypes.fileImageChecked)
                } else {
                    try indexPasteNowTypes(for: payload, id: id, kind: kind)
                }
            }
            func adoptSearchOverflow(id: Int64, clearingExisting: Bool = true) throws {
                if clearingExisting { try clearSearchOverflow(id: id) }
                if !hasSearchOverflow || clips.integer(21) != 0 {
                    try recoverSearchOverflow(for: payload, excerpt: excerpt, indexedPrefix: search, kind: kind,
                                              importedBody: pasteNowFields?.body, id: id, clearingExisting: false)
                } else if clips.integer(20) != 0 {
                    try copyArchivedSearchOverflow(from: archive, sourceID: sourceID, id: id)
                }
            }
            if let existing = try matchingClip(payload: payload, fingerprint: fingerprint) {
                summary.mergedCount += 1
                let entryID = existing.integer(0)
                try restoreStagedClip(entryID)
                ids[sourceID] = entryID
                let existingDate = existing.real(3)
                let existingHasCustomTitle = existing.integer(2) != 0
                let isRichDuplicate = rawKind == ClipKind.richText.rawValue && existing.text(7) == rawKind
                if createdAt > existingDate {
                    let keepExistingTitle = existingHasCustomTitle && !hasCustomTitle
                    let mergedTitle = keepExistingTitle ? (existing.text(1) ?? "") : title
                    var mergedExcerpt = excerpt
                    var mergedSearch = search
                    var keptExistingBody = false
                    if isRichDuplicate, excerpt == nil, search.isEmpty {
                        let body = try connection.statement("SELECT excerpt, search_text FROM clips WHERE id = ?", [.integer(entryID)])
                        if try body.next(), let indexedText = body.text(1) {
                            mergedExcerpt = body.text(0)
                            mergedSearch = indexedText
                            keptExistingBody = true
                        }
                    }
                    try connection.run("""
                        UPDATE clips SET kind = ?, title = ?, excerpt = ?, search_text = ?, search_metadata = ?, source_app = ?,
                            source_bundle = ?, created_at = ?, custom_title = ? WHERE id = ?
                        """, fields(title: mergedTitle, excerpt: mergedExcerpt, search: mergedSearch)
                            + [.integer(keepExistingTitle || hasCustomTitle ? 1 : 0), .integer(entryID)])
                    if pasteNowFields != nil || !keptExistingBody {
                        try updateMatchFields(id: entryID, excerpt: mergedExcerpt)
                    }
                    if !keptExistingBody { try adoptSearchOverflow(id: entryID) }
                    try updateMatchTypes(id: entryID)
                    try saveExclusionTypes(exclusionTypes, id: entryID)
                } else {
                    if hasCustomTitle, !existingHasCustomTitle {
                        try updateCustomTitle(Self.validatedCustomTitle(title), id: entryID)
                    }
                    if createdAt == existingDate, let pasteNowTypes, pasteNowTypes.imported,
                       try connection.scalar("SELECT imported FROM clip_pastenow_types WHERE clip_id = ?", [.integer(entryID)]) != 1 {
                        try savePasteNowTypes(pasteNowTypes.types, id: entryID, imported: true)
                    }
                    if isRichDuplicate, existing.integer(6) == 1, let excerpt, !search.isEmpty {
                        try connection.run("UPDATE clips SET excerpt = ?, search_text = ? WHERE id = ? AND search_text = ''",
                                           [.text(excerpt), .text(search), .integer(entryID)])
                        if sqlite3_changes(connection.handle) > 0 {
                            if try connection.scalar("SELECT imported FROM clip_pastenow_fields WHERE clip_id = ?", [.integer(entryID)]) != 1 {
                                try updateMatchFields(id: entryID, excerpt: excerpt)
                            }
                            try adoptSearchOverflow(id: entryID)
                        }
                    }
                }
                if pinned, existing.integer(4) == 0 { newPinnedIDs.append(entryID) }
                if rawKind == ClipKind.file.rawValue { try indexFileSuffixes(payload, id: entryID) }
            } else {
                try connection.run("""
                    INSERT INTO clips(kind, title, excerpt, search_text, search_metadata, source_app, source_bundle, created_at,
                        custom_title, bytes, fingerprint) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
                    """, fields(title: title, excerpt: excerpt, search: search)
                        + [.integer(hasCustomTitle ? 1 : 0), .integer(Int64(encoded.count)), .integer(fingerprint)])
                let entryID = sqlite3_last_insert_rowid(connection.handle)
                try PayloadInsert.insertEncoded(encoded, id: entryID, into: connection)
                try indexPayloadLayout(payload, id: entryID)
                if rawKind == ClipKind.file.rawValue { try indexFileSuffixes(payload, id: entryID) }
                try updateMatchFields(id: entryID, excerpt: excerpt)
                try updateMatchTypes(id: entryID)
                if let exclusionTypes { try saveExclusionTypes(exclusionTypes, id: entryID) }
                try adoptSearchOverflow(id: entryID, clearingExisting: false)
                summary.addedCount += 1
                ids[sourceID] = entryID
                if pinned { newPinnedIDs.append(entryID) }
                if clips.integer(19) != 0 { newHiddenIDs.append(entryID) }
            }
            // The one-time maintenance cursor may have already passed a merged row.
            if kind == .link, let id = ids[sourceID], let text = groupedLinkTextProvider?(payload) {
                try refreshGroupedLinkIndexes(text, id: id)
            }
        }
        try updatePinned(true, entryIDs: newPinnedIDs)
        try updateHiddenFromHistory(true, entryIDs: newHiddenIDs)
        return (ids, summary)
    }

    private func copyArchivedSearchOverflow(from archive: SQLiteConnection, sourceID: Int64, id: Int64) throws {
        // SQLite archives may store TEXT in UTF-16. Check a safe upper bound before reading the text,
        // then check the exact UTF-8 length of each streamed part.
        let parts = try archive.statement("""
            SELECT part, CASE WHEN typeof(part) = 'integer' AND typeof(text) = 'text'
                AND length(CAST(text AS BLOB)) BETWEEN 1 AND ? THEN text END
            FROM clip_search_overflow WHERE clip_id = ? ORDER BY part
            """, [.integer(Int64(Self.searchOverflowPartBytes) * 2), .integer(sourceID)])
        var part: Int64 = 0
        while try parts.next() {
            guard parts.integer(0) == part, let text = parts.text(1), !text.isEmpty,
                  text.utf8.count <= Self.searchOverflowPartBytes else { throw HistoryStoreError.invalidArchive }
            try connection.run("INSERT INTO clip_search_overflow(clip_id, part, text) VALUES (?, ?, ?)",
                               [.integer(id), .integer(part), .text(text)])
            part += 1
        }
    }

    private static func archivedPasteNowFields(_ row: SQLiteStatement, excerpt: String?) throws -> (body: String?, isFileURL: Bool)? {
        guard row.integer(15) == 1 else { return nil }
        let rawFileFlag = row.integer(13)
        guard let mode = PasteNowBodyMode(rawValue: row.integer(12)), (0...1).contains(rawFileFlag) else {
            throw HistoryStoreError.invalidArchive
        }
        let isFileURL = rawFileFlag == 1
        switch mode {
        case .none: return (nil, isFileURL)
        case .excerpt:
            guard let excerpt else { throw HistoryStoreError.invalidArchive }
            return (excerpt, isFileURL)
        case .stored:
            guard let body = row.text(14) else { throw HistoryStoreError.invalidArchive }
            return (body, isFileURL)
        case .payload: throw HistoryStoreError.invalidArchive
        }
    }

    private static func archivedPasteNowTypes(_ row: SQLiteStatement) throws
        -> (types: PasteNowTypes, imported: Bool, fileImageChecked: Bool)? {
        let imported = row.integer(18)
        let fileImageChecked = row.integer(22)
        let secondary = row.text(17)
        guard let primary = row.text(16) else {
            guard imported == 0, secondary == nil else { throw HistoryStoreError.invalidArchive }
            return nil
        }
        guard (0...1).contains(imported), (0...1).contains(fileImageChecked), SmartListRule.isValidPasteNowUniformType(primary),
              secondary.map(SmartListRule.isValidPasteNowUniformType) ?? true else {
            throw HistoryStoreError.invalidArchive
        }
        return (PasteNowTypes(primary: primary, secondary: secondary), imported == 1, fileImageChecked == 1)
    }

    private func importLists(from archive: SQLiteConnection,
                             version: Int64) throws -> (ids: [Int64: Int64], needsPasteNowFields: Bool, needsPasteNowTypes: Bool) {
        let sortColumn = version >= 3 ? "sort_mode" : "CASE WHEN rule IS NULL THEN 1 ELSE 0 END"
        let sourceLists = try archive.statement("SELECT id, name, rule, \(sortColumn) FROM lists ORDER BY position, id")
        var existing = try lists()
        var ids: [Int64: Int64] = [:]
        var needsPasteNowFields = false
        var needsPasteNowTypes = false
        while try sourceLists.next() {
            guard let name = sourceLists.text(1), let sortMode = ClipListSortMode(rawValue: sourceLists.integer(3)) else {
                throw HistoryStoreError.invalidArchive
            }
            let rule = try Self.decodeRule(sourceLists.blob(2))
            needsPasteNowFields = needsPasteNowFields || rule?.requiresPasteNowText == true
            needsPasteNowTypes = needsPasteNowTypes || rule?.requiresPasteNowTypes == true
            let id: Int64
            if let matching = existing.first(where: { $0.name == name && $0.rule == rule }) {
                id = matching.id
            } else {
                id = try createList(name: name, rule: rule, sortMode: sortMode)
                existing.append(.init(id: id, name: name, rule: rule, sortMode: rule == nil ? sortMode : .byTime))
            }
            ids[sourceLists.integer(0)] = id
        }
        return (ids, needsPasteNowFields, needsPasteNowTypes)
    }
}
