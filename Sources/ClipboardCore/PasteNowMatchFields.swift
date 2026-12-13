import Foundation

enum PasteNowBodyMode: Int64 {
    case none = 0
    case excerpt = 1
    case payload = 2
    case stored = 3
}

extension HistoryStore {
    static let pasteNowMatchSchema = """
        CREATE TABLE IF NOT EXISTS clip_pastenow_fields (
            clip_id INTEGER PRIMARY KEY REFERENCES clips(id) ON DELETE CASCADE,
            body_mode INTEGER NOT NULL CHECK (body_mode BETWEEN 0 AND 3),
            is_file_url INTEGER NOT NULL CHECK (is_file_url IN (0, 1)),
            body TEXT,
            imported INTEGER NOT NULL CHECK (imported IN (0, 1)),
            CHECK ((body_mode = 3) = (body IS NOT NULL))
        );
        """

    /// Keeps an exact local matching subject without duplicating the original payload.
    func indexPasteNowFields(for payload: ClipboardPayload, excerpt: String?, id: Int64) throws {
        let filePath = Self.pasteNowFilePath(payload)
        let mode: PasteNowBodyMode
        if let filePath {
            mode = excerpt.map { filePath.utf8.elementsEqual($0.utf8) } == true ? .excerpt : .payload
        } else if let plain = Self.pasteNowPlainData(payload).first {
            mode = excerpt.map { plain.elementsEqual($0.utf8) } == true ? .excerpt : .payload
        } else {
            mode = .none
        }
        try connection.run("""
            INSERT INTO clip_pastenow_fields (clip_id, body_mode, is_file_url, body, imported) VALUES (?, ?, ?, NULL, 0)
            ON CONFLICT(clip_id) DO UPDATE SET body_mode = excluded.body_mode, is_file_url = excluded.is_file_url,
                                               body = NULL, imported = 0
            """, [.integer(id), .integer(mode.rawValue), .integer(filePath == nil ? 0 : 1)])
    }

    /// Imported fields and local link groups can differ from the plain text representation.
    func savePasteNowFields(body: String?, isFileURL: Bool, id: Int64, imported: Bool = true) throws {
        try connection.run("""
            INSERT INTO clip_pastenow_fields (clip_id, body_mode, is_file_url, body, imported)
            SELECT c.id,
                   CASE WHEN ?1 IS NULL THEN 0 WHEN c.excerpt = ?1 COLLATE BINARY THEN 1 ELSE 3 END,
                   ?2, CASE WHEN c.excerpt = ?1 COLLATE BINARY THEN NULL ELSE ?1 END, ?4
            FROM clips c WHERE c.id = ?3
            ON CONFLICT(clip_id) DO UPDATE SET body_mode = excluded.body_mode, is_file_url = excluded.is_file_url,
                                               body = excluded.body, imported = excluded.imported
            """, [.textOrNull(body), .integer(isFileURL ? 1 : 0), .integer(id), .integer(imported ? 1 : 0)])
    }

    /// Called by explicit imports of compatible rules, inside the import transaction.
    func backfillPasteNowFields() throws {
        var afterID: Int64 = 0
        while true {
            let ids = try pasteNowIDsWithoutFields(after: afterID)
            guard let last = ids.last else { return }
            for id in ids {
                #if canImport(Darwin)
                try autoreleasepool { try backfillPasteNowFields(for: id) }
                #else
                try backfillPasteNowFields(for: id)
                #endif
            }
            afterID = last
        }
    }

    private func pasteNowIDsWithoutFields(after id: Int64) throws -> [Int64] {
        let query = try connection.statement("""
            SELECT c.id FROM clips c JOIN clip_payloads p ON p.clip_id = c.id
            WHERE c.id > ? AND NOT EXISTS (SELECT 1 FROM clip_pastenow_fields f WHERE f.clip_id = c.id)
                AND c.id NOT IN (SELECT clip_id FROM quarantined_payloads)
            ORDER BY c.id LIMIT 256
            """, [.integer(id)])
        var ids: [Int64] = []
        while try query.next() { ids.append(query.integer(0)) }
        return ids
    }

    private func backfillPasteNowFields(for id: Int64) throws {
        let row = try connection.statement("""
            SELECT c.excerpt, p.data FROM clips c JOIN clip_payloads p ON p.clip_id = c.id WHERE c.id = ?
            """, [.integer(id)])
        guard try row.next(), let encoded = row.blob(1), let payload = try? Self.decodePayload(encoded) else { return }
        try indexPasteNowFields(for: payload, excerpt: row.text(0), id: id)
    }

    static func pasteNowLocalSubject(_ payload: ClipboardPayload) -> (body: String?, isFileURL: Bool) {
        if let path = pasteNowFilePath(payload) { return (path, true) }
        let text = pasteNowPlainData(payload).lazy.compactMap { String(data: $0, encoding: .utf8) }.first
        return (text, false)
    }

    private static func pasteNowFilePath(_ payload: ClipboardPayload) -> String? {
        payload.items.lazy.flatMap(\.representations).compactMap { representation -> String? in
            guard representation.type == "public.file-url",
                  let value = String(data: representation.data, encoding: .utf8),
                  let url = URL(string: value), url.isFileURL else { return nil }
            return url.path
        }.first
    }

    private static func pasteNowPlainData(_ payload: ClipboardPayload) -> [Data] {
        payload.items.lazy.flatMap(\.representations).compactMap { representation in
            representation.type == "public.utf8-plain-text" ? representation.data : nil
        }
    }
}
