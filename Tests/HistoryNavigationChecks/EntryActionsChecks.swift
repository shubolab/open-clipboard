import AppKit
@testable import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkDefaultSections() throws {
        let name = "dev.openclipboard.default-filters.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: name)!
        defer { defaults.removePersistentDomain(forName: name) }
        let preferences = AppPreferences(defaults: defaults)
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        try preferences.installCollections(in: store)
        let sections = preferences.collectionLayout.sections(lists: try store.lists(),
                                                              extras: preferences.showsExtraHistoryFilters, order: [])
        let filters: [HistoryFilter] = [.all, .pinned] + DefaultSmartList.allCases.compactMap {
            preferences.defaultListIDs[$0].map(HistoryFilter.list)
        }
        try expect(filters.count == 6 && sections.dropFirst(2).map(\.title) == DefaultSmartList.allCases.map(\.title),
                   "Four editable sample lists after the special collections")
        try expect(sections.map(\.filter) == filters && sections[1].tabTitle == "📌", "Factory collection order")
        try expect(filters.map(preferences.style(for:)) == [.rich, .rich, .rich, .compact, .grid, .rich],
                   "Factory collection styles")
        let picker = HistoryCollectionMenu(sections: sections)
        try expect(picker.items.map(\.title) == sections.map(\.tabTitle), "Tabs and picker use the same compact titles")
        preferences.setStyle(.rich, for: filters[4])
        preferences.panelStyle = .compact
        try expect(preferences.style(for: filters[4]) == .rich && preferences.style(for: .all) == .compact,
                   "Custom styles take precedence over user and factory defaults")
        preferences.sidebarOrder = ["kind.file", "pinned", "all"]
        try expect(preferences.showsExtraHistoryFilters && preferences.visibleSidebarOrder.first == "kind.file",
                   "Previous ordering restores extra filters")
        preferences.showsExtraHistoryFilters = false
        try expect(HistoryWindow.firstCollection(in: [], preferredOrder: preferences.visibleSidebarOrder) == .pinned,
                   "Quick paste skips hidden filters")
        let history = HistoryWindow()
        history.setExtraFiltersVisible(true)
        history.navigate(.kind(.file), search: "fixture")
        try expect(history.filter == .kind(.file), "Files can be revealed")
        history.setExtraFiltersVisible(false)
        try expect(history.filter == .all, "Hiding the selected extra filter restores All")
    }

    static func checkEntryActions() throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: false)
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        func make(_ kind: ClipKind, _ value: String) throws -> ClipSummary {
            let id = try store.record(.init(kind: kind, title: value, text: value,
                payload: .init(items: [.init(representations: [.init(type: kind == .file ? "public.file-url" : "public.utf8-plain-text", data: Data(value.utf8))])])))
            let entry = try store.entry(for: id)
            return entry!
        }
        let text = try make(.text, "alpha")
        let link = try make(.link, "https://example.org")
        let secondLink = try make(.link, "https://example.org/docs")
        let file1 = try make(.file, "file:///tmp/fixture1")
        let file2 = try make(.file, "file:///tmp/fixture2")
        let history = HistoryWindow()
        var styleReads: [Int64] = []
        history.onTextListStyles = { ids, _, reply in
            styleReads.append(contentsOf: ids)
            reply(ids == [text.id] ? [.dash, .star, .numbered] : [])
        }
        history.onFilter = { _, _, _, _ in [text] }
        history.navigate(.all)
        func menu(_ selection: [ClipSummary], target: String? = "Fixture", option: Bool = false) -> NSMenu {
            let menu = NSMenu()
            history.populateEntryMenu(menu, selected: selection, target: target, option: option)
            return menu
        }
        let single = menu([text])
        try expect(single.items[0].title.contains("Fixture") && single.items[0].keyEquivalent == "\r" &&
                   single.items[0].keyEquivalentModifierMask.isEmpty, "Paste target and Return are displayed")
        try expect(single.items[1].title == uiText("Paste As") && single.items[2].title == uiText("Copy") &&
                   single.items[3].title == uiText("Copy As"), "Paste and copy options are grouped in order")
        try expect(styleReads.isEmpty, "Opening the main menu must not load the payload")
        history.menuNeedsUpdate(single.items[1].submenu!)
        history.menuNeedsUpdate(single.items[3].submenu!)
        try expect(styleReads == [text.id], "Share a single list-style lookup between format menus")
        let paste = single.items[1].submenu?.items ?? []
        try expect(paste.first?.title == uiText("Plain Text") && paste.first?.keyEquivalentModifierMask == .option &&
                   paste.last?.title == uiText("Plain Text with Numbering"), "Format toggle and list styles")
        try expect(single.items.last?.title == uiText("Share…") && single.item(withTitle: uiText("Add Exclusion Rule…")) != nil,
                   "Single clips offer sharing and quick exclusions")
        let alternate = menu([text], option: true)
        try expect(alternate.items.last?.title == uiText("Export Original Data…") &&
                   alternate.item(withTitle: uiText("Exclusions"))?.submenu != nil, "Option exposes original data and exact matches")
        history.defaultTextPasteFormat = .plainText
        let url = menu([link], target: nil)
        let copy = url.item(withTitle: uiText("Copy As"))?.submenu
        try expect(url.items.first?.title == uiText("Copy") && copy?.items.first?.title == uiText("Original Text")
                   && copy?.item(withTitle: "Markdown") != nil, "Copy-only menu with link conversion")
        let multiple = menu([link, text])
        let alternateCopy = multiple.item(withTitle: uiText("Copy As"))?.submenu
        let choice = alternateCopy?.items.first
        try expect(choice?.title == uiText("Original Text") && choice?.keyEquivalent == "c" &&
                   choice?.keyEquivalentModifierMask == [.command, .option] &&
                   alternateCopy?.item(withTitle: uiText("Copy Link to Clip")) == nil &&
                   multiple.item(withTitle: uiText("Paste As"))?.submenu?.items.first?.title == uiText("Original Text") &&
                   multiple.item(withTitle: uiText("Add Exclusion Rule…")) == nil,
                   "Mixed text selection offers the alternate format without single-clip commands")
        history.temporaryPlainTextModifier = .command
        let commandCopy = menu([text]).item(withTitle: uiText("Copy As"))?.submenu?.items.first
        try expect(commandCopy?.keyEquivalent == "", "Command alone is reserved for ordinary Copy")
        history.temporaryPlainTextModifier = .option
        let files = menu([file1, file2])
        try expect(files.item(withTitle: uiText("Copy As"))?.submenu?.items.map(\.title) == [uiText("Full Path")],
                   "A file selection can copy all paths")
        history.onFilter = { _, _, _, _ in [link, file1] }
        history.navigate(.all)
        history.selectContextTarget(at: 0)
        var requests: [Int64] = []
        var reply: ((String?) -> Void)?
        history.onResolveOpenApplication = { entry, completion in
            requests.append(entry.id)
            reply = completion
        }
        let mainOpen = HistoryNavigationItem(.item(.open))
        _ = history.validateMenuItem(mainOpen)
        history.menuWillOpen(files)
        history.menuNeedsUpdate(url)
        try expect(requests.isEmpty && files.item(withTitle: uiText("Open")) == nil,
                   "Validation and multiple files never request a default app")
        let openLink = url.item(withTitle: uiText("Open"))
        history.menuWillOpen(url)
        reply?("Fixture Browser")
        try expect(requests == [link.id] && openLink?.title == uiText("Open in “%@”", "Fixture Browser") &&
                   openLink?.keyEquivalent == "o" && openLink?.keyEquivalentModifierMask == .command &&
                   mainOpen.title == uiText("Open"), "Only the context item names the browser and keeps Command-O")
        history.menuDidClose(url)
        history.selectContextTarget(at: 1)
        let fileMenu = menu([file1])
        let openFile = fileMenu.item(withTitle: uiText("Open"))
        history.menuWillOpen(fileMenu)
        reply?("Fixture Editor")
        try expect(requests == [link.id, file1.id] && openFile?.title == uiText("Open File in “%@”", "Fixture Editor") &&
                   fileMenu.item(withTitle: uiText("Show in Finder")) != nil, "Files name their editor alongside Finder")
        history.menuDidClose(fileMenu)
        let staleMenu = menu([file1])
        history.menuWillOpen(staleMenu)
        history.menuDidClose(staleMenu)
        reply?("Late Editor")
        try expect(staleMenu.item(withTitle: uiText("Open")) != nil, "Closing the menu discards late lookups")

        let group = try store.createList(name: "Fixture group")
        try store.setMembership(true, entryID: file1.id, listID: group)
        history.setLists(try store.lists())
        history.onFilter = { _, _, _, _ in [file1, file2] }
        history.navigate(.all)
        var reads = 0
        history.onMemberships = { ids, _, reply in
            reads += 1
            reply(try? store.membershipCounts(for: ids))
        }
        let list = findHistoryTable(in: history.window!.contentView!)!
        list.selectRowIndexes(IndexSet([0, 1]), byExtendingSelection: false)
        let memberRoot = menu([file1, file2])
        let memberMenu = memberRoot.item(withTitle: uiText("Add to Collection"))?.submenu
        try expect(reads == 0 && memberMenu?.items.first?.action == nil, "No synchronous membership query")
        history.menuNeedsUpdate(memberMenu!)
        try expect(reads == 1, "Request collection membership on first expansion")
        try expect(memberMenu?.items.first?.title == uiText("None") &&
                   memberMenu?.items.last?.state == .mixed, "Partial membership has a mixed checkmark")
        list.selectRowIndexes(IndexSet(integer: 0), byExtendingSelection: false)
        let singleRoot = menu([file1])
        let singleMember = singleRoot.item(withTitle: uiText("Add to Collection"))?.submenu
        history.menuNeedsUpdate(singleMember!)
        try expect(singleMember?.items.last?.state == .on && singleMember?.items.first?.state == .off,
                   "Single membership is checked")
        history.pastesSelection = false
        try expect(menu([text]).items.first?.title == uiText("Copy"), "Disabling automatic paste hides paste actions")
        let copyLinks = menu([link, secondLink])
        try expect(copyLinks.item(withTitle: uiText("Paste As")) == nil &&
                   copyLinks.item(withTitle: uiText("Copy As"))?.submenu?.items.prefix(2).map(\.title)
                       == [uiText("Original Text"), "Markdown"],
                   "Manual mode offers Markdown for multiple links without any single-clip actions")
        if case .editImage? = HistoryItemCommand.editText.action(for: .image) {} else {
            try expect(false, "Command-E edits images")
        }
        try checkNonTextFormats(file: file1, text: text)
        try checkMembershipPicker([file1, file2])
        try checkEntryMenuSelection(link: link, secondLink: secondLink, firstFile: file1, secondFile: file2)
        try checkDestinationRequests(link: link, file: file1)
        try checkDeferredMenuDetails(history, store: store, entry: text, listID: group)
    }

    private static func checkMembershipPicker(_ clips: [ClipSummary]) throws {
        let history = HistoryWindow()
        let counts: [Int64: Int] = [1: 2, 2: 1]
        let status = CollectionMemberships(counts: counts, total: clips.count)
        let manual = (1...512).map { ClipList(id: Int64($0), name: "Folder \($0)", rule: nil, sortMode: .manual) }
        let smart = ClipList(id: 700, name: "Smart", rule: .init(search: "x"), sortMode: .byTime)
        history.onFilter = { _, _, _, _ in clips }
        history.navigate(.all)
        guard let table = findHistoryTable(in: history.window!.contentView!) else { throw Failure(message: "No timeline") }
        table.selectRowIndexes([0, 1], byExtendingSelection: false)
        var requests = 0
        history.onMemberships = { _, _, done in requests += 1; done(counts) }
        for count in [20, 21, 512] {
            history.setLists([smart] + Array(manual.prefix(count)))
            let before = requests
            guard let menu = history.entryMenu(at: 1, option: false),
                  let add = menu.item(withTitle: uiText("Add to Collection"))?.submenu else {
                throw Failure(message: "Missing collection submenu")
            }
            try expect(requests == before, "Do not read memberships before expansion")
            history.menuNeedsUpdate(add)
            history.menuNeedsUpdate(add)
            try expect(requests == before + 1 && add.items.first?.title == uiText("None") &&
                       add.items[2].title == "📌" && add.item(withTitle: "Smart") == nil,
                       "One membership read per menu, preserving None and Pin and excluding smart groups")
            if count == 20 {
                try expect(add.items.count == 23 && add.items[3].state == .on && add.items[4].state == .mixed
                           && add.items[5].state == .off, "Exactly twenty regular groups retain the native submenu")
            } else {
                try expect(add.items.count == 4 && add.items.last?.title == uiText("Find a Collection…")
                           && add.items.last?.target === history, "Only one search command for large collections")
                history.menuDidClose(menu)
                try expect(history.validateMenuItem(add.items[3]), "Closing the menu stops reads but still allows dispatch")
                history.invalidateMembershipMenus()
                try expect(!history.validateMenuItem(add.items[3]), "Clearing memberships invalidates the previous pin snapshot")
            }
        }
        let sections = history.sections.filter { section in
            if case .list(let id) = section.filter { return id <= 512 }
            return false
        }
        let picker = HistoryCollectionPicker(sections: sections, current: .list(2), memberships: status)
        guard let list = picker.view.subviews.compactMap({ ($0 as? NSScrollView)?.documentView as? NSTableView }).first,
              let button = picker.view.subviews.compactMap({ $0 as? NSButton }).first,
              let search = picker.view.subviews.compactMap({ $0 as? NSSearchField }).first else {
            throw Failure(message: "Missing membership picker controls")
        }
        try expect(list.numberOfRows == 512 && list.selectedRow == 1, "Open on the current regular group")
        var choices: [HistoryFilter] = []
        picker.onChoose = { choices.append($0) }
        for row in [1, 0, 511] {
            let id = Int64(row + 1)
            list.selectRowIndexes(IndexSet(integer: row), byExtendingSelection: false)
            let cell = picker.tableView(list, viewFor: list.tableColumns.first, row: row)
            try expect(button.title == uiText(row == 0 ? "Remove from Collection" : "Add to Collection")
                       && cell?.toolTip == "Folder \(id) · " + status.summary(for: id),
                       "The visible action and accessible count must follow the selected group")
            button.sendAction(button.action, to: button.target)
        }
        search.stringValue = "nothing here"
        picker.controlTextDidChange(.init(name: NSControl.textDidChangeNotification, object: search))
        button.sendAction(button.action, to: button.target)
        try expect(choices == [.list(2), .list(1), .list(512)] && !button.isEnabled && list.numberOfRows == 0,
                   "A blank result cannot submit a previous choice")
        print("PASS searchable membership menu at 21 and 512 regular groups, state, cancellation and actions")
    }

    private static func checkNonTextFormats(file: ClipSummary, text: ClipSummary) throws {
        let history = HistoryWindow()
        history.onTextListStyles = { _, _, reply in reply([]) }
        func clip(_ id: Int64, _ kind: ClipKind, _ value: String?) -> ClipSummary {
            ClipSummary(id: id, kind: kind, title: "Fixture", hasCustomTitle: false, text: value,
                        sourceApp: nil, sourceBundleID: nil, createdAt: .now, isPinned: false,
                        byteCount: 16, isHiddenFromHistory: false)
        }
        func formats(_ selection: [ClipSummary]) -> (paste: [String]?, copy: [String]?) {
            let menu = NSMenu()
            history.populateEntryMenu(menu, selected: selection, target: "Fixture", option: false)
            func titles(_ name: String) -> [String]? {
                menu.item(withTitle: name)?.submenu?.items.map { $0.isSeparatorItem ? "-" : $0.title }
            }
            return (titles(uiText("Paste As")), titles(uiText("Copy As")))
        }
        let image = clip(101, .image, "Image caption")
        let binary = clip(102, .other, nil)
        let otherText = clip(103, .other, "First\nSecond")
        let clipLinks = [uiText("Copy Link to Clip"), uiText("Share Clip Link…")]
        for format in TextPasteFormat.allCases {
            history.defaultTextPasteFormat = format
            for entry in [image, binary] {
                let choices = formats([entry])
                try expect(choices.paste == nil && choices.copy == clipLinks,
                           "Non-text clips keep clip links without empty paste formats or a leading separator")
            }
            let paths = formats([file])
            try expect(paths.paste == [uiText("Full Path")] && paths.copy == [uiText("Full Path"), "-"] + clipLinks,
                       "A file offers path conversion and clip links without text-only options")
            let alternate = format == .original ? uiText("Plain Text") : uiText("Original Text")
            let mixed = formats([image, file, text])
            try expect(mixed.paste == [alternate] && mixed.copy == [alternate],
                       "Mixed selections still allow changing the text format")
            let other = formats([otherText])
            try expect(other.copy?.first == alternate && other.paste?.last == uiText("Loading list styles…"),
                       "Other clips with text retain deferred list formatting")
        }
    }

    private static func checkDestinationRequests(link: ClipSummary, file: ClipSummary) throws {
        typealias Request = AppDelegate.DestinationRequest
        for mode in [HistoryWindow.Mode.panel, .standalone] {
            let history = HistoryWindow(mode: mode)
            guard let window = history.window else { throw Failure(message: "Missing destination window") }
            window.alphaValue = 0
            window.ignoresMouseEvents = true
            history.onFilter = { _, _, _, _ in [link, file] }
            history.present(anchor: .centered, lists: [], startIn: .all)
            defer { history.dismiss() }
            window.contentView?.layoutSubtreeIfNeeded()
            guard let open = Request(for: link, in: history) else {
                throw Failure(message: "Open should work while search owns the keyboard")
            }
            try expect(open.currentHistory(in: history) === history && open.currentHistory(in: nil) == nil &&
                       Request(for: file, in: history) == nil, "Require the original window and selected entry")
            try expect(open.shareAnchor(for: link, in: history)?.window === window,
                       "A current share request has a visible card in the original window")
            history.navigate(.all, search: "fixture")
            try expect(open.currentHistory(in: history) == nil, "A different query invalidates the old URL")
            try expect(history.selectedEntries() == [link] && open.shareAnchor(for: link, in: history) == nil,
                       "An older share cannot open on a matching clip after a search")
            guard let menu = history.entryMenu(at: 1, option: false),
                  let reveal = menu.item(withTitle: uiText("Show in Finder")) else {
                throw Failure(message: "Missing Finder action on a file")
            }
            var captured: Request?
            history.onAction = { [weak history] action, entries in
                if case .revealInFinder = action, let entry = entries.first {
                    captured = Request(for: entry, in: history)
                }
            }
            history.menuDidClose(menu)
            menu.performActionForItem(at: menu.indexOfItem(withTitle: reveal.title))
            try expect(captured?.currentHistory(in: history) === history, "Closing a context menu still allows Finder")
            _ = history.selectContextTarget(at: 0)
            _ = history.selectContextTarget(at: 1)
            try expect(captured?.currentHistory(in: history) == nil && captured?.shareAnchor(for: file, in: history) == nil,
                       "Reselecting a file cannot revive a delayed reveal or share")
            guard let current = Request(for: file, in: history) else { throw Failure(message: "Missing file selection") }
            history.dismiss()
            try expect(current.currentHistory(in: history) == nil, "A dismissed picker cannot launch a file")
        }
        print("PASS delayed Open and Finder requests track menu dispatch, selection, search and dismissal")
    }

    private static func findHistoryTable(in view: NSView) -> HistoryTableView? {
        if let table = view as? HistoryTableView { return table }
        for child in view.subviews {
            if let table = findHistoryTable(in: child) { return table }
        }
        return nil
    }

    private static func checkDeferredMenuDetails(_ history: HistoryWindow, store: HistoryStore,
                                                 entry: ClipSummary, listID: Int64) throws {
        try store.setMembership(true, entryID: entry.id, listID: listID)
        history.onFilter = { _, _, _, _ in [entry] }
        history.navigate(.all)
        let loader = HistoryMenuLoader(store: store)
        history.onMemberships = loader.memberships
        history.onTextListStyles = { ids, token, reply in
            loader.listStyles(ids, limit: .max, cancellation: token, completion: reply)
        }
        func menu() -> NSMenu {
            let menu = NSMenu()
            history.populateEntryMenu(menu, selected: [entry], target: nil, option: false)
            return menu
        }
        let stylesTitle = uiText("Copy As"), listsTitle = uiText("Add to Collection")
        let ready = DispatchSemaphore(value: 0), release = DispatchSemaphore(value: 0)
        DispatchQueue.global(qos: .utility).async {
            store.synchronized {
                ready.signal()
                _ = release.wait(timeout: .now() + 3)
            }
        }
        defer { release.signal() }
        try expect(ready.wait(timeout: .now() + 2) == .success, "Hold fixture database for menu read")
        let start = Date()
        let root = menu()
        let copy = root.item(withTitle: stylesTitle)!.submenu!
        let lists = root.item(withTitle: listsTitle)!.submenu!
        history.menuNeedsUpdate(copy)
        history.menuNeedsUpdate(lists)
        let elapsed = Date().timeIntervalSince(start)
        try expect(elapsed < 1 && copy.items.last?.action == nil && lists.items.first?.action == nil,
                   "A busy database must not block either submenu or present false checkmarks")
        release.signal()
        let deadline = Date().addingTimeInterval(3)
        while (copy.items.last?.action == nil || lists.items.first?.action == nil) && Date() < deadline {
            RunLoop.current.run(mode: .eventTracking, before: Date().addingTimeInterval(0.01))
        }
        try expect(copy.items.last?.title == uiText("Plain Text with Numbering") && lists.items.last?.state == .on,
                   "Both submenus must update in the menu tracking run loop")
        var dispatched: [Int64] = []
        history.onAction = { _, clips in dispatched = clips.map(\.id) }
        history.menuDidClose(root)
        copy.performActionForItem(at: copy.items.count - 1)
        try expect(dispatched == [entry.id], "A click still dispatches after AppKit closes its menu")
        history.navigate(.all, search: "different")
        try expect(!history.validateMenuItem(copy.items.last!) && !history.validateMenuItem(lists.items.last!),
                   "Late-bound actions must keep their original query")

        var reply: (([Int64: Int]?) -> Void)?
        var cancellation: HistorySearchCancellation?
        history.onMemberships = { _, token, completion in cancellation = token; reply = completion }
        let closed = menu()
        let pending = closed.item(withTitle: listsTitle)!.submenu!
        history.menuNeedsUpdate(pending)
        history.menuDidClose(closed)
        reply?([listID: 1])
        try expect(cancellation?.isCancelled == true && pending.items.count == 1 && pending.items.first?.action == nil,
                   "Closing cancels outstanding work and discards stale callbacks")
        let failed = menu()
        let failedList = failed.item(withTitle: listsTitle)!.submenu!
        history.menuNeedsUpdate(failedList)
        reply?(nil)
        try expect(failedList.items.first?.title == uiText("Could not load collections") && failedList.items.first?.action == nil,
                   "Reading membership failed, so do not offer destructive actions based on an empty result")
        print("PASS deferred menu reads, cancellation and selection safety, busy store \(Int(elapsed * 1000)) ms")
    }

    private static func checkEntryMenuSelection(link: ClipSummary, secondLink: ClipSummary,
                                                firstFile: ClipSummary, secondFile: ClipSummary) throws {
        let history = HistoryWindow()
        guard let window = history.window, let root = window.contentView else { throw Failure(message: "Missing history window") }
        window.alphaValue = 0
        window.ignoresMouseEvents = true
        history.onFilter = { _, search, _, _ in search.isEmpty ? [link, firstFile, secondFile, secondLink] : [link] }
        var calls: [(ClipAction, [Int64])] = []
        history.onAction = { action, clips in calls.append((action, clips.map(\.id))) }
        history.present(anchor: .centered, lists: [], startIn: .all)
        defer { history.dismiss() }

        func menu() -> NSMenu {
            let result = NSMenu()
            history.populateEntryMenu(result, selected: history.selectedEntries(), target: nil, option: true)
            return result
        }
        func reject(_ items: [NSMenuItem], after change: String) throws {
            calls.removeAll()
            for item in items {
                // AppKit may already have validated an action before an asynchronous refresh.
                // Dispatch its selector directly so a disabled item cannot mask a missing guard.
                guard let action = item.action, NSApp.sendAction(action, to: history, from: item) else {
                    throw Failure(message: "Could not dispatch \(item.title)")
                }
                try expect(calls.isEmpty && !history.validateMenuItem(item), "\(item.title) stayed active after \(change)")
            }
        }

        let original = menu()
        guard let open = original.item(withTitle: uiText("Open")),
              let remove = original.item(withTitle: uiText("Remove from History…")),
              let copyAs = original.item(withTitle: uiText("Copy As"))?.submenu,
              let markdown = copyAs.item(withTitle: "Markdown"),
              let export = original.item(withTitle: uiText("Export Original Data…")) else {
            throw Failure(message: "Missing single-entry menu actions")
        }
        original.performActionForItem(at: original.indexOfItem(withTitle: open.title))
        copyAs.performActionForItem(at: copyAs.indexOfItem(withTitle: markdown.title))
        guard calls.count == 2, case .open = calls[0].0, case .copyMarkdown = calls[1].0 else {
            throw Failure(message: "Current Open and nested Copy As actions must still dispatch")
        }
        try expect(calls.allSatisfy { $0.1 == [link.id] }, "Current actions target the original link")
        try expect(history.selectContextTarget(at: 1) && history.selectedEntries() == [firstFile], "Move to a different openable clip")
        try reject([remove, open, markdown, export], after: "moving to another entry")

        history.navigate(.all)
        try expect(history.selectContextTarget(at: 0), "Select the original link")
        let beforeSearch = menu()
        guard let oldOpen = beforeSearch.item(withTitle: uiText("Open")),
              let oldRemove = beforeSearch.item(withTitle: uiText("Remove from History…")) else {
            throw Failure(message: "Missing actions before search")
        }
        history.navigate(.all, search: "example.org")
        try expect(history.selectedEntries() == [link] && !history.removesFromUnsearchedHistory,
                   "The same link now has different deletion semantics")
        try reject([oldRemove, oldOpen], after: "changing the search with the same selected ID")
        let beforeSwitch = menu()
        guard let oldDelete = beforeSwitch.item(withTitle: uiText("Delete…")) else {
            throw Failure(message: "Missing search result deletion action")
        }
        history.navigate(.pinned, search: "example.org")
        try expect(history.filter == .pinned && history.selectedEntries() == [link], "Preserve the entry and query across collections")
        try reject([oldDelete], after: "switching collections with the same search and ID")

        history.navigate(.all)
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        guard let table = descendants(root).compactMap({ $0 as? NSTableView }).first(where: { $0.doubleAction != nil }) else {
            throw Failure(message: "Missing history list")
        }
        table.selectRowIndexes(IndexSet([0, 1]), byExtendingSelection: false)
        let batch = menu()
        guard let actions = batch.item(withTitle: uiText("Add to Collection"))?.submenu,
              let none = actions.item(withTitle: uiText("None")) else {
            throw Failure(message: "Missing batch collection action")
        }
        actions.performActionForItem(at: actions.indexOfItem(withTitle: none.title))
        guard calls.count == 1, case .clearMemberships = calls[0].0, calls[0].1 == [link.id, firstFile.id] else {
            throw Failure(message: "The original batch must dispatch in selection order")
        }
        table.selectRowIndexes(IndexSet([0, 2]), byExtendingSelection: false)
        try expect(history.selectedEntries() == [link, secondFile], "Change only the second selected item")
        try reject([none], after: "changing a batch without changing its size or first ID")

        try expect(window.makeFirstResponder(table), "Focus the candidate list for Edit > Copy")
        table.selectRowIndexes(IndexSet(integer: 2), byExtendingSelection: false)
        table.selectRowIndexes(IndexSet(integer: 1), byExtendingSelection: true)
        let reversedFiles = [secondFile, firstFile]
        try expect(history.selectedEntries() == reversedFiles, "Select files from bottom to top")
        let files = NSMenu()
        history.populateEntryMenu(files, selected: reversedFiles, target: "Fixture", option: false)
        guard let copy = EditingMenus.edit().item(withTitle: uiText("Copy")), let copyAction = copy.action,
              history.validateMenuItem(copy), NSApp.sendAction(copyAction, to: history, from: copy),
              let copyFileAs = files.item(withTitle: uiText("Copy As"))?.submenu,
              let pasteFileAs = files.item(withTitle: uiText("Paste As"))?.submenu,
              let copyPaths = copyFileAs.item(withTitle: uiText("Full Path")),
              let pastePaths = pasteFileAs.item(withTitle: uiText("Full Path")),
              let removeFiles = files.item(withTitle: uiText("Remove %lld Items from History…", Int64(2))) else {
            throw Failure(message: "Missing actions for the selected files")
        }
        files.performActionForItem(at: 0)
        copyFileAs.performActionForItem(at: copyFileAs.indexOfItem(withTitle: copyPaths.title))
        pasteFileAs.performActionForItem(at: pasteFileAs.indexOfItem(withTitle: pastePaths.title))
        guard calls.count == 4, case .copyUsingTextFormat = calls[0].0, case .paste = calls[1].0,
              case .copyPath = calls[2].0, case .pastePath = calls[3].0,
              calls.allSatisfy({ $0.1 == [firstFile.id, secondFile.id] }) else {
            throw Failure(message: "Edit > Copy, Paste and both path actions must use display order")
        }
        files.performActionForItem(at: files.indexOfItem(withTitle: removeFiles.title))
        guard calls.count == 5, case .delete = calls[4].0, calls[4].1 == reversedFiles.map(\.id),
              history.selectedEntries() == reversedFiles else {
            throw Failure(message: "Deletion confirmation must still receive the original selection order")
        }
        table.selectRowIndexes(IndexSet(integer: 1), byExtendingSelection: false)
        table.selectRowIndexes(IndexSet(integer: 2), byExtendingSelection: true)
        try reject([copyPaths, pastePaths, removeFiles], after: "reselecting the same files in another order")

        table.selectRowIndexes(IndexSet(integer: 3), byExtendingSelection: false)
        table.selectRowIndexes(IndexSet(integer: 0), byExtendingSelection: true)
        try expect(history.selectedEntries() == [secondLink, link], "Select noncontiguous links in reverse order")
        let links = NSMenu()
        history.populateEntryMenu(links, selected: history.selectedEntries(), target: "Fixture", option: false)
        guard let copyMenu = links.item(withTitle: uiText("Copy As"))?.submenu,
              let pasteMenu = links.item(withTitle: uiText("Paste As"))?.submenu,
              let copyLinks = copyMenu.item(withTitle: "Markdown"),
              let pasteLinks = pasteMenu.item(withTitle: "Markdown") else {
            throw Failure(message: "Missing Markdown actions for a noncontiguous selection of links")
        }
        copyMenu.performActionForItem(at: copyMenu.indexOfItem(withTitle: copyLinks.title))
        pasteMenu.performActionForItem(at: pasteMenu.indexOfItem(withTitle: pasteLinks.title))
        guard calls.count == 2, case .copyMarkdown = calls[0].0, case .pasteMarkdown = calls[1].0,
              calls.allSatisfy({ $0.1 == [link.id, secondLink.id] }) else {
            throw Failure(message: "Both Markdown actions must dispatch every link in display order")
        }
        table.selectRowIndexes(IndexSet([0, 2]), byExtendingSelection: false)
        try reject([copyLinks, pasteLinks], after: "replacing the second selected link with a file")
        print("PASS ordered multi-link Markdown menus, manual mode and stale selection rejection")
    }

    static func checkQuickExclusions() throws {
        let name = "dev.openclipboard.quick-rules.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: name)!
        defer { defaults.removePersistentDomain(forName: name) }
        let prefs = AppPreferences(defaults: defaults)
        typealias Candidate = QuickExclusionCandidate
        let keyword = Candidate(kind: .text, value: "ExcludeMe", isSelected: true)
        let source = Candidate(kind: .sourceApp, value: "org.example.editor", isSelected: true)
        let pattern = Candidate(kind: .filename, value: "*.temp", isSelected: true)
        let unchecked = Candidate(kind: .images, value: "public.image", isSelected: false)
        let invalid = Candidate(kind: .text, value: " ", isSelected: true)
        var changes = 0
        prefs.onChange = { changes += 1 }
        do {
            _ = try prefs.addExclusions([source, keyword, invalid])
            try expect(false, "An empty pattern must not be accepted")
        } catch ClipboardExclusionRuleError.emptyPattern {}
        try expect(changes == 0 && prefs.contentExclusionRules.isEmpty && prefs.blockedBundleIDs.isEmpty,
                   "Invalid input leaves both sets unchanged")
        let result = try prefs.addExclusions([keyword, source, unchecked, pattern])
        try expect(result.added == 3 && result.duplicates == 0 && changes == 1 &&
                   prefs.blockedBundleIDs == [source.value] && prefs.contentExclusionRules.count == 2,
                   "One save applies all checked choices exactly once")
        let replay = try prefs.addExclusions([keyword, source, pattern])
        try expect(replay.added == 0 && replay.duplicates == 3 && changes == 1, "Duplicates are skipped without rewriting")
        try expect(prefs.availableExclusions([keyword, source]) == [keyword], "Already ignored source applications are hidden")
        let matcher = ClipboardExclusionMatcher(prefs.contentExclusionRules)
        let text = "prefix excludeme suffix"
        try expect(matcher.excludes(.init(kind: .text, title: "test", text: text, payload: .init(items: [
            .init(representations: [.init(type: "public.utf8-plain-text", data: Data(text.utf8))])
        ]))) && !matcher.excludesPasteboardTypes(["public.png"]), "Checked text rules apply without enabling the image rule")
        let disabled = ClipboardExclusionRule(isEnabled: false, field: .sourceApp, operation: .isExactly,
                                               pattern: source.value, caseSensitive: true)
        try prefs.setExclusions(rules: [disabled], apps: [])
        _ = try prefs.addExclusions([source])
        try expect(prefs.contentExclusionRules.first?.id == disabled.id && prefs.contentExclusionRules.first?.isEnabled == true &&
                   prefs.blockedBundleIDs.isEmpty, "Previously disabled source rules are re-enabled in place")
        let many = (0..<ClipboardExclusionRule.maximumRules).map {
            ClipboardExclusionRule(field: .text, operation: .contains, pattern: "word-\($0)")
        }
        try prefs.setExclusions(rules: many, apps: [])
        do {
            _ = try prefs.addExclusions([source, keyword])
            try expect(false, "Limit must be enforced")
        } catch ClipboardExclusionRuleError.tooManyRules {}
        try expect(prefs.contentExclusionRules == many && prefs.blockedBundleIDs.isEmpty, "Capacity failures do not partially save")
        try checkQuickDialog([keyword, unchecked, pattern, source, keyword, pattern])
    }

    private static func checkQuickDialog(_ choices: [QuickExclusionCandidate]) throws {
        let appName = String(repeating: "Example ", count: 20) + "Editor"
        let path = QuickExclusionCandidate(kind: .pathContains,
            value: String(repeating: "/sample/folder", count: 12) + "/name.txt", isSelected: false)
        let candidates = choices + [path]
        var submitted: [QuickExclusionCandidate] = []
        let dialog = QuickExclusionForm().makeDialog(candidates: candidates, appName: appName, manage: {}) { submitted = $0 }
        let window = dialog.window!
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        let root = window.contentView!
        root.layoutSubtreeIfNeeded()
        let children = descendants(root)
        let scroll = children.compactMap { $0 as? NSScrollView }.first!
        let boxes = children.compactMap { $0 as? NSButton }.filter { $0.title.hasPrefix("Exclude") }
        try expect(!window.isVisible && window.contentMinSize == NSSize(width: 480, height: 340) &&
                   root.frame.size == NSSize(width: 560, height: 420), "New rule window has the expected size")
        window.setContentSize(window.contentMinSize)
        root.layoutSubtreeIfNeeded()
        try expect(scroll.documentView!.bounds.height > scroll.contentSize.height && scroll.contentSize.height > 90,
                   "Long lists scroll within the minimum window")
        try expect(boxes.count == candidates.count && dialog.primaryButton.isEnabled, "One checkbox per suggestion")
        guard let pathField = children.compactMap({ $0 as? NSTextField }).first(where: { $0.stringValue == path.value }),
              let pathBox = boxes.first(where: { $0.title == path.title(appName: appName) }) else {
            throw Failure(message: "Missing long path suggestion")
        }
        try expect(!pathField.isEnabled && pathField.lineBreakMode == .byTruncatingMiddle &&
                   pathField.allowsExpansionToolTips && boxes.contains { $0.toolTip?.contains(appName) == true },
                   "Long paths and app names can be inspected without selecting a rule")
        pathBox.performClick(nil)
        let pathRect = pathField.convert(pathField.bounds, to: scroll.documentView)
        try expect(pathField.isEnabled && scroll.documentVisibleRect.contains(pathRect),
                   "Checking the last option brings its editor into view")
        for box in boxes where box.state == .on { box.performClick(nil) }
        try expect(!dialog.primaryButton.isEnabled && submitted.isEmpty, "No selection disables Add")
        boxes[1].performClick(nil)
        dialog.primaryButton.performClick(nil)
        try expect(submitted.count == 1 && submitted.first?.kind == .images, "Only checked values are submitted")
        let single = QuickExclusionForm().makeDialog(candidates: [path], appName: nil, manage: {}) { _ in }
        let focus = single.window?.initialFirstResponder as? NSButton
        try expect(focus?.title == pathBox.title && !single.primaryButton.isEnabled,
                   "An unchecked suggestion starts on its checkbox without enabling Add")
    }
}
