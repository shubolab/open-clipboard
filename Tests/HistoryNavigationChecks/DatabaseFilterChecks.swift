import AppKit
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkDatabaseFilters() throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: false,
                                                attributes: [.posixPermissions: 0o700])
        defer { try? FileManager.default.removeItem(at: directory) }
        try autoreleasepool { try runDatabaseChecks(in: directory) }
    }

    private static func runDatabaseChecks(in directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        func record(_ value: String, source: String, time: TimeInterval) throws -> Int64 {
            let text = ClipboardRepresentation(type: "public.utf8-plain-text", data: Data(value.utf8))
            return try store.record(ClipDraft(kind: .text, title: value, text: value, sourceApp: source,
                                              payload: .init(items: [.init(representations: [text])]),
                                              createdAt: Date(timeIntervalSince1970: time)))
        }
        let oldest = try record("alpha one", source: "Editor", time: 1)
        let middle = try record("beta", source: "Browser", time: 2)
        let newest = try record("alpha two", source: "Editor", time: 3)
        let outside = try record("alpha outside", source: "Browser", time: 4)
        let listID = try store.createList(name: "Fixture")
        let list = HistoryFilter.list(listID)
        try store.setMembership(true, entryIDs: [oldest, middle, newest], listID: listID)
        try store.setPinned(true, entryIDs: [middle, outside])
        try store.setHiddenFromHistory(true, entryIDs: [newest])

        func page(_ filter: HistoryFilter, _ input: String = "", idOnly: Bool = false,
                  offset: Int = 0) throws -> (ids: [Int64], offset: Int) {
            let scope: DatabaseWindowController.Scope = idOnly ? .recordID : .content
            let listID: Int64?
            if case .list(let id) = filter { listID = id } else { listID = nil }
            let page = try store.databasePage(search: scope.query(input), listID: listID,
                                              pinnedOnly: filter == .pinned, offset: offset, limit: 3)
            return (page.rows.map(\.clip.id), page.offset)
        }
        let all = try page(.all)
        try expect(all.ids == [outside, newest, middle], "Database includes hidden entries in chronological order")
        let first = try page(list)
        let last = try page(list, offset: 2)
        let stale = try page(list, offset: 4)
        try expect(first.ids == [newest, middle, oldest] && last.ids == [oldest] && last.offset == 2,
                   "The first batch and subsequent page include only collection members")
        try expect(stale.ids == first.ids && stale.offset == 0, "Empty stale pages reopen the same collection at the start")
        let byContent = try page(list, "alpha")
        let bySource = try page(list, "Browser")
        try expect(byContent.ids == [newest, oldest] && bySource.ids == [middle],
                   "Database content and source searches both respect collection membership")
        let byNumber = try page(list, "\(oldest)", idOnly: true, offset: 2)
        let byHash = try page(list, "#\(newest)")
        let byPrefix = try page(list, "ID: \(outside)")
        let invalid = try page(list, "alpha", idOnly: true)
        try expect(byNumber.ids == [oldest] && byNumber.offset == 0 && byHash.ids == [newest]
                   && byPrefix.ids.isEmpty && invalid.ids.isEmpty,
                   "Clip ID forms ignore page offsets, exclude nonmembers and never fall back to a text search")
        let pins = try page(.pinned)
        let unpinnedID = try page(.pinned, "#\(oldest)")
        let pinnedID = try page(.pinned, "id:\(outside)")
        try expect(pins.ids == [outside, middle] && unpinnedID.ids.isEmpty && pinnedID.ids == [outside],
                   "Pinned database view checks pin status for exact clip IDs")
        let cancellation = HistorySearchCancellation()
        cancellation.cancel()
        do {
            _ = try store.databasePage(search: .exactID(oldest), listID: listID, cancellation: cancellation)
            try expect(false, "Superseded database searches should stop before accessing storage")
        } catch is CancellationError {}

        let viewer = DatabaseWindowController(store: store)
        guard let window = viewer.window, let root = window.contentView else { throw CocoaError(.fileReadUnknown) }
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        let views = descendants(root)
        let toolbarItems = window.toolbar?.items ?? []
        guard let search = toolbarItems.compactMap({ $0 as? NSSearchToolbarItem }).first?.searchField,
              let table = views.compactMap({ $0 as? NSTableView }).first,
              let scopes = views.compactMap({ $0 as? NSSegmentedControl }).first,
              let importer = toolbarItems.compactMap({ $0 as? NSMenuToolbarItem }).first,
              let exporter = toolbarItems.compactMap({ $0 as? NSMenuToolbarItem }).last else {
            throw Failure(message: "Missing database toolbar or table")
        }
        try expect(table.tableColumns.map { $0.identifier.rawValue } == ["id", "text", "timestamp", "textLength", "list"]
                   && table.tableColumns.filter { $0.sortDescriptorPrototype != nil }.count == 4
                   && table.allowsMultipleSelection && table.doubleAction == nil,
                   "Five columns, only Record ID is unsortable, native multi-selection and no double-click action")
        try expect(scopes.selectedSegment == 0 && scopes.label(forSegment: 0) == uiText("Record ID"),
                   "Record ID is the default search scope")
        func waitFor(_ message: String, _ predicate: () -> Bool) throws {
            // The CLI can run at background priority on a busy desktop. Wait only
            // until the requested table state appears, including its async cells.
            let deadline = ContinuousClock.now + .seconds(12)
            while !predicate() {
                guard ContinuousClock.now < deadline else {
                    throw Failure(message: "\(message) (timed out, rows=\(table.numberOfRows), selected=\(table.selectedRow))")
                }
                RunLoop.main.run(until: Date(timeIntervalSinceNow: 0.015))
            }
        }
        func commit(_ value: String) {
            search.stringValue = value
            _ = search.sendAction(search.action, to: search.target)
        }
        func cell(_ row: Int, _ column: Int) -> String? {
            let view = viewer.tableView(table, viewFor: table.tableColumns[column], row: row)
            return (view as? NSTextField)?.stringValue
        }
        commit("")
        try waitFor("The full database is one continuous table") { table.numberOfRows == 4 }
        root.layoutSubtreeIfNeeded()
        try expect(root.frame.size == NSSize(width: 1024, height: 600) && window.frameAutosaveName.isEmpty,
                   "The database opens at its native size without saving test window preferences")
        window.setContentSize(NSSize(width: 670, height: 380))
        root.layoutSubtreeIfNeeded()
        try expect(table.rect(ofColumn: 4).maxX <= table.visibleRect.maxX + 1 && table.tableColumns[1].width >= 100,
                   "All five columns fit at minimum width")
        window.setContentSize(NSSize(width: 1024, height: 600))
        root.layoutSubtreeIfNeeded()
        try expect(cell(0, 0) == String(outside) && cell(0, 1) == "alpha outside" && cell(0, 3) == "13"
                   && window.subtitle == uiText("%lld items", Int64(4)), "Visible values use the full text and actual total")
        try expect(viewer.menu(forRow: -1) == nil && viewer.menu(forRow: 4) == nil, "Blank space has no delete menu")
        let selected = IndexSet([1, 3])
        table.selectRowIndexes(selected, byExtendingSelection: false)
        var deleted: [Int64] = []
        viewer.onDelete = { deleted = $0 }
        guard let menu = viewer.menu(forRow: 1), let action = menu.items.first else {
            throw Failure(message: "Missing database item menu")
        }
        try expect(menu.items.count == 1 && action.title == uiText("Delete") && table.selectedRowIndexes == selected,
                   "A contextual click inside a multi-selection keeps it intact")
        menu.performActionForItem(at: 0)
        try expect(deleted == [newest, oldest], "Delete sends the selected IDs in visual order")
        deleted = []
        _ = viewer.menu(forRow: 2)
        menu.performActionForItem(at: 0)
        try expect(deleted.isEmpty && table.selectedRowIndexes == IndexSet(integer: 2),
                   "A stale menu cannot delete a replacement selection")
        table.sortDescriptors = [NSSortDescriptor(key: "textLength", ascending: true)]
        try waitFor("A sort applies to the entire table and keeps the selected clip") {
            cell(0, 0) == String(middle) && table.selectedRow == 0
        }
        viewer.setUndoCount(2)
        var restored = false
        viewer.onUndoDelete = { restored = true }
        let button = descendants(root).compactMap { $0 as? NSButton }.first { $0.title == uiText("Undo") }
        button?.performClick(nil)
        try expect(restored, "The database can undo the pending global batch")
        viewer.setUndoCount(0)
        scopes.selectedSegment = DatabaseWindowController.Scope.text.rawValue
        commit("alpha")
        commit("beta")
        try waitFor("Only the latest async text query is rendered") { table.numberOfRows == 1 && cell(0, 1) == "beta" }
        commit("#" + String(middle))
        try waitFor("Text mode treats ID notation literally") { table.numberOfRows == 0 }
        scopes.selectedSegment = DatabaseWindowController.Scope.content.rawValue
        commit("Browser")
        try waitFor("Source search remains available") { table.numberOfRows == 2 }
        let originalTitle = window.title
        let section = HistorySection(filter: list, title: "Fixture", symbol: "folder")
        viewer.setCollection(section)
        try expect(window.title == uiText("Database View") + " - Fixture"
                   && exporter.menu.items.contains { $0.title == uiText("Export Entire Database…") },
                   "A collection title and whole-database export label make the two scopes explicit")
        var exported: HistoryFilter?
        var imported: HistoryFilter?
        viewer.onExportCollection = { exported = $0 }
        viewer.onImportTextFile = { imported = $0 }
        exporter.menu.performActionForItem(at: 0)
        importer.menu.performActionForItem(at: 0)
        try expect(exported == list && imported == list, "The primary file actions target the active collection")
        commit("")
        try waitFor("The actual window query is restricted to the list") { table.numberOfRows == 3 }
        try expect(viewer.menu(forRow: 0)?.items.first?.title == uiText("Delete from the database and all lists"),
                   "Scoped windows make the effect of deletion explicit")
        search.stringValue = "alpha"
        viewer.updateCollection([HistorySection(filter: list, title: "Renamed", symbol: "folder")])
        try expect(window.title.hasSuffix(" - Renamed") && search.stringValue == "alpha",
                   "Renaming a group preserves its current database search")
        try store.deleteList(listID)
        let removed = try page(list, "#\(oldest)")
        try expect(removed.ids.isEmpty, "A pending query for a missing group never returns an unrelated clip")
        viewer.updateCollection([])
        try expect(window.title == originalTitle && search.stringValue.isEmpty,
                   "Removing the active group resets the window to the whole database")
        let pinned = HistorySection(filter: .pinned, title: "Pinned", symbol: "pin")
        viewer.setCollection(pinned)
        viewer.setCollection(nil)
        try expect(window.title == originalTitle && exporter.menu.items.first?.title == uiText("Export for PasteNow…"),
                   "Reopening from the main menu clears the prior collection")
        viewer.setCollection(pinned)
        viewer.setCollection(HistorySection(filter: .all, title: "All", symbol: "clock"))
        try expect(window.title == originalTitle && !window.isVisible,
                   "The All collection restores the whole database without showing a window during checks")
        let bulk = try store.recordBatch((0..<345).map { number in
            let value = "row-\(number)"
            let text = ClipboardRepresentation(type: "public.utf8-plain-text", data: Data(value.utf8))
            return ClipDraft(kind: .text, title: value, text: value, payload: .init(items: [.init(representations: [text])]),
                             createdAt: Date(timeIntervalSince1970: 100 + Double(number)))
        })
        table.sortDescriptors = [NSSortDescriptor(key: "timestamp", ascending: false)]
        try waitFor("The table reports all rows, including rows without materialized cells") { table.numberOfRows == 349 }
        try waitFor("Scrolling across pages loads the requested detail in place") { cell(322, 1) == "row-22" }
        table.selectRowIndexes(IndexSet([0, 322]), byExtendingSelection: false)
        viewer.menu(forRow: 322)?.performActionForItem(at: 0)
        try expect(deleted == [bulk[344], bulk[22]], "Selection and delete cover distant rows without loading every clip")
        window.close()
        try expect(table.numberOfRows == 0, "Closing discards database rows and cancels detail reads")
        print("PASS database toolbar, continuous scrolling, multi-selection, scoped actions, sort and search")
    }
}
