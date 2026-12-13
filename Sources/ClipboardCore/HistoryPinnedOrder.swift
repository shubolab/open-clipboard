extension HistoryStore {
    static let pinnedOrderSchema = """
        CREATE TABLE IF NOT EXISTS pinned_collection_state (
            id INTEGER PRIMARY KEY CHECK (id = 1),
            sort_mode INTEGER NOT NULL CHECK (sort_mode IN (0, 1))
        );
        CREATE TABLE IF NOT EXISTS pinned_order (
            clip_id INTEGER PRIMARY KEY REFERENCES clips(id) ON DELETE CASCADE,
            position INTEGER NOT NULL
        );
        """

    static func manualPinnedOrder(fromEnd: Bool = false) -> String {
        let direction = fromEnd ? "ASC" : "DESC"
        return "po.position \(direction), \(chronologicalOrder(fromEnd: fromEnd))"
    }

    public func pinnedSortMode() throws -> ClipListSortMode {
        try synchronized { try storedPinnedSortMode() ?? .byTime }
    }

    public func setPinnedSortMode(_ mode: ClipListSortMode) throws {
        try transaction {
            let stored = try storedPinnedSortMode()
            guard (stored ?? .byTime) != mode else { return }
            if mode == .manual, stored == nil {
                try savePinnedOrder(orderedPinnedIDs(mode: .byTime))
            }
            try writePinnedSortMode(mode)
        }
    }

    public func setPinned(_ pinned: Bool, id: Int64) throws {
        try setPinned(pinned, entryIDs: [id])
    }

    /// Removing the pin collection changes membership only. No payloads are read or removed.
    public func removePinnedCollection() throws {
        try transaction {
            try connection.execute("""
                UPDATE clips SET pinned = 0 WHERE pinned = 1;
                DELETE FROM pinned_order;
                DELETE FROM pinned_collection_state;
                """)
        }
    }

    public func hasPinnedClips() throws -> Bool {
        try synchronized { try connection.scalar("SELECT 1 FROM clips WHERE pinned = 1 LIMIT 1") == 1 }
    }

    public func setPinned(_ pinned: Bool, entryIDs: [Int64]) throws {
        guard !entryIDs.isEmpty else { return }
        try transaction { try updatePinned(pinned, entryIDs: entryIDs) }
    }

    public func reorderPinned(_ entryIDs: [Int64]) throws {
        guard entryIDs.count > 1 else { return }
        try transaction {
            let mode = try storedPinnedSortMode() ?? .byTime
            let current = try orderedPinnedIDs(mode: mode)
            let updated = Self.reordered(current: current, with: entryIDs)
            try saveReorderedPins(updated, from: current, mode: mode)
        }
    }

    /// Positions a pin relative to displayed neighbors while retaining the order of other pins.
    public func positionPinned(_ entryID: Int64, before nextID: Int64?, after previousID: Int64?) throws {
        try positionPinned([entryID], before: nextID, after: previousID)
    }

    public func positionPinned(_ ids: [Int64], before nextID: Int64?, after previousID: Int64?) throws {
        try transaction {
            try updatePinnedPosition(ids, before: [nextID].compactMap { $0 }, after: [previousID].compactMap { $0 })
        }
    }

    @discardableResult
    public func recordPinned(_ draft: ClipDraft, before nextID: Int64?, after previousID: Int64?) throws -> Int64 {
        let ids = try recordDropped([draft], pinned: true, before: [nextID].compactMap { $0 },
                                    after: [previousID].compactMap { $0 })
        guard let id = ids.first else { throw HistoryStoreError.emptyPayload }
        return id
    }

    func storedPinnedSortMode() throws -> ClipListSortMode? {
        try Self.storedPinnedSortMode(on: connection)
    }

    static func storedPinnedSortMode(on connection: SQLiteConnection) throws -> ClipListSortMode? {
        guard let value = try connection.scalar("SELECT sort_mode FROM pinned_collection_state WHERE id = 1") else { return nil }
        guard let mode = ClipListSortMode(rawValue: value) else { throw HistoryStoreError.invalidArchive }
        return mode
    }

    /// Updates a batch inside the caller's transaction. Each newly pinned entry is prepended.
    func updatePinned(_ pinned: Bool, entryIDs: [Int64]) throws {
        var seen: Set<Int64> = []
        let ids = entryIDs.filter { seen.insert($0).inserted }
        guard !ids.isEmpty else { return }
        let keepsPositions = try pinned && storedPinnedSortMode() != nil
        var highestPosition: Int64 = 0
        if keepsPositions {
            highestPosition = try maximumPinnedPosition()
            if highestPosition > Int64.max - Int64(ids.count) {
                try connection.execute("DELETE FROM pinned_order WHERE clip_id IN (SELECT id FROM clips WHERE pinned = 0)")
                try savePinnedOrder(orderedPinnedIDs(mode: .manual))
                highestPosition = try maximumPinnedPosition()
            }
        }
        let chunkSize = 500
        let target: Int64 = pinned ? 1 : 0
        for start in stride(from: 0, to: ids.count, by: chunkSize) {
            let chunk = ids[start ..< min(start + chunkSize, ids.count)]
            let parameters = chunk.map(SQLiteValue.integer)
            let placeholders = Self.placeholders(chunk.count)
            if keepsPositions {
                let values = (1...chunk.count).map { "(?, \($0))" }.joined(separator: ", ")
                try connection.run("""
                    WITH incoming(clip_id, ordinal) AS (VALUES \(values))
                    INSERT INTO pinned_order(clip_id, position)
                    SELECT c.id, ? + incoming.ordinal FROM incoming JOIN clips c ON c.id = incoming.clip_id
                    WHERE c.pinned = 0
                    ON CONFLICT(clip_id) DO UPDATE SET position = excluded.position
                    """, parameters + [.integer(highestPosition)])
                highestPosition += Int64(chunk.count)
            } else if !pinned {
                try connection.run("DELETE FROM pinned_order WHERE clip_id IN (\(placeholders))", parameters)
            }
            try connection.run("UPDATE clips SET pinned = ? WHERE pinned <> ? AND id IN (\(placeholders))",
                               [.integer(target), .integer(target)] + parameters)
        }
    }

    /// Applies the source's manual ordering while leaving pins outside the import in their slots.
    func applyImportedPinnedOrder(_ entryIDs: [Int64]) throws {
        let mode = try storedPinnedSortMode() ?? .byTime
        let current = try orderedPinnedIDs(mode: mode)
        guard !entryIDs.isEmpty || current.isEmpty else { return }
        let updated = Self.reordered(current: current, with: entryIDs)
        if mode != .manual || current != updated { try savePinnedOrder(updated) }
        if mode != .manual { try writePinnedSortMode(.manual) }
    }

    func updatePinnedPosition(_ ids: [Int64], before next: [Int64], after previous: [Int64]) throws {
        guard !next.isEmpty || !previous.isEmpty else { return }
        let mode = try storedPinnedSortMode() ?? .byTime
        let current = try orderedPinnedIDs(mode: mode)
        let updated = Self.positioned(ids, in: current, before: next, after: previous)
        try saveReorderedPins(updated, from: current, mode: mode)
    }

    private func orderedPinnedIDs(mode: ClipListSortMode) throws -> [Int64] {
        let join = mode == .manual ? "LEFT JOIN pinned_order po ON po.clip_id = c.id" : ""
        let order = mode == .manual ? Self.manualPinnedOrder() : Self.chronologicalOrder()
        let rows = try connection.statement("SELECT c.id FROM clips c \(join) WHERE c.pinned = 1 ORDER BY \(order)")
        var ids: [Int64] = []
        while try rows.next() { ids.append(rows.integer(0)) }
        return ids
    }

    private func maximumPinnedPosition() throws -> Int64 {
        try connection.scalar("SELECT MAX(0, COALESCE(MAX(position), 0)) FROM pinned_order") ?? 0
    }

    private func saveReorderedPins(_ updated: [Int64], from current: [Int64], mode: ClipListSortMode) throws {
        guard current != updated else { return }
        try savePinnedOrder(updated)
        if mode != .manual { try writePinnedSortMode(.manual) }
    }

    private func savePinnedOrder(_ ids: [Int64]) throws {
        let chunkSize = 500
        for start in stride(from: 0, to: ids.count, by: chunkSize) {
            let end = min(start + chunkSize, ids.count)
            let values = (start..<end).map { "(?, \(ids.count - $0))" }.joined(separator: ", ")
            try connection.run("""
                INSERT INTO pinned_order(clip_id, position) VALUES \(values)
                ON CONFLICT(clip_id) DO UPDATE SET position = excluded.position
                WHERE pinned_order.position <> excluded.position
                """, ids[start..<end].map(SQLiteValue.integer))
        }
    }

    private func writePinnedSortMode(_ mode: ClipListSortMode) throws {
        try connection.run("""
            INSERT INTO pinned_collection_state(id, sort_mode) VALUES (1, ?)
            ON CONFLICT(id) DO UPDATE SET sort_mode = excluded.sort_mode
            """, [.integer(mode.rawValue)])
    }
}
