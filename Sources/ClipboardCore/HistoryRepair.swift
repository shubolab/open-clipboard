import CSQLite
import Foundation

extension HistoryStoreError {
    public var indicatesDatabaseCorruption: Bool {
        guard case .sqlite(let code, _) = self else { return false }
        let primary = code & 0xff
        return primary == SQLITE_CORRUPT || primary == SQLITE_NOTADB
    }
}

extension HistoryStore {
    func quarantinePayload(id: Int64) throws {
        try connection.run("INSERT OR IGNORE INTO quarantined_payloads(clip_id) VALUES (?)", [.integer(id)])
    }

    func quarantineUnreadablePayloads() throws {
        try transaction {
            let invalid: [Int64] = try {
                let query = try connection.statement("""
                    SELECT c.id, p.data FROM clips c LEFT JOIN clip_payloads p ON p.clip_id = c.id
                    WHERE c.id NOT IN (\(Self.pendingDeletionIDs))
                        AND c.id NOT IN (SELECT clip_id FROM quarantined_payloads)
                    """)
                var ids: [Int64] = []
                while try query.next() {
                    guard let data = query.blob(1), (try? Self.decodePayload(data)) != nil else {
                        ids.append(query.integer(0))
                        continue
                    }
                }
                return ids
            }()
            for id in invalid { try quarantinePayload(id: id) }
        }
    }

    func inactivePayloadIDsForArchive() throws -> [Int64] {
        try synchronized {
            let query = try connection.statement("""
                SELECT id FROM (\(Self.pendingDeletionIDs))
                UNION SELECT clip_id FROM quarantined_payloads
                """)
            var ids: [Int64] = []
            while try query.next() { ids.append(query.integer(0)) }
            return ids
        }
    }

    /// Changes only the automatic display title. A new capture, edit, or manual rename invalidates the request.
    @discardableResult
    public func updateLinkTitle(_ title: String, id: Int64, ifTitleIs expectedTitle: String,
                                capturedAt date: Date) throws -> Bool {
        let normalized = String(decoding: title.trimmingCharacters(in: .whitespacesAndNewlines).utf8.prefix(1_024), as: UTF8.self)
        guard !normalized.isEmpty else { return false }
        let expected = String(decoding: expectedTitle.utf8.prefix(1_024), as: UTF8.self)
        return try transaction {
            let query = try connection.statement("""
                SELECT c.title, c.source_app, c.source_bundle FROM clips c
                WHERE c.id = ? AND c.kind = 'link' AND c.custom_title = 0 AND c.created_at = ?
                    AND c.id NOT IN (\(Self.pendingDeletionIDs))
                    AND c.id NOT IN (SELECT clip_id FROM quarantined_payloads)
                """, [.integer(id), .real(date.timeIntervalSince1970)])
            guard try query.next(), query.text(0) == expected, normalized != expected else { return false }
            let search = Self.metadata(title: normalized, sourceApp: query.text(1), bundleID: query.text(2))
            try connection.run("UPDATE clips SET title = ?, search_metadata = ? WHERE id = ?",
                               [.text(normalized), .text(search), .integer(id)])
            return true
        }
    }
}

public enum HistoryLocation {
    private static let originalFilename = "history.sqlite"
    private static let activeFilename = "active-history-name"
    private static let replacementPrefix = "history-recovered-"
    private static let replacementExtension = ".sqlite"

    public static func activeURL(in directory: URL) throws -> URL {
        let pointer = directory.appendingPathComponent(activeFilename)
        let name: String
        do {
            let handle = try FileHandle(forReadingFrom: pointer)
            defer { try? handle.close() }
            guard let bytes = try handle.read(upToCount: 81), bytes.count <= 80,
                  let value = String(data: bytes, encoding: .utf8) else {
                throw CocoaError(.fileReadCorruptFile)
            }
            name = value
        } catch let error as CocoaError where error.code == .fileNoSuchFile || error.code == .fileReadNoSuchFile {
            return directory.appendingPathComponent(originalFilename)
        }
        guard name.hasPrefix(replacementPrefix), name.hasSuffix(replacementExtension),
              UUID(uuidString: String(name.dropFirst(replacementPrefix.count).dropLast(replacementExtension.count))) != nil
        else { throw CocoaError(.fileReadCorruptFile) }
        let candidate = directory.appendingPathComponent(name)
        let details = try candidate.resourceValues(forKeys: [.isRegularFileKey, .isSymbolicLinkKey])
        guard details.isRegularFile == true, details.isSymbolicLink != true else { throw CocoaError(.fileReadCorruptFile) }
        return candidate
    }

    /// Switches to an empty database after it opens successfully, preserving all files of the previous database.
    public static func startFresh(in directory: URL) throws -> HistoryStore {
        _ = try activeURL(in: directory)
        let name = replacementPrefix + UUID().uuidString + replacementExtension
        let store = try HistoryStore(url: directory.appendingPathComponent(name))
        try Data(name.utf8).write(to: directory.appendingPathComponent(activeFilename), options: .atomic)
        return store
    }
}
