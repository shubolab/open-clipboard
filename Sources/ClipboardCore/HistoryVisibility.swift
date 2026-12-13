import Foundation

extension HistoryStore {
    static let historyVisibilitySchema = """
        CREATE TABLE IF NOT EXISTS hidden_from_history (
            clip_id INTEGER PRIMARY KEY REFERENCES clips(id) ON DELETE CASCADE
        );
        """
    static let hiddenFromHistoryPredicate = """
        (c.id IN (SELECT clip_id FROM hidden_from_history) OR c.id IN (\(pendingHistoryHideIDs)))
        """
    static let ordinaryMembershipPredicate = """
        EXISTS (SELECT 1 FROM memberships m JOIN lists l ON l.id = m.list_id WHERE m.entry_id = c.id AND l.rule IS NULL)
        """

    /// Hides or restores clips in the main history without changing their lists or payloads.
    public func setHiddenFromHistory(_ hidden: Bool, entryIDs: [Int64]) throws {
        guard !entryIDs.isEmpty else { return }
        try transaction { try updateHiddenFromHistory(hidden, entryIDs: entryIDs) }
    }

    /// Updates visibility inside the caller's transaction.
    func updateHiddenFromHistory(_ hidden: Bool, entryIDs: [Int64]) throws {
        let chunkSize = 500
        for start in stride(from: 0, to: entryIDs.count, by: chunkSize) {
            let chunk = entryIDs[start..<min(start + chunkSize, entryIDs.count)]
            let placeholders = Self.placeholders(chunk.count)
            let bindings = chunk.map(SQLiteValue.integer)
            if hidden {
                try connection.run("""
                    INSERT INTO hidden_from_history(clip_id)
                    SELECT id FROM clips WHERE id IN (\(placeholders))
                    ON CONFLICT(clip_id) DO NOTHING
                    """, bindings)
            } else {
                try connection.run("DELETE FROM hidden_from_history WHERE clip_id IN (\(placeholders))", bindings)
                try connection.run("""
                    DELETE FROM temp.pending_deletions WHERE hide_only = 1 AND id IN (\(placeholders))
                    """, bindings)
            }
        }
    }

    /// Clears the main history while preserving pins and hiding clips saved in ordinary lists.
    public func clearHistory() throws {
        try transaction {
            try finalizeDeletion()
            try hideVisibleCollectionMembers()
            try connection.execute("""
                DELETE FROM clips AS c WHERE c.pinned = 0 AND \(Self.visible)
                    AND NOT \(Self.hiddenFromHistoryPredicate) AND NOT (\(Self.ordinaryMembershipPredicate))
                """)
        }
    }

    func hideVisibleCollectionMembers(olderThan timestamp: TimeInterval? = nil) throws {
        let bindings = timestamp.map { [SQLiteValue.real($0)] } ?? []
        let age = timestamp == nil ? "" : "AND c.created_at < ?"
        try connection.run("""
            INSERT INTO hidden_from_history(clip_id)
            SELECT c.id FROM clips c WHERE c.pinned = 0 AND \(Self.visible)
                AND NOT \(Self.hiddenFromHistoryPredicate) AND \(Self.ordinaryMembershipPredicate) \(age)
            ON CONFLICT(clip_id) DO NOTHING
            """, bindings)
    }
}
