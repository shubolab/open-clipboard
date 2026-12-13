import CSQLite

extension HistoryStore {
    static let pendingDeletionIDs = "SELECT id FROM temp.pending_deletions WHERE hide_only = 0"
    static let pendingHistoryHideIDs = "SELECT id FROM temp.pending_deletions WHERE hide_only = 1"

    /// Hides a single batch of up to 10,000 clips. A subsequent valid batch finalizes the earlier one.
    /// Uncommitted deletions are restored when the store closes, including after a crash.
    public func stageDeletion(_ ids: [Int64]) throws {
        _ = try stageDeletion(ids, hidingCollectionMembers: false)
    }

    /// Optionally hide clips saved in ordinary lists while staging unfiled clips for deletion.
    public func stageDeletion(_ ids: [Int64], hidingCollectionMembers: Bool) throws
        -> (deletedIDs: [Int64], hiddenIDs: [Int64]) {
        guard !ids.isEmpty else { return ([], []) }
        guard ids.count <= 10_000 else { throw HistoryStoreError.deletionBatchTooLarge }
        return try transaction {
            let hide = hidingCollectionMembers ? Self.ordinaryMembershipPredicate : "0"
            let visibleInHistory = hidingCollectionMembers ? "AND NOT \(Self.hiddenFromHistoryPredicate)" : ""
            let chunkSize = 500
            for start in stride(from: 0, to: ids.count, by: chunkSize) {
                let chunk = ids[start ..< min(start + chunkSize, ids.count)]
                try connection.run("""
                    INSERT OR IGNORE INTO temp.pending_deletions(id, hide_only, next_batch)
                    SELECT c.id, \(hide), 1 FROM clips c
                    WHERE c.id IN (\(Self.placeholders(chunk.count))) AND c.id NOT IN (\(Self.pendingDeletionIDs))
                        \(visibleInHistory)
                    """, chunk.map(SQLiteValue.integer))
            }
            let staged = try pendingDeletionBatch(nextBatch: 1)
            guard !staged.deletedIDs.isEmpty || !staged.hiddenIDs.isEmpty else { return ([], []) }
            try finalizeDeletion()
            try connection.execute("UPDATE temp.pending_deletions SET next_batch = 0 WHERE next_batch = 1")
            var deleted = Set(staged.deletedIDs)
            var hidden = Set(staged.hiddenIDs)
            return (ids.filter { deleted.remove($0) != nil }, ids.filter { hidden.remove($0) != nil })
        }
    }

    public func pendingDeletionBatch() throws -> (deletedIDs: [Int64], hiddenIDs: [Int64]) {
        try synchronized { try pendingDeletionBatch(nextBatch: 0) }
    }

    private func pendingDeletionBatch(nextBatch: Int64) throws -> (deletedIDs: [Int64], hiddenIDs: [Int64]) {
        let query = try connection.statement("""
            SELECT id, hide_only FROM temp.pending_deletions WHERE next_batch = ? ORDER BY id
            """, [.integer(nextBatch)])
        var deletedIDs: [Int64] = []
        var hiddenIDs: [Int64] = []
        while try query.next() {
            if query.integer(1) == 0 { deletedIDs.append(query.integer(0)) }
            else { hiddenIDs.append(query.integer(0)) }
        }
        return (deletedIDs, hiddenIDs)
    }

    /// Restores the pending batch to its original visibility, IDs, list positions and payloads.
    @discardableResult
    public func undoDeletion() throws -> Bool {
        try synchronized {
            try connection.execute("DELETE FROM temp.pending_deletions")
            return sqlite3_changes(connection.handle) > 0
        }
    }

    /// Commits the currently staged hides and deletions. An empty batch is a no-op.
    public func commitDeletion() throws {
        try transaction { try finalizeDeletion() }
    }

    func finalizeDeletion() throws {
        try connection.execute("""
            INSERT INTO hidden_from_history(clip_id)
            SELECT p.id FROM temp.pending_deletions p JOIN clips c ON c.id = p.id
            WHERE p.next_batch = 0 AND p.hide_only = 1
            ON CONFLICT(clip_id) DO NOTHING;
            DELETE FROM clips WHERE id IN (\(Self.pendingDeletionIDs) AND next_batch = 0);
            DELETE FROM temp.pending_deletions WHERE next_batch = 0;
            """)
    }

    func restoreStagedClip(_ id: Int64) throws {
        try connection.run("DELETE FROM temp.pending_deletions WHERE id = ? AND hide_only = 0", [.integer(id)])
    }
}
