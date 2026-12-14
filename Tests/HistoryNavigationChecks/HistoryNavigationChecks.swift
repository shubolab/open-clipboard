import AppKit
import Carbon
import ClipboardCore
@testable import OpenClipboard

@main
@MainActor
struct HistoryNavigationChecks {
    static func main() async throws {
        NSApplication.shared.setActivationPolicy(.prohibited)
        if CommandLine.arguments.dropFirst().first == "--slow-provider" {
            try serveSlowProvider()
            return
        }
        if CommandLine.arguments.dropFirst().first == "--paste-receiver" {
            try receivePrivatePaste()
            return
        }
        // Modal dialogs and simulated clicks pump AppKit's run loop. Starting
        // async checks in that same process can exit at the first suspension.
        if CommandLine.arguments.dropFirst().first == "--editor" {
            try checkClipEditor()
            try checkSourcePicker()
            print("Completed editor checks")
            return
        }
        if CommandLine.arguments.dropFirst().first == "--navigation" {
            try checkNavigation()
            print("Completed navigation checks")
            return
        }
        try await checkInitialMenuBarPlacement()
        try await checkPasteLoading()
        try await checkCaptureBeforeReplacement()
        try await checkAsyncCapture()
        try await checkPasteboardInspector()
        try await checkPreviewLoader()
        try await checkImageGroups()
        try await checkFinderSVG()
        try await checkTIFFCards()
        try await checkImageEditPicker()
        try await checkImageEditSession()
        try await checkPasteDelivery()
        try await checkBatchDelivery()
        print("Completed history checks")
    }

    private static func checkNavigation() throws {
        try checkCollectionOrder()
        try checkPanelAppearance()
        try checkCellLayout()
        try checkHTMLCardStyles()
        try checkPreviewMatchHighlights()
        try checkRichCards()
        try checkCardSearch()
        try checkQuickPreview()
        try checkLinkPreviewBrowsers()
        try checkWebKitLinkGroups()
        try checkGroupedPreviewShare()
        try checkEditorFont()
        try checkTextEditInput()
        try checkHistoryStorage()
        try checkPreferencePages()
        try checkManualSessionMarker()
        try checkRecoveryLimits()
        try checkRecoveryNotices()
        try checkHistoryAgeLimit()
        try checkEditingMenus()
        try checkSmartDates()
        try checkToolbar()
        try checkWelcome()
        try checkReleaseNotes()
        try checkKeyboardNavigation()
        try checkDeferredSearch()
        try checkOpeningCapture()
        try checkCandidateInteraction()
        try checkPasteAccess()
        try checkManualDocumentFormats()
        try checkDvorakPreferences()
        try checkPinnedPasteDestination()
        try checkExcelCapture()
        try checkDiagnosticReport()
        try checkShortcutMigration()
        try checkGlobalShortcutRecovery()
        try checkCollectionMenu()
        try checkListCommands()
        try checkItemCommands()
        try checkOpenDestinations()
        try checkQuickCandidates()
        try checkExactExclusions()
        try checkDefaultSections()
        try checkDatabaseFilters()
        try checkEditableCollections()
        try checkVisibleDropTargets()
        try checkDragWriters()
        try checkDragSession()
        try checkDragPresentation()
        try checkEntryActions()
        try checkContextClicks()
        try checkQuickExclusions()
        print("PASS default collections, contextual menus, exclusion candidates, isolated preferences and rule window")
        print("PASS history navigation, shortcut migration, item menus, open destinations, and resizing after filtering")
    }

    private static func checkCollectionOrder() throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: false, attributes: [.posixPermissions: 0o700])
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let custom = HistoryFilter.list(try store.createList(name: "Fixture"))
        let lists = try store.lists()
        let original: [HistoryFilter] = [.all, .today, .pinned, custom]
        let preferenceOrder = ["list.999999", custom.preferenceKey, custom.preferenceKey, "today"]

        try expect(HistoryWindow.firstCollection(in: [], preferredOrder: []) == .all, "Fresh history starts with All")
        var reads = 0
        func loadLists() -> [ClipList] {
            reads += 1
            return lists
        }
        let builtIn = HistoryWindow.firstCollection(in: loadLists(), preferredOrder: ["kind.other", "pinned", custom.preferenceKey])
        try expect(builtIn == .pinned && reads == 0, "A built-in first group should not read the database")
        try expect(HistoryWindow.firstCollection(in: lists, preferredOrder: preferenceOrder) == custom,
                   "The first existing custom collection takes precedence")
        try expect(HistoryWindow.firstCollection(in: [], preferredOrder: preferenceOrder) == .today,
                   "Deleted collections are skipped when resolving the first collection")
        try expect(HistoryWindow.reorderedSidebar(original, preferredOrder: preferenceOrder) == [custom, .today, .all, .pinned],
                   "Saved order skips unknown and repeated keys and appends unlisted collections")
        try expect(HistoryWindow.movingSidebarEntry("all", before: original.count, in: original) == [.today, .pinned, custom, .all],
                   "All can move to the last position")
        try expect(HistoryWindow.movingSidebarEntry(custom.preferenceKey, before: 0, in: original) == [custom, .all, .today, .pinned],
                   "A custom collection can move ahead of All")
        try expect(HistoryWindow.movingSidebarEntry("list.999999", before: 0, in: original) == nil,
                   "An unavailable source collection cannot move")
        try checkHiddenGrid(store)
    }

    private static func checkHiddenGrid(_ store: HistoryStore) throws {
        try store.recordBatch((0..<12).map { index in
            let text = "Result \(index)"
            return ClipDraft(kind: .text, title: text, text: text, payload: .init(items: [
                .init(representations: [.init(type: "public.utf8-plain-text", data: Data(text.utf8))])
            ]))
        })
        let rows = try store.entries()
        let history = HistoryWindow()
        func findGrid(in view: NSView) -> NSCollectionView? {
            if let grid = view as? NSCollectionView { return grid }
            for child in view.subviews {
                if let grid = findGrid(in: child) { return grid }
            }
            return nil
        }
        guard let window = history.window, let root = window.contentView, let grid = findGrid(in: root) else {
            throw Failure(message: "Missing history grid")
        }
        history.onFilter = { _, text, _, _ in rows.filter { text.isEmpty || $0.title == text } }
        history.resolveStyle = { $0 == .pinned ? .grid : .rich }
        history.navigate(.all)
        root.layoutSubtreeIfNeeded()
        try expect(history.collectionView(grid, numberOfItemsInSection: 0) == 0, "Hidden grid must not cache list rows")
        history.navigate(.pinned)
        root.layoutSubtreeIfNeeded()
        try expect(history.collectionView(grid, numberOfItemsInSection: 0) == rows.count, "Grid exposes visible results")
        history.navigate(.all, search: "Result 2")
        window.setContentSize(NSSize(width: 360, height: 540))
        root.layoutSubtreeIfNeeded()
        try expect(history.visibleEntries.count == 1 && history.collectionView(grid, numberOfItemsInSection: 0) == 0,
                   "Filtering back to one row clears the hidden grid")
        history.navigate(.all, search: "Missing")
        window.setContentSize(NSSize(width: 360, height: 840))
        root.layoutSubtreeIfNeeded()
        try expect(!window.isVisible && history.visibleEntries.isEmpty && history.selectedEntries().isEmpty,
                   "Resizing with no results must not restore a stale row")
    }

    private static func checkListCommands() throws {
        let main = NSMenu()
        let commands = HistoryNavigationItem.install(in: main)
        let expected: [HistoryNavigation] = [.top, .bottom, .first, .last, .panel(.previousCollection),
                                             .panel(.nextCollection), .panel(.jumpToCollection)]
        let entries = main.items.last?.submenu?.items ?? []
        try expect(entries.compactMap { ($0 as? HistoryNavigationItem)?.command } == expected,
                   "List menu matches the navigation commands in order")
        try expect(commands.first?.command == .panel(.resetHistory) && entries.filter(\.isSeparatorItem).count == 2,
                   "Reset belongs to View and navigation groups are separated")
        guard let quick = commands.last else { throw Failure(message: "Missing quick selection") }
        let custom = ClipboardShortcut(keyCode: UInt16(kVK_ANSI_J), modifiers: NSEvent.ModifierFlags.command.rawValue)
        quick.update(shortcuts: [.jumpToCollection: custom])
        try expect(!quick.keyEquivalent.isEmpty || quick.title.contains(custom.displayLabel), "Assigned shortcut is visible")
        quick.update(shortcuts: [:])
        try expect(quick.keyEquivalent.isEmpty && quick.title == quick.command.title, "Clearing a binding removes its label")
    }

    private static func checkItemCommands() throws {
        let main = NSMenu()
        _ = HistoryNavigationItem.install(in: main)
        try expect(main.items.map(\.title) == [uiText("View"), uiText("Item"), uiText("List")],
                   "Item appears between View and List")
        let menu = main.items[1].submenu?.items.compactMap { $0 as? HistoryNavigationItem } ?? []
        try expect(menu.map(\.command) == [.item(.editTitle), .item(.editText), .item(.open)],
                   "Item menu command order")
        try expect(menu.map(\.keyEquivalent) == ["t", "e", "o"] &&
                   menu.allSatisfy { $0.keyEquivalentModifierMask == .command && $0.target == nil },
                   "Item shortcuts must go to the focused history window")
        let hidden = HistoryWindow(mode: .standalone)
        try expect(menu.allSatisfy { !hidden.validateMenuItem($0) }, "Hidden history cannot receive item commands")
        for kind in ClipKind.allCases {
            try expect(HistoryItemCommand.editTitle.action(for: kind) != nil, "All clips may be renamed")
            try expect((HistoryItemCommand.editText.action(for: kind) != nil) == (kind.canEditText || kind == .image),
                       "The edit command handles text and image clips")
            try expect((HistoryItemCommand.open.action(for: kind) != nil) == (kind == .file || kind == .link),
                       "Only file references and links have open targets")
        }
    }

    private static func checkOpenDestinations() throws {
        func payload(_ pairs: [(String, String)]) -> ClipboardPayload {
            .init(items: [.init(representations: pairs.map { .init(type: $0.0, data: Data($0.1.utf8)) })])
        }
        let plain = NSPasteboard.PasteboardType.string.rawValue
        let file = URL(fileURLWithPath: "/tmp/Example Folder/image with spaces.png")
        let native = "https://example.org/" + String(repeating: "a", count: 500) + "?q=test#item"
        let link = payload([(plain, "Short label"), ("public.url", native)])
        try expect(ClipPresentation.openDestination(for: .link, in: link)?.absoluteString == native,
                   "Native URL wins over display text, including long paths and query strings")
        let fileClip = payload([("public.file-url", file.absoluteString), ("public.png", "snapshot")])
        try expect(ClipPresentation.openDestination(for: .file, in: fileClip)?.path == file.path,
                   "Finder image opens its original file")
        try expect(ClipPresentation.openDestination(for: .image, in: payload([("public.png", "snapshot")])) == nil,
                   "A raw image has no original file to open")
        let textURL = payload([(plain, " https://example.org/\n")])
        try expect(ClipPresentation.openDestination(for: .link, in: textURL)?.host == "example.org" &&
                   ClipPresentation.openDestination(for: .text, in: textURL) == nil,
                   "Plain URL representations require a recognized link clip")
        for invalid in ["relative", "https://", "https://example.org/ extra", file.absoluteString] {
            try expect(ClipPresentation.openDestination(for: .link, in: payload([(plain, invalid)])) == nil,
                       "Reject invalid destinations and local paths in link text")
        }
    }

    private static func checkShortcutMigration() throws {
        let freshName = "dev.openclipboard.navigation-checks.\(UUID().uuidString)"
        let legacyName = "dev.openclipboard.navigation-checks.\(UUID().uuidString)"
        guard let freshDefaults = UserDefaults(suiteName: freshName), let legacyDefaults = UserDefaults(suiteName: legacyName) else {
            throw Failure(message: "Could not create isolated preferences")
        }
        defer {
            freshDefaults.removePersistentDomain(forName: freshName)
            legacyDefaults.removePersistentDomain(forName: legacyName)
        }

        let action = PanelShortcutAction.jumpToCollection
        let fresh = AppPreferences(defaults: freshDefaults)
        try expect(fresh.panelShortcut(for: action) == nil, "Fresh history leaves the collection jump shortcut unassigned")
        try expect(fresh.panelShortcut == .panelDefault && fresh.quickPasteShortcut == nil
                   && fresh.pointerShortcut == nil && fresh.pauseShortcut == nil
                   && fresh.clearClipboardShortcut == nil && fresh.clearHistoryShortcut == nil,
                   "Fresh installations register only the history shortcut")
        try expect(fresh.quickPasteSource == .latest, "New installations quick paste the most recent history item")
        fresh.hasOpenedHistory = true
        let nextLaunch = AppPreferences(defaults: freshDefaults)
        try expect(nextLaunch.panelShortcut(for: action) == nil && nextLaunch.quickPasteShortcut == nil
                   && nextLaunch.quickPasteSource == .latest,
                   "Opening history for the first time preserves fresh bindings and quick paste source")

        legacyDefaults.set(true, forKey: "hasOpenedHistory")
        let legacy = AppPreferences(defaults: legacyDefaults)
        let commandJ = ClipboardShortcut(keyCode: UInt16(kVK_ANSI_J), modifiers: NSEvent.ModifierFlags.command.rawValue)
        let optionCommandV = ClipboardShortcut(keyCode: UInt16(kVK_ANSI_V),
                                              modifiers: NSEvent.ModifierFlags([.option, .command]).rawValue)
        try expect(legacy.panelShortcut(for: action) == commandJ && legacy.quickPasteShortcut == optionCommandV
                   && legacy.quickPasteSource == .firstResult,
                   "Existing installations retain Command-J and Option-Command-V with the current view's first result")
        // A previous background launch wrote the quick-select preference without opening history.
        legacyDefaults.removeObject(forKey: "hasOpenedHistory")
        legacyDefaults.removeObject(forKey: "quickPasteShortcut")
        legacyDefaults.removeObject(forKey: "quickPasteSource")
        let background = AppPreferences(defaults: legacyDefaults)
        try expect(background.quickPasteShortcut == optionCommandV && background.quickPasteSource == .firstResult,
                   "A background-only installation retains the old implicit binding and first-result behavior")
        let custom = ClipboardShortcut(keyCode: UInt16(kVK_ANSI_G), modifiers: NSEvent.ModifierFlags([.option, .command]).rawValue)
        let customPaste = ClipboardShortcut(keyCode: UInt16(kVK_ANSI_P), modifiers: custom.modifiers)
        background.setPanelShortcut(custom, for: action)
        background.quickPasteShortcut = customPaste
        background.quickPasteSource = .latest
        let reopened = AppPreferences(defaults: legacyDefaults)
        try expect(reopened.panelShortcut(for: action) == custom && reopened.quickPasteShortcut == customPaste
                   && reopened.quickPasteSource == .latest,
                   "Custom bindings and a changed quick paste source survive reopening preferences")
        reopened.setPanelShortcut(nil, for: action)
        reopened.quickPasteShortcut = nil
        let cleared = AppPreferences(defaults: legacyDefaults)
        try expect(cleared.panelShortcut(for: action) == nil && cleared.quickPasteShortcut == nil
                   && cleared.panelShortcut == .panelDefault && cleared.quickPasteSource == .latest,
                   "Clearing old bindings leaves the activation shortcut and explicit source intact")

        // Even an explicitly cleared shortcut is evidence of a pre-source installation.
        legacyDefaults.removePersistentDomain(forName: legacyName)
        legacyDefaults.set(Data(), forKey: "quickPasteShortcut")
        let unbound = AppPreferences(defaults: legacyDefaults)
        try expect(unbound.quickPasteSource == .firstResult && unbound.quickPasteShortcut == nil,
                   "Migrate a previously unbound shortcut without assigning it")

        let settings = PreferencesWindowController(preferences: nextLaunch)
        defer { settings.close() }
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        let titles = [QuickPasteSource.latest.title, QuickPasteSource.firstResult.title]
        guard let tabs = settings.window?.contentViewController as? NSTabViewController,
              let pane = tabs.tabViewItems.first(where: { $0.label == settingsText("Shortcuts") })?.viewController?.view,
              let popup = descendants(pane).compactMap({ $0 as? NSPopUpButton }).first(where: { $0.itemTitles == titles })
        else { throw Failure(message: "Missing quick paste source popup in Shortcuts") }
        var changes = 0
        nextLaunch.onChange = { changes += 1 }
        for source in [QuickPasteSource.firstResult, .latest] {
            popup.selectItem(withTitle: source.title)
            try expect(popup.sendAction(popup.action, to: popup.target), "Missing quick paste source binding")
            let saved = AppPreferences(defaults: freshDefaults)
            try expect(saved.quickPasteSource == source && saved.quickPasteShortcut == nil,
                       "Changing the quick paste source persists without binding a shortcut")
        }
        try expect(changes == 2, "Each quick paste source change should notify the app once")
        print("PASS quick paste source defaults, migration, shortcut independence and settings popup")
    }

    private static func checkCollectionMenu() throws {
        try expect(!HistoryCollectionMenu.prefersSearch(sectionCount: 20)
                   && HistoryCollectionMenu.prefersSearch(sectionCount: 21)
                   && HistoryCollectionMenu.prefersSearch(sectionCount: 512),
                   "Quick selection switches to a filterable list above twenty visible collections")
        let first = HistoryFilter.list(11)
        let second = HistoryFilter.list(42)
        let sections = [
            HistorySection(filter: second, title: "Same title", symbol: "folder"),
            HistorySection(filter: .all, title: "All clips", symbol: "clock"),
            HistorySection(filter: first, title: "Same title", symbol: "folder"),
        ]
        let menu = HistoryCollectionMenu(sections: sections)
        try expect(menu.items.map(\.title) == sections.map(\.title), "Menu contains one item per collection in the supplied order")
        try expect(menu.items.allSatisfy { $0.state == .off }, "Collection menu has no checkmarks")
        try expect(menu.selectedFilter == nil, "An unselected menu has no destination")
        menu.performActionForItem(at: 0)
        try expect(menu.selectedFilter == second, "A same-name item resolves to its own collection ID")
        menu.performActionForItem(at: 2)
        try expect(menu.selectedFilter == first, "The other same-name item resolves to the other ID")
        menu.performActionForItem(at: 1)
        try expect(menu.selectedFilter == .all, "The All item resolves to its filter in a moved position")
    }

    struct Failure: LocalizedError {
        let message: String
        var errorDescription: String? { message }
    }

    static func expect(_ condition: @autoclosure () -> Bool, _ message: String) throws {
        guard condition() else { throw Failure(message: message) }
    }
}
