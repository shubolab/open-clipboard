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
    @discardableResult
    func refreshGroupedLinkIndexes(_ text: String, id: Int64) throws -> Bool {
        let excerpt = Self.bounded(text, bytes: 4_096)
        let search = Self.searchable(text)
        let row = try connection.statement("""
            SELECT t.primary_type = 'public.text' OR t.secondary_type = 'public.text',
                   c.excerpt = ?2 AND c.search_text = ?3 AND t.primary_type = 'public.url'
                   AND f.is_file_url = 0 AND CASE f.body_mode WHEN 1 THEN c.excerpt WHEN 3 THEN f.body END = ?4
            FROM clips c LEFT JOIN clip_pastenow_fields f ON f.clip_id = c.id
            LEFT JOIN clip_pastenow_types t ON t.clip_id = c.id
            WHERE c.id = ?1 AND c.kind = 'link' AND IFNULL(f.imported, 0) = 0 AND IFNULL(t.imported, 0) = 0
            """, [.integer(id), .text(excerpt), .text(search), .text(text)])
        guard try row.next(), row.integer(1) != 1 else { return false }
        let hasText = row.integer(0) == 1
        try connection.run("UPDATE clips SET excerpt = ?, search_text = ? WHERE id = ?",
                           [.text(excerpt), .text(search), .integer(id)])
        try replaceSearchOverflow(text, id: id)
        try saveGroupedLinkFields(text, id: id, hasText: hasText)
        return true
    }

    /// Work backwards through pre-upgrade rows once. A link group may have no
    /// indexed native type at all, so use the clip kind before reading any blob.
    public func maintainGroupedLinkIndexes() throws -> Bool {
        guard let provider = synchronized({ groupedLinkTextProvider }) else { return false }
        let page = try synchronized { try groupedLinkPage() }
        guard let page else { return false }
        var changed = false
        for (id, bytes) in page.snapshots {
            guard let payload = try? Self.decodePayload(bytes), let text = provider(payload) else { continue }
            try transaction {
                // Decoding ran outside the writer lock. An edit can retain the same ID and size.
                guard try connection.scalar("""
                    SELECT 1 FROM clip_payloads p JOIN clips c ON c.id = p.clip_id
                    WHERE p.clip_id = ? AND \(Self.visible) AND p.data = ?
                    """, [.integer(id), .blob(bytes)]) == 1 else { return }
                if try refreshGroupedLinkIndexes(text, id: id) { changed = true }
            }
        }
        try synchronized {
            try connection.run("UPDATE grouped_link_progress SET next_id = MIN(next_id, ?)", [.integer(page.nextID)])
        }
        return changed
    }

    private func groupedLinkPage() throws -> (nextID: Int64, snapshots: [(Int64, Data)])? {
        try connection.execute("""
            CREATE TABLE IF NOT EXISTS grouped_link_progress AS SELECT IFNULL(MAX(id), 0) AS next_id FROM clips
            """)
        guard let start = try connection.scalar("SELECT next_id FROM grouped_link_progress"), start > 0 else { return nil }
        let rows = try connection.statement("""
            SELECT c.id, c.kind = 'link' FROM clips c WHERE c.id BETWEEN 1 AND ? ORDER BY c.id DESC LIMIT 2048
            """, [.integer(start)])
        let read = try connection.statement("""
            SELECT data FROM clip_payloads WHERE clip_id = ? AND typeof(data) = 'blob'
                AND length(data) BETWEEN 1 AND 131072 AND clip_id NOT IN (SELECT clip_id FROM quarantined_payloads)
            """)
        var snapshots: [(Int64, Data)] = []
        var budget = 1_048_576
        var candidates = 0
        var visited = 0
        while try rows.next() {
            let id = rows.integer(0)
            visited += 1
            if rows.integer(1) == 1 {
                candidates += 1
                try read.reset(with: [.integer(id)])
                if try read.next(), let data = read.blob(0) {
                    snapshots.append((id, data))
                    budget -= data.count
                }
            }
            if candidates == 64 || budget < 131_072 || visited == 2_048 { return (id - 1, snapshots) }
        }
        return (0, snapshots)
    }
}
