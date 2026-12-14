import Foundation

extension HistoryStore {
    /// The platform parser returns the complete, bounded text of a valid link group.
    /// It runs on capture and maintenance queues and must not perform I/O.
    public func setGroupedLinkTextProvider(_ provider: @escaping @Sendable (ClipboardPayload) -> String?) {
        synchronized { groupedLinkTextProvider = provider }
    }

    func saveGroupedLinkFields(_ text: String, id: Int64, hasText: Bool) throws {
        try savePasteNowFields(body: text, isFileURL: false, id: id, imported: false)
        try savePasteNowTypes(.init(primary: "public.url", secondary: hasText ? "public.text" : nil),
                              id: id, imported: false)
    }

    /// Imported subjects and types are authoritative. In particular, an imported
    /// subject may refer to the original excerpt instead of storing a second copy.
    /// The ordinary search index can still include the remaining addresses.
    @discardableResult
    func refreshGroupedLinkIndexes(_ text: String, id: Int64) throws -> Bool {
        let excerpt = Self.bounded(text, bytes: 4_096)
        let search = Self.searchable(text)
        let row = try connection.statement("""
            SELECT t.primary_type = 'public.text' OR t.secondary_type = 'public.text',
                   c.excerpt = ?2 AND t.primary_type = 'public.url'
                   AND f.is_file_url = 0 AND CASE f.body_mode WHEN 1 THEN c.excerpt WHEN 3 THEN f.body END = ?4,
                   f.imported = 1 OR t.imported = 1, instr(c.search_text, ?3) > 0, instr(?3, c.search_text) > 0
            FROM clips c LEFT JOIN clip_pastenow_fields f ON f.clip_id = c.id
            LEFT JOIN clip_pastenow_types t ON t.clip_id = c.id
            WHERE c.id = ?1 AND c.kind = 'link'
            """, [.integer(id), .text(excerpt), .text(search), .text(text)])
        guard try row.next() else { return false }
        let hasText = row.integer(0) == 1
        let imported = row.integer(2) == 1
        let indexed = row.integer(3) == 1
        if indexed && (imported || row.integer(1) == 1) { return false }
        if !imported, row.integer(4) == 1 {
            try connection.run("UPDATE clips SET excerpt = ?, search_text = ? WHERE id = ?",
                               [.text(excerpt), .text(search), .integer(id)])
            try replaceSearchOverflow(text, id: id)
        } else {
            // Imported captions and older browser descriptions may differ from
            // the current link labels. Keep their terms and any indexed tail.
            try recoverPendingSearchOverflow(id: id)
            if !indexed {
                try connection.run("UPDATE clips SET search_text = search_text || char(10) || ? WHERE id = ?",
                                   [.text(search), .integer(id)])
            }
            if imported { return true }
            try connection.run("UPDATE clips SET excerpt = ? WHERE id = ?", [.text(excerpt), .integer(id)])
        }
        try saveGroupedLinkFields(text, id: id, hasText: hasText)
        return true
    }

    /// Load just the fields the link parser needs, never the browser icons.
    /// An oversized bookmark list cannot be replaced by its first compatibility URL.
    static func linkGroupPayload(_ items: [[BinaryPayloadRanges.Format]], from blob: PayloadBlob) throws -> ClipboardPayload? {
        var remaining = 131_072
        var result: [ClipboardItem] = []
        for item in items {
            try Task.checkCancellation()
            var fields: [ClipboardRepresentation] = []
            let hasURL = item.contains { $0.type == "public.url" }
            for format in item {
                let count = format.range.count
                switch format.type {
                case "public.url":
                    guard count <= 8_192 else { return nil }
                case "public.url-name":
                    guard count <= 8_192 else { continue }
                case "public.utf8-plain-text":
                    if hasURL && count > 8_192 { continue }
                case "WebURLsWithTitlesPboardType", "dyn.ah62d4rv4gu8zs3pcnzme2641rf4guzdmsv0gn64uqm10c6xenv61a3k":
                    guard count <= 32_768 else { return nil }
                default: continue
                }
                guard count <= remaining else { return nil }
                remaining -= count
                fields.append(.init(type: format.type, data: try blob.data(format.range)))
            }
            guard !fields.isEmpty else { return nil }
            result.append(.init(representations: fields))
        }
        return ClipboardPayload(items: result)
    }

    private enum GroupedLinkSource {
        case bytes(Data)
        case revision(String)
    }

    /// Work backwards through pre-upgrade rows once. A link group may have no
    /// indexed native type at all, so use the clip kind before reading any blob.
    public func maintainGroupedLinkIndexes() throws -> Bool {
        guard let provider = synchronized({ groupedLinkTextProvider }) else { return false }
        let page = try synchronized { try groupedLinkPage() }
        guard let page else { return false }
        var changed = false
        var reader: SQLiteConnection?
        for (id, source) in page.snapshots {
            let payload: ClipboardPayload?
            switch source {
            case .bytes(let bytes):
                payload = try? Self.decodePayload(bytes)
            case .revision(let revision):
                if reader == nil { reader = try synchronized { try databaseReader(cancellation: nil) } }
                guard let reader, try reader.scalar("SELECT 1 FROM clip_payload_layouts WHERE clip_id = ? AND revision = ?",
                                                     [.integer(id), .text(revision)]) == 1 else { continue }
                let blob = try PayloadBlob(reader: reader, id: id)
                guard let items = try blob.formats() else { continue }
                payload = try Self.linkGroupPayload(items, from: blob)
            }
            guard let payload, let text = provider(payload) else { continue }
            try transaction {
                // Decoding ran outside the writer lock. An edit can retain the same ID and size.
                let current: Int64?
                switch source {
                case .bytes(let bytes):
                    current = try connection.scalar("""
                        SELECT 1 FROM clip_payloads p JOIN clips c ON c.id = p.clip_id
                        WHERE p.clip_id = ? AND \(Self.visible) AND p.data = ?
                        """, [.integer(id), .blob(bytes)])
                case .revision(let revision):
                    current = try connection.scalar("""
                        SELECT 1 FROM clip_payload_layouts l JOIN clips c ON c.id = l.clip_id
                        WHERE l.clip_id = ? AND \(Self.visible) AND l.revision = ?
                        """, [.integer(id), .text(revision)])
                }
                guard current == 1 else { return }
                if try refreshGroupedLinkIndexes(text, id: id) { changed = true }
            }
        }
        try synchronized {
            try connection.run("UPDATE grouped_link_progress_v2 SET next_id = MIN(next_id, ?)", [.integer(page.nextID)])
        }
        return changed
    }

    private func groupedLinkPage() throws -> (nextID: Int64, snapshots: [(Int64, GroupedLinkSource)])? {
        // The first cursor only covered single WebKit items. Start one fresh
        // pass on upgrade, even if that cursor already reached zero.
        try connection.execute("""
            CREATE TABLE IF NOT EXISTS grouped_link_progress_v2 AS SELECT IFNULL(MAX(id), 0) AS next_id FROM clips
            """)
        guard let start = try connection.scalar("SELECT next_id FROM grouped_link_progress_v2"), start > 0 else { return nil }
        let rows = try connection.statement("""
            SELECT c.id, c.kind = 'link' FROM clips c WHERE c.id BETWEEN 1 AND ? ORDER BY c.id DESC LIMIT 2048
            """, [.integer(start)])
        let read = try connection.statement("""
            SELECT CASE WHEN length(p.data) <= 131072 THEN p.data END, l.revision
            FROM clip_payloads p LEFT JOIN clip_payload_layouts l ON l.clip_id = p.clip_id
            WHERE p.clip_id = ? AND typeof(p.data) = 'blob' AND length(p.data) > 0
                AND p.clip_id NOT IN (SELECT clip_id FROM quarantined_payloads)
            """)
        var snapshots: [(Int64, GroupedLinkSource)] = []
        var budget = 1_048_576
        var candidates = 0
        var visited = 0
        while try rows.next() {
            let id = rows.integer(0)
            visited += 1
            if rows.integer(1) == 1 {
                candidates += 1
                try read.reset(with: [.integer(id)])
                if try read.next() {
                    if let data = read.blob(0) {
                        snapshots.append((id, .bytes(data)))
                        budget -= data.count
                    } else if let revision = read.text(1) {
                        snapshots.append((id, .revision(revision)))
                        budget -= 131_072
                    }
                }
            }
            if candidates == 64 || budget < 131_072 || visited == 2_048 { return (id - 1, snapshots) }
        }
        return (0, snapshots)
    }
}
