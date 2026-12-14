import AppKit
import Carbon
@testable import ClipboardCore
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
        try checkAllCollectionMenuSize()
        try checkCollectionSearch()
        try checkCollectionComposition()
        try checkCollectionNavigation(in: store)
        print("PASS editable sample lists, list menus, migration, deletion, quick paste order and restore")
    }

    private static func checkAllCollectionMenuSize() throws {
        let history = HistoryWindow()
        let search = uiText("Find a Collection…")
        guard let action = history.historyToolsMenu().item(withTitle: search)?.action else {
            throw Failure(message: "Missing collection search command")
        }
        for count in [20, 21, 512] {
            // All and Pinned are already visible.
            history.setLists((1...(count - 2)).map {
                ClipList(id: Int64($0), name: "Group \($0)", rule: nil, sortMode: .manual)
            })
            try expect(history.sections.count == count, "Count visible collections including All and Pinned")
            for option in [false, true] {
                let menu = NSMenu()
                history.populateCollectionMenu(menu, for: .all, option: option)
                let commands = [uiText("Empty Items")] + (option ? [uiText("Delete List")] : [])
                    + ["-", uiText("Database View"), "-"]
                let links = count == 20 ? history.sections.filter { $0.filter != .all }.map(\.tabTitle) : [search]
                let titles = menu.items.map { $0.isSeparatorItem ? "-" : $0.title }
                try expect(titles == commands + links, "All keeps its commands and limits shortcuts at \(count) groups")
                if count > 20 {
                    let find = menu.items.last
                    try expect(find?.target === history && find?.action == action,
                               "The All menu reuses the collection picker for large lists")
                }
            }
        }
    }

    private static func checkCollectionSearch() throws {
        let sections = HistoryCollectionLayout().sections(lists: [], extras: false, order: [])
        let picker = HistoryCollectionPicker(sections: sections, current: .all)
        guard let search = picker.view.subviews.compactMap({ $0 as? NSSearchField }).first else {
            throw Failure(message: "Missing collection search field")
        }
        let editor = NSTextView(frame: .zero)
        var choices = [HistoryFilter]()
        picker.onChoose = { choices.append($0) }
        for query in [" 📌 ", "no-such-collection", uiText("Pinned"), uiText("History")] {
            search.stringValue = query
            picker.controlTextDidChange(Notification(name: NSControl.textDidChangeNotification, object: search))
            _ = picker.control(search, textView: editor, doCommandBy: #selector(NSResponder.insertNewline(_:)))
        }
        try expect(choices == [.pinned, .pinned, .all],
                   "Find the pin by its tab or its full name, ignore empty results and keep the History alias")
    }

    private static func checkCollectionComposition() throws {
        let sections = [
            HistorySection(filter: .list(1), title: "工作室", symbol: "folder"),
            HistorySection(filter: .list(2), title: "工作日志", symbol: "folder"),
            HistorySection(filter: .list(3), title: "工具", symbol: "folder"),
            HistorySection(filter: .list(4), title: "工作日志", symbol: "folder"),
        ]
        let picker = HistoryCollectionPicker(sections: sections, current: .list(3))
        let panel = NSPanel(contentRect: picker.view.bounds, styleMask: .titled, backing: .buffered, defer: false)
        panel.alphaValue = 0
        panel.ignoresMouseEvents = true
        panel.contentViewController = picker
        panel.orderBack(nil)
        defer { panel.orderOut(nil) }
        let controls = picker.view.subviews
        guard let search = controls.compactMap({ $0 as? NSSearchField }).first,
              let table = controls.compactMap({ ($0 as? NSScrollView)?.documentView as? NSTableView }).first,
              let open = controls.compactMap({ $0 as? NSButton }).first,
              panel.makeFirstResponder(search), let editor = search.currentEditor() as? NSTextView else {
            throw Failure(message: "Missing collection picker controls or field editor")
        }
        var choices = [HistoryFilter]()
        var cancelled = false
        picker.onChoose = { choices.append($0) }
        picker.onCancel = { cancelled = true }
        let change = Notification(name: NSControl.textDidChangeNotification, object: search)
        func replace(_ text: String) {
            editor.insertText(text, replacementRange: NSRange(location: 0, length: editor.string.utf16.count))
            picker.controlTextDidChange(change)
        }
        func compose() {
            editor.setMarkedText("zuo", selectedRange: NSRange(location: 3, length: 0),
                                 replacementRange: NSRange(location: 1, length: 0))
            picker.controlTextDidChange(change)
        }
        func command(_ selector: Selector) -> Bool {
            picker.control(search, textView: editor, doCommandBy: selector)
        }
        let down = #selector(NSResponder.moveDown(_:)), up = #selector(NSResponder.moveUp(_:))
        let confirm = #selector(NSResponder.insertNewline(_:)), cancel = #selector(NSResponder.cancelOperation(_:))
        replace("工")
        try expect(table.selectedRow == 2 && command(down) && table.selectedRow == 3,
                   "A matching current collection stays selected when typing, then Down moves one row")
        compose()
        try expect(editor.hasMarkedText() && !table.isEnabled && !open.isEnabled
                   && !command(up) && !command(down) && !command(confirm) && !command(cancel),
                   "Composition owns arrows, Return and Escape and blocks clicks on the previous results")
        open.sendAction(open.action, to: open.target)
        try expect(choices.isEmpty && !cancelled && table.numberOfRows == 4 && table.selectedRow == 3,
                   "An in-flight Open action cannot choose a stale result or disturb selection")
        replace("工")
        try expect(!editor.hasMarkedText() && open.isEnabled && table.isEnabled && table.selectedRow == 3,
                   "Cancelling marked text restores the original results and keyboard selection")
        compose()
        replace("工作")
        try expect(table.numberOfRows == 3 && table.selectedRow == 2 && command(confirm) && choices == [.list(4)],
                   "Committing a narrower query follows the selected ID across row changes and duplicate names")

        // Exercise native selection notifications without a synthetic change,
        // an extra command or a focus change to repair the results.
        replace("工")
        for commit in [false, true] {
            let mark = commit ? "作" : "zuo"
            editor.setMarkedText(mark, selectedRange: NSRange(location: mark.utf16.count, length: 0),
                                 replacementRange: NSRange(location: 1, length: 0))
            open.sendAction(open.action, to: open.target)
            try expect(editor.hasMarkedText() && !table.isEnabled && !open.isEnabled && choices == [.list(4)],
                       "A native mark blocks clicks on the last committed collection")
            if commit { editor.unmarkText() }
            else {
                editor.setMarkedText("", selectedRange: NSRange(location: 0, length: 0),
                                     replacementRange: NSRange(location: NSNotFound, length: 0))
            }
            let deadline = Date().addingTimeInterval(0.5)
            while !table.isEnabled && Date() < deadline {
                RunLoop.main.run(until: Date().addingTimeInterval(0.005))
            }
            try expect(!editor.hasMarkedText() && search.currentEditor() === editor && table.isEnabled && open.isEnabled
                       && table.numberOfRows == (commit ? 3 : 4) && table.selectedRow == (commit ? 2 : 3),
                       "An unmarked or cancelled search restores the selected collection before another key or click")
        }
        open.sendAction(open.action, to: open.target)
        try expect(choices == [.list(4), .list(4)], "The enabled Open button dispatches the committed collection by ID")
        replace("工作室")
        try expect(table.selectedRow == 0 && command(confirm) && choices.last == .list(1),
                   "Fall back to the first match when the previous choice no longer matches")
        replace("")
        try expect(table.selectedRow == 2 && command(cancel) && cancelled,
                   "Clearing search restores the active collection and Escape closes the picker")
    }

    private static func checkCollectionNavigation(in store: HistoryStore) throws {
        for index in 1...4 { _ = try store.createList(name: "A wide collection tab \(index)") }
        let lists = try store.lists()
        let ids = try store.recordBatch(["First", "Second"].map { text in
            ClipDraft(kind: .text, title: text, text: text, payload: .init(items: [
                .init(representations: [.init(type: "public.utf8-plain-text", data: Data(text.utf8))])
            ]))
        })
        let rows = try ids.compactMap { try store.entry(for: $0) }
        let history = HistoryWindow()
        let tools = history.historyToolsMenu()
        let show = tools.indexOfItem(withTitle: uiText("Show Collections Sidebar"))
        guard rows.count == 2, show >= 0, let window = history.window, let root = window.contentView else {
            throw Failure(message: "Missing collection navigation fixture")
        }
        window.alphaValue = 0
        window.ignoresMouseEvents = true
        defer { history.dismiss() }
        var query = ""
        history.onFilter = { _, text, _, _ in query = text; return rows }
        history.resolveStyle = { $0 == .pinned ? .grid : .rich }
        tools.performActionForItem(at: show)
        history.present(anchor: .centered, lists: lists, targetClipID: ids[0])
        root.layoutSubtreeIfNeeded()
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        guard let strip = descendants(root).compactMap({ $0 as? HistoryCollectionStrip }).first,
              let document = strip.documentView, let sidebar = strip.sidebar,
              let pin = history.sections.firstIndex(where: { $0.filter == .pinned }) else {
            throw Failure(message: "Missing collection controls")
        }
        func key(_ code: Int, _ text: String, _ flags: NSEvent.ModifierFlags = []) -> NSEvent {
            NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: flags, timestamp: 0,
                             windowNumber: window.windowNumber, context: nil, characters: text,
                             charactersIgnoringModifiers: text, isARepeat: false, keyCode: UInt16(code))!
        }
        try expect(query == ClipLink.idQuery(for: ids[0]), "A clip link opens with a temporary ID filter")
        sidebar.selectRowIndexes(IndexSet(integer: pin), byExtendingSelection: false)
        try expect(history.filter == .pinned && query.isEmpty && history.panelSnapshot()?.query == "",
                   "Choosing a collection in the sidebar clears the temporary clip link")

        history.navigate(.all, search: "keep")
        let arrowFlags: NSEvent.ModifierFlags = [.numericPad, .function]
        let down = key(kVK_DownArrow, "\u{f701}", arrowFlags), up = key(kVK_UpArrow, "\u{f700}", arrowFlags)
        try expect(window.makeFirstResponder(sidebar) && history.handleKey(down) === down,
                   "The sidebar receives its Down arrow")
        sidebar.keyDown(with: down)
        try expect(history.filter == .pinned && query == "keep" && window.firstResponder === sidebar
                   && history.handleKey(up) === up, "Moving down changes collections and preserves a typed query")
        sidebar.keyDown(with: up)
        try expect(history.filter == .all && query == "keep", "Up returns to the previous collection")

        history.present(anchor: .centered, lists: lists, startIn: .all, waitsForOpeningCapture: true)
        sidebar.selectRowIndexes(IndexSet(integer: pin), byExtendingSelection: false)
        try expect(history.isWaitingForOpeningCapture && history.panelSnapshot()?.style == .grid,
                   "A sidebar choice switches to its grid layout even while the latest copy is loading")
        history.finishOpeningCapture(newCaptures: 0, resetsHistory: false, canPaste: false)
        history.present(anchor: .centered, lists: lists, startIn: .all)
        try expect(history.handleKey(down) == nil && history.selectedEntries() == [rows[1]],
                   "Down from search still navigates the candidate list")

        history.navigate(.all, search: "keep")
        root.layoutSubtreeIfNeeded()
        let end = document.bounds.width - strip.contentView.bounds.width
        func firstTabVisible() -> Bool {
            document.subviews.contains { $0 is NSButton && $0.tag == 0 && strip.contentView.bounds.contains($0.frame) }
        }
        try expect(end > 150 && firstTabVisible(), "Fixture has an overflowing strip with its first tab selected")
        for command in [key(kVK_LeftArrow, "\u{f702}", .command), key(kVK_ANSI_R, "r", .command)] {
            strip.contentView.scroll(to: NSPoint(x: end, y: 0))
            strip.reflectScrolledClipView(strip.contentView)
            strip.update(sections: history.sections, selected: .all)
            strip.layoutSubtreeIfNeeded()
            try expect(!firstTabVisible(), "A passive refresh preserves horizontal scrolling")
            try expect(history.handleKey(command) == nil, "Handle explicit collection navigation")
            root.layoutSubtreeIfNeeded()
            try expect(history.filter == .all && firstTabVisible(), "Show the selected tab again on explicit navigation")
            try expect(query == (command.keyCode == UInt16(kVK_ANSI_R) ? "" : "keep"),
                       "Only Reset clears an ordinary search")
        }
        print("PASS sidebar navigation, link queries, pending layouts and revealing an offscreen selected tab")

        // Fit exactly two long names plus All and Pinned. Crossing this edge
        // by one point must yield the same result in both resize directions.
        guard let bar = strip.superview as? HistoryCollectionBar,
              let add = bar.subviews.compactMap({ $0 as? NSButton }).first(where: { $0.toolTip == uiText("Add Collection") }),
              let overflow = bar.subviews.compactMap({ $0 as? NSButton }).first(where: { $0 !== add }),
              let quick = HistoryNavigationItem.install(in: NSMenu()).first(where: { $0.command == .panel(.jumpToCollection) })
        else { throw Failure(message: "Missing collection bar controls") }
        let wide = Array(lists.filter { $0.name.hasPrefix("A wide collection tab") }.prefix(2))
        guard wide.count == 2 else { throw Failure(message: "Missing long names") }
        history.setLists(wide)
        let last = HistoryFilter.list(wide[1].id)
        history.navigate(last, search: "keep")
        let threshold = document.bounds.width + 15 + 14 + 24 + 3
        func checkBar(fits: Bool) throws {
            root.layoutSubtreeIfNeeded()
            let expected = bar.bounds.width - (fits ? 27 : 54)
            try expect(overflow.isHidden == fits && add.frame.maxX == bar.bounds.maxX &&
                       strip.frame.width == expected && strip.frame.height == 26,
                       "Only reserve a menu button when tabs overflow at \(bar.bounds.width) pt")
            try expect(document.subviews.contains {
                $0 is NSButton && $0.tag == history.sections.count - 1 && strip.contentView.bounds.contains($0.frame)
            }, "Keep the selected last tab fully visible")
            if fits { try expect(strip.contentView.bounds.minX == 0, "Reset horizontal offset after expanding") }
        }
        for delta: CGFloat in [-1, 0, 1, 0, -1] {
            window.setContentSize(NSSize(width: threshold + delta, height: 460))
            try checkBar(fits: delta >= 0)
            bar.needsLayout = true
            try checkBar(fits: delta >= 0)
        }
        history.setLists([wide[1]])
        try checkBar(fits: true)
        try expect(history.validateMenuItem(quick), "The quick selection command works without an overflow button")
        history.setLists(wide)
        try checkBar(fits: false)
        history.savedStandaloneFrame = { [weak history] in
            history?.window?.ignoresMouseEvents = true
            history?.window?.alphaValue = 0
            return nil
        }
        try expect(history.switchMode(to: .standalone, anchor: .centered), "Cannot switch to standalone")
        try checkBar(fits: true)
        history.savedSize = { [weak history] _ in
            history?.window?.ignoresMouseEvents = true
            history?.window?.alphaValue = 0
            return NSSize(width: 360, height: 460)
        }
        try expect(history.switchMode(to: .panel, anchor: .centered), "Cannot restore the smaller panel")
        history.repositionAfterDisplayChange()
        try checkBar(fits: false)
        try expect(history.filter == last && query == "keep", "Preserve the filter and search across width changes")
        print("PASS collection overflow, one-point resize boundary, list changes, quick selection and window modes")
    }
}
