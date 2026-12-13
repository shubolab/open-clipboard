import CSQLite
import Foundation

public enum DefaultSmartList: String, CaseIterable, Sendable {
    case today, text, image, link

    public var rule: SmartListRule {
        let condition: SmartListRule.Condition
        switch self {
        case .today: condition = .pasteNowCreationDate(.dynamicDate(.today))
        case .text: condition = .pasteNowUniformType("public.text")
        case .image: condition = .pasteNowUniformType("public.image")
        case .link: condition = .pasteNowUniformType("public.url")
        }
        return SmartListRule(matchMode: .all, conditions: [condition])
    }
}

extension HistoryStore {
    /// A missing row is a new default. A NULL reference records the user's deletion.
    public func installDefaultSmartLists(named names: [DefaultSmartList: String],
                                         restoringMissing: Bool = false) throws -> [DefaultSmartList: Int64] {
        try transaction {
            try connection.execute("""
                CREATE TABLE IF NOT EXISTS default_smart_lists (
                    role TEXT PRIMARY KEY,
                    list_id INTEGER UNIQUE REFERENCES lists(id) ON DELETE SET NULL CHECK (list_id > 0)
                ) WITHOUT ROWID
                """)
            let rows = try connection.statement("SELECT role, list_id FROM default_smart_lists")
            var installed: [DefaultSmartList: Int64] = [:]
            var known: Set<DefaultSmartList> = []
            while try rows.next() {
                guard let key = rows.text(0), let role = DefaultSmartList(rawValue: key) else { continue }
                known.insert(role)
                if rows.integer(1) > 0 { installed[role] = rows.integer(1) }
            }
            let missing = DefaultSmartList.allCases.filter {
                names[$0] != nil && installed[$0] == nil && (restoringMissing || !known.contains($0))
            }
            guard !missing.isEmpty else { return installed }

            let existing = try lists()
            var usedNames = Set(existing.map(\.name))
            let first = try connection.scalar("SELECT MIN(position) FROM lists") ?? 0
            for (index, role) in missing.enumerated() {
                let base = String((names[role] ?? "").trimmingCharacters(in: .whitespacesAndNewlines).prefix(128))
                guard !base.isEmpty else { throw HistoryStoreError.invalidListName }
                let rule = role.rule
                let id: Int64
                // A single condition has the same meaning under either match mode.
                if let match = existing.first(where: {
                    $0.id > 0 && !installed.values.contains($0.id) && $0.name == base && $0.rule?.conditions == rule.conditions
                }) {
                    id = match.id
                } else {
                    var name = base
                    var number = 2
                    while usedNames.contains(name) {
                        let suffix = " (\(number))"
                        name = String(base.prefix(128 - suffix.count)) + suffix
                        number += 1
                    }
                    usedNames.insert(name)
                    let (position, overflow) = first.subtractingReportingOverflow(Int64(missing.count - index))
                    guard !overflow else { throw HistoryStoreError.invalidArchive }
                    // Leave legacy type indexing to the first type query. Startup only touches lists.
                    try connection.run("""
                        INSERT INTO lists (name, rule, position, sort_mode) VALUES (?, ?, ?, ?)
                        """, [.text(name), .blob(try JSONEncoder().encode(rule)), .integer(position),
                              .integer(ClipListSortMode.byTime.rawValue)])
                    id = sqlite3_last_insert_rowid(connection.handle)
                }
                try connection.run("""
                    INSERT INTO default_smart_lists (role, list_id) VALUES (?, ?)
                    ON CONFLICT(role) DO UPDATE SET list_id = excluded.list_id
                    """, [.text(role.rawValue), .integer(id)])
                installed[role] = id
            }
            return installed
        }
    }
}
