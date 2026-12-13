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
}
