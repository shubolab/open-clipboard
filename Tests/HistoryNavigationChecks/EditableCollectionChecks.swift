import AppKit
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkEditableCollections() throws {
        let name = "dev.openclipboard.collection-checks.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: name)!
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer {
            defaults.removePersistentDomain(forName: name)
            try? FileManager.default.removeItem(at: directory)
        }
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let preferences = AppPreferences(defaults: defaults)
        let existing = try store.createList(name: "Existing", sortMode: .manual)
        let manual = HistoryFilter.list(existing)
        preferences.sidebarOrder = [manual.preferenceKey, "today", "pinned", "kind.image", "kind.text", "all"]
        preferences.lastHistoryFilterKey = "kind.text"
        preferences.setStyle(.compact, for: .kind(.image))
        try preferences.installCollections(in: store)
        let roles = preferences.defaultListIDs
        let today = HistoryFilter.list(roles[.today]!)
        let image = HistoryFilter.list(roles[.image]!)
        let text = HistoryFilter.list(roles[.text]!)
        try expect(preferences.lastHistoryFilterKey == text.preferenceKey && preferences.style(for: image) == .compact,
                   "Upgrade migrates the open collection and per-collection layout")
        let available = try store.lists()
        preferences.historyReopenMode = .restore
        try expect(preferences.initialCollection(in: available, hasNewCopies: true) == text,
                   "Quick paste before the first opening restores the migrated collection")
        preferences.historyReopenMode = .unlessCopied
        try expect(preferences.initialCollection(in: available, hasNewCopies: false) == text &&
                   preferences.initialCollection(in: available, hasNewCopies: true) == manual,
                   "A new copy decides whether to use the first list on cold start")
        preferences.historyReopenMode = .reset
        try expect(preferences.initialCollection(in: available, hasNewCopies: false) == manual,
                   "The first list is used when restoring is disabled")
        preferences.historyReopenMode = .restore
        preferences.lastHistoryFilterKey = "list.9999999"
        try expect(preferences.initialCollection(in: available, hasNewCopies: false) == manual, "Ignore a deleted list")
        preferences.lastHistoryFilterKey = "pinned"
        var reads = 0
        func loadLists() -> [ClipList] { reads += 1; return available }
        try expect(preferences.initialCollection(in: loadLists(), hasNewCopies: true) == .pinned && reads == 0,
                   "Restoring the pin collection does not read the list table")
        let history = HistoryWindow()
        func refresh() throws {
            history.setLists(try store.lists(), layout: preferences.collectionLayout, order: preferences.sidebarOrder)
        }
        try refresh()
        let order: [HistoryFilter] = [manual, today, .pinned, image, text, .all, .list(roles[.link]!)]
        try expect(history.sections.map(\.filter) == order, "Upgrade keeps the existing sidebar order")
        let current = history.sections[1]
        let pin = history.sections[2]
        let menu: (HistoryFilter, Bool) -> NSMenu = { filter, option in
            let menu = NSMenu()
            history.populateCollectionMenu(menu, for: filter, option: option)
            return menu
        }
        let titles: (NSMenu) -> [String] = { $0.items.map { $0.isSeparatorItem ? "-" : $0.title } }
        let edit = [uiText("Edit List"), uiText("Delete List")]
        let database = ["-", uiText("Database View")]
        let normal = menu(manual, true)
        try expect(titles(normal) == edit + ["-", uiText("Sort by Time"), "-", uiText("Import Content")] + database,
                   "Option reveals import after the restore-sort group")
        try expect(titles(menu(today, false)) == edit + database && titles(menu(.pinned, false)) == edit + database,
                   "All sample lists are editable")
        let all = menu(.all, true)
        try expect(titles(all) == [uiText("Empty Items"), uiText("Delete List")] + database + ["-"]
                   + history.sections.filter { $0.filter != .all }.map(\.tabTitle), "All links follow tab order")
        try expect(!titles(menu(.all, false)).contains(uiText("Delete List")), "All removal requires Option")
        history.navigate(manual, search: "keep query")
        all.performActionForItem(at: 6)
        try expect(history.filter == today && history.hasDateDependentFilter, "All jumps by identity")
        var databaseTarget: HistoryFilter?
        var importTarget: HistoryFilter?
        history.onAction = { action, _ in
            if case .collectionDatabase(let scope) = action { databaseTarget = scope?.filter }
            if case .importTextFile(let filter) = action { importTarget = filter }
        }
        normal.performActionForItem(at: normal.items.count - 1)
        try expect(databaseTarget == manual, "Right click scopes the database to the clicked manual collection")
        menu(today, false).performActionForItem(at: 3)
        try expect(databaseTarget == nil, "Smart list opens the complete database")
        menu(.pinned, true).performActionForItem(at: 3)
        try expect(importTarget == .pinned, "Import targets the clicked pin collection")
        let newRule = SmartListRule(matchMode: .all, conditions: [.containsText("saved")])
        _ = try preferences.saveCollection(in: store, editing: current, name: "Changed", rule: newRule)
        _ = try preferences.saveCollection(in: store, editing: pin, name: "Favorites", rule: nil)
        try refresh()
        try expect(history.filter == today && !history.hasDateDependentFilter && history.sections[1].title == "Changed",
                   "Editing rules retains identity and updates calendar behavior")
        try expect(history.sections[2].tabTitle == "Favorites", "Pin title is editable")
        do {
            _ = try preferences.saveCollection(in: store, editing: current, name: "Favorites", rule: newRule)
            try expect(false, "Duplicate titles must be rejected")
        } catch is CollectionNameConflict {}
        try preferences.deleteCollection(image, in: store)
        try refresh()
        try expect(history.filter == today, "Removing another collection does not change the selection")
        try preferences.deleteCollection(today, in: store)
        try refresh()
        try expect(history.filter == manual, "Removing the active collection selects the first remaining collection")
        let reopened = AppPreferences(defaults: defaults)
        try reopened.installCollections(in: store)
        try expect(reopened.defaultListIDs[.today] == nil && reopened.pinnedCollectionName == "Favorites",
                   "Deletion and renaming persist across launch")
        try reopened.deleteCollection(.all, in: store)
        try reopened.deleteCollection(.pinned, in: store)
        let remaining = try store.lists()
        try expect(!reopened.showsAllCollection && reopened.pinnedCollectionName == nil
                   && reopened.firstCollection(in: remaining) == manual, "Quick paste resolves after removal")
        let next = AppPreferences(defaults: defaults)
        try next.installCollections(in: store)
        try expect(next.showsAllCollection && next.pinnedCollectionName == nil, "Only All returns automatically")
        try next.installCollections(in: store, restoringMissing: true)
        try expect(next.defaultListIDs.count == 4 && next.pinnedCollectionName == "📌" && next.defaultListIDs[.text] == roles[.text],
                   "Restoring defaults does not replace retained lists")
        try next.deleteCollection(.list(next.defaultListIDs[.today]!), in: store)
        _ = try next.saveCollection(in: store, editing: pin, name: DefaultSmartList.today.title, rule: nil)
        try next.installCollections(in: store, restoringMissing: true)
        let restored = next.collectionLayout.sections(lists: try store.lists(), extras: false, order: [])
        try expect(Set(restored.map(\.tabTitle)).count == restored.count,
                   "The title of a renamed pin is reserved when restoring samples")
        try next.deleteCollection(.pinned, in: store)
        do {
            _ = try next.saveCollection(in: store, editing: nil, name: "📌", rule: nil)
            try expect(false, "Do not shadow the pin tab when it is restored")
        } catch is CollectionNameConflict {}
        print("PASS editable sample lists, list menus, migration, deletion, quick paste order and restore")
    }
}
