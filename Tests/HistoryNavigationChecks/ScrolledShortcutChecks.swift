import AppKit
import Carbon
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkScrolledCandidateShortcuts(rows: [ClipSummary]) throws {
        for style in HistoryPanelStyle.allCases {
            let history = HistoryWindow()
            func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
            guard let window = history.window, let root = window.contentView,
                  let search = descendants(root).compactMap({ $0 as? NSSearchField }).first,
                  let table = descendants(root).compactMap({ $0 as? NSTableView }).first(where: { $0.doubleAction != nil }),
                  let grid = descendants(root).compactMap({ $0 as? NSCollectionView }).first,
                  let scroll = (style == .grid ? grid.enclosingScrollView : table.enclosingScrollView)
            else { throw Failure(message: "Missing history controls") }
            window.ignoresMouseEvents = true
            window.alphaValue = 0
            window.setContentSize(NSSize(width: 320, height: 240))
            history.resolveStyle = { _ in style }
            history.onFilter = { filter, text, _, _ in
                if !text.isEmpty { return Array(rows[6...7]) }
                return filter == .pinned ? Array(rows[12...39]) : Array(rows.prefix(28))
            }
            var submitted = [[ClipSummary]]()
            history.onAction = { _, entries in submitted.append(entries) }
            history.navigate(.all)
            window.orderBack(nil)
            defer { window.orderOut(nil) }
            root.layoutSubtreeIfNeeded()
            history.updateCandidateModifiers(.command)
            func key(_ code: Int, _ text: String, flags: NSEvent.ModifierFlags = .command) throws {
                guard let event = NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: flags,
                    timestamp: 0, windowNumber: window.windowNumber, context: nil, characters: text,
                    charactersIgnoringModifiers: text, isARepeat: false, keyCode: UInt16(code)) else {
                    throw Failure(message: "Missing shortcut event")
                }
                try expect(history.handleKey(event) == nil, "Candidate key should be handled in \(style)")
            }
            func scrollTo(_ y: CGFloat) {
                scroll.contentView.scroll(to: NSPoint(x: 0, y: y))
                scroll.reflectScrolledClipView(scroll.contentView)
            }
            func verify(_ row: Int) throws {
                // Check the hint *before* pressing the digit, without waiting
                // for the next run-loop turn to repair a stale assignment.
                let numbered = history.visibleEntries.indices.filter { history.candidateShortcut(at: $0) == "⌘ 1" }
                try expect(numbered == [row], "Expected row \(row) to hold slot 1 in \(style), got \(numbered)")
                let expected = history.visibleEntries[row]
                submitted.removeAll()
                try key(kVK_ANSI_1, "1")
                try expect(submitted == [[expected]], "Digit and hint identify the same clip in \(style)")
            }
            func badgeFrame(row: Int, digit: Int) throws -> NSRect {
                root.layoutSubtreeIfNeeded()
                let cell = style == .grid
                    ? grid.item(at: IndexPath(item: row, section: 0))?.view
                    : table.view(atColumn: 0, row: row, makeIfNecessary: true)
                guard let cell, let document = scroll.documentView,
                      let label = descendants(cell).compactMap({ $0 as? NSTextField }).first(where: {
                          !$0.isHidden && $0.stringValue == "⌘ \(digit)"
                      }) else { throw Failure(message: "Missing badge for row \(row) in \(style)") }
                cell.layoutSubtreeIfNeeded()
                let frame = label.convert(label.bounds, to: document)
                try expect(!frame.isEmpty && scroll.documentVisibleRect.contains(frame),
                           "The entire ⌘ \(digit) label must be visible in \(style): \(frame) in \(scroll.documentVisibleRect)")
                return frame
            }

            // At minimum height the grid's first row is taller than the viewport.
            // In a list the next card becomes slot 1 just as the previous one leaves.
            let clippedRow = style == .grid ? 0 : 1
            let offset: CGFloat = style == .grid ? 0 : 37
            scrollTo(offset)
            let initialBadge = try badgeFrame(row: clippedRow, digit: 1)
            try verify(clippedRow)
            scrollTo(offset + 9)
            let movedBadge = try badgeFrame(row: clippedRow, digit: 1)
            try expect(movedBadge.minY > initialBadge.minY, "Scrolling moves even a badge whose number did not change")
            try verify(clippedRow)
            if style == .grid {
                _ = try badgeFrame(row: 1, digit: 2)
                submitted.removeAll()
                try key(kVK_ANSI_2, "2")
                try expect(submitted == [[rows[1]]], "The clipped second column pastes its own entry")
            }
            scrollTo(style == .grid ? 56 : 0)
            let sliver = style == .grid ? 2 : 1
            try expect(history.candidateShortcut(at: sliver) == nil, "A thin bottom sliver has no digit in \(style)")
            submitted.removeAll()
            try key(style == .grid ? kVK_ANSI_3 : kVK_ANSI_2, String(sliver + 1))
            try expect(submitted.isEmpty, "A digit cannot paste a card with only a sliver showing")

            window.setContentSize(NSSize(width: 360, height: 840))
            history.navigate(.all)
            root.layoutSubtreeIfNeeded()
            history.updateCandidateModifiers(.command, force: true)
            try verify(0)
            let edge: CGFloat = style == .grid ? 122 : 37
            scrollTo(edge - 1)
            try verify(0)
            scrollTo(edge)
            try verify(style == .grid ? 2 : 1)
            scrollTo(150)
            try verify(2)
            try key(kVK_DownArrow, "\u{f701}")
            try verify(20)
            try key(kVK_UpArrow, "\u{f700}")
            try verify(0)
            scrollTo(210)
            history.navigate(.pinned)
            try verify(0)
            try expect(submitted == [[rows[12]]], "Changing groups resets the numbered viewport")
            for query in ["narrow", ""] {
                search.stringValue = query
                history.controlTextDidChange(Notification(name: NSControl.textDidChangeNotification, object: search))
                try expect(history.candidateShortcut(at: 0) == nil, "No stale hints while a search is outstanding")
                submitted.removeAll()
                try key(kVK_ANSI_2, "2")
                try expect(submitted == [[rows[query.isEmpty ? 13 : 7]]] && history.candidateShortcut(at: 1) == "⌘ 2",
                           "Quick paste flushes the current query and updates the number labels")
                if !query.isEmpty {
                    try key(kVK_ANSI_3, "3")
                    try expect(submitted.count == 1, "An absent candidate cannot paste an item from the prior list")
                }
            }
            history.updateCandidateModifiers([])
            scrollTo(150)
            try expect(history.candidateShortcut(at: 2) == nil, "Scrolling alone does not show digit hints")
            try key(kVK_ANSI_1, "1")
            try expect(submitted.last == [rows[14]], "Fast digit without a preceding modifier event uses the new viewport")

            var clips = Array(rows[12...51])
            history.onFilter = { _, _, _, _ in clips }
            history.navigate(.all, search: "fixture")
            let menu = history.historyToolsMenu()
            let pin = menu.indexOfItem(withTitle: uiText("Keep Window Open"))
            try expect(pin >= 0, "Missing panel pin command")
            menu.performActionForItem(at: pin)
            try expect(history.isPinnedPanel && history.selectContextTarget(at: 3), "Pick a clip in the pinned panel")
            let selection = history.selectedEntries()
            func refocus() throws {
                history.togglePresentedPanelFromShortcut { history.waitForPinnedCapture() }
                try expect(history.isWaitingForOpeningCapture && window.isKeyWindow && history.visibleEntries.isEmpty,
                           "The pinned shortcut waits for the new clipboard before accepting a digit")
            }
            func finish(_ count: Int) -> [ClipSummary]? {
                submitted.removeAll()
                history.finishOpeningCapture(newCaptures: count, resetsHistory: false, canPaste: true)
                return submitted.isEmpty ? nil : submitted.flatMap { $0 }
            }
            try refocus()
            try key(kVK_ANSI_1, "1")
            clips.insert(rows[11], at: 0)
            try expect(finish(1) == [rows[11]] && history.selectedEntries() == selection &&
                       search.stringValue == "fixture", "New top slot, same query and highlighted clip in \(style)")

            scrollTo(150)
            let scrolledFirst = clips[2]
            let step = style == .grid ? 2 : 1
            try refocus()
            try key(kVK_ANSI_1, "1")
            clips.insert(contentsOf: rows[(11 - step)..<11], at: 0)
            try expect(finish(step) == [scrolledFirst] && history.selectedEntries() == selection,
                       "Inserting a row must keep the same scrolled slot in \(style)")
            history.updateCandidateModifiers(.command)
            clips.insert(contentsOf: rows[(8 - step)..<8], at: 0)
            history.refresh()
            root.layoutSubtreeIfNeeded()
            try verify(2 + 2 * step)
            try expect(submitted == [[scrolledFirst]], "A live capture must preserve the scrolled slot in \(style)")
            history.updateCandidateModifiers([])
            try refocus()
            try key(kVK_Return, "\r", flags: [])
            clips.insert(rows[8], at: 0)
            try expect(finish(1) == selection, "Return follows the pinned selection across an insertion")
            try refocus()
            try key(kVK_Return, "\r", flags: [])
            clips.removeAll { selection.contains($0) }
            var suppressed = false
            submitted.removeAll()
            history.finishOpeningCapture(newCaptures: 1, resetsHistory: false, canPaste: true,
                                         onSuppressedPaste: { suppressed = true })
            try expect(submitted.isEmpty && suppressed, "An expired selection cannot silently paste a different row")
            history.dismiss()
        }
        print("PASS visible digit labels at minimum panel size, scrolling with unchanged slots and clipped bottom rows")
        print("PASS pinned shortcut selection, top and scrolled digits, query retention and removed clips")
        print("PASS quick paste numbers at clipped rows, group changes, boundaries and immediate search confirmation")
    }
}
