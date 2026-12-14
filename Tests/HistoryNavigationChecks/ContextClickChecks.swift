import AppKit
import Carbon
@testable import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkContextClicks() throws {
        func clip(_ id: Int64, _ kind: ClipKind, _ text: String) -> ClipSummary {
            ClipSummary(id: id, kind: kind, title: text, hasCustomTitle: false, text: text,
                        sourceApp: nil, sourceBundleID: nil, createdAt: .now, isPinned: false,
                        byteCount: text.utf8.count, isHiddenFromHistory: false)
        }
        let rows = [clip(1, .text, "First clip"), clip(2, .link, "https://example.invalid/")]
        let history = HistoryWindow()
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        guard let window = history.window, let root = window.contentView,
              let table = descendants(root).compactMap({ $0 as? HistoryTableView }).first,
              let grid = descendants(root).compactMap({ $0 as? NSCollectionView }).first else {
            throw Failure(message: "Missing context menu views")
        }
        window.ignoresMouseEvents = true
        window.alphaValue = 0
        window.setContentSize(NSSize(width: 360, height: 600))
        history.onFilter = { _, _, _, _ in rows }
        history.navigate(.all)
        window.orderBack(nil)
        defer { window.orderOut(nil) }

        // Pass the event directly to AppKit's menu hook. Neither post a click
        // nor depend on the current keyboard modifiers on the host Mac.
        func click(_ view: NSView, at point: NSPoint, option: Bool) throws -> NSMenu? {
            guard let event = NSEvent.mouseEvent(with: .rightMouseDown, location: view.convert(point, to: nil),
                modifierFlags: option ? .option : [], timestamp: 0, windowNumber: window.windowNumber,
                context: nil, eventNumber: 1, clickCount: 1, pressure: 1) else {
                throw Failure(message: "Could not create a context click")
            }
            return view.menu(for: event)
        }
        for style in HistoryPanelStyle.allCases {
            history.resolveStyle = { _ in style }
            history.navigate(.all)
            root.layoutSubtreeIfNeeded()
            for (row, option) in [(1, true), (0, false), (1, false), (0, true)] {
                let target: NSView
                let rect: NSRect
                if style == .grid {
                    guard let card = grid.item(at: IndexPath(item: row, section: 0)) else {
                        throw Failure(message: "Missing grid card \(row)")
                    }
                    target = card.view
                    rect = target.bounds
                } else {
                    target = table
                    rect = table.rect(ofRow: row)
                }
                guard let menu = try click(target, at: NSPoint(x: rect.midX, y: rect.midY), option: option) else {
                    throw Failure(message: "Missing context menu for row \(row) in \(style)")
                }
                try expect(history.selectedEntries() == [rows[row]], "Right click selects row \(row) in \(style)")
                let markdown = menu.item(withTitle: uiText("Copy As"))?.submenu?.item(withTitle: "Markdown")
                try expect((markdown != nil) == (rows[row].kind == .link), "Menu reflects the clicked clip in \(style)")
                let share = menu.item(withTitle: uiText("Share…"))
                let export = menu.item(withTitle: uiText("Export Original Data…"))
                let exclusions = menu.item(withTitle: uiText("Exclusions"))?.submenu
                try expect((share == nil) == option && (export != nil) == option && (exclusions != nil) == option,
                           "Use the right-click event's Option flag in \(style)")
            }
            if style != .grid {
                let last = table.rect(ofRow: rows.count - 1)
                let point = NSPoint(x: last.midX, y: last.maxY + 12)
                try expect(table.row(at: point) == -1, "Expected empty space below the last row")
                let blank = try click(table, at: point, option: true)
                try expect(blank == nil && history.selectedEntries() == [rows[0]],
                           "A blank click must not offer actions for the previous selection in \(style)")
            }
        }
        print("PASS list and grid context clicks, Option menus and empty rows")

        let files = clip(3, .file, "Two files")
        let screen = NSRect(x: -1440, y: 0, width: 1440, height: 900)
        let anchor = NSPoint(x: -200, y: 620)
        let size = NSSize(width: 460, height: 970)
        func position(_ point: NSPoint, _ pointer: NSPoint) -> NSPoint {
            HistoryDestinationMenu.adjustedOrigin(point, size: size, pointer: pointer, screen: screen)
        }
        let left = position(anchor, NSPoint(x: -300, y: 890))
        let right = position(NSPoint(x: -1400, y: 620), NSPoint(x: -1300, y: 620))
        try expect(left.x + size.width < -300 && left.y == anchor.y && right.x > -1300 &&
                   position(anchor, NSPoint(x: -1200, y: 890)) == anchor &&
                   position(anchor, NSPoint(x: 50, y: 620)) == anchor,
                   "Open a preferred destination clear of the pointer on either side of a secondary display")
        let urls = ["one", "two"].map { URL(fileURLWithPath: "/tmp/\($0)/notes.txt", isDirectory: false) }
        let items = urls.map {
            ClipboardItem(representations: [.init(type: "public.file-url", data: Data($0.absoluteString.utf8))])
        }
        guard let group = FilePreviewGroup(payload: .init(items: items)),
              let choices = HistoryDestinationMenu(files: group, preferredIndex: nil) else {
            throw Failure(message: "Missing file menu")
        }
        func togglePin() throws {
            let tools = history.historyToolsMenu()
            let index = tools.indexOfItem(withTitle: uiText("Keep Window Open"))
            try expect(index >= 0, "Missing pin command")
            tools.performActionForItem(at: index)
        }
        try togglePin()
        history.resolveStyle = { _ in .rich }
        history.onFilter = { _, _, _, _ in [files] }
        history.navigate(.all)
        root.layoutSubtreeIfNeeded()
        let rect = table.rect(ofRow: 0)
        guard let menu = try click(table, at: .init(x: rect.midX, y: rect.midY), option: false),
              let open = menu.item(withTitle: uiText("Open")) else { throw Failure(message: "Missing file action") }
        var opening: HistoryWindow.PasteContext?
        history.onAction = { [weak history] action, selection in
            if case .open = action, selection == [files] { opening = history?.pasteContext }
        }
        menu.performActionForItem(at: menu.index(of: open))
        guard let opening, !opening.isKey, opening.isPinned else { throw Failure(message: "Expected a non-key pinned panel") }
        let destination = history.chooseDestination(in: choices, for: files, context: opening) { picker, _, _ in
            picker.performActionForItem(at: 1)
        }
        try expect(destination == urls[1] && !window.isKeyWindow,
                   "Right-click opens the selected file without taking keyboard focus")
        let stale = history.chooseDestination(in: HistoryDestinationMenu(files: group, preferredIndex: nil)!,
                                              for: files, context: history.pasteContext!) { picker, _, _ in
            window.makeKey()
            picker.performActionForItem(at: 0)
        }
        try expect(window.isKeyWindow && stale == nil, "A focus change while the file menu is open invalidates the choice")
        try togglePin()
        history.onFilter = { _, _, _, _ in rows }
        history.onAction = nil
        print("PASS non-key pinned context menu, second file selection and cancellation on focus change")

        history.present(anchor: .centered, lists: [], startIn: .all)
        defer { history.dismiss() }
        root.layoutSubtreeIfNeeded()
        guard let strip = descendants(root).compactMap({ $0 as? HistoryCollectionStrip }).first,
              let sidebarMenu = strip.sidebar?.menu,
              let tab = strip.documentView?.subviews.compactMap({ $0 as? NSButton }).first(where: { $0.tag == 0 }) else {
            throw Failure(message: "Missing collection context menu controls")
        }
        let enter = NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: [], timestamp: 0,
            windowNumber: window.windowNumber, context: nil, characters: "\r", charactersIgnoringModifiers: "\r",
            isARepeat: false, keyCode: UInt16(kVK_Return))!
        var submitted: [HistoryWindow.PasteContext] = []
        var openedDatabase = false
        history.onAction = { [weak history] action, _ in
            if action.isPaste, let context = history?.pasteContext { submitted.append(context) }
            if case .collectionDatabase = action { openedDatabase = true }
        }
        func checkCancellation(_ interaction: () throws -> Void) throws {
            submitted.removeAll()
            guard history.handleKey(enter) == nil, let before = submitted.first, before.isKey else {
                throw Failure(message: "Expected a paste request before collection interaction")
            }
            try interaction()
            let after = history.pasteContext
            try expect(after?.query == before.query && after?.ids == before.ids && after?.isKey == true
                       && after?.focus != before.focus, "Revoke the pending paste while retaining focus and selection")
        }
        try checkCancellation {
            let point = NSPoint(x: tab.bounds.midX, y: tab.bounds.midY)
            guard let menu = try click(tab, at: point, option: true),
                  let index = menu.items.firstIndex(where: { $0.title == uiText("Database View") }) else {
                throw Failure(message: "Missing collection tab menu")
            }
            menu.performActionForItem(at: index)
            try expect(openedDatabase, "Revoking a paste does not suppress the newly selected menu action")
        }
        try checkCancellation {
            let beforeValidation = history.pasteContext
            history.menuNeedsUpdate(sidebarMenu)
            try expect(history.pasteContext == beforeValidation, "Menu validation alone leaves confirmation intact")
            history.menuWillOpen(sidebarMenu)
            history.menuDidClose(sidebarMenu)
        }
        try checkCancellation { strip.onBeginMove?() }
        try checkCancellation { tab.performClick(nil) }
        history.present(anchor: .centered, lists: [], startIn: .all, waitsForOpeningCapture: true)
        submitted.removeAll()
        try expect(history.handleKey(enter) == nil, "Queue Return before reselecting the current tab")
        tab.performClick(nil)
        history.finishOpeningCapture(newCaptures: 1, resetsHistory: false, canPaste: true)
        try expect(submitted.isEmpty, "Refocusing the current collection cancels the outstanding confirmation")
        history.present(anchor: .centered, lists: [], startIn: .all, waitsForOpeningCapture: true)
        submitted.removeAll()
        try expect(history.handleKey(enter) == nil, "Queue Return before the first page")
        history.menuWillOpen(sidebarMenu)
        history.menuDidClose(sidebarMenu)
        history.finishOpeningCapture(newCaptures: 1, resetsHistory: false, canPaste: true)
        try expect(submitted.isEmpty && history.handleKey(enter) == nil && submitted.count == 1,
                   "Opening a collection menu revokes the old Return and allows a fresh one")
        print("PASS current tab, collection and sidebar menus cancel queued and in-flight pastes")

        func navigate(_ code: Int, _ text: String, _ flags: NSEvent.ModifierFlags) throws {
            let event = NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: flags, timestamp: 0,
                windowNumber: window.windowNumber, context: nil, characters: text, charactersIgnoringModifiers: text,
                isARepeat: false, keyCode: UInt16(code))!
            try expect(history.handleKey(event) == nil, "Handle the collection shortcut")
        }
        func checkReselection(_ filter: HistoryFilter, using reselect: () throws -> Void) throws {
            history.navigate(filter, search: "clip")
            try expect(window.makeFirstResponder(table) && history.selectContextTarget(at: 1),
                       "Start with a non-initial selection in the results")
            try checkCancellation(reselect)
            try expect(window.firstResponder === table && history.selectedEntries() == [rows[1]],
                       "Reselecting a collection preserves the keyboard target and selected clip")

            history.present(anchor: .centered, lists: [], startIn: filter, waitsForOpeningCapture: true)
            submitted.removeAll()
            try expect(history.handleKey(enter) == nil, "Queue Return during capture")
            try reselect()
            history.finishOpeningCapture(newCaptures: 1, resetsHistory: false, canPaste: true)
            try expect(history.filter == filter && submitted.isEmpty && history.handleKey(enter) == nil && submitted.count == 1,
                       "Reselection cancels the queued Return and accepts a new confirmation")
        }
        try checkReselection(.all) { try navigate(kVK_LeftArrow, "\u{f702}", .command) }
        try checkReselection(.pinned) { try navigate(kVK_RightArrow, "\u{f703}", .command) }
        try checkReselection(.pinned) { history.navigateFromMenu(HistoryNavigationItem(.last)) }
        history.setLists([], layout: HistoryCollectionLayout(pinnedName: nil))
        try expect(history.sections.count == 1, "A single collection wraps to itself")
        try checkReselection(.all) { try navigate(kVK_Tab, "\t", .control) }
        print("PASS current collection keyboard jumps, menu and single-collection cycle revoke stale pastes")
    }
}
