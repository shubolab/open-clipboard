import AppKit
import Carbon
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkInitialMenuBarPlacement() async throws {
        // On an external display the desktop origin can be negative. Match the
        // leading edge when possible and move left only as far as necessary.
        let display = NSRect(x: -1672, y: 8, width: 1664, height: 1034)
        let desired = NSSize(width: 360, height: 840)
        for (left, expectedLeft) in [(-641, -641), (-369, -369), (-367, -368), (-34, -368)] {
            let button = NSRect(x: left, y: 1050, width: 24, height: 24)
            let panel = HistoryPanelPlacement.frame(in: display, desired: desired, minimum: .zero,
                                                     anchor: .menuBar(button))
            try expect(panel.minX == CGFloat(expectedLeft) && display.contains(panel)
                       && panel.maxY == display.maxY - 4 && panel.size == desired,
                       "Menu bar alignment and right edge on a secondary display")
        }
        let history = HistoryWindow()
        guard let window = history.window,
              let screen = NSScreen.screens.first(where: { $0.frame.contains(NSEvent.mouseLocation) }) ?? NSScreen.main
        else { throw Failure(message: "Missing panel or display") }
        window.ignoresMouseEvents = true
        window.alphaValue = 0
        defer { history.dismiss() }

        let area = screen.visibleFrame.insetBy(dx: 8, dy: 8)
        let icon = NSRect(x: area.midX - 11, y: screen.frame.maxY - 22, width: 22, height: 22)
        let transient = icon.offsetBy(dx: -area.width / 4, dy: 0)
        let invalid = icon.offsetBy(dx: 0, dy: -screen.frame.height / 2)
        let size = HistoryPanelPlacement.panelDefaultSize(visibleHeight: screen.visibleFrame.height)
        let expected = HistoryPanelPlacement.frame(in: area, desired: size, minimum: window.minSize, anchor: .menuBar(icon))
        try expect(size.width == 324 && size.height == (screen.visibleFrame.height * 0.8).rounded(),
                   "Use a narrow picker on new displays")
        let lower = NSRect(x: 0, y: -900, width: 1440, height: 900)
        let negative = NSRect(x: 800, y: -24, width: 22, height: 22)
        try expect(HistoryPanelPlacement.containsMenuBarButton(negative, screen: lower, menuBarHeight: 24)
                   && !HistoryPanelPlacement.containsMenuBarButton(negative, screen: lower.offsetBy(dx: 0, dy: 900),
                                                                 menuBarHeight: 24),
                   "An offscreen status frame must be checked against the window's own display")
        var reads = 0
        var positions = [NSRect]()
        let anchor = HistoryPanelAnchor.menuBar(invalid, whileStarting: { [weak window] in
            reads += 1
            if let window { positions.append(window.frame) }
            switch reads {
            case 1: return transient
            case 2: return nil
            case 3: return invalid
            default: return icon
            }
        })
        history.present(anchor: anchor, lists: [])
        let initial = window.frame
        for _ in 0..<100 {
            if reads >= 5 { break }
            try await Task.sleep(for: .milliseconds(15))
        }
        try expect(reads == 5 && positions.allSatisfy { $0 == initial } && initial != expected,
                   "A transient on-screen location must not move the panel")
        try expect(abs(window.frame.midX - expected.midX) <= 1 && abs(window.frame.maxY - expected.maxY) <= 1,
                   "The first panel follows the stable status item")

        history.present(anchor: anchor, lists: [])
        window.setFrameOrigin(window.frame.offsetBy(dx: -24, dy: 0).origin)
        let moved = window.frame
        try await Task.sleep(for: .milliseconds(235))
        try expect(reads == 5 && window.frame == moved && moved != initial, "Respect a user move during launch")
        history.present(anchor: anchor, lists: [])
        history.dismiss()
        history.present(anchor: .centered, lists: [])
        let centered = window.frame
        try await Task.sleep(for: .milliseconds(235))
        try expect(reads == 5 && window.frame == centered, "A stale launch placement must not move a reopened panel")
        history.present(anchor: anchor, lists: [], waitsForOpeningCapture: true)
        let field = window.firstResponder as? NSTextView
        field?.string = "bookmark"
        let pointer = HistoryPanelAnchor.pointer(NSPoint(x: area.minX + 70, y: area.maxY - 110))
        let target = HistoryPanelPlacement.frame(in: area, desired: size, minimum: window.minSize, anchor: pointer)
        history.reveal(at: pointer)
        try await Task.sleep(for: .milliseconds(235))
        try expect(reads == 5 && abs(window.frame.midX - target.midX) <= 1 && abs(window.frame.maxY - target.maxY) <= 1
                   && history.isWaitingForOpeningCapture && field?.string == "bookmark" && window.firstResponder === field,
                   "An explicit pointer shortcut supersedes pending menu alignment without losing search or capture")
        history.reveal()
        try expect(abs(window.frame.midX - target.midX) <= 1, "A simple reveal preserves the requested location")
        var samples = 0
        let late = HistoryPanelAnchor.menuBar(invalid, whileStarting: {
            samples += 1
            return samples <= 3 ? transient : icon
        })
        history.present(anchor: late, lists: [])
        for _ in 0..<100 where samples < 5 { try await Task.sleep(for: .milliseconds(15)) }
        try expect(samples >= 5 && abs(window.frame.midX - expected.midX) <= 1,
                   "A plausible placeholder can persist for three samples before the final slot appears")
        history.present(anchor: late, lists: [])
        let clicked = window.frame
        let down = NSEvent.mouseEvent(with: .leftMouseDown, location: .zero, modifierFlags: [], timestamp: 0,
            windowNumber: window.windowNumber, context: nil, eventNumber: 0, clickCount: 1, pressure: 1)!
        _ = history.handlePanelEvent(down)
        try await Task.sleep(for: .milliseconds(230))
        try expect(window.frame == clicked, "An initial click stops alignment before the candidate can move")
        for type in [NSEvent.EventType.rightMouseDown, .otherMouseDown] {
            history.present(anchor: late, lists: [])
            let before = window.frame
            guard let click = NSEvent.mouseEvent(with: type, location: .zero, modifierFlags: [], timestamp: 0,
                windowNumber: window.windowNumber, context: nil, eventNumber: 0, clickCount: 1, pressure: 1)
            else { throw Failure(message: "Missing mouse event") }
            try expect(history.handlePanelEvent(click) === click, "Keep secondary button delivery intact")
            try await Task.sleep(for: .milliseconds(210))
            try expect(window.frame == before, "Stop menu bar tracking on any mouse button")
        }
        history.dismiss()
        // A tiny nonzero opacity exercises the actual first paint policy
        // without presenting visible clipboard contents during a test run.
        window.alphaValue = 0.005
        let originalOpacity = window.alphaValue
        var earlyFrames = 0
        var earlyPaint = false
        let unresolved = HistoryPanelAnchor.menuBar(nil, whileStarting: { [weak window] in
            earlyFrames += 1
            if window?.alphaValue != 0 { earlyPaint = true }
            return earlyFrames <= 3 ? transient : icon
        })
        var saved: [HistoryPanelLocation] = []
        history.onSaveLocation = { saved.append($0) }
        history.present(anchor: unresolved, lists: [], waitsForOpeningCapture: true)
        guard let edit = window.firstResponder as? NSTextView else { throw Failure(message: "No opening editor") }
        edit.string = "输入"
        history.savePanelLocation()
        try expect(saved.isEmpty && window.isVisible && window.isKeyWindow && window.alphaValue == 0,
                   "Accept keys while keeping a provisional frame offscreen and unsaved")
        for _ in 0..<80 where window.alphaValue == 0 { try await Task.sleep(for: .milliseconds(10)) }
        try expect(!earlyPaint && earlyFrames >= 5 && window.alphaValue == originalOpacity &&
                   abs(window.frame.minX - expected.minX) <= 1 && window.firstResponder === edit && edit.string == "输入",
                   "First exposed frame must use the stable icon and keep the same editor")
        history.dismiss()
        // Background scheduling may coalesce timers. Model a late status item
        // by elapsed time, independently of the number of callbacks delivered.
        var availableAt: ContinuousClock.Instant?
        var confirmedReads = 0
        var showedFallback = false
        history.present(anchor: .menuBar(nil, whileStarting: { [weak window] in
            if window?.alphaValue != 0 { showedFallback = true }
            guard let availableAt, ContinuousClock.now >= availableAt else { return nil }
            confirmedReads += 1
            return icon
        }), lists: [])
        availableAt = .now + .milliseconds(210)
        for _ in 0..<70 where window.alphaValue == 0 { try await Task.sleep(for: .milliseconds(10)) }
        try expect(!showedFallback && confirmedReads >= 2 && window.alphaValue == originalOpacity &&
                   abs(window.frame.minX - expected.minX) <= 1,
                   "A delayed status window should not flash the top-right fallback first")
        history.dismiss()
        // Simulate the first AppKit layout occupying the entire timeout.
        // The first read can still see the offscreen status window.
        var busyReads = 0
        history.present(anchor: .menuBar(nil, whileStarting: {
            busyReads += 1
            if busyReads == 1 {
                Thread.sleep(forTimeInterval: 0.42)
                return nil
            }
            return icon
        }), lists: [])
        for _ in 0..<80 where window.alphaValue == 0 { try await Task.sleep(for: .milliseconds(10)) }
        try expect(busyReads >= 4 && window.alphaValue == originalOpacity && abs(window.frame.minX - expected.minX) <= 1,
                   "An overrun on the first read must not force fallback before the status item can move")
        history.dismiss()
        var lateSlot: NSRect?
        let absent = HistoryPanelAnchor.menuBar(nil, whileStarting: { lateSlot })
        history.present(anchor: absent, lists: [])
        try expect(window.alphaValue == 0, "Wait for the status item even if it has no window yet")
        history.dismiss()
        try expect(!window.isVisible && window.alphaValue == originalOpacity, "An early dismissal restores opacity")
        history.present(anchor: absent, lists: [])
        history.reveal(at: pointer)
        try expect(window.alphaValue == originalOpacity && abs(window.frame.midX - target.midX) <= 1,
                   "Changing anchors restores the first paint immediately")
        history.dismiss()
        history.present(anchor: absent, lists: [])
        let fallback = window.frame
        for _ in 0..<70 where window.alphaValue == 0 { try await Task.sleep(for: .milliseconds(10)) }
        try expect(window.frame == fallback && window.alphaValue == originalOpacity && window.isKeyWindow,
                   "A missing icon must not strand an invisible picker")
        lateSlot = icon
        try await Task.sleep(for: .milliseconds(210))
        try expect(window.frame == fallback, "A late menu slot must not move an already-exposed fallback")
        print("PASS delayed menu slot before first paint and stationary fallback after timeout")
        history.dismiss()
        history.present(anchor: .menuBar(icon), lists: [])
        try expect(window.alphaValue == originalOpacity && abs(window.frame.midX - expected.midX) <= 1,
                   "Normal invocations use an available status item immediately")
        print("PASS startup first paint, bounded fallback, typed search, secondary clicks and opacity restoration")
        print("PASS status item startup placement, transient frames, user moves and dismissal")
    }

    static func checkPanelGeometry(rows: [ClipSummary]) throws {
        let history = HistoryWindow()
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        guard let window = history.window, let root = window.contentView,
              let table = descendants(root).compactMap({ $0 as? NSTableView }).first(where: { $0.doubleAction != nil }),
              let grid = descendants(root).compactMap({ $0 as? NSCollectionView }).first,
              let listScroll = table.enclosingScrollView, let gridScroll = grid.enclosingScrollView
        else { throw Failure(message: "Missing history views") }
        window.ignoresMouseEvents = true
        window.alphaValue = 0
        window.setContentSize(NSSize(width: 360, height: 840))
        history.onFilter = { _, text, _, _ in Array(rows.prefix(text.isEmpty ? 40 : 2)) }
        history.navigate(.all)
        window.orderBack(nil)
        defer { window.orderOut(nil) }

        for layout in HistoryPanelStyle.allCases {
            history.resolveStyle = { _ in layout }
            let isGrid = layout == .grid
            let scroll = isGrid ? gridScroll : listScroll
            for query in ["", "few", ""] {
                history.navigate(.all, search: query)
                root.layoutSubtreeIfNeeded()
                try expect(!scroll.isHidden && history.visibleEntries.count == (query.isEmpty ? 40 : 2),
                           "Panel changes between long and short results")
                for style in [NSScroller.Style.legacy, .overlay, .legacy] {
                    scroll.scrollerStyle = style
                    scroll.tile()
                    root.layoutSubtreeIfNeeded()
                    let first: NSView
                    if isGrid {
                        guard let item = grid.item(at: IndexPath(item: 0, section: 0)),
                              let second = grid.item(at: IndexPath(item: 1, section: 0)) else {
                            throw Failure(message: "Missing first two grid items")
                        }
                        first = item.view
                        let left = first.convert(first.bounds, to: scroll)
                        let right = second.view.convert(second.view.bounds, to: scroll)
                        try expect(left.minY == right.minY && left.width == 160 && right.width == 160
                                   && right.minX - left.maxX == 10 && scroll.bounds.maxX - right.maxX == 15,
                                   "Grid should keep two columns and a 10-point gap: \(left), \(right)")
                    } else {
                        guard let row = table.view(atColumn: 0, row: 0, makeIfNecessary: true) as? HistoryCell,
                              let card = row.subviews.first else { throw Failure(message: "Missing first list card") }
                        row.layoutSubtreeIfNeeded()
                        first = card
                        try expect(card.bounds.size == NSSize(width: 330, height: 80),
                                   "List card width changed with scroller visibility: \(card.frame)")
                    }
                    let rect = first.convert(first.bounds, to: scroll)
                    try expect(rect.minX == 15 && scroll.contentView.frame.contains(rect),
                               "Card fits beside the scroller: \(rect) in \(scroll.contentView.frame)")
                    try expect(history.previewRect(for: rows[0].id) == first.convert(first.bounds, to: root),
                               "Preview follows the card after a scrollbar or search change")
                }
            }
        }
        print("PASS panel margins, preview anchors and grid spacing with legacy and overlay scrollers")
        try checkLiveResize(history, rows: rows, table: table, grid: grid)
        try checkSidebarReturnToPanel(rows: rows)
        try checkSuspendedHistory(rows: rows)
    }

    private static func checkSuspendedHistory(rows: [ClipSummary]) throws {
        for style in HistoryPanelStyle.allCases {
            let history = HistoryWindow(mode: .standalone)
            defer { history.dismiss() }
            let window = history.window!
            window.alphaValue = 0
            window.ignoresMouseEvents = true
            var suspensions = 0
            var directReads = 0
            history.onSuspendHistory = { suspensions += 1 }
            history.resolveStyle = { _ in style }
            history.onFilter = { _, _, _, _ in directReads += 1; return Array(rows[8..<48]) }
            history.navigate(.all, search: "Fixture")
            window.orderBack(nil)
            window.contentView?.layoutSubtreeIfNeeded()
            try expect(history.selectContextTarget(at: 2), "Select the third result before hiding")
            let selected = history.selectedEntries()
            // Hold a detached cell as AppKit's reuse pool does. Releasing
            // only the application cache or visible views would miss it.
            let table = NSTableView()
            guard let recycled = history.tableView(table, viewFor: nil, row: 0) as? HistoryCell else {
                throw Failure(message: "Missing detached history cell")
            }
            let sample = NSImage(size: NSSize(width: 100, height: 100))
            recycled.update(rows[8], rich: true, thumbnail: sample)
            guard let artwork = recycled.subviews.first?.subviews.compactMap({ $0 as? NSImageView })
                .first(where: { $0.image === sample }) else { throw Failure(message: "Missing detached thumbnail") }
            var reads = [(limit: Int, token: HistorySearchCancellation, reply: ([ClipSummary]?) -> Void)]()
            history.onSearch = { _, _, limit, _, token, reply in reads.append((limit, token, reply)) }
            try expect(history.hideStandaloneIfVisible() && history.isPresented && history.isHistorySuspended
                       && history.visibleEntries.isEmpty && history.quickPasteQuery?.text == "Fixture"
                       && history.panelSnapshot()?.selection == selected.map(\.id),
                       "A hidden window keeps its query and selection without retaining the page")
            try withExtendedLifetime(recycled) {
                try expect(artwork.image == nil, "Suspending also releases offscreen recycled thumbnails")
            }
            for _ in 0..<3 { history.didCapture(1, hasPendingWrites: false) }
            history.refresh()
            try expect(reads.isEmpty && directReads == 1 && suspensions == 1,
                       "Hidden captures and metadata changes must not read pages")
            history.reveal()
            guard let first = reads.first else { throw Failure(message: "No request after revealing history") }
            try expect(reads.count == 1 && !history.isHistorySuspended, "Schedule one deferred read")
            let mini = Notification(name: NSWindow.didMiniaturizeNotification, object: window)
            history.windowDidMiniaturize(mini)
            history.windowDidMiniaturize(mini)
            first.reply(Array(rows[5..<48]))
            history.didCapture(2, hasPendingWrites: false)
            try expect(suspensions == 2 && first.token.isCancelled && reads.count == 1 && history.visibleEntries.isEmpty,
                       "Minimizing cancels a pending reveal and drops late replies")
            history.windowDidDeminiaturize(Notification(name: NSWindow.didDeminiaturizeNotification, object: window))
            try expect(reads.count == 2 && reads.last?.limit == first.limit + 2,
                       "A Dock restore includes copies made during both suspension intervals")
            reads.last?.reply(Array(rows[3..<48]))
            try expect(history.visibleEntries.first == rows[3] && history.selectedEntries() == selected,
                       "Restore the selected clip by identity across hidden insertions")

            try expect(history.hideStandaloneIfVisible(), "Hide again before a pending copy")
            history.didCapture(2, hasPendingWrites: false)
            guard let saved = history.panelSnapshot() else { throw Failure(message: "Missing hidden viewport") }
            history.present(anchor: .centered, lists: [], resume: saved, waitsForOpeningCapture: true,
                            loadsInitialPageAsynchronously: true)
            try expect(reads.count == 2 && history.isWaitingForOpeningCapture, "Wait for the current copy")
            history.finishOpeningCapture(newCaptures: 1, resetsHistory: false, canPaste: false)
            try expect(reads.count == 3 && reads.last?.limit == saved.readRange(adding: 3).count + 1,
                       "The pending copy must augment the two copies already made while hidden")
            reads.last?.reply(Array(rows[..<48]))
            try expect(history.selectedEntries() == selected && history.quickPasteQuery?.text == "Fixture",
                       "The pending-copy path restores the same filtered selection")
        }
        print("PASS suspended standalone pages, deferred reads, late replies, capture offsets and quick paste query")
    }

    private static func checkLiveResize(_ history: HistoryWindow, rows: [ClipSummary],
                                        table: NSTableView, grid: NSCollectionView) throws {
        let window = history.window!
        let root = window.contentView!
        let tools = history.historyToolsMenu()
        let index = tools.indexOfItem(withTitle: uiText("Show Collections Sidebar"))
        try expect(index >= 0, "Missing sidebar toggle")
        tools.performActionForItem(at: index)
        var reads = 0
        history.onFilter = { _, _, offset, limit in
            reads += 1
            return Array(rows.dropFirst(offset).prefix(limit))
        }
        func resize(_ width: CGFloat, _ height: CGFloat = 520) {
            window.setContentSize(NSSize(width: width, height: height))
            history.windowDidResize(Notification(name: NSWindow.didResizeNotification, object: window))
            root.layoutSubtreeIfNeeded()
        }
        let start = Notification(name: NSWindow.willStartLiveResizeNotification, object: window)
        let end = Notification(name: NSWindow.didEndLiveResizeNotification, object: window)
        for layout in HistoryPanelStyle.allCases {
            history.resolveStyle = { _ in layout }
            history.hidesStatusBar = layout == .compact
            history.navigate(.all)
            resize(400)
            let scroll = (layout == .grid ? grid.enclosingScrollView : table.enclosingScrollView)!
            func frame(_ row: Int) -> NSRect {
                if layout != .grid { return table.rect(ofRow: row) }
                return grid.layoutAttributesForItem(at: IndexPath(item: row, section: 0))?.frame ?? .zero
            }
            let clip = scroll.contentView
            // 400 and 404 points straddle the one/two-column threshold
            // with the 143-point sidebar. Start partway through an odd row.
            clip.scroll(to: NSPoint(x: 0, y: frame(19).minY + 11))
            scroll.reflectScrolledClipView(clip)
            let count = reads
            history.windowWillStartLiveResize(start)
            for width: CGFloat in [404, 490, 400, 404] {
                resize(width)
                let first = layout == .grid && width >= 403 ? 18 : 19
                let snapshot = history.panelSnapshot()
                try expect(snapshot?.firstVisibleID == rows[first].id && abs((snapshot?.visibleOffset ?? 0) - 11) <= 1,
                           "Keep the same clipped card through a resize in \(layout) at \(width)")
            }
            history.windowDidEndLiveResize(end)
            try expect(history.selectedEntries() == [rows[0]], "Offscreen selection survives resizing")
            try expect(history.selectContextTarget(at: 21) && frame(21).intersects(clip.bounds),
                       "Missing visible selection before narrowing")
            history.windowWillStartLiveResize(start)
            resize(400, 300)
            history.windowDidEndLiveResize(end)
            try expect(history.selectedEntries() == [rows[21]] && frame(21).intersection(clip.bounds).height >= 75,
                       "Keep the visible selection when the window shrinks in \(layout)")
            try expect(reads == count, "Resizing should not reload history in \(layout)")
        }
        print("PASS live resize anchors, visible and offscreen selections, grid reflow and hidden footer")
    }

    private static func checkSidebarReturnToPanel(rows: [ClipSummary]) throws {
        let history = HistoryWindow(mode: .standalone)
        defer { history.dismiss() }
        let window = history.window!
        window.alphaValue = 0
        window.ignoresMouseEvents = true
        history.onFilter = { _, _, _, _ in Array(rows.prefix(4)) }
        history.navigate(.all, search: "Fixture")
        window.orderBack(nil)
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        let views = descendants(window.contentView!)
        guard let sidebar = views.compactMap({ $0 as? HistoryCollectionStrip }).first?.sidebar,
              let search = views.compactMap({ $0 as? NSSearchField }).first,
              window.makeFirstResponder(sidebar), window.firstResponder === sidebar else {
            throw Failure(message: "Cannot focus standalone sidebar")
        }
        history.savedSize = { [weak history] _ in
            history?.window?.ignoresMouseEvents = true
            history?.window?.alphaValue = 0
            return NSSize(width: 360, height: 520)
        }
        try expect(history.switchMode(to: .panel, anchor: .centered), "Cannot return to floating history")
        let panel = history.window!
        try expect(sidebar.isHiddenOrHasHiddenAncestor && search.stringValue == "Fixture" &&
                   (panel.firstResponder === search || (search.currentEditor() != nil && panel.firstResponder === search.currentEditor())),
                   "Return to a visible search field when the sidebar disappears")
        let down = NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: [], timestamp: 0,
            windowNumber: panel.windowNumber, context: nil, characters: "\u{f701}", charactersIgnoringModifiers: "\u{f701}",
            isARepeat: false, keyCode: UInt16(kVK_DownArrow))!
        try expect(history.handleKey(down) == nil && history.selectedEntries() == [rows[1]] && history.filter == .all,
                   "Down moves a candidate instead of changing a hidden collection")
        print("PASS standalone sidebar focus returns to panel search and candidate navigation")
    }
}
