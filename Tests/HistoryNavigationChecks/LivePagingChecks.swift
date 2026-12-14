import AppKit
import Carbon
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkLiveHistoryPaging(rows: [ClipSummary]) throws {
        for style in HistoryPanelStyle.allCases {
            let history = HistoryWindow()
            let window = history.window!
            window.alphaValue = 0
            window.ignoresMouseEvents = true
            window.setContentSize(NSSize(width: 360, height: 520))
            var clips = Array(rows[1...80])
            var submitted = [[ClipSummary]]()
            history.resolveStyle = { _ in style }
            history.onFilter = { _, _, offset, limit in Array(clips.dropFirst(offset).prefix(limit)) }
            history.onEndingPage = { _, _, offset, limit in Array(clips.reversed().dropFirst(offset).prefix(limit)) }
            history.onResolveEntry = { id in clips.first { $0.id == id } }
            history.onAction = { _, selection in submitted.append(selection) }
            history.navigate(.all)
            window.orderBack(nil)
            defer { window.orderOut(nil) }
            let menu = history.historyToolsMenu()
            menu.performActionForItem(at: menu.indexOfItem(withTitle: uiText("Keep Window Open")))
            func key(_ code: Int, _ text: String, flags: NSEvent.ModifierFlags = []) throws {
                let event = NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: flags, timestamp: 0,
                    windowNumber: window.windowNumber, context: nil, characters: text,
                    charactersIgnoringModifiers: text, isARepeat: false, keyCode: UInt16(code))!
                try expect(history.handleKey(event) == nil, "Expected paging key \(code) in \(style)")
                window.contentView?.layoutSubtreeIfNeeded()
            }
            func next() throws { try key(kVK_ANSI_N, "n", flags: .control) }
            func checkPage(_ action: String) throws {
                let visible = history.visibleEntries
                try expect(visible == Array(clips.prefix(visible.count)), "\(action) changed page order in \(style)")
            }

            try expect(history.isPinnedPanel && history.selectContextTarget(at: 79), "Select last loaded clip")
            clips.insert(rows[0], at: 0)
            history.didCapture(1, hasPendingWrites: false)
            try key(kVK_Return, "\r")
            try expect(submitted == [[rows[80]]], "A background copy replaced the selected 80th clip in \(style)")

            clips = Array(rows.suffix(80))
            history.navigate(.all)
            try expect(history.selectContextTarget(at: 79), "Prepare a multi-page file capture")
            try key(kVK_ANSI_P, "p", flags: [.control, .shift])
            let batch = Array(rows.suffix(2))
            clips.insert(contentsOf: rows[41...100], at: 0)
            history.didCapture(60, hasPendingWrites: true)
            try expect(history.visibleEntries.count == 80, "Wait for all pending writes to finish")
            clips.insert(contentsOf: rows[0...40], at: 0)
            history.didCapture(41, hasPendingWrites: false)
            try key(kVK_Return, "\r")
            try expect(submitted.count == 2 && submitted.last == batch, "Retain the entire displaced batch in \(style)")
            clips.removeLast()
            history.didCapture(1, hasPendingWrites: false)
            history.refresh()
            try key(kVK_Return, "\r")
            try expect(submitted.count == 2 && history.selectedEntries().isEmpty,
                       "Do not silently submit a partial batch after expiry in \(style)")
            try next()
            try expect(history.selectedEntries() == [clips[0]], "The user can select a new clip after expiry in \(style)")

            // The writer can commit after the first page was read, before the
            // main queue processes its refresh callback. Cross the boundary now.
            for insert in [true, false] {
                clips = Array(rows[1...])
                history.navigate(.all)
                try expect(history.selectContextTarget(at: 79), "Select boundary clip")
                if insert { clips.insert(rows[0], at: 0) } else { clips.removeFirst() }
                try next()
                try checkPage(insert ? "Insertion" : "Removal")
                try expect(history.selectedEntries() == [rows[81]], "Advance from the original boundary clip in \(style)")
            }

            // Revisit an off-page selection by scrolling, without selecting
            // another clip. Both AppKit and the next arrow must see its row.
            clips = rows
            history.navigate(.all)
            try expect(history.selectContextTarget(at: 79), "Prepare off-page selection")
            try next()
            try key(kVK_DownArrow, "\u{f701}", flags: .command)
            try key(kVK_UpArrow, "\u{f700}", flags: .command)
            try expect(history.selectedEntries() == [rows[80]] && history.visibleEntries.count == 80,
                       "Carry selected clip across jumps in \(style)")
            func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
            let views = descendants(window.contentView!)
            let table = views.compactMap { $0 as? NSTableView }.first { $0.doubleAction != nil }!
            let grid = views.compactMap { $0 as? NSCollectionView }.first!
            let scroll = (style == .grid ? grid.enclosingScrollView : table.enclosingScrollView)!
            let bottom = (scroll.documentView?.bounds.maxY ?? 0) - scroll.contentView.bounds.height
            scroll.contentView.scroll(to: NSPoint(x: 0, y: bottom))
            scroll.reflectScrolledClipView(scroll.contentView)
            let indices = style == .grid ? grid.selectionIndexes : table.selectedRowIndexes
            try expect(history.visibleEntries.count > 80 && history.panelSnapshot()?.keepsUnloadedSelection == false,
                       "Reattach the carried selection when its page is appended in \(style)")
            try expect(indices == IndexSet(integer: 80), "Highlight the carried selection in \(style)")
            try next()
            try expect(history.selectedEntries() == [rows[81]], "Navigate from the reloaded selection in \(style)")
            try key(kVK_ANSI_N, "n", flags: [.control, .shift])
            try key(kVK_DownArrow, "\u{f701}", flags: .command)
            try expect(history.selectedEntries() == Array(rows[81...82]), "Carry a batch to the tail in \(style)")
            clips.remove(at: 82)
            history.didCapture(1, hasPendingWrites: false)
            try key(kVK_Return, "\r")
            try expect(submitted.count == 2 && history.panelSnapshot()?.selection == [],
                       "An expired off-page clip cancels the whole confirmation in \(style)")
        }
        print("PASS live capture at page boundaries, concurrent insertion and removal, off-page selection recovery")
        try checkSlidingHistoryPaging()
    }
}
