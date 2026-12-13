import ClipboardCore
import CSQLite
import Foundation

extension ClipboardCoreChecks {
    func testDefaultSmartLists(_ directory: URL) throws {
        struct Failure: Error { let line: Int }
        func check(_ condition: Bool, line: Int = #line) throws {
            guard condition else { throw Failure(line: line) }
        }
        let names: [DefaultSmartList: String] = [.today: "Today", .text: "Text", .image: "Image", .link: "Link"]
        let url = directory.appendingPathComponent("history.sqlite")
        let store = try HistoryStore(url: url)
        try check(try store.lists().isEmpty)
        var invalid = names
        invalid[.link] = " "
        do {
            _ = try store.installDefaultSmartLists(named: invalid)
            throw Failure(line: #line)
        } catch HistoryStoreError.invalidListName {}
        try check(try store.lists().isEmpty)

        let manual = try store.createList(name: "Text")
        let custom = try store.createList(name: "Text (2)", rule: .init(search: "custom"))
        let format = ClipboardRepresentation(type: "public.utf8-plain-text", data: Data("Example".utf8))
        let clip = try store.record(.init(kind: .text, title: "Example", text: "Example",
                                         payload: .init(items: [.init(representations: [format])])))
        // Simulate an older database with an unindexed payload and forbid eager indexing.
        var db: OpaquePointer?
        defer { sqlite3_close(db) }
        try check(sqlite3_open_v2(url.path, &db, SQLITE_OPEN_READWRITE, nil) == SQLITE_OK)
        try check(sqlite3_exec(db, """
            DELETE FROM clip_pastenow_types;
            CREATE TRIGGER no_backfill BEFORE INSERT ON clip_pastenow_types
            BEGIN SELECT RAISE(ABORT, 'unexpected startup indexing'); END;
            """, nil, nil, nil) == SQLITE_OK)
        let ids = try store.installDefaultSmartLists(named: names)
        try check(sqlite3_exec(db, "DROP TRIGGER no_backfill", nil, nil, nil) == SQLITE_OK)
        let lists = try store.lists()
        try check(lists.map(\.name) == ["Today", "Text (3)", "Image", "Link", "Text", "Text (2)"])
        try check(lists.suffix(2).map(\.id) == [manual, custom])
        for (role, list) in zip(DefaultSmartList.allCases, lists) {
            try check(ids[role] == list.id && list.id > 0 && list.rule == role.rule && list.sortMode == .byTime)
        }
        try check(try store.entries(listID: ids[.text]).map(\.id) == [clip])

        try store.updateList(lists[0].id, name: "My Day", rule: .init(search: "changed"))
        try store.reorderLists(lists.reversed().map(\.id))
        try store.deleteList(lists[2].id)
        let remaining = try store.lists()
        let reopened = try HistoryStore(url: url)
        let current = try reopened.installDefaultSmartLists(named: names)
        try check(current == ids.filter { $0.key != .image })
        try check(try reopened.lists() == remaining)
        let restored = try reopened.installDefaultSmartLists(named: names, restoringMissing: true)
        try check(restored[.image] != nil && restored[.image] != ids[.image])
        try check(try Array(reopened.lists().dropFirst()) == remaining)
        try check(try reopened.installDefaultSmartLists(named: names) == restored)

        // Reuse an equivalent single-condition rule only when another role does not own it.
        try reopened.deleteList(lists[3].id)
        let equivalent = SmartListRule(matchMode: .any, conditions: [.pasteNowUniformType("public.url")])
        try reopened.updateList(lists[0].id, name: "Link", rule: equivalent)
        let candidate = try reopened.createList(name: "Link", rule: equivalent)
        let adopted = try reopened.installDefaultSmartLists(named: names, restoringMissing: true)
        try check(adopted[.link] == candidate && adopted[.today] == ids[.today])
    }

    func testResetHistory(_ directory: URL) throws {
        struct Failure: Error { let line: Int }
        func check(_ condition: Bool, line: Int = #line) throws {
            guard condition else { throw Failure(line: line) }
        }
        func draft(_ text: String) -> ClipDraft {
            let format = ClipboardRepresentation(type: "public.utf8-plain-text", data: Data(text.utf8))
            return .init(kind: .text, title: String(text.prefix(32)), text: text,
                         payload: .init(items: [.init(representations: [format])]))
        }
        let names: [DefaultSmartList: String] = [.today: "Today", .text: "Text", .image: "Image", .link: "Link"]
        let url = directory.appendingPathComponent("history.sqlite")
        let store = try HistoryStore(url: url)
        // Reset also works before the default list and migration tables have been installed.
        let initial = try store.resetHistory(defaultLists: names)
        try check(initial.count == names.count)
        guard let textList = initial[.text] else { throw Failure(line: #line) }
        try store.deleteList(textList)
        let list = try store.createList(name: "Old collection")
        _ = try store.createList(name: "Old smart list", rule: .init(search: "hidden"))
        let imported = directory.appendingPathComponent("lists.json")
        try Data(#"{"items":[],"lists":[{"name":"Legacy","listType":0}],"applications":[],"excludeRules":[]}"#.utf8)
            .write(to: imported)
        try store.importPasteNowExport(from: imported)
        let clips = try store.recordCaptured([draft("hidden"), draft("pinned"), draft("pending"),
                                              draft("broken"), draft(String(repeating: "z", count: 150_000))],
                                             exclusionTypes: ["com.example.private"])
        try store.setMembership(true, entryID: clips[0], listID: list)
        try store.setHiddenFromHistory(true, entryIDs: [clips[0]])
        try store.setPinned(true, id: clips[1])
        try store.setPinnedSortMode(.manual)
        try store.stageDeletion([clips[2]])
        try store.recordReuse(.paste)
        var db: OpaquePointer?
        defer { sqlite3_close(db) }
        try check(sqlite3_open_v2(url.path, &db, SQLITE_OPEN_READWRITE, nil) == SQLITE_OK)
        try check(sqlite3_exec(db, "INSERT INTO quarantined_payloads VALUES (\(clips[3]))", nil, nil, nil) == SQLITE_OK)
        let lists = try store.lists()
        let statistics = try store.usageStatistics()

        // Invalid last name fails after deletion and the first three default-list inserts.
        var invalid = names
        invalid[.link] = " "
        do {
            _ = try store.resetHistory(defaultLists: invalid)
            throw Failure(line: #line)
        } catch HistoryStoreError.invalidListName {}
        try check(try store.lists() == lists)
        try check(try store.pendingDeletionBatch().deletedIDs == [clips[2]])
        try check(try store.entries(listID: list).first?.isHiddenFromHistory == true)
        try check(try store.pinnedSortMode() == .manual)
        try check(try store.entries(pinnedOnly: true).map(\.id) == [clips[1]])
        try check(try store.usageStatistics() == statistics)

        let restored = try store.resetHistory(defaultLists: names)
        try check(try !store.undoDeletion())
        let reopened = try HistoryStore(url: url)
        try check(try reopened.installDefaultSmartLists(named: names) == restored)
        try check(try reopened.lists().map(\.name) == ["Today", "Text", "Image", "Link"])
        try check(try reopened.entries().isEmpty)
        try check(try reopened.pinnedSortMode() == .byTime)
        try check(try reopened.usageStatistics() == HistoryUsageStatistics())
        try check((restored.values.min() ?? 0) > (lists.map(\.id).max() ?? 0))
        for table in ["clips", "clip_payloads", "hidden_from_history", "quarantined_payloads", "memberships",
                      "pinned_order", "pinned_collection_state", "clip_exclusion_types", "clip_search_overflow",
                      "clip_pastenow_fields", "clip_pastenow_types", "pastenow_migration_lists"] {
            var statement: OpaquePointer?
            defer { sqlite3_finalize(statement) }
            try check(sqlite3_prepare_v2(db, "SELECT 1 FROM \(table) LIMIT 1", -1, &statement, nil) == SQLITE_OK)
            try check(sqlite3_step(statement) == SQLITE_DONE)
        }
        let fresh = try reopened.record(draft("pinned"))
        try check(fresh > (clips.max() ?? 0))
        try check(try store.entry(for: clips[1]) == nil)
        try check(try store.entries(listID: restored[.text]).map(\.id) == [fresh])
    }
}
