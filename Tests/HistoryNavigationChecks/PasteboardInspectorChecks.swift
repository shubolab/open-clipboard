import AppKit
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkPasteboardInspector() throws {
        let board = NSPasteboard.withUniqueName()
        let drop = NSPasteboard.withUniqueName()
        defer {
            board.releaseGlobally()
            drop.releaseGlobally()
        }

        let type = NSPasteboard.PasteboardType("dev.openclipboard.tests.promised-data")
        let provider = InspectorDataProvider()
        let item = NSPasteboardItem()
        try expect(item.setDataProvider(provider, forTypes: [type]), "Install a delayed representation")
        board.clearContents()
        try expect(board.writeObjects([item]), "Write a private pasteboard fixture")
        let inspector = PasteboardInspector.controller(for: board, autosaveName: nil)
        defer { inspector.close() }
        guard let window = inspector.window, let root = window.contentView,
              let formats = inspector.table.enclosingScrollView, let detail = inspector.details.enclosingScrollView else {
            try expect(false, "The viewer needs a window, a format table and a detail pane")
            return
        }
        try expect(!window.isVisible && window.sheetParent == nil && !(window is NSPanel)
                   && window.styleMask.contains([.closable, .miniaturizable, .resizable]),
                   "The viewer is a separate resizable window")
        try expect(window.frameAutosaveName.isEmpty, "Offscreen checks must not save window preferences")
        root.layoutSubtreeIfNeeded()
        try expect(root.bounds.size == NSSize(width: 1200, height: 720), "Initial viewer content size")
        let oldHeight = formats.frame.height
        let oldWidth = detail.frame.width
        window.setContentSize(NSSize(width: 640, height: 420))
        root.layoutSubtreeIfNeeded()
        try expect(formats.frame.height > 0 && formats.frame.height < oldHeight
                   && detail.frame.width < oldWidth && detail.frame.height > 0,
                   "Both panes fit after resizing the viewer")
        try expect(inspector.table.numberOfRows == 1 && inspector.table.selectedRow == 0
                   && inspector.details.string.isEmpty && !provider.wasRead,
                   "Listing and selecting formats must not read their payloads")
        inspector.inspectSelected()
        try expect(provider.wasRead && inspector.details.string.contains(type.rawValue),
                   "Inspect reads the requested representation")

        drop.setString("Dropped sample", forType: .string)
        try expect(formats.registeredDraggedTypes.contains(.string) && inspector.showDrop(drop),
                   "The format table accepts a separate dropped source")
        inspector.inspectSelected()
        try expect(inspector.details.string.contains("Dropped sample"), "Inspect the dropped source")
        try expect(PasteboardInspector.controller(for: board, autosaveName: nil) === inspector
                   && inspector.details.string.contains("Dropped sample"), "Reopening preserves the current inspection")
        drop.clearContents()
        inspector.inspectSelected()
        try expect(!inspector.details.string.contains("Dropped sample"), "Discard stale dropped data")
        inspector.showClipboard()
        board.clearContents()
        board.setString("Replacement sample", forType: .string)
        inspector.inspectSelected()
        try expect(!inspector.details.string.contains("Replacement sample"), "A source change requires a fresh selection")
        inspector.inspectSelected()
        try expect(inspector.details.string.contains("Replacement sample"), "Refresh reads only after confirmation")
        window.close()
        let reopened = PasteboardInspector.controller(for: board, autosaveName: nil)
        defer { reopened.close() }
        try expect(reopened !== inspector && reopened.details.string.isEmpty, "Closing releases the active inspection")
        print("PASS standalone pasteboard viewer, lazy reads, resizing, drops, reuse and close")
    }
}

private final class InspectorDataProvider: NSObject, NSPasteboardItemDataProvider {
    private let lock = NSLock()
    private var requested = false
    var wasRead: Bool { lock.withLock { requested } }

    func pasteboard(_ pasteboard: NSPasteboard?, item: NSPasteboardItem, provideDataForType type: NSPasteboard.PasteboardType) {
        lock.withLock { requested = true }
        item.setData(Data([0x01, 0x02]), forType: type)
    }
}
