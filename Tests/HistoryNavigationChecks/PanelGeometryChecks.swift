import AppKit
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkInitialMenuBarPlacement() async throws {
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
    }
}
