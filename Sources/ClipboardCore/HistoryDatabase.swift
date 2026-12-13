import CSQLite
import Foundation

public enum DatabaseSearch: Equatable, Sendable {
    case recordID(String)
    case exactID(Int64)
    case text(String)
    case content(String)
}

public struct DatabaseSort: Equatable, Sendable {
    public enum Column: String, Sendable { case text, timestamp, textLength, list }
    public let column: Column
    public let ascending: Bool

    public init(_ column: Column, ascending: Bool) {
        self.column = column
        self.ascending = ascending
    }
}

public struct DatabaseRow: Sendable {
    public let clip: ClipSummary
    public let text: String?
    public let textLength: Int
    public let listNames: String
}

public struct DatabasePage: Sendable {
    /// The table can select any range without keeping every clip or its text in memory.
    public let orderedIDs: [Int64]
    public let offset: Int
    public let rows: [DatabaseRow]
    public var total: Int { orderedIDs.count }
}

public struct HistorySourceApp: Sendable, Equatable {
    public let bundleID: String
    public let name: String?

    public init(bundleID: String, name: String?) {
        self.bundleID = bundleID
        self.name = name
    }
}

extension HistoryStore {
    /// Read only application metadata for the smart list picker. A later
    /// capture without a display name must not erase a previously known name.
    public func sourceApplications(cancellation: HistorySearchCancellation? = nil) throws -> [HistorySourceApp] {
        try cancellation?.checkCancellation()
        let reader = try synchronized { try databaseReader(cancellation: cancellation) }
        return try reader.withSearchCancellation(cancellation) {
            let query = try reader.statement("""
                WITH sources AS (
                    SELECT c.source_bundle AS bundle, c.created_at, c.id,
                           nullif(trim(substr(c.source_app, 1, 256), ' ' || char(9, 10, 13)), '') AS name
                    FROM clips c WHERE \(Self.visible)
                      AND length(CAST(c.source_bundle AS BLOB)) BETWEEN 1 AND 512
                )
                SELECT bundle, name FROM (
                    SELECT bundle, name, row_number() OVER (
                        PARTITION BY bundle ORDER BY name IS NULL, created_at DESC, id DESC
                    ) AS rank FROM sources
                ) WHERE rank = 1
                """)
            var applications: [HistorySourceApp] = []
            let invalid = CharacterSet.whitespacesAndNewlines.union(.controlCharacters)
            while try query.next() {
                guard let bundle = query.text(0), bundle.rangeOfCharacter(from: invalid) == nil else { continue }
                applications.append(HistorySourceApp(bundleID: bundle, name: query.text(1)))
            }
            return applications
        }
    }

    /// Use the native text field for imported clips even if the available clipboard formats differ.
    /// Do not fetch image and file blobs just to populate a column in the table.
    private static let databaseBody = """
        CASE f.body_mode
            WHEN 0 THEN CASE
                WHEN f.imported = 1 THEN NULL
                WHEN length(CAST(c.excerpt AS BLOB)) >= 2730 AND c.kind <> 'image' THEN
                    coalesce(openclipboard_database_body((SELECT p.data FROM clip_payloads p WHERE p.clip_id = c.id),
                                                         c.kind), c.excerpt)
                ELSE c.excerpt END
            WHEN 1 THEN c.excerpt
            WHEN 3 THEN f.body
            ELSE coalesce(openclipboard_database_body(
                (SELECT p.data FROM clip_payloads p WHERE p.clip_id = c.id), c.kind), c.excerpt)
        END
        """

    private static let databaseLists = """
        coalesce((SELECT group_concat(name, ', ') FROM (
            SELECT ? AS name, 0 AS rank, 0 AS position, 0 AS id WHERE c.pinned = 1
            UNION ALL
            SELECT l.name, 1, l.position, l.id FROM memberships member JOIN lists l ON l.id = member.list_id
            WHERE member.entry_id = c.id AND l.rule IS NULL
            ORDER BY 2, 3, 4
        )), '')
        """

    public func databasePage(search: DatabaseSearch = .recordID(""), listID: Int64? = nil,
                             pinnedOnly: Bool = false, pinnedListName: String = "📌", sort: [DatabaseSort] = [],
                             offset: Int = 0, limit: Int = 100,
                             cancellation: HistorySearchCancellation? = nil) throws -> DatabasePage {
        let content: String
        if case .content(let value) = search { content = value } else { content = "" }
        return try withEntryQuery(search: content, searchScope: .includingSource, kind: nil,
                                  pasteNowUniformType: nil, listID: listID, pinnedOnly: pinnedOnly, since: nil,
                                  excludingHiddenFromHistory: false, cancellation: cancellation,
                                  requiresSnapshot: true) { match, reader in
            try Self.installDatabaseFunctions(on: reader)
            var bindings = match.bindings
            var condition = match.whereClause
            var readsBody = false
            switch search {
            case .recordID(let value) where !value.isEmpty:
                condition += " AND instr(CAST(c.id AS TEXT), ?) > 0"
                bindings.append(.text(value))
            case .exactID(let id):
                condition += " AND c.id = ?"
                bindings.append(.integer(id))
            case .text(let value) where !value.isEmpty:
                condition += " AND openclipboard_database_contains(\(Self.databaseBody), ?)"
                bindings.append(.text(value))
                readsBody = true
            default: break
            }

            var ordering: [String] = []
            var seen = Set<DatabaseSort.Column>()
            for descriptor in sort where seen.insert(descriptor.column).inserted {
                let key: String
                switch descriptor.column {
                case .timestamp: key = "c.created_at"
                case .text:
                    readsBody = true
                    key = "\(Self.databaseBody) COLLATE openclipboard_natural"
                case .textLength:
                    readsBody = true
                    key = "openclipboard_character_count(\(Self.databaseBody))"
                case .list:
                    key = "\(Self.databaseLists) COLLATE openclipboard_natural"
                    bindings.append(.text(pinnedListName))
                }
                ordering.append(key + (descriptor.ascending ? " ASC" : " DESC"))
            }
            if !seen.contains(.timestamp) { ordering.append("c.created_at DESC") }
            ordering.append("c.id DESC")
            let fields = readsBody ? "LEFT JOIN clip_pastenow_fields f ON f.clip_id = c.id" : ""
            let result = try reader.statement("""
                SELECT c.id FROM clips c \(match.joins) \(fields) \(condition)
                ORDER BY \(ordering.joined(separator: ", "))
                """, bindings)
            var ids: [Int64] = []
            while try result.next() { ids.append(result.integer(0)) }
            let start = ids.indices.contains(offset) ? offset : 0
            let pageIDs = Array(ids.dropFirst(start).prefix(max(0, limit)))
            let rows = try readDatabaseRows(pageIDs, from: reader, pinnedListName: pinnedListName, cancellation: cancellation)
            return DatabasePage(orderedIDs: ids, offset: start, rows: rows)
        } ?? DatabasePage(orderedIDs: [], offset: 0, rows: [])
    }

    /// Refill an already ordered table by ID. A removed clip can never be replaced by its new neighbor.
    public func databaseRows(ids: [Int64], pinnedListName: String = "📌",
                             cancellation: HistorySearchCancellation? = nil) throws -> [DatabaseRow] {
        try cancellation?.checkCancellation()
        let reader = try synchronized { try databaseReader(cancellation: cancellation) }
        return try reader.withSearchCancellation(cancellation) {
            try Self.installDatabaseFunctions(on: reader)
            return try readDatabaseRows(ids, from: reader, pinnedListName: pinnedListName, cancellation: cancellation)
        }
    }

    /// Establish the WAL snapshot while holding the store lock, then release it before
    /// decoding any text. The pending undo batch belongs to the writer's TEMP schema.
    func databaseReader(cancellation: HistorySearchCancellation?) throws -> SQLiteConnection {
        try cancellation?.checkCancellation()
        let reader = try SQLiteConnection(url: url, writable: false)
        try reader.execute("""
            PRAGMA trusted_schema = OFF;
            PRAGMA cache_size = -512;
            CREATE TEMP TABLE pending_deletions(id INTEGER, hide_only INTEGER, PRIMARY KEY(id, hide_only)) WITHOUT ROWID;
            """)
        let pending = try connection.statement("SELECT id, hide_only FROM temp.pending_deletions")
        var batch: [SQLiteValue] = []
        func flush() throws {
            guard !batch.isEmpty else { return }
            let values = Array(repeating: "(?,?)", count: batch.count / 2).joined(separator: ",")
            try reader.run("INSERT INTO temp.pending_deletions VALUES \(values)", batch)
            batch.removeAll(keepingCapacity: true)
        }
        while try pending.next() {
            batch.append(.integer(pending.integer(0)))
            batch.append(.integer(pending.integer(1)))
            if batch.count == 500 {
                try cancellation?.checkCancellation()
                try flush()
            }
        }
        try flush()
        try reader.execute("PRAGMA query_only = ON; BEGIN")
        _ = try reader.scalar("SELECT count(*) FROM sqlite_master")
        return reader
    }

    private func readDatabaseRows(_ ids: [Int64], from reader: SQLiteConnection, pinnedListName: String,
                                  cancellation: HistorySearchCancellation?) throws -> [DatabaseRow] {
        var results: [DatabaseRow] = []
        for start in stride(from: 0, to: ids.count, by: 256) {
            let batch = ids[start...].prefix(256)
            let query = try reader.statement("""
                SELECT \(Self.summaryColumns), \(Self.databaseLists), \(Self.databaseBody)
                FROM clips c LEFT JOIN clip_pastenow_fields f ON f.clip_id = c.id
                WHERE c.id IN (\(Self.placeholders(batch.count))) AND \(Self.visible)
                """, [.text(pinnedListName)] + batch.map(SQLiteValue.integer))
            var byID: [Int64: DatabaseRow] = [:]
            while try query.next() {
                try cancellation?.checkCancellation()
                let clip = try summary(query)
                let body = query.text(12)
                let display = body.map { text -> String in
                    guard text.utf8.count > 4_096 else { return text }
                    let end = text.utf8.index(text.startIndex, offsetBy: 4_096)
                    var boundary = end
                    while boundary > text.startIndex && text.utf8[boundary] & 0xc0 == 0x80 {
                        text.utf8.formIndex(before: &boundary)
                    }
                    return String(text[..<boundary])
                }
                byID[clip.id] = DatabaseRow(clip: clip, text: display, textLength: body?.count ?? 0,
                                             listNames: query.text(11) ?? "")
            }
            results += batch.compactMap { byID[$0] }
        }
        return results
    }

    /// SQLite length() counts Unicode scalar values and stops at NUL. Swift's count measures
    /// extended grapheme clusters, including an entire emoji sequence as one character.
    private static func installDatabaseFunctions(on connection: SQLiteConnection) throws {
        let flags = SQLITE_UTF8 | SQLITE_DETERMINISTIC
        try connection.check(sqlite3_create_function_v2(connection.handle, "openclipboard_database_body", 2, flags, nil,
            { context, _, args in
                guard let context, let arg = args?[0], let bytes = sqlite3_value_blob(arg) else { return }
                withDatabasePool {
                    let data = Data(bytes: bytes, count: Int(sqlite3_value_bytes(arg)))
                    guard let payload = try? HistoryStore.decodePayload(data),
                          let kind = databaseString(args?[1]).flatMap(ClipKind.init(rawValue:)),
                          let text = HistoryStore.legacySearchBody(for: payload, kind: kind)
                            ?? HistoryStore.pasteNowLocalSubject(payload).body else { return }
                    let transient = unsafeBitCast(-1, to: sqlite3_destructor_type.self)
                    text.withCString {
                        sqlite3_result_text64(context, $0, UInt64(text.utf8.count), transient, UInt8(SQLITE_UTF8))
                    }
                }
            }, nil, nil, nil))
        try connection.check(sqlite3_create_function_v2(connection.handle, "openclipboard_character_count", 1, flags, nil,
            { context, _, args in
                sqlite3_result_int64(context, Int64(databaseString(args?[0])?.count ?? 0))
            }, nil, nil, nil))
        try connection.check(sqlite3_create_function_v2(connection.handle, "openclipboard_database_contains", 2, flags, nil,
            { context, _, args in
                let match = withDatabasePool {
                    // Match a SQLite-backed Core Data CONTAINS[cd] fetch. Its text operands
                    // end at the first NUL, and matches can start inside a Swift Character.
                    guard let body = sqlite3_value_text(args?[0]), let query = sqlite3_value_text(args?[1]),
                          query.pointee != 0 else { return false }
                    let value = String(cString: body) as NSString
                    let options: NSString.CompareOptions = [.literal, .caseInsensitive, .diacriticInsensitive, .widthInsensitive]
                    return value.range(of: String(cString: query), options: options).location != NSNotFound
                }
                sqlite3_result_int(context, match ? 1 : 0)
            }, nil, nil, nil))
        try connection.check(sqlite3_create_collation_v2(connection.handle, "openclipboard_natural", SQLITE_UTF8, nil,
            { _, leftCount, left, rightCount, right in
                withDatabasePool {
                    let a = String(decoding: UnsafeRawBufferPointer(start: left, count: Int(leftCount)), as: UTF8.self)
                    let b = String(decoding: UnsafeRawBufferPointer(start: right, count: Int(rightCount)), as: UTF8.self)
                    return Int32(a.localizedStandardCompare(b).rawValue)
                }
            }, nil))
    }
}

private func databaseString(_ value: OpaquePointer?) -> String? {
    guard let bytes = sqlite3_value_text(value) else { return nil }
    return String(decoding: UnsafeBufferPointer(start: bytes, count: Int(sqlite3_value_bytes(value))), as: UTF8.self)
}

private func withDatabasePool<T>(_ work: () -> T) -> T {
    #if canImport(Darwin)
    return autoreleasepool(invoking: work)
    #else
    return work()
    #endif
}
