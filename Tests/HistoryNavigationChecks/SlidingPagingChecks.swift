import AppKit
import Carbon
@testable import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkSlidingHistoryPaging() throws {
        // Leave a partial final page. The IDs deliberately differ from row numbers.
        let rows = (0..<1_246).map { index in
            let text = "History item \(index)"
            return ClipSummary(id: Int64(10_000 - 3 * index), kind: .text, title: text, hasCustomTitle: false,
                               text: text, sourceApp: nil, sourceBundleID: nil, createdAt: .now,
                               isPinned: false, byteCount: text.utf8.count, isHiddenFromHistory: false)
        }
        let positions = Dictionary(uniqueKeysWithValues: rows.indices.map { (rows[$0].id, $0) })
        for style in HistoryPanelStyle.allCases {
            let history = HistoryWindow()
            func views(_ root: NSView) -> [NSView] { [root] + root.subviews.flatMap(views) }
            guard let window = history.window, let root = window.contentView,
                  let table = views(root).compactMap({ $0 as? HistoryTableView }).first,
                  let grid = views(root).compactMap({ $0 as? NSCollectionView }).first,
                  let scroll = (style == .grid ? grid.enclosingScrollView : table.enclosingScrollView),
                  let document = scroll.documentView else { throw Failure(message: "Missing \(style) scroll view") }
            window.alphaValue = 0
            window.ignoresMouseEvents = true
            window.setContentSize(NSSize(width: 360, height: 520))
            history.resolveStyle = { _ in style }
            history.onFilter = { _, _, offset, limit in Array(rows.dropFirst(offset).prefix(limit)) }
            history.onEndingPage = { _, _, offset, limit in Array(rows.reversed().dropFirst(offset).prefix(limit)) }
            history.onResolveEntry = { id in positions[id].map { rows[$0] } }
            var submitted = [[ClipSummary]]()
            history.onAction = { _, selection in submitted.append(selection) }
            history.navigate(.all)
            window.orderBack(nil)
            defer { window.orderOut(nil) }
            root.layoutSubtreeIfNeeded()

            func key(_ code: Int, _ value: String, _ flags: NSEvent.ModifierFlags = []) throws {
                guard let event = NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: flags, timestamp: 0,
                    windowNumber: window.windowNumber, context: nil, characters: value,
                    charactersIgnoringModifiers: value, isARepeat: false, keyCode: UInt16(code)) else {
                    throw Failure(message: "Missing paging key \(code)")
                }
                try expect(history.handleKey(event) == nil, "Unhandled paging key \(code) in \(style)")
                root.layoutSubtreeIfNeeded()
            }
            func frame(_ index: Int) throws -> NSRect {
                if style != .grid { return table.rect(ofRow: index) }
                guard let frame = grid.layoutAttributesForItem(at: IndexPath(item: index, section: 0))?.frame
                else { throw Failure(message: "Missing layout for grid item \(index)") }
                return frame
            }
            func loaded() throws -> Range<Int> {
                let entries = history.visibleEntries
                guard let first = entries.first, let start = positions[first.id] else {
                    throw Failure(message: "Lost the loaded rows in \(style)")
                }
                try expect(entries.count <= HistoryPageWindow.capacity && entries.elementsEqual(rows.dropFirst(start).prefix(entries.count)),
                           "Keep a bounded contiguous range at \(start) in \(style), got \(entries.count) rows")
                return start..<(start + entries.count)
            }
            func quickPaste() throws {
                let entries = history.visibleEntries
                let first = entries.indices.filter { history.candidateShortcut(at: $0) == "⌘ 1" }
                guard first.count == 1, let index = first.first, try frame(index).intersects(scroll.documentVisibleRect)
                else { throw Failure(message: "Slot 1 must identify a visible row in \(style), got \(first)") }
                let selection = history.selectedEntries()
                submitted.removeAll()
                try key(kVK_ANSI_1, "1", .command)
                try expect(submitted == [[entries[index]]] && history.selectedEntries() == selection,
                           "A digit must follow the viewport without replacing the selection in \(style)")
            }
            func scrollPages(forward: Bool, stopInMiddle: Bool = false) throws {
                let selection = history.selectedEntries()
                for _ in 0..<40 {
                    let old = try loaded()
                    let edge = forward ? old.upperBound - 1 : old.lowerBound
                    let y = forward ? document.bounds.maxY - scroll.contentView.bounds.height : document.bounds.minY
                    let offset = try frame(edge - old.lowerBound).minY - y
                    scroll.contentView.scroll(to: NSPoint(x: 0, y: y))
                    scroll.reflectScrolledClipView(scroll.contentView)
                    root.layoutSubtreeIfNeeded()
                    let new = try loaded()
                    try expect(new.contains(edge), "Discarded a visible \(style) card at \(edge)")
                    let moved = try frame(edge - new.lowerBound).minY - scroll.documentVisibleRect.minY
                    try expect(abs(moved - offset) <= 1, "Paging moved \(style) card \(edge) from \(offset) to \(moved)")
                    let selected = style == .grid ? grid.selectionIndexes : table.selectedRowIndexes
                    let expected = IndexSet(selection.compactMap { entry -> Int? in
                        guard let index = positions[entry.id], new.contains(index) else { return nil }
                        return index - new.lowerBound
                    })
                    try expect(history.selectedEntries() == selection && selected == expected,
                               "Losing or recovering off-page highlights changed the selection at \(new) in \(style)")
                    if edge == (forward ? rows.count - 1 : 0) ||
                        (stopInMiddle && new.contains(rows.count / 2)) {
                        try quickPaste()
                        return
                    }
                    try expect(forward ? new.upperBound > old.upperBound : new.lowerBound < old.lowerBound,
                               "Scrolling stalled at \(old) in \(style)")
                }
                throw Failure(message: "Paging never reached the requested position in \(style)")
            }

            try expect(history.selectContextTarget(at: 5), "Select a pair in \(style)")
            try key(kVK_ANSI_N, "n", [.control, .shift])
            let pair = Array(rows[5...6])
            try expect(history.selectedEntries() == pair, "Select consecutive items in \(style)")
            history.updateCandidateModifiers(.command, force: true)
            try scrollPages(forward: true)
            submitted.removeAll()
            try key(kVK_Return, "\r")
            try expect(submitted == [pair], "Return must resolve the displaced pair in \(style)")
            try scrollPages(forward: false)
            try key(kVK_UpArrow, "\u{f700}")
            try expect(history.selectedEntries().count == 1, "Resume arrow navigation after scrolling in \(style)")

            // Start again from both absolute ends. In the middle, cross the
            // opposite (evicted) edge with a single arrow instead of scrolling.
            for tail in [true, false] {
                let prior = history.selectedEntries()
                if tail { try key(kVK_End, "\u{f72b}") } else { try key(kVK_Home, "\u{f729}") }
                let jump = try loaded()
                let end = tail ? rows.count - 1 : 0
                try expect(jump.contains(end) && history.selectedEntries() == prior,
                           "Home and End must preserve the selected entry in \(style)")
                let endFrame = try frame(end - jump.lowerBound)
                try expect(endFrame.intersects(scroll.documentVisibleRect), "The requested end must be visible in \(style)")
                try quickPaste()
                func arrow() throws {
                    if tail { try key(kVK_DownArrow, "\u{f701}") } else { try key(kVK_UpArrow, "\u{f700}") }
                }
                try expect(history.selectContextTarget(at: end - jump.lowerBound), "Select the true end in \(style)")
                try arrow()
                try expect(history.selectedEntries() == [rows[end]], "Arrows must stop at the true end in \(style)")
                try scrollPages(forward: !tail, stopInMiddle: true)
                let middle = try loaded()
                let edge = tail ? middle.upperBound - 1 : middle.lowerBound
                let destination = edge + (tail ? 1 : -1) * (style == .grid ? 2 : 1)
                try expect(rows.indices.contains(destination) && history.selectContextTarget(at: edge - middle.lowerBound),
                           "Both sides of a middle page should have more clips in \(style)")
                try arrow()
                try expect(history.selectedEntries() == [rows[destination]],
                           "An arrow across the unloaded edge at \(edge) must keep its column in \(style)")
                try quickPaste()
            }

            // Moving up in a two-column grid adds two IDs in ascending order.
            // The last added ID is not the one the next arrow must start from.
            history.updateCandidateModifiers([])
            for reverse in [false, true] {
                history.navigate(.all)
                let anchor = 6
                let step = (reverse ? -1 : 1) * (style == .grid ? 2 : 1)
                try expect(window.makeFirstResponder(style == .grid ? grid : table)
                           && history.selectContextTarget(at: anchor), "Focus a \(style) range anchor")
                for _ in 0..<2 {
                    try key(reverse ? kVK_UpArrow : kVK_DownArrow, reverse ? "\u{f700}" : "\u{f701}", .shift)
                }
                try expect(history.selectedEntries().count == 1 + 2 * abs(step), "Extend twice in \(style)")
                submitted.removeAll()
                try reopenShiftSelection(history) {
                    try key(reverse ? kVK_DownArrow : kVK_UpArrow, reverse ? "\u{f701}" : "\u{f700}", .shift)
                    try key(kVK_Return, "\r")
                    try expect(submitted.isEmpty, "Wait for the saved range before confirming")
                }
                let lead = anchor + step
                let expected = Array(rows[min(anchor, lead)...max(anchor, lead)])
                try expect(submitted == [expected] && history.selectedEntries().first == rows[anchor],
                           "Shrink the restored \(style) selection from \(anchor) to \(lead) before Return")
            }
        }
        print("PASS Shift selection restoration and queued reversal before Return in lists and grids")
        print("PASS bounded bidirectional history scrolling, stable anchors, off-page selections, digits and edge arrows")
        // A permutation breaks both increasing and decreasing ID order. Keep
        // one extra row after six pages to exercise a short final page.
        try checkSlidingSelection((0..<481).map { rows[($0 * 73) % 481] })
    }

    private static func reopenShiftSelection(_ history: HistoryWindow, whileLoading: () throws -> Void = {}) throws {
        var snapshot: HistoryPanelSnapshot?
        history.onDismiss = { snapshot = $0 }
        history.dismiss()
        history.onDismiss = nil
        guard let snapshot else { throw Failure(message: "Missing selection on dismissal") }
        var deliver: (() -> Void)?
        history.onSearch = { [head = history.onFilter, tail = history.onEndingPage] query, offset, limit, fromEnd, _, reply in
            let page = (fromEnd ? tail : head)?(query.filter, query.text, offset, limit)
            deliver = { reply(page) }
        }
        history.savedSize = { _ in NSSize(width: 360, height: 520) }
        history.present(anchor: .centered, lists: [], resume: snapshot, loadsInitialPageAsynchronously: true)
        guard let deliver else { throw Failure(message: "Missing page request for saved range") }
        try whileLoading()
        history.onSearch = nil
        deliver()
        history.window?.contentView?.layoutSubtreeIfNeeded()
    }

    private static func checkSlidingSelection(_ rows: [ClipSummary]) throws {
        let history = HistoryWindow()
        func views(_ root: NSView) -> [NSView] { [root] + root.subviews.flatMap(views) }
        guard let window = history.window, let root = window.contentView,
              let table = views(root).compactMap({ $0 as? HistoryTableView }).first,
              let scroll = table.enclosingScrollView else { throw Failure(message: "Missing compact history") }
        window.alphaValue = 0
        window.ignoresMouseEvents = true
        window.setContentSize(NSSize(width: 360, height: 520))
        let byID = Dictionary(uniqueKeysWithValues: rows.map { ($0.id, $0) })
        history.resolveStyle = { _ in .compact }
        history.onFilter = { _, _, offset, limit in Array(rows.dropFirst(offset).prefix(limit)) }
        history.onEndingPage = { _, _, offset, limit in Array(rows.reversed().dropFirst(offset).prefix(limit)) }
        history.onResolveEntry = { byID[$0] }
        var submitted = [[ClipSummary]]()
        history.onAction = { _, entries in submitted.append(entries) }
        history.navigate(.all)
        window.orderBack(nil)
        defer { window.orderOut(nil) }
        root.layoutSubtreeIfNeeded()

        // Exercise the panel's command handler directly. No input is posted
        // to the application and the action callback only records summaries.
        func key(_ code: Int, _ text: String, _ flags: NSEvent.ModifierFlags = [], times: Int = 1) throws {
            guard let event = NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: flags, timestamp: 0,
                windowNumber: window.windowNumber, context: nil, characters: text, charactersIgnoringModifiers: text,
                isARepeat: false, keyCode: UInt16(code)) else { throw Failure(message: "Missing selection key") }
            for _ in 0..<times {
                try autoreleasepool {
                    try expect(history.handleKey(event) == nil, "Unhandled selection key \(code)")
                }
            }
            root.layoutSubtreeIfNeeded()
        }
        for reverse in [false, true] {
            if reverse { try key(kVK_End, "\u{f72b}") }
            let anchor = reverse ? rows.count - 4 : 3
            guard let index = history.visibleEntries.firstIndex(of: rows[anchor]),
                  history.selectContextTarget(at: index) else { throw Failure(message: "Missing selection anchor") }
            var distance = 0
            // Reverse while the anchor is still off-page, shrink through
            // the reloaded anchor, then cross it by one and return.
            for next in [401, 416, 415, 332, 2, 0, -1, 0] {
                let forward = (next > distance) != reverse
                try key(forward ? kVK_ANSI_N : kVK_ANSI_P, forward ? "n" : "p",
                        [.control, .shift], times: abs(next - distance))
                distance = next
                let lead = anchor + (reverse ? -next : next)
                let expected = Array(rows[min(anchor, lead)...max(anchor, lead)])
                if next == 416 { try reopenShiftSelection(history) }
                let selected = history.selectedEntries()
                if next > 400 {
                    try expect(!history.visibleEntries.contains(rows[anchor]), "The range must outlive its loaded anchor")
                }
                try expect(selected.count == expected.count && selected.first == rows[anchor] &&
                           history.orderedForDocumentPaste(selected) == expected,
                           "Shift selection from \(anchor) to \(lead) lost its anchor, extent or display order")
            }
        }

        try key(kVK_Home, "\u{f729}")
        try key(kVK_ANSI_A, "a", .command)
        for forward in [true, false] {
            let end = forward ? rows.last : rows.first
            for _ in 0..<8 {
                let before = history.visibleEntries
                let y = forward ? table.bounds.maxY - scroll.contentView.bounds.height : table.bounds.minY
                scroll.contentView.scroll(to: NSPoint(x: 0, y: y))
                scroll.reflectScrolledClipView(scroll.contentView)
                root.layoutSubtreeIfNeeded()
                let loaded = history.visibleEntries
                try expect(loaded != before && loaded.count < rows.count && table.selectedRowIndexes.count == loaded.count,
                           "Select All must keep highlights as the compact window slides")
                let selected = history.selectedEntries()
                try expect(selected.count == rows.count && history.orderedForDocumentPaste(selected) == rows,
                           "Select All must interleave loaded and unloaded rows in document order")
                submitted.removeAll()
                try key(kVK_Return, "\r")
                try expect(submitted == [rows], "Return must submit all pages once in display order")
                if (forward ? loaded.last : loaded.first) == end { break }
            }
            try expect((forward ? history.visibleEntries.last : history.visibleEntries.first) == end,
                       "Select All must allow scrolling to both ends")
        }
        print("PASS compact Shift selection restored across evicted anchors and Select All document order in both directions")
    }
}
