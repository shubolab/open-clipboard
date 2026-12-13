import AppKit
import Carbon
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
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
        try expect(history.handleKey(end) == nil && history.visibleEntries.last == rows.last
                   && history.selectedEntries() == selected, "End reads the tail and preserves off-page selection")
        try expect(history.handleKey(key(kVK_PageUp, "\u{f72c}")) == nil
                   && history.selectedEntries() == selected, "Page Up preserves off-page selection")
        try expect(history.handleKey(key(kVK_Home, "\u{f729}")) == nil
                   && history.visibleEntries.first == rows.first && history.selectedEntries() == selected,
                   "Home restores the first page and the original selection")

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

        let editor = NSTextView(frame: .zero)
        window.contentView?.addSubview(editor)
        try expect(window.makeFirstResponder(editor), "The field editor can receive keyboard input")
        try expect(history.handleKey(right) === right && history.handleKey(slash) === slash,
                   "Editing preserves horizontal cursor movement and literal slash input")
        editor.setMarkedText("拼", selectedRange: NSRange(location: 1, length: 0),
                             replacementRange: NSRange(location: NSNotFound, length: 0))
        try expect(editor.hasMarkedText() && history.handleKey(down) === down && history.handleKey(end) === end,
                   "Navigation leaves composition keys to the input method")
        editor.unmarkText()
        for style in HistoryPanelStyle.allCases {
            try checkPasteCommand(rows: rows, mode: .panel, style: style)
        }
        try checkPasteCommand(rows: rows, mode: .standalone, style: .grid)
        print("PASS page scrolling, grid ranges, Vim navigation and marked text")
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
                    try expect(width >= 120 && width + 30 <= scroll.contentSize.width,
                               "Grid remeasures after a scroller change (item \(width), viewport \(scroll.contentSize.width))")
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

        _ = history.handleKey(key(kVK_DownArrow, "\u{f701}", .shift))
        let multiple = history.selectedEntries()
        try expect(multiple.count > 1 && history.handleKey(paste) === paste && actions.count == 2,
                   "Command-V leaves multiple selections alone")
        _ = history.handleKey(key(kVK_ANSI_C, "c"))
        guard actions.count == 3, case .copyUsingTextFormat = actions[2].0, actions[2].1 == multiple else {
            throw Failure(message: "Multi-selection still supports Command-C")
        }

        _ = history.handleKey(key(kVK_UpArrow, "\u{f700}", []))
        _ = history.handleKey(key(kVK_ANSI_F, "f"))
        try expect(history.selectedEntries().count == 1 && history.handleKey(paste) === paste && actions.count == 3,
                   "The search field retains its system paste behavior")
        let editor = NSTextView(frame: .zero)
        window.contentView?.addSubview(editor)
        try expect(window.makeFirstResponder(editor) && history.handleKey(paste) === paste && actions.count == 3,
                   "Text editors handle their own paste commands")
    }
}
