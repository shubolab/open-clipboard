import CSQLite
import Foundation
#if canImport(Darwin)
import Darwin
#else
import Glibc
#endif

/// Cancels a history query before it starts or while SQLite is reading results.
public final class HistorySearchCancellation: @unchecked Sendable {
    private let lock = NSLock()
    private var cancelled = false

    public init() {}

    #if DEBUG
    // Allow the checks target to coordinate writes with an in-flight SQLite scan.
    private(set) var onProgress: (@Sendable (HistorySearchCancellation) -> Void)?

    package init(onProgress: @escaping @Sendable (HistorySearchCancellation) -> Void) {
        self.onProgress = onProgress
    }
    #endif

    public var isCancelled: Bool { lock.withLock { cancelled } }

    public func cancel() {
        lock.withLock { cancelled = true }
    }

    func checkCancellation() throws {
        if isCancelled { throw CancellationError() }
    }
}

public enum HistorySearchScope: Sendable {
    case titleAndBody
    case includingSource
}

public final class HistoryStore: @unchecked Sendable {
    static let applicationID: Int64 = 0x4f434c50
    static let schemaVersion: Int64 = 3
    static func chronologicalOrder(fromEnd: Bool = false) -> String {
        let direction = fromEnd ? "ASC" : "DESC"
        return "c.created_at \(direction), c.id \(direction)"
    }

    static func manualMembershipOrder(fromEnd: Bool = false) -> String {
        let direction = fromEnd ? "ASC" : "DESC"
        return "m.position \(direction), c.id \(direction)"
    }
    static let visible = """
        c.id NOT IN (\(pendingDeletionIDs)) AND c.id NOT IN (SELECT clip_id FROM quarantined_payloads)
        """
    private static let preserved = """
        c.pinned = 1 OR EXISTS (SELECT 1 FROM memberships m WHERE m.entry_id = c.id) OR \(hiddenFromHistoryPredicate)
        """
    static let summaryColumns = """
        c.id, c.kind, c.title, c.excerpt, c.source_app, c.source_bundle, c.created_at, c.pinned, c.bytes, c.custom_title,
        \(hiddenFromHistoryPredicate)
        """
    public let url: URL
    let connection: SQLiteConnection
    private let lock = NSRecursiveLock()
    private let databaseTextEncoding: String.Encoding
    var hasPendingSearchOverflow = false
    var preparedPasteNowTypeDataVersion: Int64?
    var listSnapshot: (localChanges: Int64, dataVersion: Int64, rows: [ClipList])?
    var groupedLinkTextProvider: (@Sendable (ClipboardPayload) -> String?)?

    public init(url: URL) throws {
        self.url = url.standardizedFileURL
        let directory = self.url.deletingLastPathComponent()
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        try Self.createPrivateFileIfNeeded(self.url)
        connection = try SQLiteConnection(url: self.url, writable: true)
        databaseTextEncoding = try Self.textEncoding(on: connection)
        if try connection.scalar("PRAGMA application_id") == 0 {
            try connection.execute("PRAGMA auto_vacuum = INCREMENTAL")
        }
        try transaction {
            let applicationID = try connection.scalar("PRAGMA application_id")
            let version = try connection.scalar("PRAGMA user_version")
            if applicationID == 0, version == 0 {
                guard try connection.scalar("SELECT count(*) FROM sqlite_master WHERE type = 'table'") == 0 else {
                    throw HistoryStoreError.invalidArchive
                }
                try connection.execute(Self.schema)
                try connection.execute(Self.fileSuffixSchema)
                try connection.execute("PRAGMA application_id = \(Self.applicationID)")
                try connection.execute("PRAGMA user_version = \(Self.schemaVersion)")
            } else if applicationID == Self.applicationID, version == 1 || version == 2 {
                if version == 1 { try migrateFileSuffixes() }
                // Legacy ordinary lists always displayed their saved membership positions.
                try connection.execute("""
                    ALTER TABLE lists ADD COLUMN sort_mode INTEGER NOT NULL DEFAULT 1 CHECK (sort_mode IN (0, 1));
                    UPDATE lists SET sort_mode = 0 WHERE rule IS NOT NULL;
                    """)
                try connection.execute("PRAGMA user_version = \(Self.schemaVersion)")
            } else if applicationID != Self.applicationID || version != Self.schemaVersion {
                throw HistoryStoreError.invalidArchive
            }
            try connection.execute(Self.usageStatisticsSchema)
            try connection.execute(Self.historyVisibilitySchema)
            try connection.execute(Self.pinnedOrderSchema)
            try connection.execute(Self.exclusionTypesSchema)
            try connection.execute(Self.payloadLayoutSchema)
        }
        try connection.execute("""
            PRAGMA journal_mode = WAL;
            PRAGMA synchronous = NORMAL;
            PRAGMA foreign_keys = ON;
            PRAGMA secure_delete = FAST;
            PRAGMA trusted_schema = OFF;
            PRAGMA cache_size = -1024;
            -- Allow dirty pages to reach the WAL before a large capture commits.
            -- Some system SQLite builds disable spilling even with a small cache.
            PRAGMA cache_spill = ON;
            CREATE INDEX IF NOT EXISTS clips_chronological ON clips(created_at DESC, id DESC);
            -- Retention reads just the byte count and rowid, not the indexed text of every clip.
            CREATE INDEX IF NOT EXISTS clips_bytes ON clips(bytes);
            CREATE INDEX IF NOT EXISTS clips_fingerprint_recency ON clips(fingerprint, created_at DESC, id DESC);
            DROP INDEX IF EXISTS clips_fingerprint;
            CREATE INDEX IF NOT EXISTS clips_plain_text_prefix
                ON clips(substr(excerpt, 1, 64), created_at DESC, id DESC)
                WHERE kind = 'text' AND excerpt IS NOT NULL;
            CREATE TABLE IF NOT EXISTS quarantined_payloads (
                clip_id INTEGER PRIMARY KEY REFERENCES clips(id) ON DELETE CASCADE
            );
            CREATE TEMP TABLE pending_deletions (
                id INTEGER NOT NULL,
                hide_only INTEGER NOT NULL CHECK (hide_only IN (0, 1)),
                next_batch INTEGER NOT NULL CHECK (next_batch IN (0, 1)),
                PRIMARY KEY (id, hide_only)
            ) WITHOUT ROWID;
            """)
        try connection.execute(Self.pasteNowMatchSchema)
        try installPasteNowTypes()
        try connection.installPasteNowTextMatcher()
        try Self.installSearchTitleFold(on: connection)
        try installSearchOverflow(databaseTextEncoding: databaseTextEncoding)
    }

    private static func textEncoding(on connection: SQLiteConnection) throws -> String.Encoding {
        let query = try connection.statement("PRAGMA encoding")
        guard try query.next() else { return .utf8 }
        switch query.text(0) {
        case "UTF-16le": return .utf16LittleEndian
        case "UTF-16be": return .utf16BigEndian
        default: return .utf8
        }
    }

    @discardableResult
    public func record(_ draft: ClipDraft) throws -> Int64 {
        try transaction { try writeClip(draft).id }
    }

    @discardableResult
    public func recordBatch(_ drafts: [ClipDraft], listID: Int64? = nil, pinned: Bool = false) throws -> [Int64] {
        guard !drafts.isEmpty else { return [] }
        return try transaction {
            let ids = try writeBatch(drafts)
            if let listID { try updateMemberships(true, entryIDs: ids, listID: listID) }
            if pinned { try updatePinned(true, entryIDs: ids) }
            return ids
        }
    }

    private func writeBatch(_ drafts: some Sequence<ClipDraft>) throws -> [Int64] {
        try drafts.map { try writeClip($0).id }
    }

    /// Saves one drop, including its optional destination and relative order, in a single transaction.
    /// Returned IDs correspond to input drafts. A repeated clip occupies only its first slot in the group.
    @discardableResult
    public func recordDropped(_ drafts: [ClipDraft], listID: Int64? = nil, pinned: Bool = false,
                              before next: [Int64] = [], after previous: [Int64] = []) throws -> [Int64] {
        guard !drafts.isEmpty else { return [] }
        return try transaction {
            // The first occurrence should win a duplicate and receive the highest ID on a timestamp tie.
            let ids = Array(try writeBatch(drafts.reversed()).reversed())
            guard listID != nil || pinned else { return ids }
            var seen: Set<Int64> = []
            let members = ids.filter { seen.insert($0).inserted }
            // Both membership operations prepend each new member. Existing members stay put
            // unless the drop also supplied a valid insertion point.
            let incoming = Array(members.reversed())
            if let listID {
                try updateMemberships(true, entryIDs: incoming, listID: listID)
                if !next.isEmpty || !previous.isEmpty {
                    try updateMembershipPosition(members, before: next, after: previous, listID: listID)
                }
            }
            if pinned {
                try updatePinned(true, entryIDs: incoming)
                try updatePinnedPosition(members, before: next, after: previous)
            }
            return ids
        }
    }

    /// Saves clips and optional manual list memberships together, counting only new clips.
    @discardableResult
    public func recordCaptured(_ drafts: [ClipDraft], exclusionTypes: [String] = [],
                               listID: Int64? = nil) throws -> [Int64] {
        guard !drafts.isEmpty else { return [] }
        let identifiers = Self.encodeExclusionTypes(exclusionTypes)
        return try transaction {
            var newClips: Int64 = 0
            var recopiedIDs: [Int64] = []
            let ids = try drafts.map { draft in
                let saved = try writeClip(draft, exclusionTypes: identifiers)
                if saved.isNew { newClips += 1 }
                else { recopiedIDs.append(saved.id) }
                return saved.id
            }
            try updateHiddenFromHistory(false, entryIDs: recopiedIDs)
            if let listID { try updateMemberships(true, entryIDs: ids, listID: listID) }
            if newClips > 0 { try incrementUsageStatistics(newClips: newClips) }
            return ids
        }
    }

    /// With `fromEnd`, results start with the last entry in the usual display order and the offset counts from that end.
    public func entries(
        search: String = "", searchScope: HistorySearchScope = .includingSource,
        kind: ClipKind? = nil, pasteNowUniformType: String? = nil, listID: Int64? = nil, pinnedOnly: Bool = false,
        pinnedFirst: Bool = true, since: Date? = nil, limit: Int = 100, offset: Int = 0, fromEnd: Bool = false,
        excludingHiddenFromHistory: Bool = false,
        cancellation: HistorySearchCancellation? = nil, clipID: Int64? = nil
    ) throws -> [ClipSummary] {
        try orderedEntries(columns: Self.summaryColumns, search: search, searchScope: searchScope,
                           kind: kind, pasteNowUniformType: pasteNowUniformType, listID: listID,
                           pinnedOnly: pinnedOnly, pinnedFirst: pinnedFirst, since: since, limit: limit,
                           offset: offset, fromEnd: fromEnd, excludingHiddenFromHistory: excludingHiddenFromHistory,
                           cancellation: cancellation, clipID: clipID, decode: summary).rows
    }

    /// Find an off-page clip and read its neighbors from the same ordered snapshot.
    /// A clip outside the current filter yields an empty page.
    public func pageContaining(
        _ id: Int64, search: String = "", searchScope: HistorySearchScope = .includingSource,
        kind: ClipKind? = nil, pasteNowUniformType: String? = nil, listID: Int64? = nil, pinnedOnly: Bool = false,
        pinnedFirst: Bool = true, since: Date? = nil, limit: Int, alignment: Int = 1, excludingHiddenFromHistory: Bool = false,
        cancellation: HistorySearchCancellation
    ) throws -> (offset: Int, rows: [ClipSummary]) {
        try orderedEntries(columns: Self.summaryColumns, search: search, searchScope: searchScope,
                           kind: kind, pasteNowUniformType: pasteNowUniformType, listID: listID,
                           pinnedOnly: pinnedOnly, pinnedFirst: pinnedFirst, since: since, limit: limit,
                           excludingHiddenFromHistory: excludingHiddenFromHistory, cancellation: cancellation,
                           anchorID: id, alignment: alignment, decode: summary)
    }

    /// Returns up to `limit` matching IDs in display order without loading off-page summaries.
    public func selectionIDs(
        search: String = "", searchScope: HistorySearchScope = .includingSource,
        kind: ClipKind? = nil, pasteNowUniformType: String? = nil, listID: Int64? = nil, pinnedOnly: Bool = false,
        pinnedFirst: Bool = true, since: Date? = nil, limit: Int = 100, excludingHiddenFromHistory: Bool = false,
        cancellation: HistorySearchCancellation? = nil
    ) throws -> [Int64] {
        try orderedEntries(columns: "c.id", search: search, searchScope: searchScope,
                           kind: kind, pasteNowUniformType: pasteNowUniformType, listID: listID,
                           pinnedOnly: pinnedOnly, pinnedFirst: pinnedFirst, since: since, limit: limit,
                           excludingHiddenFromHistory: excludingHiddenFromHistory, cancellation: cancellation) { $0.integer(0) }.rows
    }

    private func orderedEntries<Row>(
        columns: String, search: String, searchScope: HistorySearchScope, kind: ClipKind?, pasteNowUniformType: String?,
        listID: Int64?, pinnedOnly: Bool, pinnedFirst: Bool, since: Date?, limit: Int, offset: Int = 0,
        fromEnd: Bool = false, excludingHiddenFromHistory: Bool, cancellation: HistorySearchCancellation?,
        clipID: Int64? = nil, anchorID: Int64? = nil, alignment: Int = 1, decode: (SQLiteStatement) throws -> Row
    ) throws -> (offset: Int, rows: [Row]) {
        try withEntryQuery(search: search, searchScope: searchScope, kind: kind, pasteNowUniformType: pasteNowUniformType,
                           listID: listID, pinnedOnly: pinnedOnly, since: since,
                           excludingHiddenFromHistory: excludingHiddenFromHistory, cancellation: cancellation) { match, reader in
            var joins = match.joins
            let chronologicalOrder = Self.chronologicalOrder(fromEnd: fromEnd)
            let pinDirection = fromEnd ? "ASC" : "DESC"
            var order = pinnedFirst ? "c.pinned \(pinDirection), \(chronologicalOrder)" : chronologicalOrder
            if let list = match.list, list.rule == nil {
                let usesManualOrder = list.sortMode == .manual && match.isBlankSearch
                order = usesManualOrder ? Self.manualMembershipOrder(fromEnd: fromEnd) : chronologicalOrder
            } else if match.list == nil, pinnedOnly, match.isBlankSearch, try Self.storedPinnedSortMode(on: reader) == .manual {
                joins = "LEFT JOIN pinned_order po ON po.clip_id = c.id"
                order = Self.manualPinnedOrder(fromEnd: fromEnd)
            }
            let idClause = clipID == nil ? "" : "AND c.id = ?"
            var bindings = match.bindings
            if let clipID { bindings.append(.integer(clipID)) }
            var start = max(0, offset)
            if let anchorID {
                // Rank only IDs. Do not decode the intervening summaries or
                // retain a selection-sized array for a single arrow key.
                guard limit > 0, let position = try reader.scalar("""
                    SELECT position FROM (
                        SELECT c.id, row_number() OVER (ORDER BY \(order)) - 1 AS position
                        FROM clips c \(joins) \(match.whereClause)
                    ) WHERE id = ? LIMIT 1
                    """, bindings + [.integer(anchorID)]) else { return (0, []) }
                start = max(0, Int(position) - (limit - 1) / 2)
                // Keep complete grid rows when a previous page is prepended.
                if alignment > 1, alignment <= limit / 2 { start -= start % alignment }
            }
            bindings += [.integer(Int64(max(0, limit))), .integer(Int64(start))]
            let query = try reader.statement("""
                SELECT \(columns) FROM clips c \(joins) \(match.whereClause) \(idClause)
                ORDER BY \(order) LIMIT ? OFFSET ?
                """, bindings)
            var results: [Row] = []
            while try query.next() { results.append(try decode(query)) }
            return (start, results)
        } ?? (0, [])
    }

    /// Counts matching history entries before pagination.
    public func countEntries(
        search: String = "", searchScope: HistorySearchScope = .includingSource,
        kind: ClipKind? = nil, pasteNowUniformType: String? = nil, listID: Int64? = nil, pinnedOnly: Bool = false,
        since: Date? = nil, excludingHiddenFromHistory: Bool = false,
        cancellation: HistorySearchCancellation? = nil
    ) throws -> Int {
        try withEntryQuery(search: search, searchScope: searchScope, kind: kind, pasteNowUniformType: pasteNowUniformType,
                           listID: listID, pinnedOnly: pinnedOnly, since: since,
                           excludingHiddenFromHistory: excludingHiddenFromHistory, cancellation: cancellation) { match, reader in
            let count = try reader.scalar("SELECT COUNT(*) FROM clips c \(match.joins) \(match.whereClause)", match.bindings)
            return Int(clamping: count ?? 0)
        } ?? 0
    }

    struct EntryQuery {
        let list: ClipList?
        let isBlankSearch: Bool
        let joins: String
        let whereClause: String
        let bindings: [SQLiteValue]
    }

    func withEntryQuery<Result>(
        search: String, searchScope: HistorySearchScope, kind: ClipKind?, pasteNowUniformType: String?,
        listID: Int64?, pinnedOnly: Bool, since: Date?, excludingHiddenFromHistory: Bool,
        cancellation: HistorySearchCancellation?, requiresSnapshot: Bool = false,
        _ query: (EntryQuery, SQLiteConnection) throws -> Result
    ) throws -> Result? {
        try cancellation?.checkCancellation()
        if let pasteNowUniformType, !SmartListRule.isValidPasteNowUniformType(pasteNowUniformType) { return nil }
        let isBlankSearch = search.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty

        // Resolve list metadata and any legacy backfill on the writer before opening a snapshot.
        func prepare<Value>(_ run: (ClipList?) throws -> Value) throws -> Value? {
            try lock.withLock {
                try cancellation?.checkCancellation()
                let list = try listID.flatMap { try self.list(withID: $0) }
                if listID != nil, list == nil { return nil }
                if !isBlankSearch || list?.rule?.conditions.contains(where: Self.usesSearchOverflow) == true {
                    try recoverPendingSearchOverflow(cancellation: cancellation)
                }
                if pasteNowUniformType != nil || list?.rule?.requiresPasteNowTypes == true {
                    try preparePasteNowTypes(cancellation: cancellation)
                }
                return try run(list)
            }
        }

        func read(_ list: ClipList?, on reader: SQLiteConnection) throws -> Result {
            try reader.withSearchCancellation(cancellation) {
                var filters = [Self.visible]
                if excludingHiddenFromHistory {
                    filters.append("NOT \(Self.hiddenFromHistoryPredicate)")
                }
                var bindings: [SQLiteValue] = []
                var joins = ""
                if let list {
                    if let rule = list.rule {
                        appendSmartListRule(rule, to: &filters, bindings: &bindings)
                    } else {
                        joins = "JOIN memberships m ON m.entry_id = c.id AND m.list_id = ?"
                        bindings.append(.integer(list.id))
                    }
                }
                if let kind {
                    filters.append("c.kind = ?")
                    bindings.append(.text(kind.rawValue))
                }
                if let pasteNowUniformType { Self.appendPasteNowType(pasteNowUniformType, to: &filters, bindings: &bindings) }
                if pinnedOnly { filters.append("c.pinned = 1") }
                if let since {
                    filters.append("c.created_at >= ?")
                    bindings.append(.real(since.timeIntervalSince1970))
                }
                appendSearch(search, scope: searchScope, to: &filters, bindings: &bindings)
                let whereClause = "WHERE " + filters.joined(separator: " AND ")
                return try query(EntryQuery(list: list, isBlankSearch: isBlankSearch, joins: joins,
                                            whereClause: whereClause, bindings: bindings), reader)
            }
        }

        // Keep short synchronous lookups on the existing connection. A background scan
        // can hold its WAL snapshot for the whole page or count without blocking capture.
        if cancellation == nil, !requiresSnapshot {
            return try prepare { try read($0, on: connection) }
        }
        let snapshot = try prepare { ($0, try databaseReader(cancellation: cancellation)) }
        guard let (list, reader) = snapshot else { return nil }
        if !search.isEmpty, searchScope == .titleAndBody { try Self.installSearchTitleFold(on: reader) }
        if list?.rule != nil { try reader.installPasteNowTextMatcher() }
        return try read(list, on: reader)
    }

    public func entry(for id: Int64) throws -> ClipSummary? {
        try lock.withLock {
            let query = try connection.statement("SELECT \(Self.summaryColumns) FROM clips c WHERE c.id = ? AND \(Self.visible)", [.integer(id)])
            return try query.next() ? summary(query) : nil
        }
    }

    /// Resolve an off-page selection in one read snapshot. A missing clip
    /// invalidates the entire selection, including rows from earlier batches.
    public func summaries(for ids: [Int64], cancellation: HistorySearchCancellation) throws -> [ClipSummary]? {
        try cancellation.checkCancellation()
        guard !ids.isEmpty else { return [] }
        let reader = try synchronized { try databaseReader(cancellation: cancellation) }
        return try reader.withSearchCancellation(cancellation) {
            var results: [ClipSummary] = []
            results.reserveCapacity(ids.count)
            let batchSize = 500
            for start in stride(from: 0, to: ids.count, by: batchSize) {
                try cancellation.checkCancellation()
                let batch = ids[start...].prefix(batchSize)
                let query = try reader.statement("""
                    SELECT \(Self.summaryColumns) FROM clips c
                    WHERE c.id IN (\(Self.placeholders(batch.count))) AND \(Self.visible)
                    """, batch.map(SQLiteValue.integer))
                var byID = Dictionary<Int64, ClipSummary>(minimumCapacity: batch.count)
                while try query.next() {
                    let clip = try summary(query)
                    byID[clip.id] = clip
                }
                // IN collapses duplicates and has no ordering guarantee.
                for id in batch {
                    guard let clip = byID[id] else { return nil }
                    results.append(clip)
                }
            }
            return results
        }
    }

    public func payload(for id: Int64, maximumEncodedBytes: Int? = nil) throws -> ClipboardPayload? {
        let row: (available: Bool, data: Data?) = try synchronized {
            let maximum = maximumEncodedBytes.map { SQLiteValue.integer(Int64($0)) } ?? .null
            let query = try connection.statement("""
                SELECT p.data FROM clips c LEFT JOIN clip_payloads p ON p.clip_id = c.id
                WHERE c.id = ? AND \(Self.visible) AND (? IS NULL OR length(p.data) <= ?)
                """, [.integer(id), maximum, maximum])
            return try query.next() ? (true, query.blob(0)) : (false, nil)
        }
        // blob() owns a copy. Decoding a large image payload can run alongside
        // other readers and writes once the SQLite statement is finished.
        guard row.available else { return nil }
        if let data = row.data, let payload = try? Self.decodePayload(data) { return payload }
        guard maximumEncodedBytes == nil, try quarantinePayload(id: id, ifUnchanged: row.data) else { return nil }
        throw HistoryStoreError.unreadablePayload
    }

    package func quarantinePayload(id: Int64, ifUnchanged bytes: Data?) throws -> Bool {
        try synchronized {
            // Compare the exact snapshot and quarantine in one atomic write.
            // IS also handles the missing row of a damaged LEFT JOIN.
            try connection.run("""
                INSERT OR IGNORE INTO quarantined_payloads(clip_id)
                SELECT c.id FROM clips c LEFT JOIN clip_payloads p ON p.clip_id = c.id
                WHERE c.id = ? AND \(Self.visible) AND CAST(p.data AS BLOB) IS ?
                """, [.integer(id), bytes.map(SQLiteValue.blob) ?? .null])
            return sqlite3_changes(connection.handle) > 0
        }
    }

    /// Reads a selection in display order. Keep blobs out of SQLite sort buffers,
    /// and enforce the limit against current data even when a displayed summary is stale.
    public func payloads(for ids: [Int64], maximumEncodedBytes: Int,
                         cancellation: HistorySearchCancellation? = nil) throws -> [ClipboardPayload]? {
        guard !ids.isEmpty else { return [] }
        if let cancellation {
            return try payloads(for: ids, maximumEncodedBytes: maximumEncodedBytes, cancellation: cancellation,
                                projecting: nil)
        }
        return try synchronized {
            var result: [ClipboardPayload] = []
            let complete = try readPayloads(ids, limit: maximumEncodedBytes, from: connection, cancellation: nil) {
                result.append($0)
            }
            return complete ? result : nil
        }
    }

    /// For large items the caller can request individual formats by position.
    /// Returning nil keeps every original representation of that item.
    package typealias ItemProjection = (_ id: Int64, _ types: [String], _ sizes: [Int], _ read: (Int) throws -> Data) throws -> ClipboardItem?

    package func payloads(for ids: [Int64], maximumEncodedBytes: Int, cancellation: HistorySearchCancellation,
                          projecting: ItemProjection?) throws -> [ClipboardPayload]? {
        var result: [ClipboardPayload] = []
        let complete = try visitPayloads(for: ids, maximumEncodedBytes: maximumEncodedBytes,
                                         cancellation: cancellation, projecting: projecting, batchSize: 400) {
            result.append($0)
        }
        return complete ? result : nil
    }

    /// The visitor can discard each source after conversion. Publish the result only
    /// when this returns true, as a later row may have disappeared or exceeded the budget.
    package func visitPayloads(for ids: [Int64], maximumEncodedBytes: Int, cancellation: HistorySearchCancellation,
                               projecting: ItemProjection?, batchSize: Int = 16,
                               visit: (ClipboardPayload) throws -> Void) throws -> Bool {
        guard !ids.isEmpty else { return true }
        // Keep pending deletions, format reads and fallbacks on the same WAL snapshot.
        let reader = try synchronized { try databaseReader(cancellation: cancellation) }
        return try reader.withSearchCancellation(cancellation) {
            try readPayloads(ids, limit: maximumEncodedBytes, from: reader, cancellation: cancellation,
                             projecting: projecting, batchSize: batchSize, visit: visit)
        }
    }

    private func readPayloads(_ ids: [Int64], limit maximumEncodedBytes: Int, from reader: SQLiteConnection,
                              cancellation: HistorySearchCancellation?,
                              projecting: ItemProjection? = nil, batchSize: Int = 400,
                              visit: (ClipboardPayload) throws -> Void) throws -> Bool {
        let step = min(max(batchSize, 1), 400)
        var remaining = maximumEncodedBytes
        for start in stride(from: 0, to: ids.count, by: step) {
            let batch = ids[start..<min(start + step, ids.count)]
            let inlineLimit = projecting == nil ? remaining : min(remaining, 64 * 1024)
            let query = try reader.statement("""
                SELECT c.id, length(p.data), CASE WHEN length(p.data) <= ? THEN p.data END
                FROM clips c LEFT JOIN clip_payloads p ON p.clip_id = c.id
                WHERE c.id IN (\(Self.placeholders(batch.count))) AND \(Self.visible)
                """, [.integer(Int64(inlineLimit))] + batch.map(SQLiteValue.integer))
            var rows: [Int64: (payload: ClipboardPayload, bytes: Int)] = [:]
            var batchLimit = remaining
            while try query.next() {
                try cancellation?.checkCancellation()
                let id = query.integer(0)
                let bytes = Int(query.integer(1))
                guard bytes <= batchLimit else { throw HistoryStoreError.selectionTooLarge }
                let decoded: ClipboardPayload?
                if bytes > inlineLimit, let projecting, let cancellation {
                    let blob = try PayloadBlob(reader: reader, id: id)
                    guard blob.size == bytes else { throw HistoryStoreError.unreadablePayload }
                    decoded = try blob.payload(id: id, cancellation: cancellation, projecting: projecting)
                } else {
                    decoded = query.blob(2).flatMap { try? Self.decodePayload($0) }
                }
                guard let payload = decoded else {
                    try cancellation?.checkCancellation()
                    // A snapshot can outlive an edit. Only quarantine a corrupt live payload.
                    _ = try payload(for: id)
                    return false
                }
                batchLimit -= bytes
                rows[id] = (payload, bytes)
            }
            for id in batch {
                try cancellation?.checkCancellation()
                guard let row = rows[id] else { return false }
                guard row.bytes <= remaining else { throw HistoryStoreError.selectionTooLarge }
                remaining -= row.bytes
                try visit(row.payload)
            }
        }
        return true
    }

    /// Reorder a reuse batch without displacing a more recent copy that
    /// arrived while delivery was in progress. Manual positions are unchanged.
    public func touch(_ ids: [Int64], at date: Date = .now) throws {
        guard let first = ids.first else { return }
        guard ids.count > 1 else { try touch(first, at: date); return }
        try transaction {
            let update = try connection.statement("UPDATE clips SET created_at = ? WHERE id = ? AND created_at <= ?")
            let cutoff = date.timeIntervalSince1970
            var timestamp = cutoff
            var seen = Set<Int64>()
            for id in ids where seen.insert(id).inserted {
                try update.reset(with: [.real(timestamp), .integer(id), .real(cutoff)])
                _ = try update.next()
                // Keep adjacent rows distinct without spreading a large
                // selection over several seconds of unrelated history.
                timestamp = timestamp.nextDown
            }
        }
    }

    public func touch(_ id: Int64, at date: Date = .now) throws {
        try lock.withLock {
            try connection.run("UPDATE clips SET created_at = ?1 WHERE id = ?2 AND created_at <= ?1",
                               [.real(date.timeIntervalSince1970), .integer(id)])
        }
    }

    public func delete(_ id: Int64) throws {
        try transaction {
            try connection.run("DELETE FROM clips WHERE id = ?", [.integer(id)])
            try connection.run("DELETE FROM temp.pending_deletions WHERE id = ?", [.integer(id)])
        }
    }

    /// Clearing history preserves pinned, saved and hidden clips by default.
    public func clear(keepingPinned: Bool = true) throws {
        try transaction {
            try finalizeDeletion()
            try connection.execute(keepingPinned
                ? "DELETE FROM clips AS c WHERE NOT (\(Self.preserved))"
                : "DELETE FROM clips")
        }
    }

    /// Retention preserves pinned, saved and hidden clips, as well as staged deletions.
    /// Returns whether any clips were hidden or removed.
    @discardableResult
    public func prune(maxCount: Int, maxAge: TimeInterval? = nil, maxBytes: Int? = nil, now: Date = .now) throws -> Bool {
        try transaction {
            let initialChanges = sqlite3_total_changes64(connection.handle)
            if let maxAge {
                let cutoff = now.timeIntervalSince1970 - max(0, maxAge)
                try hideVisibleCollectionMembers(olderThan: cutoff)
                try connection.run("DELETE FROM clips AS c WHERE \(Self.visible) AND NOT (\(Self.preserved)) AND c.created_at < ?",
                                   [.real(cutoff)])
            }
            guard maxCount != .max || maxBytes != nil else {
                return sqlite3_total_changes64(connection.handle) != initialChanges
            }
            // A staged hide still counts against both budgets. Staged deletions and
            // quarantined payloads do not. Usually neither table needs a per-row lookup.
            let excluded = try connection.scalar("""
                SELECT EXISTS (\(Self.pendingDeletionIDs)) OR EXISTS (SELECT 1 FROM quarantined_payloads)
                """) == 1
            let scope = excluded ? "WHERE \(Self.visible)" : ""
            let countLimit = Int64(max(0, maxCount))
            let totals = maxBytes == nil ? "count(*)" : "count(*), coalesce(sum(c.bytes), 0)"
            let usage = try connection.statement("SELECT \(totals) FROM clips c \(scope)")
            guard try usage.next() else { return sqlite3_total_changes64(connection.handle) != initialChanges }
            if let maxBytes, usage.integer(1) > Int64(max(0, maxBytes)) {
                let protected = try connection.statement("""
                    SELECT count(*), coalesce(sum(c.bytes), 0) FROM clips c WHERE \(Self.visible) AND (\(Self.preserved))
                    """)
                guard try protected.next() else { return sqlite3_total_changes64(connection.handle) != initialChanges }
                let permittedCount = max(0, countLimit - protected.integer(0))
                let permittedBytes = max(0, Int64(max(0, maxBytes)) - protected.integer(1))
                // A clip too large to fit even by itself must consume neither
                // budget. Keep the newest prefix of the remaining clips.
                try connection.run("""
                    DELETE FROM clips WHERE id IN (
                        SELECT id FROM (
                            SELECT c.id, c.bytes,
                                   count(*) FILTER (WHERE c.bytes <= ?1) OVER recent AS position,
                                   sum(c.bytes) FILTER (WHERE c.bytes <= ?1) OVER recent AS used
                            FROM clips c WHERE \(Self.visible) AND NOT (\(Self.preserved))
                            WINDOW recent AS (ORDER BY \(Self.chronologicalOrder()) ROWS UNBOUNDED PRECEDING)
                        ) WHERE bytes > ?1 OR used > ?1 OR position > ?2
                    )
                    """, [.integer(permittedBytes), .integer(permittedCount)])
            } else if usage.integer(0) > countLimit {
                // With room for every byte, remove only the excess from the old
                // end of the time index. Protected clips still occupy count slots.
                try connection.run("""
                    DELETE FROM clips WHERE id IN (
                        SELECT c.id FROM clips c WHERE \(Self.visible) AND NOT (\(Self.preserved))
                        ORDER BY \(Self.chronologicalOrder(fromEnd: true)) LIMIT ?
                    )
                    """, [.integer(usage.integer(0) - countLimit)])
            }
            return sqlite3_total_changes64(connection.handle) != initialChanges
        }
    }

    public func releaseCachedPages() {
        synchronized {
            listSnapshot = nil
            _ = sqlite3_db_release_memory(connection.handle)
        }
    }

    /// Recovers at most the requested number of free pages per pass, then checkpoints without waiting on readers.
    public func maintainStorage(maxPages: Int = 128) throws {
        let pageLimit = max(0, min(maxPages, 4_096))
        try lock.withLock {
            if pageLimit > 0, (try connection.scalar("PRAGMA freelist_count") ?? 0) > 256 {
                try connection.execute("PRAGMA incremental_vacuum(\(pageLimit))")
            }
            let status = sqlite3_wal_checkpoint_v2(connection.handle, nil, SQLITE_CHECKPOINT_PASSIVE, nil, nil)
            if status != SQLITE_BUSY { try connection.check(status) }
        }
    }

    /// Check a large clip's revision or an older clip's exact original in the
    /// update transaction. A title, pin or list change alone keeps the edit valid.
    @discardableResult
    public func editText(_ text: String, id: Int64, formatted: ClipboardRepresentation? = nil,
                         concealed: Bool = false, recognizesHexColors: Bool = false,
                         ifUnchanged expected: ClipboardPayload? = nil,
                         matching layout: ClipboardPayloadLayout? = nil) throws -> Bool {
        if let layout, layout.id != id { return false }
        var representations = [ClipboardRepresentation(type: "public.utf8-plain-text", data: Data(text.utf8))]
        if let formatted { representations.insert(formatted, at: 0) }
        if concealed { representations.append(.init(type: "org.nspasteboard.ConcealedType", data: Data())) }
        let color = formatted == nil && recognizesHexColors ? ClipboardHexColor.recognized(in: text) : nil
        let kind: ClipKind
        if formatted != nil {
            kind = .richText
        } else if color != nil {
            kind = .color
        } else {
            kind = .text
        }
        let payload = ClipboardPayload(items: [ClipboardItem(representations: representations)])
        let encoded = try Self.encodePayload(payload)
        let editedTitle = color?.hexString ?? Self.title(for: text)
        let fingerprint = Self.fingerprint(payload)
        return try transaction {
            let query = try connection.statement("""
                SELECT c.title, c.source_app, c.source_bundle, c.custom_title, CASE WHEN ? THEN p.data END
                FROM clips c JOIN clip_payloads p ON p.clip_id = c.id
                LEFT JOIN clip_payload_layouts l ON l.clip_id = c.id
                WHERE c.id = ? AND (?3 IS NULL OR l.revision = ?3) AND \(Self.visible)
                """, [.integer(expected == nil ? 0 : 1), .integer(id), layout.map { .text($0.revision) } ?? .null])
            guard try query.next() else { return false }
            if let expected {
                guard let data = query.blob(4), (try? Self.decodePayload(data)) == expected else { return false }
            }
            let title = query.integer(3) != 0 || editedTitle.isEmpty ? (query.text(0) ?? "") : editedTitle
            let metadata = Self.metadata(title: title, sourceApp: query.text(1), bundleID: query.text(2))
            try connection.run("""
                UPDATE clips SET kind = ?, title = ?, excerpt = ?, search_text = ?, search_metadata = ?,
                    bytes = ?, fingerprint = ? WHERE id = ?
                """, [.text(kind.rawValue), .text(title), .text(Self.bounded(text, bytes: 4_096)), .text(Self.searchable(text)), .text(metadata),
                      .integer(Int64(encoded.count)), .integer(fingerprint), .integer(id)])
            let update = try connection.statement("UPDATE clip_payloads SET data = ?2 WHERE clip_id = ?1", [.integer(id)])
            try update.runWithBorrowedBlob(encoded, at: 2)
            try indexPayloadLayout(payload, id: id)
            try saveExclusionTypes(nil, id: id)
            try replaceSearchOverflow(text, id: id)
            try connection.run("DELETE FROM clip_file_suffixes WHERE clip_id = ?", [.integer(id)])
            try indexPasteNowFields(for: payload, excerpt: Self.bounded(text, bytes: 4_096), id: id)
            try indexPasteNowTypes(for: payload, id: id, kind: kind)
            return true
        }
    }

    public func rename(_ id: Int64, title: String) throws {
        let validated = try Self.validatedCustomTitle(title)
        try transaction { try updateCustomTitle(validated, id: id) }
    }

    static func validatedCustomTitle(_ title: String) throws -> String {
        let trimmed = bounded(title.trimmingCharacters(in: .whitespacesAndNewlines), bytes: 1_024)
        guard !trimmed.isEmpty else { throw HistoryStoreError.invalidClipTitle }
        return trimmed
    }

    func updateCustomTitle(_ title: String, id: Int64) throws {
        let query = try connection.statement("SELECT source_app, source_bundle FROM clips WHERE id = ?", [.integer(id)])
        guard try query.next() else { return }
        let metadata = Self.metadata(title: title, sourceApp: query.text(0), bundleID: query.text(1))
        try connection.run("UPDATE clips SET title = ?, search_metadata = ?, custom_title = 1 WHERE id = ?", [.text(title), .text(metadata), .integer(id)])
    }

    func transaction<T>(_ work: () throws -> T) throws -> T {
        try lock.withLock {
            try connection.execute("BEGIN IMMEDIATE")
            do {
                let result = try work()
                try connection.execute("COMMIT")
                return result
            } catch {
                try? connection.execute("ROLLBACK")
                throw error
            }
        }
    }

    func synchronized<T>(_ work: () throws -> T) rethrows -> T { try lock.withLock(work) }

    /// Allow a short overlapping read to finish without queuing a synchronous
    /// AppKit drag behind a long transaction on the main thread.
    public func ifAvailable<T>(_ work: () throws -> T?) rethrows -> T? {
        guard lock.try() || lock.lock(before: Date(timeIntervalSinceNow: 0.004)) else { return nil }
        defer { lock.unlock() }
        return try work()
    }

    func writeClip(_ draft: ClipDraft, exclusionTypes: Data? = nil,
                   knownMatch: SQLiteStatement? = nil) throws -> (id: Int64, isNew: Bool) {
        let fingerprint = Self.fingerprint(draft.payload)
        let date = draft.createdAt.timeIntervalSince1970
        let groupText = draft.kind == .link ? groupedLinkTextProvider?(draft.payload) : nil
        let exactMatch = try knownMatch ?? matchingClip(payload: draft.payload, fingerprint: fingerprint)
        if let matching = try exactMatch ?? matchingPlainTextClip(draft) {
            let id = matching.integer(0)
            try restoreStagedClip(id)
            let title = matching.text(1) ?? Self.bounded(draft.title, bytes: 1_024)
            let metadata = Self.metadata(title: title, sourceApp: draft.sourceApp, bundleID: draft.sourceBundleID)
            if draft.kind == .richText, exactMatch?.integer(6) == 1, let text = draft.text, !text.isEmpty {
                try connection.run("UPDATE clips SET excerpt = ?, search_text = ? WHERE id = ?",
                                   [.text(Self.bounded(text, bytes: 4_096)), .text(Self.searchable(text)), .integer(id)])
                try replaceSearchOverflow(text, id: id)
            } else if let groupText, exactMatch?.text(7) == ClipKind.link.rawValue {
                try refreshGroupedLinkIndexes(groupText, id: id)
            }
            try refreshCapturedPasteNowFileType(draft, id: id)
            try saveExclusionTypes(exclusionTypes, id: id)
            try connection.run("""
                UPDATE clips SET search_metadata = ?, source_app = ?, source_bundle = ?, created_at = ? WHERE id = ?
                """, [.text(metadata), .textOrNull(draft.sourceApp), .textOrNull(draft.sourceBundleID), .real(date), .integer(id)])
            return (id, false)
        }
        let id = try insertClip(draft, fingerprint: fingerprint, groupText: groupText)
        if let exclusionTypes { try saveExclusionTypes(exclusionTypes, id: id) }
        return (id, true)
    }

    func insertClip(_ draft: ClipDraft, fingerprint: Int64, groupText: String? = nil) throws -> Int64 {
        let encoded = try PayloadInsert(draft.payload)
        let text = groupText ?? draft.text
        let excerpt = text.map { Self.bounded($0, bytes: 4_096) }
        let searchText = Self.searchable(text ?? "")
        let title = Self.bounded(draft.title, bytes: 1_024)
        let metadata = Self.metadata(title: title, sourceApp: draft.sourceApp, bundleID: draft.sourceBundleID)
        try connection.run("""
            INSERT INTO clips(kind, title, excerpt, search_text, search_metadata, source_app, source_bundle, created_at, bytes, fingerprint)
            VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
            """, [.text(draft.kind.rawValue), .text(title), .textOrNull(excerpt), .text(searchText), .text(metadata),
                  .textOrNull(draft.sourceApp), .textOrNull(draft.sourceBundleID),
                  .real(draft.createdAt.timeIntervalSince1970), .integer(Int64(encoded.count)),
                  .integer(fingerprint)])
        let id = sqlite3_last_insert_rowid(connection.handle)
        try encoded.write(id: id, to: connection)
        try indexPayloadLayout(draft.payload, id: id)
        try replaceSearchOverflow(text, id: id, clearingExisting: false)
        if draft.kind == .file { try indexFileSuffixes(draft.payload, id: id) }
        if let groupText {
            let types = Self.classifyPasteNowTypes(draft.payload, kind: .link, nativeTypeOrder: draft.nativeTypeOrder)
            try saveGroupedLinkFields(groupText, id: id, hasText: types?.primary == "public.text" || types?.secondary == "public.text")
        } else {
            try indexPasteNowFields(for: draft.payload, excerpt: excerpt, id: id)
            try indexPasteNowTypes(for: draft.payload, id: id, kind: draft.kind, nativeTypeOrder: draft.nativeTypeOrder,
                                  hasImageFileThumbnail: draft.hasImageFileThumbnail)
        }
        return id
    }

    func summary(_ query: SQLiteStatement) throws -> ClipSummary {
        guard let kind = query.text(1).flatMap(ClipKind.init(rawValue:)), let title = query.text(2) else {
            throw HistoryStoreError.invalidArchive
        }
        return .init(id: query.integer(0), kind: kind, title: title, hasCustomTitle: query.integer(9) != 0,
                     text: query.text(3), sourceApp: query.text(4),
                     sourceBundleID: query.text(5), createdAt: Date(timeIntervalSince1970: query.real(6)),
                     isPinned: query.integer(7) != 0, byteCount: Int(query.integer(8)),
                     isHiddenFromHistory: query.integer(10) != 0)
    }

    package static func searchTerms(_ search: String) -> [Substring] {
        let normalized = Self.fold(Self.bounded(search, bytes: 4_096))
        var seen: Set<Data> = []
        return normalized.split(whereSeparator: \.isWhitespace).filter { seen.insert(Data($0.utf8)).inserted }
    }

    private func appendSearch(_ search: String, scope: HistorySearchScope = .includingSource,
                              to filters: inout [String], bindings: inout [SQLiteValue]) {
        let words = Self.searchTerms(search)
        func matches(_ parameter: String) -> String {
            let metadataMatch: String
            if scope == .titleAndBody {
                // metadata() starts with the folded title and LF. A search term
                // contains no whitespace, so a match before LF cannot span into
                // the source. Use positions instead of substr to preserve NULs.
                // Custom multiline titles and legacy rows need the full fold.
                metadataMatch = """
                    CASE WHEN instr(c.title, char(10)) = 0 AND instr(c.search_metadata, char(10)) > 0
                         THEN instr(c.search_metadata, \(parameter)) BETWEEN 1 AND instr(c.search_metadata, char(10)) - 1
                         ELSE instr(openclipboard_fold_title(c.title), \(parameter)) > 0 END
                    """
            } else {
                metadataMatch = "instr(c.search_metadata, \(parameter)) > 0"
            }
            return "instr(c.search_text, \(parameter)) > 0 OR \(metadataMatch) OR \(Self.searchOverflowMatch(parameter))"
        }
        if words.count <= 16 {
            for word in words {
                let parameter = "?\(bindings.count + 1)"
                filters.append("(\(matches(parameter)))")
                bindings.append(.text(String(word)))
            }
            return
        }
        // Give a long query one bound value. Slicing bytes preserves embedded NULs and keeps
        // the number of SQL parameters and expression depth independent of its word count.
        let parameter = "?\(bindings.count + 1)"
        let encoding = databaseTextEncoding
        var bytes = Data()
        let rows = words.map { word in
            let term = String(word).data(using: encoding) ?? Data(word.utf8)
            let offset = bytes.count + 1
            bytes.append(term)
            return "(CAST(substr(\(parameter), \(offset), \(term.count)) AS TEXT))"
        }
        filters.append("""
            NOT EXISTS (SELECT 1 FROM (VALUES \(rows.joined(separator: ","))) AS terms
                        WHERE NOT (\(matches("terms.column1"))))
            """)
        bindings.append(.blob(bytes))
    }

    private func appendSmartListRule(_ rule: SmartListRule, to filters: inout [String],
                                     bindings: inout [SQLiteValue]) {
        guard !rule.conditions.isEmpty else { return }
        let calendar = Calendar.current
        let now = Date.now
        var predicates: [String] = []
        for condition in rule.conditions {
            switch condition {
            case .historySearch(let value):
                var words: [String] = []
                appendSearch(value, to: &words, bindings: &bindings)
                if !words.isEmpty { predicates.append("(" + words.joined(separator: " AND ") + ")") }
            case .containsText(let value):
                let parameter = "?\(bindings.count + 1)"
                predicates.append("(instr(c.search_text, \(parameter)) > 0 OR \(Self.searchOverflowMatch(parameter)))")
                bindings.append(.text(Self.fold(value)))
            case .kinds(let kinds):
                predicates.append("c.kind IN (\(Self.placeholders(kinds.count)))")
                bindings.append(contentsOf: kinds.map { .text($0.rawValue) })
            case .sourceApps(let identifiers):
                predicates.append("c.source_bundle IN (\(Self.placeholders(identifiers.count)))")
                bindings.append(contentsOf: identifiers.map(SQLiteValue.text))
            case .pastDays(let days):
                predicates.append("c.created_at >= ?")
                bindings.append(.real(now.timeIntervalSince1970 - Double(days) * 86_400))
            case .date(let date):
                appendDateInterval(calendar.dateInterval(of: .day, for: date), to: &predicates, bindings: &bindings)
            case .calendarPeriod(let period):
                let interval: DateInterval?
                switch period {
                case .today: interval = calendar.dateInterval(of: .day, for: now)
                case .yesterday:
                    interval = calendar.date(byAdding: .day, value: -1, to: now)
                        .flatMap { calendar.dateInterval(of: .day, for: $0) }
                case .thisWeek: interval = calendar.dateInterval(of: .weekOfYear, for: now)
                case .thisMonth: interval = calendar.dateInterval(of: .month, for: now)
                case .thisYear: interval = calendar.dateInterval(of: .year, for: now)
                }
                appendDateInterval(interval, to: &predicates, bindings: &bindings)
            case .pasteNowCreationDate(let date):
                appendPasteNowDate(date, calendar: calendar, now: now, to: &predicates, bindings: &bindings)
            case .pasteNowContainsText(let text):
                appendPasteNowTextMatch(text, fileSuffix: false, to: &predicates, bindings: &bindings)
            case .pasteNowFileExtension(let suffix):
                appendPasteNowTextMatch("." + suffix, fileSuffix: true, to: &predicates, bindings: &bindings)
            case .pasteNowUniformType(let type):
                Self.appendPasteNowType(type, to: &predicates, bindings: &bindings)
            case .fileExtensions(let extensions):
                predicates.append("""
                    (c.kind = 'file' AND EXISTS (SELECT 1 FROM clip_file_suffixes f
                        WHERE f.clip_id = c.id AND f.suffix IN (\(Self.placeholders(extensions.count)))))
                    """)
                bindings.append(contentsOf: extensions.map(SQLiteValue.text))
            }
        }
        guard !predicates.isEmpty else { return }
        let connector = rule.matchMode == .all ? " AND " : " OR "
        filters.append("(" + predicates.joined(separator: connector) + ")")
    }

    private func appendPasteNowTextMatch(_ text: String, fileSuffix: Bool, to predicates: inout [String],
                                         bindings: inout [SQLiteValue]) {
        let fileCheck = fileSuffix ? "AND (f.clip_id IS NULL OR f.is_file_url = 1)" : ""
        predicates.append("""
            EXISTS (SELECT 1 FROM clip_payloads p LEFT JOIN clip_pastenow_fields f ON f.clip_id = p.clip_id
                    WHERE p.clip_id = c.id \(fileCheck)
                    AND openclipboard_pastenow_match(?, ?, f.is_file_url, f.body_mode,
                        CASE f.body_mode WHEN 1 THEN c.excerpt WHEN 3 THEN f.body END,
                        CASE WHEN f.clip_id IS NULL OR f.body_mode = 2 THEN p.data END))
            """)
        bindings += [.integer(fileSuffix ? 1 : 0), .text(text)]
    }

    private func appendPasteNowDate(_ date: SmartListRule.PasteNowCreationDate, calendar: Calendar, now: Date,
                                    to predicates: inout [String], bindings: inout [SQLiteValue]) {
        let lower: Date?
        var upper: Date?
        switch date {
        case .staticDate(let selected):
            let start = calendar.startOfDay(for: selected)
            guard let next = calendar.date(byAdding: .day, value: 1, to: start) else {
                predicates.append("0")
                return
            }
            lower = start
            upper = next
        case .dynamicDate(let period):
            switch period {
            case .today: lower = calendar.startOfDay(for: now)
            case .yesterday:
                let today = calendar.startOfDay(for: now)
                lower = today.addingTimeInterval(-86_400)
                upper = today
            case .thisWeek:
                // PasteNow uses ISO weeks even when the user's calendar starts on Sunday.
                let iso = Calendar(identifier: .iso8601)
                lower = iso.date(from: iso.dateComponents([.yearForWeekOfYear, .weekOfYear], from: now))
            case .thisMonth:
                lower = calendar.date(from: calendar.dateComponents([.year, .month], from: now))
            case .thisYear:
                lower = calendar.dateInterval(of: .year, for: now)?.start
            }
        }
        guard let lower else {
            predicates.append("0")
            return
        }
        bindings.append(.real(lower.timeIntervalSince1970))
        if let upper {
            predicates.append("(c.created_at >= ? AND c.created_at <= ?)")
            bindings.append(.real(upper.timeIntervalSince1970))
        } else {
            predicates.append("c.created_at >= ?")
        }
    }

    private func appendDateInterval(_ interval: DateInterval?, to predicates: inout [String],
                                    bindings: inout [SQLiteValue]) {
        guard let interval else {
            predicates.append("0")
            return
        }
        predicates.append("(c.created_at >= ? AND c.created_at < ?)")
        bindings += [.real(interval.start.timeIntervalSince1970), .real(interval.end.timeIntervalSince1970)]
    }

    private static func title(for text: String) -> String {
        let line = text.split(maxSplits: 1, whereSeparator: \.isNewline).first.map(String.init) ?? text
        return bounded(line.trimmingCharacters(in: .whitespaces), bytes: 1_024)
    }

    static func bounded(_ text: String, bytes: Int) -> String { String(decoding: text.utf8.prefix(bytes), as: UTF8.self) }

    static func fold(_ text: String) -> String {
        text.folding(options: [.caseInsensitive, .diacriticInsensitive, .widthInsensitive], locale: Locale(identifier: "en_US_POSIX"))
    }

    private static func installSearchTitleFold(on connection: SQLiteConnection) throws {
        try connection.check(sqlite3_create_function_v2(connection.handle, "openclipboard_fold_title", 1,
            SQLITE_UTF8 | SQLITE_DETERMINISTIC, nil, { context, _, arguments in
                guard let context, let value = arguments?[0], let bytes = sqlite3_value_text(value) else { return }
                let title = String(decoding: UnsafeBufferPointer(start: bytes, count: Int(sqlite3_value_bytes(value))), as: UTF8.self)
                #if canImport(Darwin)
                let folded = autoreleasepool { HistoryStore.fold(title) }
                #else
                let folded = HistoryStore.fold(title)
                #endif
                let transient = unsafeBitCast(-1, to: sqlite3_destructor_type.self)
                folded.withCString {
                    sqlite3_result_text64(context, $0, UInt64(folded.utf8.count), transient, UInt8(SQLITE_UTF8))
                }
            }, nil, nil, nil))
    }

    static func searchable(_ text: String) -> String { fold(bounded(text, bytes: searchBodyPrefixBytes)) }

    static func metadata(title: String, sourceApp: String?, bundleID: String?) -> String {
        fold([title, sourceApp ?? "", bundleID ?? ""].joined(separator: "\n"))
    }

    static func placeholders(_ count: Int) -> String { Array(repeating: "?", count: count).joined(separator: ",") }

    static func encodePayload(_ payload: ClipboardPayload) throws -> Data {
        guard !payload.items.isEmpty, payload.items.allSatisfy({ !$0.representations.isEmpty }) else {
            throw HistoryStoreError.emptyPayload
        }
        let encoder = PropertyListEncoder()
        encoder.outputFormat = .binary
        return try encoder.encode(payload)
    }

    static func decodePayload(_ data: Data) throws -> ClipboardPayload {
        let payload = try PropertyListDecoder().decode(ClipboardPayload.self, from: data)
        guard !payload.items.isEmpty, payload.items.allSatisfy({ !$0.representations.isEmpty }) else {
            throw HistoryStoreError.emptyPayload
        }
        return payload
    }

    func matchingClip(payload: ClipboardPayload, fingerprint: Int64) throws -> SQLiteStatement? {
        let matches = try connection.statement("""
            SELECT c.id, c.title, c.custom_title, c.created_at, c.pinned,
                CASE WHEN length(p.data) <= 65536 THEN p.data END,
                c.kind = 'richText' AND c.excerpt IS NULL, c.kind
            FROM clips c JOIN clip_payloads p ON p.clip_id = c.id WHERE c.fingerprint = ?
                AND c.id NOT IN (SELECT clip_id FROM quarantined_payloads)
            ORDER BY c.created_at DESC, c.id DESC
            """, [.integer(fingerprint)])
        while try matches.next() {
            let candidate: Data
            if let small = matches.blob(5) {
                candidate = small
            } else {
                let blob = try PayloadBlob(reader: connection, id: matches.integer(0))
                if let same = try blob.matches(payload) {
                    if same { return matches }
                    continue
                }
                // A legacy plist outside the indexed schema can still be valid.
                candidate = try blob.data(0..<blob.size)
            }
            if let decoded = try? Self.decodePayload(candidate) {
                if decoded == payload { return matches }
            } else {
                try quarantinePayload(id: matches.integer(0))
            }
        }
        return nil
    }

    static func fingerprint(_ payload: ClipboardPayload) -> Int64 {
        // Sample each representation. Matching identifiers still undergo a full equality check.
        var hash: UInt64 = 14_695_981_039_346_656_037
        func append(_ value: UInt64) { hash = (hash ^ value) &* 1_099_511_628_211 }
        append(UInt64(payload.items.count))
        for item in payload.items {
            append(UInt64(item.representations.count))
            for representation in item.representations {
                append(UInt64(representation.type.utf8.count))
                for byte in representation.type.utf8 { append(UInt64(byte)) }
                let data = representation.data
                append(UInt64(data.count))
                for byte in data.prefix(2_048) { append(UInt64(byte)) }
                if data.count > 2_048 {
                    for byte in data.suffix(2_048) { append(UInt64(byte)) }
                }
            }
        }
        return Int64(bitPattern: hash)
    }

    static func createPrivateFileIfNeeded(_ url: URL) throws {
        try url.withUnsafeFileSystemRepresentation { path in
            guard let path else { throw CocoaError(.fileWriteInvalidFileName) }
            let descriptor = open(path, O_WRONLY | O_CREAT | O_EXCL, mode_t(0o600))
            if descriptor >= 0 {
                close(descriptor)
                return
            }
            let error = errno
            guard error == EEXIST else { throw POSIXError(POSIXErrorCode(rawValue: error) ?? .EIO) }
        }
    }

    private static let schema = """
        CREATE TABLE clips (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            kind TEXT NOT NULL,
            title TEXT NOT NULL,
            excerpt TEXT,
            search_text TEXT NOT NULL,
            search_metadata TEXT NOT NULL,
            source_app TEXT,
            source_bundle TEXT,
            created_at REAL NOT NULL,
            pinned INTEGER NOT NULL DEFAULT 0,
            bytes INTEGER NOT NULL,
            fingerprint INTEGER NOT NULL,
            custom_title INTEGER NOT NULL DEFAULT 0
        );
        CREATE INDEX clips_order ON clips(pinned DESC, created_at DESC, id DESC);
        CREATE INDEX clips_fingerprint_recency ON clips(fingerprint, created_at DESC, id DESC);
        CREATE TABLE clip_payloads (
            clip_id INTEGER PRIMARY KEY REFERENCES clips(id) ON DELETE CASCADE,
            data BLOB NOT NULL
        );
        CREATE TABLE lists (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            name TEXT NOT NULL,
            rule BLOB,
            position INTEGER NOT NULL,
            sort_mode INTEGER NOT NULL DEFAULT 0 CHECK (sort_mode IN (0, 1))
        );
        CREATE TABLE memberships (
            list_id INTEGER NOT NULL REFERENCES lists(id) ON DELETE CASCADE,
            entry_id INTEGER NOT NULL REFERENCES clips(id) ON DELETE CASCADE,
            position INTEGER NOT NULL,
            PRIMARY KEY (list_id, entry_id)
        ) WITHOUT ROWID;
        CREATE INDEX memberships_by_entry ON memberships(entry_id);
        CREATE INDEX memberships_by_order ON memberships(list_id, position DESC);
        """
}
