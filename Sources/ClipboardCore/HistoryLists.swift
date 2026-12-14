import CSQLite
import Foundation

extension HistoryStore {
    public func lists() throws -> [ClipList] {
        try synchronized {
            // data_version covers other connections only. Never publish a
            // transaction's provisional rows, even when a rollback is rare.
            let canCache = sqlite3_get_autocommit(connection.handle) != 0
            let localChanges = sqlite3_total_changes64(connection.handle)
            if canCache, let snapshot = listSnapshot, snapshot.localChanges == localChanges,
               try connection.scalar("PRAGMA data_version") == snapshot.dataVersion {
                return snapshot.rows
            }
            listSnapshot = nil
            let query = try connection.statement("SELECT id, name, rule, sort_mode FROM lists ORDER BY position, id")
            var result: [ClipList] = []
            var dataVersion: Int64?
            while try query.next() {
                result.append(try list(from: query))
                // Skip the extra query for small collections. Sample the version
                // while SELECT still holds its snapshot, before any later commit
                // could be mistaken for the version of these rows.
                if canCache, result.count == 20 {
                    dataVersion = try connection.scalar("PRAGMA data_version")
                }
            }
            if let dataVersion { listSnapshot = (localChanges, dataVersion, result) }
            return result
        }
    }

    @discardableResult
    public func createList(name: String, rule: SmartListRule? = nil, sortMode: ClipListSortMode = .byTime) throws -> Int64 {
        let name = try Self.listName(name)
        let encodedRule = try Self.encodeRule(rule)
        let mode = rule == nil ? sortMode : .byTime
        return try synchronized {
            if rule?.requiresPasteNowTypes == true { try backfillPasteNowTypes() }
            try connection.run("""
                INSERT INTO lists(name, rule, position, sort_mode)
                VALUES (?, ?, (SELECT COALESCE(MAX(position), 0) + 1 FROM lists), ?)
                """, [.text(name), encodedRule, .integer(mode.rawValue)])
            return sqlite3_last_insert_rowid(connection.handle)
        }
    }

    public func updateList(_ id: Int64, name: String, rule: SmartListRule? = nil) throws {
        let name = try Self.listName(name)
        let encodedRule = try Self.encodeRule(rule)
        try transaction {
            if rule?.requiresPasteNowTypes == true { try backfillPasteNowTypes() }
            try connection.run("UPDATE lists SET name = ?, rule = ? WHERE id = ?", [.text(name), encodedRule, .integer(id)])
            if rule != nil {
                try writeListSortMode(.byTime, listID: id)
                try connection.run("DELETE FROM memberships WHERE list_id = ?", [.integer(id)])
            }
        }
    }

    public func deleteList(_ id: Int64) throws {
        try synchronized { try connection.run("DELETE FROM lists WHERE id = ?", [.integer(id)]) }
    }

    public func setListSortMode(_ mode: ClipListSortMode, listID: Int64) throws {
        try synchronized {
            guard let list = try list(withID: listID), list.rule == nil else { throw HistoryStoreError.invalidManualList }
            if list.sortMode != mode { try writeListSortMode(mode, listID: listID) }
        }
    }

    private func writeListSortMode(_ mode: ClipListSortMode, listID: Int64) throws {
        try connection.run("UPDATE lists SET sort_mode = ? WHERE id = ?", [.integer(mode.rawValue), .integer(listID)])
    }

    public func setMembership(_ included: Bool, entryID: Int64, listID: Int64) throws {
        guard included else {
            try setMembership(false, entryIDs: [entryID], listID: listID)
            return
        }
        try synchronized {
            guard let list = try list(withID: listID), list.rule == nil else { throw HistoryStoreError.invalidManualList }
            try connection.run("""
                INSERT INTO memberships(list_id, entry_id, position)
                VALUES (?, ?, (SELECT COALESCE(MAX(position), 0) + 1 FROM memberships WHERE list_id = ?))
                ON CONFLICT(list_id, entry_id) DO NOTHING
                """, [.integer(listID), .integer(entryID), .integer(listID)])
        }
    }

    /// Changes one batch together. Existing members keep their positions and new members are
    /// inserted in the same order as adding the entries individually.
    public func setMembership(_ included: Bool, entryIDs: [Int64], listID: Int64) throws {
        guard !entryIDs.isEmpty else { return }
        if included, entryIDs.count == 1, let entryID = entryIDs.first {
            try setMembership(included, entryID: entryID, listID: listID)
            return
        }
        try transaction {
            try updateMemberships(included, entryIDs: entryIDs, listID: listID)
        }
    }

    func updateMemberships(_ included: Bool, entryIDs: [Int64], listID: Int64) throws {
        guard let list = try list(withID: listID), list.rule == nil else { throw HistoryStoreError.invalidManualList }
        let chunkSize = 500
        for start in stride(from: 0, to: entryIDs.count, by: chunkSize) {
            let chunk = entryIDs[start ..< min(start + chunkSize, entryIDs.count)]
            try setMembershipRows(included, entryIDs: chunk, listID: listID)
        }
    }

    private func setMembershipRows(_ included: Bool, entryIDs: ArraySlice<Int64>, listID: Int64) throws {
        let ids = entryIDs.map(SQLiteValue.integer)
        if included {
            let incoming = (1...entryIDs.count).map { "(?, \($0))" }.joined(separator: ", ")
            try connection.run("""
                WITH incoming(entry_id, ordinal) AS (VALUES \(incoming))
                INSERT INTO memberships(list_id, entry_id, position)
                SELECT ?, incoming.entry_id, last.position + incoming.ordinal
                FROM incoming CROSS JOIN (
                    SELECT COALESCE(MAX(position), 0) AS position FROM memberships WHERE list_id = ?
                ) AS last
                WHERE 1
                ORDER BY incoming.ordinal
                ON CONFLICT(list_id, entry_id) DO NOTHING
                """, ids + [.integer(listID), .integer(listID)])
        } else {
            let placeholders = Self.placeholders(ids.count)
            let leavingLastList = try connection.statement("""
                SELECT c.id FROM memberships m JOIN clips c ON c.id = m.entry_id
                WHERE m.list_id = ? AND c.id IN (\(placeholders)) AND \(Self.hiddenFromHistoryPredicate)
                  AND NOT EXISTS (
                    SELECT 1 FROM memberships other JOIN lists l ON l.id = other.list_id
                    WHERE other.entry_id = c.id AND other.list_id <> ? AND l.rule IS NULL
                  )
                """, [.integer(listID)] + ids + [.integer(listID)])
            var returnsToHistory: [Int64] = []
            while try leavingLastList.next() { returnsToHistory.append(leavingLastList.integer(0)) }
            try connection.run("""
                DELETE FROM memberships WHERE list_id = ? AND entry_id IN (\(placeholders))
                """, [.integer(listID)] + ids)
            try updateHiddenFromHistory(false, entryIDs: returnsToHistory)
        }
    }

    public func membershipIDs(for entryID: Int64) throws -> Set<Int64> {
        try synchronized {
            let query = try connection.statement("""
                SELECT list_id FROM memberships WHERE entry_id = ? AND entry_id NOT IN (\(Self.pendingDeletionIDs))
                """, [.integer(entryID)])
            var result: Set<Int64> = []
            while try query.next() { result.insert(query.integer(0)) }
            return result
        }
    }

    public func membershipCounts(for entryIDs: [Int64], cancellation: HistorySearchCancellation? = nil) throws -> [Int64: Int] {
        try cancellation?.checkCancellation()
        guard !entryIDs.isEmpty else { return [:] }

        func read(on reader: SQLiteConnection) throws -> [Int64: Int] {
            let ids = Array(Set(entryIDs))
            var counts: [Int64: Int] = [:]
            for start in stride(from: 0, to: ids.count, by: 500) {
                try cancellation?.checkCancellation()
                let batch = ids[start..<min(start + 500, ids.count)]
                let query = try reader.statement("""
                    SELECT list_id, COUNT(*) FROM memberships
                    WHERE entry_id IN (\(Self.placeholders(batch.count))) AND entry_id NOT IN (\(Self.pendingDeletionIDs))
                    GROUP BY list_id
                    """, batch.map(SQLiteValue.integer))
                while try query.next() { counts[query.integer(0), default: 0] += Int(query.integer(1)) }
            }
            return counts
        }

        // Only the asynchronous menu needs a separate snapshot. Synchronous
        // callers and nested reads must see the writer's uncommitted changes.
        guard let cancellation else { return try synchronized { try read(on: connection) } }
        let reader: SQLiteConnection? = try synchronized {
            guard sqlite3_get_autocommit(connection.handle) != 0 else { return nil }
            return try databaseReader(cancellation: cancellation)
        }
        guard let reader else { return try synchronized { try read(on: connection) } }
        return try reader.withSearchCancellation(cancellation) { try read(on: reader) }
    }

    /// Removing the last manual membership must not strand hidden records.
    public func clearMemberships(for entryIDs: [Int64]) throws {
        guard !entryIDs.isEmpty else { return }
        try transaction {
            try updatePinned(false, entryIDs: entryIDs)
            try updateHiddenFromHistory(false, entryIDs: entryIDs)
            for start in stride(from: 0, to: entryIDs.count, by: 500) {
                let batch = entryIDs[start..<min(start + 500, entryIDs.count)]
                try connection.run("DELETE FROM memberships WHERE entry_id IN (\(Self.placeholders(batch.count)))",
                                   batch.map(SQLiteValue.integer))
            }
        }
    }

    public func reorderLists(_ ids: [Int64]) throws {
        try transaction {
            let orderedIDs = Self.reordered(current: try lists().map(\.id), with: ids)
            for (index, id) in orderedIDs.enumerated() {
                try connection.run("UPDATE lists SET position = ? WHERE id = ?", [.integer(Int64(index)), .integer(id)])
            }
        }
    }

    public func reorderMemberships(_ entryIDs: [Int64], listID: Int64) throws {
        try transaction {
            guard let list = try list(withID: listID), list.rule == nil else { throw HistoryStoreError.invalidManualList }
            let current = try orderedMemberships(in: list)
            let updated = Self.reordered(current: current.ids, with: entryIDs)
            try saveMembershipOrder(updated, from: current, in: list)
        }
    }

    /// Positions one member relative to displayed neighbors without swapping unmentioned members.
    /// An existing next member takes precedence, with the previous member as a fallback.
    public func positionMembership(_ entryID: Int64, before nextID: Int64?, after previousID: Int64?,
                                   listID: Int64) throws {
        try positionMemberships([entryID], before: nextID, after: previousID, listID: listID)
    }

    public func positionMemberships(_ ids: [Int64], before nextID: Int64?, after previousID: Int64?,
                                    listID: Int64) throws {
        try transaction {
            try updateMembershipPosition(ids, before: [nextID].compactMap { $0 },
                                         after: [previousID].compactMap { $0 }, listID: listID)
        }
    }

    func updateMembershipPosition(_ ids: [Int64], before next: [Int64], after previous: [Int64],
                                  listID: Int64) throws {
        guard let list = try list(withID: listID), list.rule == nil else { throw HistoryStoreError.invalidManualList }
        guard !next.isEmpty || !previous.isEmpty else { return }
        let current = try orderedMemberships(in: list)
        let updated = Self.positioned(ids, in: current.ids, before: next, after: previous)
        try saveMembershipOrder(updated, from: current, in: list)
    }

    /// Move a block relative to the nearest surviving neighbor, ignoring neighbors in the block.
    /// Keep the index limited to the supplied anchors even in very large collections.
    static func positioned(_ ids: [Int64], in current: [Int64], before next: [Int64], after previous: [Int64]) -> [Int64] {
        let moving = Set(ids)
        guard !ids.isEmpty, moving.count == ids.count else { return current }
        let anchors = Set(next + previous)
        var offsets: [Int64: Int] = [:]
        var updated: [Int64] = []
        updated.reserveCapacity(current.count)
        for id in current where !moving.contains(id) {
            if anchors.contains(id) { offsets[id] = updated.count }
            updated.append(id)
        }
        guard current.count - updated.count == ids.count else { return current }
        let destination = next.lazy.compactMap { offsets[$0] }.first
            ?? previous.lazy.compactMap { offsets[$0] }.first.map { $0 + 1 }
        guard let destination else { return current }
        updated.insert(contentsOf: ids, at: destination)
        return updated
    }

    private struct MembershipOrder {
        var ids: [Int64] = []
        var positions: [Int64] = []
    }

    private func orderedMemberships(in list: ClipList) throws -> MembershipOrder {
        let order = list.sortMode == .manual ? Self.manualMembershipOrder() : Self.chronologicalOrder()
        let query = try connection.statement("""
            SELECT m.entry_id, m.position FROM memberships m JOIN clips c ON c.id = m.entry_id
            WHERE m.list_id = ? ORDER BY \(order)
            """, [.integer(list.id)])
        var result = MembershipOrder()
        while try query.next() {
            result.ids.append(query.integer(0))
            result.positions.append(query.integer(1))
        }
        return result
    }

    private func saveMembershipOrder(_ updated: [Int64], from current: MembershipOrder, in list: ClipList) throws {
        guard updated != current.ids else { return }
        let seedFromTime = list.sortMode == .byTime
        let needsNewPositions = seedFromTime || Set(current.positions).count != current.positions.count
        for (index, entryID) in updated.enumerated() {
            let position = needsNewPositions ? Int64(updated.count - index - 1) : current.positions[index]
            guard entryID != current.ids[index] || position != current.positions[index] else { continue }
            try connection.run("UPDATE memberships SET position = ? WHERE list_id = ? AND entry_id = ?",
                               [.integer(position), .integer(list.id), .integer(entryID)])
        }
        if seedFromTime { try writeListSortMode(.manual, listID: list.id) }
    }

    func list(withID id: Int64) throws -> ClipList? {
        let query = try connection.statement("SELECT id, name, rule, sort_mode FROM lists WHERE id = ?", [.integer(id)])
        return try query.next() ? try list(from: query) : nil
    }

    private func list(from query: SQLiteStatement) throws -> ClipList {
        guard let name = query.text(1), let mode = ClipListSortMode(rawValue: query.integer(3)) else {
            throw HistoryStoreError.invalidArchive
        }
        return .init(id: query.integer(0), name: name, rule: try Self.decodeRule(query.blob(2)), sortMode: mode)
    }

    private static func listName(_ name: String) throws -> String {
        let name = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !name.isEmpty else { throw HistoryStoreError.invalidListName }
        return String(name.prefix(128))
    }

    private static func encodeRule(_ rule: SmartListRule?) throws -> SQLiteValue {
        guard let rule else { return .null }
        return .blob(try JSONEncoder().encode(rule))
    }

    static func decodeRule(_ data: Data?) throws -> SmartListRule? {
        try data.map { try JSONDecoder().decode(SmartListRule.self, from: $0) }
    }

    static func reordered(current: [Int64], with updated: [Int64]) -> [Int64] {
        let currentIDs = Set(current)
        var validIDs: Set<Int64> = []
        let validUpdate = updated.filter { currentIDs.contains($0) && validIDs.insert($0).inserted }
        var updates = validUpdate.makeIterator()
        return current.map { id in
            guard validIDs.contains(id), let updatedID = updates.next() else { return id }
            return updatedID
        }
    }
}
