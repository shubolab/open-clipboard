import AppKit
import Carbon
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkToolbar() throws {
        let name = "dev.openclipboard.toolbar.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: name)!
        defer { defaults.removePersistentDomain(forName: name) }
        let prefs = AppPreferences(defaults: defaults)
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        try prefs.installCollections(in: store)
        let regular = try store.createList(name: "Manual")
        let text = HistoryFilter.list(prefs.defaultListIDs[.text]!)
        let history = HistoryWindow()
        history.setLists(try store.lists(), layout: prefs.collectionLayout)
        history.resolveStyle = prefs.style(for:)
        history.onStyleChange = { [weak history] style in
            if let history { prefs.setStyle(style, for: history.filter) }
        }
        history.navigate(.all, search: "test")
        let menu = history.layoutMenu()
        try expect(menu.items.map(\.title) == HistoryPanelStyle.allCases.map(\.title)
                   && menu.items.allSatisfy { $0.keyEquivalent.isEmpty && $0.state == .off },
                   "Layout menu provides direct Plain, Rich and Grid choices")
        menu.performActionForItem(at: 2)
        try expect(prefs.panelStyle == .grid && prefs.style(for: text) == .compact && !history.removesFromUnsearchedHistory,
                   "All shares its layout with settings without changing smart lists or clearing search")
        history.navigate(text)
        menu.performActionForItem(at: 1)
        try expect(prefs.style(for: text) == .rich && prefs.panelStyle == .grid && history.newTextListID == nil,
                   "Editing another layout leaves All alone, smart lists cannot be direct destinations")
        history.navigate(.pinned)
        try expect(history.newTextListID == nil, "New clips do not implicitly become pinned")
        history.navigate(.list(regular))
        var createdIn: Int64?
        history.onAction = { [weak history] action, _ in
            if case .newText = action { createdIn = history?.newTextListID }
        }
        let plus = history.addMenu()
        try expect(plus.items.map(\.title) == [uiText("New Text Clip…"), "", uiText("New Collection…"),
                                              uiText("New Smart Collection…")] && plus.items[1].isSeparatorItem,
                   "Toolbar plus creates text first and groups both list commands")
        plus.performActionForItem(at: 0)
        try expect(createdIn == regular, "The plus menu uses the selected regular list")

        let commands = HistoryNavigationItem.install(in: NSMenu())
        let toggle = commands.first { $0.command == .statusBar }
        try expect(toggle?.keyEquivalent == "/" && toggle?.keyEquivalentModifierMask == .command,
                   "View provides Command-Slash for the bottom status bar")
        let window = history.window!
        let root = window.contentView!
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        let views = descendants(root)
        guard let field = views.compactMap({ $0 as? NSSearchField }).first else {
            throw Failure(message: "History search is missing")
        }
        let originalSize = window.frame.size
        for width in [window.minSize.width, 324, 360, 480] {
            window.setContentSize(NSSize(width: width, height: originalSize.height))
            root.layoutSubtreeIfNeeded()
            let frame = field.convert(field.bounds, to: root)
            try expect(frame.height == 24 && abs(frame.midX - root.bounds.midX) < 1
                       && frame.minX == 57 && frame.width == width - 114 && field.searchTextBounds.width >= 125,
                       "Search remains centered with room for both toolbar buttons at width \(width): \(frame)")
        }
        window.setContentSize(originalSize)
        let table = views.compactMap { $0 as? NSTableView }.first { $0.doubleAction != nil }!
        let scroll = table.enclosingScrollView!
        func height() -> CGFloat {
            root.layoutSubtreeIfNeeded()
            return scroll.frame.height
        }
        let initial = height()
        history.onStatusBarChange = { hidden in prefs.hidesHistoryStatusBar = hidden }
        let slash = NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: .command, timestamp: 1,
            windowNumber: window.windowNumber, context: nil, characters: "/", charactersIgnoringModifiers: "/",
            isARepeat: false, keyCode: UInt16(kVK_ANSI_Slash))!
        try expect(history.handleKey(slash) == nil && history.hidesStatusBar, "The history window handles Command-Slash")
        try expect(height() == initial + 30, "Hiding the footer reclaims 30 points (\(initial) to \(height()))")
        try expect(AppPreferences(defaults: defaults).hidesHistoryStatusBar, "Restore the hidden bar on next launch")
        history.setUndoCount(1)
        try expect(height() == initial && history.hidesStatusBar, "Undo remains visible without changing the preference")
        history.setUndoCount(0)
        try expect(height() == initial + 30, "Collapsing after undo returns the reserved space")
        let tools = history.historyToolsMenu()
        try expect(tools.item(withTitle: uiText("Switch History View"))?.submenu?.numberOfItems == 3,
                   "A hidden footer still allows layout switching")
        tools.performActionForItem(at: tools.indexOfItem(withTitle: uiText("Show Status Bar")))
        try expect(height() == initial && !prefs.hidesHistoryStatusBar, "The gear menu can restore the footer")
        try checkEmptyHistory(history, views: views, regular: .list(regular), smart: text)
        try checkMinimumEmptyHistory()
        try checkLayoutAfterPaging(history: history, store: store)
        try checkStatusMenu(history: history)
        print("PASS toolbar menus, Command-Slash, footer sizing, new text destination and status clicks")
    }

    private static func checkEmptyHistory(_ history: HistoryWindow, views: [NSView],
                                          regular: HistoryFilter, smart: HistoryFilter) throws {
        history.hidesStatusBar = true
        history.shortcutLabel = nil
        history.navigate(.all)
        let title = uiText("No clipboard history yet")
        let hint = uiText("Copy something in another app to start recording.")
        guard let message = views.compactMap({ $0 as? NSTextField }).first(where: {
            !$0.isHidden && $0.stringValue == title + "\n" + hint
        }) else { throw Failure(message: "Missing empty history guidance without a global shortcut") }

        let create = uiText("Create Example Clips")
        guard let button = views.compactMap({ $0 as? NSButton }).first(where: { $0.title == create }),
              let root = history.window?.contentView else { throw Failure(message: "Missing example controls") }
        root.layoutSubtreeIfNeeded()
        try expect(!button.isHidden && !message.frame.intersects(button.frame)
                   && button.superview?.bounds.contains(button.frame) == true,
                   "The example action must fit below the empty history instructions")
        var commands = [String]()
        let prior = history.onAction
        defer { history.onAction = prior }
        history.onAction = { action, clips in
            guard clips.isEmpty else { commands.append("unexpected selection"); return }
            switch action {
            case .createExamples: commands.append("add")
            case .undoExamples: commands.append("undo")
            case .undoDelete: commands.append("restore")
            default: break
            }
        }
        let plus = history.addMenu()
        let add = plus.indexOfItem(withTitle: create)
        try expect(add >= 0, "Missing example command under + in All")
        button.performClick(nil)
        history.exampleState = ExampleClipState(busy: true)
        plus.performActionForItem(at: add)
        try expect(button.isHidden && commands == ["add"], "A busy picker rejects a second request")
        history.exampleState = ExampleClipState(count: 5)
        root.layoutSubtreeIfNeeded()
        let undo = history.addMenu()
        let remove = undo.indexOfItem(withTitle: uiText("Undo Example Clips"))
        try expect(remove >= 0 && button.isHidden, "Offer Undo after adding a set")
        undo.performActionForItem(at: remove)
        history.exampleState = ExampleClipState()
        undo.performActionForItem(at: remove)
        try expect(commands == ["add", "undo"], "Expired example menu actions never repeat")
        history.navigate(.all, search: "missing")
        plus.performActionForItem(at: add)
        try expect(button.isHidden && commands == ["add", "undo"] && history.addMenu().item(withTitle: create) == nil,
                   "An old + menu cannot create examples while searching")
        history.navigate(.all)
        print("PASS example entry points, layout, busy state and expired actions")

        func checkMessage(_ heading: String, _ detail: String) throws {
            if heading != title { try expect(button.isHidden, "Do not cover recovery or list guidance with examples") }
            let value = message.attributedStringValue
            try expect(!message.isHidden && value.string == heading + "\n" + detail,
                       "Empty panel should show \(heading) with its own instructions")
            let headingFont = value.attribute(.font, at: 0, effectiveRange: nil) as? NSFont
            let detailFont = value.attribute(.font, at: heading.utf16.count + 1, effectiveRange: nil) as? NSFont
            try expect(headingFont?.pointSize == 16 && detailFont?.pointSize == 13,
                       "Empty results use a prominent heading and smaller guidance")
        }
        let shortcut = "⌃⌥⌘V"
        history.shortcutLabel = shortcut
        try checkMessage(title, uiText("Copy something in another app.\nPress %@, choose a clip, then press Return.", shortcut))
        history.setMonitoring(false, needsAccess: true)
        try checkMessage(uiText("Clipboard capture paused"), uiText("Choose “%@” from the gear menu.", uiText("Resume Capture")))
        history.setMonitoring(true, needsAccess: true)
        try checkMessage(uiText("Clipboard access blocked"), settingsText("System Settings → Privacy & Security → Paste from Other Apps"))
        history.navigate(.all, search: "missing")
        try expect(message.stringValue == uiText("No matching clips"), "An empty search keeps its own message")
        history.navigate(smart)
        try checkMessage(uiText("No matching items"), uiText("Items matching the rules will appear here."))
        for filter in [regular, .pinned] {
            history.navigate(filter)
            try checkMessage(uiText("This list is empty"), uiText("Items saved to this list will appear here."))
        }
        history.navigate(.all)
        history.shortcutLabel = nil
        history.setMonitoring(true, needsAccess: false)
        try checkMessage(title, hint)
        history.hidesStatusBar = false
        print("PASS empty history guidance, active shortcut, paused capture, permission recovery and filtered empty states")
    }

    static func checkMinimumEmptyHistory() throws {
        let history = HistoryWindow()
        guard let window = history.window, let root = window.contentView else {
            throw Failure(message: "Missing empty panel")
        }
        window.alphaValue = 0
        window.ignoresMouseEvents = true
        let size = NSSize(width: 320, height: 240)
        let shortcut = "⌃⌥⌘V"
        history.onFilter = { _, _, _, _ in [] }
        history.shortcutLabel = shortcut
        history.hidesStatusBar = false
        history.setMonitoring(true, needsAccess: false)
        history.navigate(.all)
        window.setContentSize(size)
        root.layoutSubtreeIfNeeded()
        let tools = history.historyToolsMenu()
        let index = tools.indexOfItem(withTitle: uiText("Show Collections Sidebar"))
        try expect(index >= 0, "Missing sidebar toggle on the empty panel")
        tools.performActionForItem(at: index)
        root.layoutSubtreeIfNeeded()

        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        let views = descendants(root)
        let buttons = views.compactMap { $0 as? NSButton }
        let table = views.compactMap { $0 as? NSTableView }.first { $0.doubleAction != nil }
        guard let area = table?.enclosingScrollView?.superview,
              let footer = buttons.first(where: { $0.action == NSSelectorFromString("showLayouts:") })?.superview,
              let examples = buttons.first(where: { $0.action == NSSelectorFromString("createExamples") }),
              let message = views.compactMap({ $0 as? NSTextField }).first(where: {
                  $0.isDescendant(of: area) && !$0.isHiddenOrHasHiddenAncestor &&
                      ($0.stringValue.contains(uiText("No clipboard history yet")) || $0.stringValue.contains(shortcut))
              }), let cell = message.cell else { throw Failure(message: "Missing narrow empty history controls") }
        let region = area.convert(area.bounds, to: root)
        let footerRect = footer.convert(footer.bounds, to: root)
        try expect(!window.isVisible && root.bounds.size == size && region.minX > 0 && !footer.isHiddenOrHasHiddenAncestor
                   && footerRect.height == 30 && root.bounds.contains(footerRect) && !region.intersects(footerRect),
                   "Exercise the minimum panel offscreen with both sidebar and footer visible: \(region), \(footerRect)")
        let label = message.convert(message.bounds, to: root)
        let button = examples.convert(examples.bounds, to: root)
        let required = cell.cellSize(forBounds: NSRect(x: 0, y: 0, width: label.width, height: 1_000)).height
        try expect(!examples.isHiddenOrHasHiddenAncestor && !label.isEmpty && !button.isEmpty
                   && region.contains(label) && region.contains(button) && !label.intersects(button)
                   && label.height + 1 >= required,
                   "Empty guidance \(label) needs \(required)pt and examples \(button) must both fit inside \(region)")
        try expect(message.stringValue.contains(shortcut) || message.toolTip?.contains(shortcut) == true,
                   "Keep the active shortcut available even when only the heading fits")
        window.setContentSize(NSSize(width: 490, height: 500))
        root.layoutSubtreeIfNeeded()
        try expect(message.stringValue.contains(shortcut) && message.toolTip == nil &&
                   area.bounds.contains(examples.frame) && area.bounds.contains(message.frame),
                   "Growing the panel restores the full guidance without another search")
        print("PASS 320x240 empty panel guidance and example button with sidebar and status bar")
    }

    private static func checkLayoutAfterPaging(history: HistoryWindow, store: HistoryStore) throws {
        try store.recordBatch((1...96).map { index in
            let value = "Clipboard item \(index)"
            return ClipDraft(kind: .text, title: value, text: value, payload: .init(items: [
                .init(representations: [.init(type: "public.utf8-plain-text", data: Data(value.utf8))])
            ]))
        })
        let rows = try store.entries()
        history.onFilter = { _, _, offset, limit in Array(rows.dropFirst(offset).prefix(limit)) }
        history.onResolveEntry = { id in rows.first { $0.id == id } }
        history.navigate(.all)
        let layout = history.layoutMenu()
        layout.performActionForItem(at: 0)
        func key(_ code: Int, _ string: String) -> NSEvent {
            NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: [], timestamp: 0,
                windowNumber: history.window!.windowNumber, context: nil, characters: string,
                charactersIgnoringModifiers: string, isARepeat: false, keyCode: UInt16(code))!
        }
        let down = key(kVK_DownArrow, "\u{f701}")
        for _ in 0..<80 { _ = history.handleKey(down) }
        try expect(history.selectedEntries().first == rows[80], "Keyboard selection reaches the second page")
        var requested: [ClipSummary] = []
        history.onAction = { _, selection in requested = selection }
        let page = history.panelSnapshot()
        layout.performActionForItem(at: 0)
        try expect(page != nil && history.panelSnapshot() == page,
                   "Choosing the current layout preserves the viewport and selection on the second page")
        _ = history.handleKey(key(kVK_Return, "\r"))
        try expect(requested == [rows[80]], "Choosing the same layout keeps the keyboard paste target")

        layout.performActionForItem(at: 2)
        _ = history.handleKey(key(kVK_Return, "\r"))
        try expect(requested == [rows[0]] && requested == history.selectedEntries(),
                   "Return after changing layouts uses the first visible clip, not the previous offscreen target")
    }

    private static func checkStatusMenu(history: HistoryWindow) throws {
        try expect(AppDelegate.statusAction(event: .leftMouseDown, flags: .control) == .toggle
                   && AppDelegate.statusAction(event: .rightMouseDown, flags: []) == .menu
                   && AppDelegate.statusAction(event: .leftMouseDown, flags: .command) == nil
                   && AppDelegate.statusAction(event: .rightMouseDown, flags: .command) == nil
                   && AppDelegate.statusAction(event: nil, flags: []) == .toggle,
                   "Handle status clicks on press, leaving Command-drag to the system")
        let app = AppDelegate(arguments: ["--test-mode"])
        let menu = app.makeActionsMenu()
        let gear = app.makeActionsMenu(historyTools: history.historyToolsMenu())
        try expect(menu.items.prefix(5).map(\.title) == [uiText("Pause Capture"), settingsText("Clipboard Monitoring Interval"),
                                                      "", uiText("Database View"), uiText("Pasteboard Viewer")],
                   "Core controls come first in the status menu")
        try expect(menu.items.map(\.action) == gear.items.map(\.action) && menu.items.allSatisfy { $0.keyEquivalent.isEmpty },
                   "Gear and status menus share actions without duplicating application shortcuts")
        let choices = menu.items[1].submenu!
        try expect(choices.items.filter { !$0.isSeparatorItem }.map(\.title) == ClipboardPollingInterval.allCases.map(\.title)
                   && choices.items[1].state == .on && choices.items[3].isSeparatorItem, "Default interval and adaptive option")
        choices.performActionForItem(at: 2)
        app.setCaptureEnabled(false)
        let updated = app.makeActionsMenu(historyTools: history.historyToolsMenu())
        try expect(updated.items[0].title == uiText("Resume Capture") && updated.items[1].submenu?.items[2].state == .on,
                   "Both menus reflect the current capture settings")
    }
}
