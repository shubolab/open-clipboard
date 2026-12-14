import Foundation

extension HistoryStore {
    func installSearchOverflow(databaseTextEncoding: String.Encoding) throws {
        try transaction {
            let hasOverflow = try connection.scalar("SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 'clip_search_overflow'") == 1
            try connection.execute(Self.searchOverflowSchema)
            try connection.execute("""
                CREATE TABLE IF NOT EXISTS clip_search_overflow_pending (
                    clip_id INTEGER PRIMARY KEY REFERENCES clips(id) ON DELETE CASCADE
                );
                """)
            if !hasOverflow {
                // A body long enough to overflow also filled the old 4 KiB preview.
                // A three-byte UTF-8 character takes two bytes in a UTF-16 database.
                let minimumStoredPreviewBytes: Int64 = databaseTextEncoding == .utf8 ? 4_096 : 2_730
                try connection.run("""
                    INSERT INTO clip_search_overflow_pending(clip_id)
                    SELECT id FROM clips WHERE length(CAST(excerpt AS BLOB)) >= ?
                    """, [.integer(minimumStoredPreviewBytes)])
            }
            hasPendingSearchOverflow = try connection.scalar("SELECT 1 FROM clip_search_overflow_pending LIMIT 1") == 1
        }
    }

    static func usesSearchOverflow(_ condition: SmartListRule.Condition) -> Bool {
        switch condition {
        case .historySearch, .containsText: return true
        default: return false
        }
    }

    func recoverPendingSearchOverflow(cancellation: HistorySearchCancellation?) throws {
        guard hasPendingSearchOverflow else { return }
        while true {
            try cancellation?.checkCancellation()
            let ids: [Int64] = try {
                let rows = try connection.statement("SELECT clip_id FROM clip_search_overflow_pending ORDER BY clip_id LIMIT 16")
                var ids: [Int64] = []
                while try rows.next() { ids.append(rows.integer(0)) }
                return ids
            }()
            guard !ids.isEmpty else {
                hasPendingSearchOverflow = false
                return
            }
            try transaction {
                for id in ids {
                    try cancellation?.checkCancellation()
                    #if canImport(Darwin)
                    try autoreleasepool { try recoverPendingSearchOverflow(id: id) }
                    #else
                    try recoverPendingSearchOverflow(id: id)
                    #endif
                }
            }
        }
    }

    func recoverPendingSearchOverflow(id: Int64) throws {
        guard hasPendingSearchOverflow else { return }
        let row = try connection.statement("""
            SELECT c.kind, c.excerpt, c.search_text,
                CASE WHEN f.imported = 1 AND f.body_mode = 3 THEN f.body END,
                CASE WHEN f.imported = 1 AND f.body_mode = 3 THEN NULL ELSE p.data END
            FROM clip_search_overflow_pending q JOIN clips c ON c.id = q.clip_id
            LEFT JOIN clip_pastenow_fields f ON f.clip_id = c.id
            LEFT JOIN clip_payloads p ON p.clip_id = c.id
            WHERE c.id = ? AND c.id NOT IN (SELECT clip_id FROM quarantined_payloads)
            """, [.integer(id)])
        guard try row.next(), let kind = row.text(0).flatMap(ClipKind.init(rawValue:)),
              let indexed = row.text(2) else {
            try connection.run("DELETE FROM clip_search_overflow_pending WHERE clip_id = ?", [.integer(id)])
            return
        }
        let importedBody = row.text(3)
        let payload = row.blob(4).flatMap { try? Self.decodePayload($0) } ?? .init(items: [])
        try recoverSearchOverflow(for: payload, excerpt: row.text(1), indexedPrefix: indexed,
                                  kind: kind, importedBody: importedBody, id: id)
    }

    func recoverSearchOverflow(for payload: ClipboardPayload, excerpt: String?, indexedPrefix: String,
                               kind: ClipKind, importedBody: String?, id: Int64, clearingExisting: Bool = true) throws {
        let body: String?
        if let excerpt, excerpt.utf8.count >= 4_096,
           let candidate = importedBody ?? Self.legacySearchBody(for: payload, kind: kind),
           candidate.utf8.count > Self.searchBodyPrefixBytes,
           String(decoding: candidate.utf8.prefix(4_096), as: UTF8.self).utf8.elementsEqual(excerpt.utf8),
           Self.searchable(candidate).utf8.elementsEqual(indexedPrefix.utf8) {
            body = candidate
        } else {
            body = nil
        }
        try replaceSearchOverflow(body, id: id, clearingExisting: clearingExisting)
    }

    static func legacySearchBody(for payload: ClipboardPayload, kind: ClipKind) -> String? {
        // A file group may advertise both a list of paths and a string
        // fallback. Avoid building two copies of the same expanded group.
        if kind == .file, let paths = joinedLegacyText(payload.items.compactMap({ legacyFileText($0.representations) })) {
            return paths
        }
        let plain = joinedLegacyText(payload.items.compactMap(legacyPlainText))
        if kind == .link, let url = legacyLink(in: payload) {
            if let plain, plain != url { return plain + "\n" + url }
            return url
        }
        return plain
    }

    private static func legacyPlainText(_ item: ClipboardItem) -> String? {
        let representations = item.representations
        for type in ["public.utf8-plain-text", "public.url"] {
            if let representation = representations.first(where: { $0.type == type }) {
                return legacyDecodeText(representation.data)
            }
        }
        if let paths = legacyFileText(representations) { return paths }
        if representations.contains(where: { $0.type == "public.rtf" && $0.data.count <= 1_048_576 }) { return nil }
        return representations.first(where: {
            ["public.utf16-plain-text", "public.utf16-external-plain-text", "public.plain-text"].contains($0.type)
        }).flatMap { legacyDecodeText($0.data) }
    }

    private static func legacyFileText(_ representations: [ClipboardRepresentation]) -> String? {
        var text = ""
        var hasPath = false
        let valid = visitLegacyFilePaths(representations) { path in
            if hasPath { text.append("\n") }
            text.append(path)
            hasPath = true
            return true
        }
        return valid && hasPath ? text : nil
    }

    /// A binary property list can reuse one long name thousands of times.
    /// Bridge and normalize only the current path. The visitor returns false
    /// to finish a successful search early. A malformed list returns false
    /// from this method so the caller can discard partial results.
    package static func visitLegacyFilePaths(_ representations: [ClipboardRepresentation],
                                             _ visit: (String) throws -> Bool) rethrows -> Bool {
        var modern = false
        for representation in representations where representation.type == "public.file-url" {
            guard let text = legacyDecodeText(representation.data),
                  let url = URL(string: text), url.isFileURL else { continue }
            modern = true
            if try !visit(url.path) { return true }
        }
        guard !modern, let legacy = representations.first(where: { $0.type == "NSFilenamesPboardType" }) else {
            return true
        }
        guard let paths = (try? PropertyListSerialization.propertyList(from: legacy.data, format: nil)) as? NSArray else {
            return false
        }
        for index in 0..<paths.count {
            let proceed = try withFilePathPool { () throws -> Bool? in
                guard let path = paths[index] as? String else { return nil }
                // Do not probe directories on a possibly offline volume.
                return try visit(URL(fileURLWithPath: path, isDirectory: path.hasSuffix("/")).path)
            }
            guard let proceed else { return false }
            if !proceed { break }
        }
        return true
    }

    private static func withFilePathPool<T>(_ work: () throws -> T) rethrows -> T {
        #if canImport(Darwin)
        return try autoreleasepool(invoking: work)
        #else
        return try work()
        #endif
    }

    private static func legacyLink(in payload: ClipboardPayload) -> String? {
        let urls = payload.items.lazy.flatMap(\.representations).filter { $0.type == "public.url" }
        if let url = urls.compactMap({ legacyDecodeText($0.data) }).first(where: { !$0.isEmpty }) { return url }
        let webTypes = ["WebURLsWithTitlesPboardType", "dyn.ah62d4rv4gu8zs3pcnzme2641rf4guzdmsv0gn64uqm10c6xenv61a3k"]
        for item in payload.items {
            guard let representation = item.representations.first(where: { webTypes.contains($0.type) }),
                  representation.data.count <= 32_768,
                  let arrays = (try? PropertyListSerialization.propertyList(from: representation.data, format: nil)) as? [[String]],
                  arrays.count == 2, arrays[0].count == arrays[1].count else { continue }
            if let url = arrays[0].first { return url }
        }
        return nil
    }

    private static func legacyDecodeText(_ data: Data) -> String? {
        String(data: data, encoding: .utf8) ?? String(data: data, encoding: .utf16)
    }

    private static func joinedLegacyText(_ parts: [String]) -> String? {
        parts.count <= 1 ? parts.first : parts.joined(separator: "\n")
    }
}
