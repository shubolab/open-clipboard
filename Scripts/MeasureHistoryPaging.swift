import AppKit
@testable import ClipboardCore
@testable import OpenClipboard

/// Exercise the real picker without opening a database or observing a pasteboard.
/// Generate only the requested summaries so the fixture doesn't dominate the peak.
@main @MainActor
final class MeasureHistoryPaging {
    private struct Failure: Error, CustomStringConvertible {
        let description: String
    }

    private let style: HistoryPanelStyle
    private let total = 10_000
    private let maximumRows = HistoryPageWindow.capacity
    private let prefix = String(repeating: "w", count: 4_085)
    private let now = Date()
    private weak var observed: HistoryWindow?
    private var peakRows = 0
    private var requests = 0
    private var rowsRead = 0

    private init(style: HistoryPanelStyle) { self.style = style }

    static func main() {
        NSApplication.shared.setActivationPolicy(.prohibited)
        guard CommandLine.arguments.count == 2, let style = HistoryPanelStyle(rawValue: CommandLine.arguments[1]) else {
            print("Expected rich, compact or grid")
            exit(2)
        }
        do {
            try MeasureHistoryPaging(style: style).run()
            print("Completed paging checks")
        } catch {
            print("Failed", style.rawValue, error)
            exit(1)
        }
    }

    private func run() throws {
        let saved = try autoreleasepool { try browse(resuming: nil) }
        try checkRelease()
        _ = try autoreleasepool { try browse(resuming: saved) }
        try checkRelease()
        print(style.rawValue, "maximum loaded", peakRows, "of", total, "summaries")
    }

    private func report(_ phase: String, history: HistoryWindow? = nil) {
        var info = task_vm_info_data_t()
        var count = mach_msg_type_number_t(MemoryLayout.size(ofValue: info) / MemoryLayout<integer_t>.stride)
        let status = withUnsafeMutablePointer(to: &info) {
            $0.withMemoryRebound(to: integer_t.self, capacity: Int(count)) {
                task_info(mach_task_self_, task_flavor_t(TASK_VM_INFO), $0, &count)
            }
        }
        precondition(status == KERN_SUCCESS)
        let memory = String(format: "footprint %.2f MiB, peak %.2f MiB",
                            Double(info.phys_footprint) / 1_048_576, Double(info.ledger_phys_footprint_peak) / 1_048_576)
        let rows = history?.visibleEntries ?? []
        print(style.rawValue, phase, "loaded", rows.count, "IDs", rows.first?.id ?? 0, "through", rows.last?.id ?? 0, memory)
        fflush(stdout)
    }

    private func wait(_ reason: String, until ready: () -> Bool) throws {
        let end = Date().addingTimeInterval(3)
        while !ready() {
            guard Date() < end else { throw Failure(description: reason) }
            RunLoop.main.run(until: Date().addingTimeInterval(0.005))
        }
    }

    private func checkRelease() throws {
        RunLoop.main.run(until: Date().addingTimeInterval(0.3))
        try wait("History controller retained after dismissal") { observed == nil }
        report("closed")
    }

    private func fetch(offset: Int, limit: Int, fromEnd: Bool) -> [ClipSummary] {
        requests += 1
        let count = min(limit, max(0, total - offset))
        rowsRead += count
        return (0..<count).map { index in
            let id = fromEnd ? total - offset - index : offset + index + 1
            let text = prefix + " #\(id)"
            return ClipSummary(id: Int64(id), kind: .text, title: "Sample \(id)", hasCustomTitle: false, text: text,
                               sourceApp: nil, sourceBundleID: nil, createdAt: now.addingTimeInterval(-Double(id)),
                               isPinned: false, byteCount: text.utf8.count, isHiddenFromHistory: false)
        }
    }

    private func browse(resuming saved: HistoryPanelSnapshot?) throws -> HistoryPanelSnapshot {
        let history = HistoryWindow()
        observed = history
        guard let window = history.window, let root = window.contentView else { throw Failure(description: "Missing picker") }
        window.alphaValue = 0
        window.ignoresMouseEvents = true
        history.savedSize = { _ in NSSize(width: 360, height: 620) }
        var dismissed: HistoryPanelSnapshot?
        history.onDismiss = { dismissed = $0 }
        history.resolveStyle = { _ in self.style }
        history.onFilter = { _, _, offset, limit in self.fetch(offset: offset, limit: limit, fromEnd: false) }
        history.onEndingPage = { _, _, offset, limit in self.fetch(offset: offset, limit: limit, fromEnd: true) }
        history.onResolveEntry = { id in self.fetch(offset: Int(id) - 1, limit: 1, fromEnd: false).first }
        history.onMatchCount = { _, _, token, reply in
            if !token.isCancelled { reply(self.total) }
        }
        history.onSearch = { _, offset, limit, fromEnd, token, reply in
            DispatchQueue.main.async {
                if !token.isCancelled { reply(self.fetch(offset: offset, limit: limit, fromEnd: fromEnd)) }
            }
        }
        requests = 0
        rowsRead = 0
        history.present(anchor: .centered, lists: [], startIn: .all, resume: saved, loadsInitialPageAsynchronously: true)
        defer { if history.isPresented { history.dismiss() } }
        try wait("Missing initial page") { !history.visibleEntries.isEmpty }
        root.layoutSubtreeIfNeeded()
        func resultScroll(_ view: NSView) -> NSScrollView? {
            let isResults = style == .grid ? view is NSCollectionView : (view as? NSTableView)?.doubleAction != nil
            if isResults {
                return view.enclosingScrollView
            }
            for child in view.subviews {
                if let scroll = resultScroll(child) { return scroll }
            }
            return nil
        }
        guard let scroll = resultScroll(root), let document = scroll.documentView else {
            throw Failure(description: "Missing result scroll view")
        }
        func showsTotal(_ view: NSView) -> Bool {
            if let label = view as? NSTextField, label.stringValue == uiText("%lld items", Int64(total)),
               !label.isHiddenOrHasHiddenAncestor { return true }
            return view.subviews.contains(where: showsTotal)
        }
        func moveToEdge(forward: Bool, inset: CGFloat = 0) {
            root.layoutSubtreeIfNeeded()
            let bottom = max(0, document.bounds.maxY - scroll.contentView.bounds.height)
            scroll.contentView.scroll(to: NSPoint(x: 0, y: forward ? bottom - inset : inset))
            scroll.reflectScrolledClipView(scroll.contentView)
        }
        func verify(selected: Int64, anchor: HistoryPanelSnapshot? = nil) throws {
            root.layoutSubtreeIfNeeded()
            let rows = history.visibleEntries
            peakRows = max(peakRows, rows.count)
            guard let first = rows.first?.id, let last = rows.last?.id,
                  first >= 1, last <= Int64(total), rows.count <= maximumRows,
                  rows.enumerated().allSatisfy({ $0.element.id == first + Int64($0.offset) }) else {
                throw Failure(description: "Invalid or unbounded page of \(rows.count) rows")
            }
            guard let state = history.panelSnapshot(), state.selection == [selected], state.firstVisibleID != nil else {
                throw Failure(description: "Lost selection \(selected) or viewport near \(first)")
            }
            if let anchor, anchor.firstVisibleID != state.firstVisibleID || abs(anchor.visibleOffset - state.visibleOffset) > 1 {
                throw Failure(description: "Visible anchor moved from \(anchor.firstVisibleID ?? 0) to \(state.firstVisibleID ?? 0)")
            }
        }
        func traverse(forward: Bool, through target: Int) throws {
            func edge() -> Int64 {
                (forward ? history.visibleEntries.last : history.visibleEntries.first)?.id ?? 0
            }
            while forward ? edge() < Int64(target) : edge() > Int64(target) {
                try autoreleasepool {
                    let prior = edge()
                    moveToEdge(forward: forward, inset: 15)
                    guard let anchor = history.panelSnapshot() else { throw Failure(description: "No prefetch anchor") }
                    try wait("Stopped scrolling at \(prior) toward \(target)") { forward ? edge() > prior : edge() < prior }
                    try verify(selected: forward ? 1 : Int64(total), anchor: anchor)
                }
            }
        }
        func chooseEdge(forward: Bool) throws {
            moveToEdge(forward: forward)
            let row = forward ? history.visibleEntries.count - 1 : 0
            guard history.selectContextTarget(at: row) else { throw Failure(description: "Cannot select boundary row") }
            try verify(selected: forward ? Int64(total) : 1)
            try wait("Footer lost the full history count") { showsTotal(root) }
        }

        if let saved {
            print(style.rawValue, "restore read", rowsRead, "rows in", requests, "requests")
            // Each fetch can include an overlap and a lookahead besides the loaded rows.
            guard rowsRead <= maximumRows + 2 * requests else {
                throw Failure(description: "Restore read an oversized range")
            }
            try verify(selected: Int64(total), anchor: saved)
            report("restored middle", history: history)
            try traverse(forward: false, through: 1)
            try chooseEdge(forward: false)
            report("back at start", history: history)
        } else {
            try verify(selected: 1)
            try wait("Missing full history count") { showsTotal(root) }
            report("initial", history: history)
            try traverse(forward: true, through: total / 2)
            report("middle", history: history)
            try traverse(forward: true, through: total)
            try chooseEdge(forward: true)
            report("end", history: history)
            try traverse(forward: false, through: total / 2)
        }
        history.dismiss()
        guard let dismissed else { throw Failure(description: "No saved state on dismissal") }
        return dismissed
    }
}
