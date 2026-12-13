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
        try expect(formats.convert(formats.bounds, to: root).maxX < detail.convert(detail.bounds, to: root).minX
                   && inspector.showsInfo, "The format list and preview sit side by side, with details on wide windows")
        let withInfo = detail.frame.width
        inspector.toggleInfo()
        root.layoutSubtreeIfNeeded()
        try expect(!inspector.showsInfo && detail.frame.width > withInfo, "Collapsing details gives the preview more room")
        inspector.toggleInfo()
        root.layoutSubtreeIfNeeded()
        let oldHeight = formats.frame.height
        let oldWidth = detail.frame.width
        window.setContentSize(NSSize(width: 640, height: 420))
        root.layoutSubtreeIfNeeded()
        try expect(root.bounds.width == 640 && !inspector.showsInfo && formats.frame.height > 0 && formats.frame.height < oldHeight
                   && detail.frame.width < oldWidth && detail.frame.height > 0,
                   "Both panes fit after resizing the viewer")
        try expect(inspector.table.numberOfRows == 1 && inspector.table.selectedRow == 0
                   && inspector.details.string.isEmpty && !provider.wasRead,
                   "Listing and selecting formats must not read their payloads")
        inspector.inspectSelected()
        try expect(provider.wasRead && inspector.details.string.contains(type.rawValue),
                   "Inspect reads the requested representation")

        try expect(inspector.details.string.contains("0000  01 02"), "Show bytes for custom binary types")
        inspector.showDroppedItems()
        try expect(inspector.table.numberOfRows == 0 && inspector.preview == nil, "Do not inspect the general board in drag mode")
        drop.setString("Dropped sample", forType: .string)
        try expect(formats.registeredDraggedTypes.contains(.string) && inspector.showDrop(drop),
                   "The format table accepts a separate dropped source")
        inspector.inspectSelected()
        try expect(inspector.details.string.contains("Dropped sample"), "Inspect the dropped source")
        try expect(PasteboardInspector.controller(for: board, autosaveName: nil) === inspector
                   && inspector.details.string.contains("Dropped sample"), "Reopening preserves the current inspection")
        inspector.showClipboard()
        inspector.showDroppedItems()
        try expect(inspector.details.string.isEmpty, "Switch sources without reading a payload")
        inspector.inspectSelected()
        try expect(inspector.details.string.contains("Dropped sample"), "Return to a valid dropped source")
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
        try checkInspectorPreview(inspector, root: root, board: board, drop: drop)
        window.close()
        let reopened = PasteboardInspector.controller(for: board, autosaveName: nil)
        defer { reopened.close() }
        try expect(reopened !== inspector && reopened.details.string.isEmpty, "Closing releases the active inspection")
        print("PASS standalone pasteboard viewer, lazy reads, resizing, drops, reuse and close")
    }

    private static func checkInspectorPreview(_ inspector: PasteboardInspector, root: NSView,
                                              board: NSPasteboard, drop: NSPasteboard) throws {
        let plist = try PropertyListSerialization.data(fromPropertyList: ["title": "星光", "pinned": true,
            "tags": ["work", "personal"], "bytes": Data([0x01, 0x02])] as [String: Any], format: .binary, options: 0)
        let type = NSPasteboard.PasteboardType("com.apple.property-list")
        let count = board.changeCount
        drop.setData(plist, forType: type)
        try expect(inspector.showDrop(drop), "Accept a binary plist")
        inspector.inspectSelected()
        let text = inspector.preview?.decoded ?? ""
        try expect(text.contains("星光") && text.contains("true") && text.contains("work")
                   && inspector.details.string.contains(text) && board.changeCount == count,
                   "Decode a nested property list without writing anything to the clipboard")
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        let buttons = descendants(root).compactMap { $0 as? NSButton }
        let raw = buttons.first { $0.toolTip == settingsText("Raw Bytes") }
        raw?.performClick(nil)
        try expect(inspector.details.string.contains("62 70 6C 69 73 74") && inspector.details.string.contains("bplist00"),
                   "Switch to the raw representation of a decoded value")
        raw?.performClick(nil)
        inspector.copyPreview()
        try expect(board.string(forType: .string) == text, "Copy only the rendered content into the injected board")
        inspector.showClipboard()
        drop.clearContents()
        drop.setString("new drag", forType: .string)
        inspector.showDroppedItems()
        inspector.inspectSelected()
        try expect(inspector.table.numberOfRows == 0 && inspector.preview == nil && !inspector.details.string.contains("new drag"),
                   "Switching sources cannot silently inspect a different drag")

        let rawData = Data(repeating: 0x41, count: 4_096) + Data([0xFE])
        let binary = InspectorPreview(data: rawData, type: .png)
        try expect(binary.decoded == nil && binary.raw.contains("0FF8  41") && !binary.raw.contains("1000  FE")
                   && binary.raw.contains(settingsText("Showing %lld of %lld bytes.", Int64(4096), Int64(4097))),
                   "Bound the hex dump and report the full length")
        let unicode = InspectorPreview(data: Data([0xFE, 0xFF, 0x4E, 0x2D]), type: .string)
        try expect(unicode.decoded == "中", "Respect big endian UTF-16 byte order marks")
        let utf8 = Data(repeating: 65, count: 47_999) + Data("😀 after".utf8)
        let limited = InspectorPreview(data: utf8, type: .string).decoded ?? ""
        try expect(!limited.contains("�") && !limited.contains("after") && limited.hasSuffix(settingsText("[Preview truncated]")),
                   "Truncate long previews at a scalar boundary")
        let malformed = InspectorPreview(data: Data("bplist00".utf8), type: type)
        let oversized = InspectorPreview(data: plist + Data(repeating: 0, count: 262_144), type: type)
        try expect(malformed.decoded == nil && oversized.decoded == nil, "Malformed and oversized binary plists stay raw")
        let many = try PropertyListSerialization.data(fromPropertyList: Array(repeating: "x", count: 3_000), format: .binary, options: 0)
        try expect(InspectorPreview(data: many, type: type).decoded?.hasSuffix(settingsText("[Preview truncated]")) == true,
                   "Limit repeated values while traversing binary property lists")
        print("PASS clipboard viewer source switching, copy, Unicode, property lists and bounded hex dumps")
    }
}

final class InspectorDataProvider: NSObject, NSPasteboardItemDataProvider {
    private let lock = NSLock()
    private var requested = false
    var wasRead: Bool { lock.withLock { requested } }

    func pasteboard(_ pasteboard: NSPasteboard?, item: NSPasteboardItem, provideDataForType type: NSPasteboard.PasteboardType) {
        lock.withLock { requested = true }
        item.setData(Data([0x01, 0x02]), forType: type)
    }
}
