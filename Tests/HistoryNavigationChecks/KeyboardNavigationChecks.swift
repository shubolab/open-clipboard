import AppKit
import Carbon
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    private static func checkOffPageMenu(_ history: HistoryWindow, store: HistoryStore, selected: [ClipSummary]) throws {
        let resolve = history.onResolveEntry
        defer {
            history.onResolveEntry = resolve
            history.onAction = nil
            history.onLoadSelection = nil
        }
        var singleReads = 0
        history.onResolveEntry = { id in singleReads += 1; return resolve?(id) }
        history.onLoadSelection = HistoryMenuLoader(store: store).selection
        var actedOn: [ClipSummary] = []
        history.onAction = { _, entries in actedOn = entries }
        let copy = uiText("Copy %lld Items", Int64(selected.count))
        guard let menu = history.entryMenu(at: 3, option: false) else {
            throw Failure(message: "Expected a pending menu for the off-page selection")
        }
        try expect(menu.items.count == 1 && menu.items.first?.action == nil && singleReads == 0,
                   "Do not synchronously resolve off-page items for a right click")
        let deadline = Date().addingTimeInterval(3)
        while menu.item(withTitle: copy) == nil && Date() < deadline {
            RunLoop.current.run(mode: .eventTracking, before: Date().addingTimeInterval(0.01))
        }
        let position = menu.indexOfItem(withTitle: copy)
        guard position >= 0 else { throw Failure(message: "Missing copy command after reading selection summaries") }
        history.menuDidClose(menu)
        menu.performActionForItem(at: position)
        try expect(actedOn == selected && singleReads == 0, "Dispatch the original batch without a second lookup")

        var pending: (([ClipSummary]?) -> Void)?
        history.onLoadSelection = { _, _, reply in pending = reply }
        guard let cancelled = history.entryMenu(at: 2, option: false) else {
            throw Failure(message: "Missing second pending menu")
        }
        history.menuDidClose(cancelled)
        pending?(selected)
        try expect(cancelled.item(withTitle: copy) == nil && singleReads == 0, "Ignore a late selection after dismissal")
        print("PASS off-page context menu preserves the batch without synchronous reads")
    }

    static func checkKeyboardNavigation() throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: false)
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        try store.recordBatch((0..<181).map { index in
            let text = "Fixture \(index)"
            return ClipDraft(kind: .text, title: text, text: text, payload: .init(items: [
                .init(representations: [.init(type: "public.utf8-plain-text", data: Data(text.utf8))])
            ]))
        })
        let rows = try store.entries(limit: 181)
        try checkPanelGeometry(rows: rows)
        try checkLiftedCard(rows: rows)
        try checkScrolledCandidateShortcuts(rows: rows)
        try checkLiveHistoryPaging(rows: rows)
        try checkDeferredPaging(rows: rows)
        let history = HistoryWindow()
        let window = history.window!
        window.setContentSize(NSSize(width: 400, height: 520))
        history.onFilter = { _, _, offset, limit in Array(rows.dropFirst(offset).prefix(limit)) }
        history.onEndingPage = { _, _, offset, limit in Array(rows.reversed().dropFirst(offset).prefix(limit)) }
        history.onResolveEntry = { id in rows.first { $0.id == id } }
        history.resolveStyle = { $0 == .pinned ? .grid : .compact }
        func key(_ code: Int, _ string: String, _ modifiers: NSEvent.ModifierFlags = []) -> NSEvent {
            NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: modifiers, timestamp: 0,
                windowNumber: window.windowNumber, context: nil, characters: string,
                charactersIgnoringModifiers: string, isARepeat: false, keyCode: UInt16(code))!
        }
        let up = key(kVK_UpArrow, "\u{f700}")
        let down = key(kVK_DownArrow, "\u{f701}")
        let right = key(kVK_RightArrow, "\u{f703}")
        let slash = key(kVK_ANSI_Slash, "/")
        let end = key(kVK_End, "\u{f72b}")
        history.navigate(.all)
        window.contentView?.layoutSubtreeIfNeeded()
        _ = history.handleKey(key(kVK_DownArrow, "\u{f701}", .shift))
        let selected = Array(rows.prefix(2))
        try expect(history.selectedEntries() == selected, "Shift-Down selects the first two list entries")
        try expect(history.handleKey(key(kVK_PageDown, "\u{f72d}")) == nil
                   && history.selectedEntries() == selected, "Page Down scrolls without moving the selection")
        history.hidesStatusBar = true
        try expect(history.handleKey(end) == nil && history.visibleEntries.last == rows.last
                   && history.selectedEntries() == selected, "End reads the tail and preserves off-page selection")
        let offPageLabel = uiText("%lld selected · %lld on other pages", Int64(2), Int64(2))
        guard let message = descendants(window.contentView!).compactMap({ $0 as? NSTextField })
            .first(where: { $0.stringValue == offPageLabel }) else {
            throw Failure(message: "Missing off-page selection count")
        }
        try expect(!message.isHiddenOrHasHiddenAncestor && history.hidesStatusBar,
                   "The temporary count shows a batch that's no longer visible without changing preferences")
        try checkOffPageMenu(history, store: store, selected: selected)
        try expect(history.handleKey(key(kVK_PageUp, "\u{f72c}")) == nil
                   && history.selectedEntries() == selected, "Page Up preserves off-page selection")
        try expect(history.handleKey(key(kVK_Home, "\u{f729}")) == nil
                   && history.visibleEntries.first == rows.first && history.selectedEntries() == selected,
                   "Home restores the first page and the original selection")
        try expect(message.isHiddenOrHasHiddenAncestor, "Restore the hidden footer with the on-page selection")
        history.hidesStatusBar = false

        history.navigate(.pinned)
        window.contentView?.layoutSubtreeIfNeeded()
        guard let first = history.previewRect(for: rows[0].id),
              let second = history.previewRect(for: rows[1].id) else {
            throw Failure(message: "Missing preview anchors for the first grid row")
        }
        try expect(first.minY == second.minY && first.maxX < second.minX,
                   "Grid layout reserves the scrollbar before placing both columns")
        _ = history.handleKey(right)
        _ = history.handleKey(up)
        try expect(history.selectedEntries() == [rows[1]], "Up from the first grid row stays in the same column")
        _ = history.handleKey(key(kVK_DownArrow, "\u{f701}", .shift))
        try expect(history.selectedEntries() == Array(rows[1...3]), "Shift-Down extends through the next grid row")
        _ = history.handleKey(key(kVK_UpArrow, "\u{f700}", .shift))
        try expect(history.selectedEntries() == [rows[1]], "Shift-Up retracts the grid range")
        for _ in 0..<40 { _ = history.handleKey(down) }
        try expect(history.selectedEntries() == [rows[81]], "Vertical grid navigation crosses a page in the same column")
        _ = history.handleKey(key(kVK_LeftArrow, "\u{f702}"))
        history.vimNavigation = true
        _ = history.handleKey(key(kVK_ANSI_J, "j"))
        try expect(history.selectedEntries() == [rows[81]], "Vim J advances one item in the grid")
        _ = history.handleKey(key(kVK_ANSI_K, "k"))
        try expect(history.selectedEntries() == [rows[80]], "Vim K goes back one item")
        try expect(history.handleKey(slash) == nil && history.panelSnapshot()?.query == "",
                   "Vim slash focuses search without inserting a slash")

        window.alphaValue = 0
        window.ignoresMouseEvents = true
        var confirmed = [[ClipSummary]]()
        history.onAction = { _, entries in confirmed.append(entries) }
        history.present(anchor: .centered, lists: [], startIn: .all)
        defer { history.dismiss() }
        do {
            func closedCopyMenu() throws -> (menu: NSMenu, copy: NSMenuItem) {
                guard let menu = history.entryMenu(at: 0, option: false),
                      let copy = menu.item(withTitle: uiText("Copy")), history.validateMenuItem(copy) else {
                    throw Failure(message: "Missing first-row Copy command")
                }
                history.menuDidClose(menu)
                return (menu, copy)
            }
            let prior = try closedCopyMenu()
            history.dismiss()
            try expect(history.prepareForRapidReopen(), "Reuse the closed picker for a second invocation")
            history.present(anchor: .centered, lists: [], startIn: .all)
            prior.menu.performActionForItem(at: prior.menu.index(of: prior.copy))
            try expect(history.selectedEntries() == [rows[0]] && !history.validateMenuItem(prior.copy) && confirmed.isEmpty,
                       "A delayed menu action cannot cross picker invocations with the same query and selection")
            let current = try closedCopyMenu()
            current.menu.performActionForItem(at: current.menu.index(of: current.copy))
            try expect(confirmed == [[rows[0]]], "The current menu still dispatches normally after menuDidClose")
            confirmed.removeAll()
        }
        window.contentView?.layoutSubtreeIfNeeded()
        try expect(history.panelSnapshot()?.focusesResults == true &&
                   history.handleKey(key(kVK_ANSI_J, "j")) == nil && history.selectedEntries() == [rows[1]],
                   "Vim handles the first J on opening an empty query")
        try expect(history.handleKey(slash) == nil && history.panelSnapshot()?.focusesResults == false,
                   "Slash explicitly switches a freshly opened Vim picker to text input")
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        guard let root = window.contentView,
              let search = descendants(root).compactMap({ $0 as? NSSearchField }).first,
              let editor = search.currentEditor() as? NSTextView else {
            throw Failure(message: "Expected the history search field editor")
        }
        try expect(history.handleKey(right) === right && history.handleKey(slash) === slash,
                   "Editing preserves horizontal cursor movement and literal slash input")
        history.updateCandidateModifiers(.command)
        guard let number = descendants(root).compactMap({ $0 as? NSTextField })
            .first(where: { !$0.isHidden && $0.stringValue == "⌘ 1" }) else {
            throw Failure(message: "Expected a visible number before composition")
        }
        editor.setMarkedText("拼", selectedRange: NSRange(location: 1, length: 0),
                             replacementRange: NSRange(location: NSNotFound, length: 0))
        try expect(number.isHidden && history.candidateShortcut(at: 0) == nil,
                   "Native marked input hides a displayed number before any committed change")
        history.updateCandidateModifiers([])
        history.updateCandidateModifiers(.command)
        let digit = key(kVK_ANSI_1, "1", .command)
        let confirm = key(kVK_Return, "\r")
        let delete = key(kVK_Delete, "\u{7f}")
        try expect(editor.hasMarkedText() && history.handleKey(down) === down && history.handleKey(end) === end
                   && history.handleKey(delete) === delete && history.handleKey(digit) === digit
                   && history.handleKey(confirm) === confirm && confirmed.isEmpty && number.isHidden
                   && history.candidateShortcut(at: 0) == nil,
                   "The input method keeps navigation, Delete, digits and Return throughout composition")
        editor.unmarkText()
        history.refresh()
        try expect(history.candidateShortcut(at: 0) == "⌘ 1" && history.handleKey(digit) == nil
                   && confirmed == [[rows[0]]], "Holding Command through composition restores the number and quick paste")
        editor.setMarkedText("音", selectedRange: NSRange(location: 1, length: 0),
                             replacementRange: NSRange(location: NSNotFound, length: 0))
        try expect(history.candidateShortcut(at: 0) == nil,
                   "A second marked range in the same field editor also hides the number")
        history.updateCandidateModifiers([])
        editor.unmarkText()
        history.refresh()
        try expect(history.candidateShortcut(at: 0) == nil && confirmed == [[rows[0]]],
                   "Releasing Command while choosing characters keeps the numbers hidden after commit")
        history.updateCandidateModifiers(.command)
        try expect(history.candidateShortcut(at: 0) == "⌘ 1", "Pressing Command after composition shows fresh numbers")
        editor.setMarkedText("pin", selectedRange: NSRange(location: 3, length: 0),
                             replacementRange: NSRange(location: NSNotFound, length: 0))
        editor.setMarkedText("", selectedRange: NSRange(location: 0, length: 0),
                             replacementRange: NSRange(location: NSNotFound, length: 0))
        // AppKit may finish clearing the mark and refresh the shortcuts in
        // separate run-loop turns, especially after a long paging test.
        func restoredAfterCancellation() -> Bool {
            !editor.hasMarkedText() && search.stringValue == "拼音" && history.candidateShortcut(at: 0) == "⌘ 1"
        }
        let deadline = Date().addingTimeInterval(2)
        while !restoredAfterCancellation() && Date() < deadline {
            RunLoop.main.run(until: Date().addingTimeInterval(0.005))
        }
        try expect(restoredAfterCancellation(),
                   "Cancelling composition must restore held numbers. Marked \(editor.hasMarkedText()), " +
                   "query \(search.stringValue), shortcut \(history.candidateShortcut(at: 0) ?? "hidden")")
        history.updateCandidateModifiers([])
        history.navigate(.all, search: "拼音")
        try expect(window.makeFirstResponder(search) && search.currentEditor() != nil && search.stringValue == "拼音",
                   "Edit a committed Chinese search with multiple matching clips")
        let savedQuery = history.panelSnapshot()
        history.present(anchor: .centered, lists: [], resume: savedQuery)
        window.contentView?.layoutSubtreeIfNeeded()
        let literalJ = key(kVK_ANSI_J, "j")
        try expect(savedQuery?.query == "拼音" && search.currentEditor() != nil && search.stringValue == "拼音"
                   && history.handleKey(literalJ) === literalJ, "A restored Vim query keeps its editor and literal keys")
        if let fieldEditor = search.currentEditor() {
            let text = fieldEditor.convert(fieldEditor.visibleRect, to: search)
            try expect(!text.isEmpty && search.bounds.contains(text)
                       && !text.intersects(search.searchButtonBounds) && !text.intersects(search.cancelButtonBounds)
                       && abs(text.midY - search.bounds.midY) <= 1,
                       "Editing a CJK query stays centered between the native search and clear controls")
        }
        let initial = history.selectedEntries()
        for flags: NSEvent.ModifierFlags in [.shift, [.command, .shift], [.option, .shift], .option] {
            let extendDown = key(kVK_DownArrow, "\u{f701}", flags)
            let extendUp = key(kVK_UpArrow, "\u{f700}", flags)
            try expect(history.handleKey(extendDown) === extendDown && history.handleKey(extendUp) === extendUp &&
                       search.currentEditor() != nil && history.selectedEntries() == initial,
                       "Modified vertical arrows edit search text without selecting clips")
        }
        try expect(history.handleKey(down) == nil && search.currentEditor() == nil && history.selectedEntries() == [rows[1]],
                   "A plain Down still moves focus from search to results")

        // Capture the same context the app compares after loading a large payload.
        var pending: HistoryWindow.PasteContext?
        history.onAction = { [weak history] action, _ in
            if case .pasteUsingTextFormat = action { pending = history?.pasteContext }
        }
        func checkRefocus(_ name: String, _ refocus: () -> Bool) throws {
            pending = nil
            guard history.handleKey(confirm) == nil, let before = pending, before.isKey,
                  refocus(), let after = history.pasteContext else {
                throw Failure(message: "Missing paste context around \(name)")
            }
            try expect(search.currentEditor() != nil && after.isKey && before.ids == after.ids &&
                       before.query == after.query && before.focus != after.focus,
                       "\(name) revokes a pending paste even without changing the search text or selection")
        }
        try checkRefocus("Command-F") { history.handleKey(key(kVK_ANSI_F, "f", .command)) == nil }
        let center = search.convert(NSPoint(x: search.bounds.midX, y: search.bounds.midY), to: nil)
        let click = NSEvent.mouseEvent(with: .leftMouseDown, location: center, modifierFlags: [], timestamp: 0,
            windowNumber: window.windowNumber, context: nil, eventNumber: 1, clickCount: 1, pressure: 1)!
        try checkRefocus("Clicking the active search field") { history.handlePanelEvent(click) === click }
        _ = history.handleKey(down)
        try checkRefocus("Vim slash") { history.handleKey(slash) == nil }
        _ = history.handleKey(down)
        let find = NSMenuItem(title: "Find", action: #selector(NSTextView.performFindPanelAction(_:)), keyEquivalent: "f")
        find.tag = Int(NSTextFinder.Action.showFindInterface.rawValue)
        try checkRefocus("Edit > Find") { NSApp.sendAction(find.action!, to: history, from: find) }
        history.dismiss()
        for style in HistoryPanelStyle.allCases {
            try checkPasteCommand(rows: rows, mode: .panel, style: style)
        }
        try checkPasteCommand(rows: rows, mode: .standalone, style: .grid)
        try checkDeletionKeys(rows: rows)
        print("PASS page scrolling, grid ranges, Vim navigation and marked text")
    }

    private static func checkDeletionKeys(rows: [ClipSummary]) throws {
        let history = HistoryWindow()
        let window = history.window!
        window.alphaValue = 0
        window.ignoresMouseEvents = true
        defer { history.dismiss() }
        let command = #selector(HistoryWindow.deleteSelectedClips(_:))
        guard let menu = EditingMenus.edit().items.first(where: { $0.action == command }) else {
            throw Failure(message: "Missing standard Delete command")
        }
        func key(_ code: Int, _ text: String, repeating: Bool = false) -> NSEvent {
            NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: [], timestamp: 0,
                windowNumber: window.windowNumber, context: nil, characters: text,
                charactersIgnoringModifiers: text, isARepeat: repeating, keyCode: UInt16(code))!
        }
        let keys: [(HistoryPanelStyle, Int, String)] = [(.rich, kVK_Delete, "\u{7f}"),
                                                       (.grid, kVK_ForwardDelete, "\u{f728}")]
        for (style, code, text) in keys {
            var remaining = Array(rows.prefix(8))
            var removed: [[Int64]] = []
            history.resolveStyle = { _ in style }
            history.onFilter = { _, _, _, _ in remaining }
            history.onAction = { [weak history] action, entries in
                guard case .delete = action else { return }
                removed.append(entries.map(\.id))
                remaining.removeAll { entries.contains($0) }
                history?.refresh()
            }
            history.present(anchor: .centered, lists: [], startIn: .all)
            let press = key(code, text)
            let held = key(code, text, repeating: true)
            try expect(history.handleKey(press) === press && !history.validateMenuItem(menu),
                       "Search keeps its own Delete key")
            _ = history.handleKey(key(kVK_DownArrow, "\u{f701}"))
            try expect(history.selectContextTarget(at: 2) && history.validateMenuItem(menu),
                       "Results focus enables the standard Delete command")
            try expect(history.handleKey(held) == nil && removed.isEmpty,
                       "A repeat arriving after a focus change cannot delete a clip")
            try expect(history.handleKey(press) == nil && removed == [[rows[2].id]],
                       "Delete removes the selected clip exactly once")
            let replacement = history.selectedEntries()
            try expect(replacement.count == 1 && history.handleKey(held) == nil && history.handleKey(held) == nil
                       && removed.count == 1 && history.selectedEntries() == replacement,
                       "Holding Delete after refresh preserves the new selection and the previous undo batch")
            try expect(history.handleKey(key(code, text)) == nil && removed.last == replacement.map(\.id)
                       && removed.count == 2, "A fresh key press deletes the next selected clip")
            try expect(NSApp.sendAction(command, to: history, from: menu) && removed.count == 3,
                       "Explicit Edit menu deletion still works")
            history.dismiss()
        }
        print("PASS Delete and Forward Delete repeat suppression, fresh presses, focus and menu routing")
    }

    private static func checkPasteCommand(rows: [ClipSummary], mode: HistoryWindow.Mode,
                                          style: HistoryPanelStyle) throws {
        let history = HistoryWindow(mode: mode)
        let window = history.window!
        window.setContentSize(NSSize(width: window.minSize.width, height: 520))
        if mode == .panel, style == .grid {
            let tools = history.historyToolsMenu()
            tools.performActionForItem(at: tools.indexOfItem(withTitle: uiText("Show Collections Sidebar")))
        }
        history.resolveStyle = { _ in style }
        history.onFilter = { _, _, _, _ in Array(rows.prefix(8)) }
        history.defaultTextPasteFormat = style == .rich ? .original : .plainText
        var actions: [(ClipAction, [ClipSummary])] = []
        history.onAction = { actions.append(($0, $1)) }
        history.navigate(.all)
        window.contentView?.layoutSubtreeIfNeeded()
        if style == .grid {
            guard let first = history.previewRect(for: rows[0].id),
                  let second = history.previewRect(for: rows[1].id) else {
                throw Failure(message: "Missing initial grid frames")
            }
            try expect(first.width >= 120 && second.width == first.width && second.height >= 120,
                       "Narrow grids keep usable cards at the minimum window width")
            if mode == .panel {
                try expect(first.minX == second.minX && first.minY != second.minY,
                           "An expanded sidebar leaves a single column in the narrow panel")
                func findGrid(_ view: NSView) -> NSCollectionView? {
                    if let grid = view as? NSCollectionView { return grid }
                    return view.subviews.lazy.compactMap(findGrid).first
                }
                guard let grid = findGrid(window.contentView!), let scroll = grid.enclosingScrollView else {
                    throw Failure(message: "No grid scroll view")
                }
                for style in [NSScroller.Style.overlay, .legacy] {
                    scroll.scrollerStyle = style
                    scroll.tile()
                    window.contentView?.layoutSubtreeIfNeeded()
                    let path = IndexPath(item: 0, section: 0)
                    let width = grid.collectionViewLayout?.layoutAttributesForItem(at: path)?.frame.width ?? 0
                    try expect(width >= 120 && abs(width + 31 - scroll.bounds.width) <= 1,
                               "Single-column grid remains inset after a scroller change (item \(width), panel \(scroll.bounds.width))")
                }
            } else {
                try expect(first.maxX < second.minX && first.minY == second.minY,
                           "The standalone window fits two columns beside its sidebar")
            }
        }

        func key(_ code: Int, _ text: String, _ modifiers: NSEvent.ModifierFlags = .command,
                 repeating: Bool = false) -> NSEvent {
            NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: modifiers, timestamp: 0,
                windowNumber: window.windowNumber, context: nil, characters: text,
                charactersIgnoringModifiers: text, isARepeat: repeating, keyCode: UInt16(code))!
        }
        let paste = key(kVK_ANSI_V, "v")
        let menu = NSMenuItem(title: "Paste", action: #selector(NSText.paste(_:)), keyEquivalent: "v")
        _ = history.handleKey(key(kVK_DownArrow, "\u{f701}", []))
        let selection = history.selectedEntries()
        try expect(selection.count == 1 && history.responds(to: menu.action!) && !history.validateMenuItem(menu),
                   "The inactive history controller handles the standard selector but disables Paste")
        history.pasteSelectedClip(menu)
        try expect(actions.isEmpty, "An inactive history window cannot intercept another window's Paste")
        try expect(history.handleKey(paste) == nil && history.handleKey(key(kVK_ANSI_V, "v", repeating: true)) == nil
                   && actions.count == 1, "Command-V confirms a focused \(style) candidate once")
        _ = history.handleKey(key(kVK_Return, "\r", []))
        guard actions.count == 2, case .pasteUsingTextFormat(let first) = actions[0].0,
              case .pasteUsingTextFormat(let second) = actions[1].0 else {
            throw Failure(message: "Command-V and Return should share the confirm path in \(mode)")
        }
        try expect(first == history.defaultTextPasteFormat && first == second &&
                   actions.allSatisfy { $0.1 == selection }, "Both commands use the same format and clip")

        let plainFlags: NSEvent.ModifierFlags = [.command, .option, .shift]
        let plain = key(kVK_ANSI_V, "v", plainFlags)
        let plainMenu = NSMenuItem(title: "Paste and Match Style",
                                   action: #selector(HistoryWindow.pasteSelectedClipAsPlainText(_:)), keyEquivalent: "v")
        try expect(history.responds(to: plainMenu.action!) && !history.validateMenuItem(plainMenu),
                   "Inactive windows cannot handle Paste and Match Style")
        try expect(history.handleKey(plain) == nil && history.handleKey(key(kVK_ANSI_V, "v", plainFlags, repeating: true)) == nil,
                   "Route the standard plain paste key only once")
        guard actions.count == 3, case .pasteUsingTextFormat(.plainText) = actions[2].0, actions[2].1 == selection else {
            throw Failure(message: "Paste and Match Style must explicitly use plain text in \(style)")
        }
        actions.removeLast()
        _ = history.handleKey(key(kVK_DownArrow, "\u{f701}", .shift))
        let multiple = history.selectedEntries()
        try expect(multiple.count > 1 && history.handleKey(paste) === paste && history.handleKey(plain) === plain && actions.count == 2,
                   "Command-V leaves multiple selections alone")
        history.temporaryPlainTextModifier = .command
        _ = history.handleKey(key(kVK_ANSI_C, "c"))
        guard case .copyUsingTextFormat(let ordinary) = actions.last?.0,
              ordinary == history.defaultTextPasteFormat, actions.last?.1 == multiple else {
            throw Failure(message: "The copy command itself must not switch formats")
        }
        actions.removeLast()
        history.temporaryPlainTextModifier = .option
        _ = history.handleKey(key(kVK_ANSI_C, "c", [.command, .option]))
        guard case .copyUsingTextFormat(let alternate) = actions.last?.0,
              alternate == history.defaultTextPasteFormat.toggled, actions.last?.1 == multiple else {
            throw Failure(message: "Option-Command-C copies every selected row with the alternate format")
        }
        actions.removeLast()
        _ = history.handleKey(key(kVK_ANSI_C, "c"))
        guard actions.count == 3, case .copyUsingTextFormat = actions[2].0, actions[2].1 == multiple else {
            throw Failure(message: "Multi-selection still supports Command-C")
        }
        try expect(history.handleKey(key(kVK_ANSI_C, "c", repeating: true)) == nil && actions.count == 3,
                   "Only the first copy event should act on the selection")
        _ = history.handleKey(key(kVK_UpArrow, "\u{f700}", []))
        try expect(history.handleKey(key(kVK_ANSI_C, "c", repeating: true)) == nil && actions.count == 3,
                   "An old repeat cannot copy the new row")
        try expect(history.handleKey(key(kVK_ANSI_C, "c")) == nil && actions.count == 4
                   && actions.last?.1 == history.selectedEntries(), "A new key press can copy the new row")
        _ = history.handleKey(key(kVK_ANSI_F, "f"))
        try expect(history.selectedEntries().count == 1 && history.handleKey(paste) === paste &&
                   history.handleKey(plain) === plain && actions.count == 4,
                   "The search field retains its system paste behavior")
        let editor = NSTextView(frame: .zero)
        window.contentView?.addSubview(editor)
        try expect(window.makeFirstResponder(editor) && history.handleKey(paste) === paste &&
                   history.handleKey(plain) === plain && actions.count == 4,
                   "Text editors handle their own paste commands")
    }
}
