import CSQLite
import Foundation

public struct HistoryExampleBatch: Sendable {
    public let ids: [Int64]
    fileprivate let ticket: ExampleTicket?
}

private enum ExampleError: Error { case exceedsBudget }

/// A recopy can have exactly the same timestamp and source. Observe writes only
/// while this undo ticket exists, including edits the user subsequently reverts.
private final class ExampleTicket: Sendable {
    let table: String
    let dropSQL: String
    private let discard: @Sendable () -> Void

    init(store: HistoryStore, ids: [Int64]) throws {
        let name = "examples_" + UUID().uuidString.replacingOccurrences(of: "-", with: "")
        let db = store.connection
        try db.execute("""
            CREATE TEMP TABLE \(name) (
                id INTEGER PRIMARY KEY, fingerprint INTEGER, created REAL, title TEXT,
                app TEXT, bundle TEXT, revision TEXT
            )
            """)
        for id in ids {
            try db.run("""
                INSERT INTO temp.\(name)
                SELECT c.id, c.fingerprint, c.created_at, c.title, c.source_app, c.source_bundle, l.revision
                FROM clips c LEFT JOIN clip_payload_layouts l ON l.clip_id = c.id WHERE c.id = ?
                """, [.integer(id)])
        }
        var drop = ""
        for (index, change) in [
            ("UPDATE ON main.clips", "id"),
            ("INSERT ON main.memberships", "entry_id"),
            ("INSERT ON main.hidden_from_history", "clip_id"),
            ("INSERT ON temp.pending_deletions", "id")
        ].enumerated() {
            try db.execute("""
                CREATE TEMP TRIGGER \(name)_\(index) AFTER \(change.0)
                BEGIN DELETE FROM \(name) WHERE id = NEW.\(change.1); END;
                """)
            drop += "DROP TRIGGER IF EXISTS temp.\(name)_\(index);"
        }
        drop += "DROP TABLE IF EXISTS temp.\(name);"
        table = name
        dropSQL = drop
        discard = { [weak store, drop] in
            guard let store else { return }
            try? store.synchronized { try store.connection.execute(drop) }
        }
    }

    deinit {
        // Expiring a ticket on the main thread must never wait for a capture.
        DispatchQueue.global(qos: .utility).async(execute: discard)
    }
}

public extension HistoryStore {
    /// A duplicate-only batch succeeds with no IDs. Exceeding either budget
    /// rolls back all inserts, leaving even pending deletions available for undo.
    func addExamples(_ drafts: [ClipDraft], maximumCount: Int, maximumBytes: Int?) throws -> HistoryExampleBatch? {
        do {
            return try transaction {
                var ids: [Int64] = []
                var seen = try existingExampleTexts(drafts)
                for draft in drafts {
                    if let text = draft.text, !text.isEmpty, seen.contains(text) { continue }
                    let fingerprint = Self.fingerprint(draft.payload)
                    guard try matchingClip(payload: draft.payload, fingerprint: fingerprint) == nil,
                          try matchingPlainTextClip(draft) == nil else { continue }
                    let group = draft.kind == .link ? groupedLinkTextProvider?(draft.payload) : nil
                    ids.append(try insertClip(draft, fingerprint: fingerprint, groupText: group))
                    if let text = draft.text, !text.isEmpty { seen.insert(text) }
                }
                guard !ids.isEmpty else { return HistoryExampleBatch(ids: [], ticket: nil) }
                if maximumCount != .max || maximumBytes != nil {
                    let bytes = maximumBytes == nil ? "0" : "coalesce(sum(bytes), 0)"
                    let totals = try connection.statement("""
                        SELECT count(*), \(bytes) FROM clips WHERE id NOT IN (SELECT clip_id FROM quarantined_payloads)
                        """)
                    guard try totals.next(), totals.integer(0) <= Int64(maximumCount),
                          totals.integer(1) <= Int64(maximumBytes ?? .max) else { throw ExampleError.exceedsBudget }
                }
                return try HistoryExampleBatch(ids: ids, ticket: ExampleTicket(store: self, ids: ids))
            }
        } catch ExampleError.exceedsBudget {
            return nil
        }
    }

    /// Consume only this batch. Recheck current values as well as the local
    /// write markers in case a different database connection changed a clip.
    @discardableResult
    func undoExamples(_ batch: HistoryExampleBatch) throws -> Int {
        guard let ticket = batch.ticket else { return 0 }
        return try transaction {
            guard try connection.scalar("SELECT 1 FROM temp.sqlite_master WHERE type = 'table' AND name = ?",
                                        [.text(ticket.table)]) != nil else { return 0 }
            try connection.execute("""
                DELETE FROM clips WHERE id IN (
                    SELECT c.id FROM temp.\(ticket.table) t JOIN clips c ON c.id = t.id
                    LEFT JOIN clip_payload_layouts l ON l.clip_id = c.id
                    WHERE c.fingerprint = t.fingerprint AND c.created_at = t.created AND c.title = t.title
                      AND c.source_app IS t.app AND c.source_bundle IS t.bundle AND l.revision IS t.revision
                      AND c.custom_title = 0 AND c.pinned = 0 AND \(Self.visible)
                      AND NOT \(Self.hiddenFromHistoryPredicate) AND NOT (\(Self.ordinaryMembershipPredicate))
                )
                """)
            let removed = Int(sqlite3_changes(connection.handle))
            try connection.execute(ticket.dropSQL)
            return removed
        }
    }

    // Short examples can have the same text in a different clipboard format.
    // Compare complete excerpts in one pass, including hidden and staged rows.
    private func existingExampleTexts(_ drafts: [ClipDraft]) throws -> Set<String> {
        let texts = drafts.compactMap(\.text).filter { !$0.isEmpty && $0.utf8.count < 4_096 }
        var found = Set<String>()
        for start in stride(from: 0, to: texts.count, by: 500) {
            let batch = texts[start...].prefix(500)
            let query = try connection.statement("""
                SELECT DISTINCT excerpt FROM clips WHERE excerpt IN (\(Self.placeholders(batch.count)))
                    AND id NOT IN (SELECT clip_id FROM quarantined_payloads)
                """, batch.map(SQLiteValue.text))
            while try query.next() {
                if let text = query.text(0) { found.insert(text) }
            }
        }
        return found
    }
}
