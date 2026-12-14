import AppKit
import Carbon
import PDFKit
@testable import OpenClipboard

@MainActor
private final class InspectorDrag: NSObject, NSDraggingInfo {
    let draggingPasteboard: NSPasteboard
    var draggingSourceOperationMask: NSDragOperation = .copy
    var draggingDestinationWindow: NSWindow? { nil }
    var draggingLocation: NSPoint { .zero }
    var draggedImageLocation: NSPoint { .zero }
    nonisolated var draggedImage: NSImage? { nil }
    var draggingSource: Any? { self }
    var draggingSequenceNumber: Int { 1 }
    var draggingFormation: NSDraggingFormation = .default
    var animatesToDestination = false
    var numberOfValidItemsForDrop = 1
    var springLoadingHighlight: NSSpringLoadingHighlight { .none }

    init(_ board: NSPasteboard) { draggingPasteboard = board }
    func slideDraggedImage(to screenPoint: NSPoint) {}
    nonisolated override func namesOfPromisedFilesDropped(atDestination dropDestination: URL) -> [String]? { nil }
    func resetSpringLoading() {}
    func enumerateDraggingItems(options: NSDraggingItemEnumerationOptions, for view: NSView?,
                                classes: [AnyClass], searchOptions: [NSPasteboard.ReadingOptionKey: Any],
                                using block: (NSDraggingItem, Int, UnsafeMutablePointer<ObjCBool>) -> Void) {}
}

extension HistoryNavigationChecks {
    static func checkPasteboardInspector() async throws {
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
        drop.clearContents()
        try expect(drop.writeObjects([item]), "Write a private pasteboard fixture")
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
        try checkInspectorPrompts(inspector, root: root, board: board, drop: drop, formats: formats)
        try expect(inspector.table.numberOfRows == 1 && inspector.table.selectedRow == 0
                   && inspector.details.string.isEmpty && !provider.wasRead,
                   "Listing and selecting formats must not read their payloads")
        inspector.inspectSelected()
        await inspector.inspection?.value
        try expect(provider.wasRead && provider.onMainThread && inspector.details.string.contains(type.rawValue),
                   "Inspect reads the requested representation")

        try expect(inspector.details.string.contains("0000  01 02"), "Show bytes for custom binary types")
        drop.clearContents()
        inspector.showDroppedItems()
        try expect(inspector.table.numberOfRows == 0 && inspector.preview == nil, "Do not inspect the general board in drag mode")
        drop.setString("Dropped sample", forType: .string)
        try expect(formats.registeredDraggedTypes.contains(.string) && inspector.showDrop(drop),
                   "The format table accepts a separate dropped source")
        inspector.inspectSelected()
        await inspector.inspection?.value
        try expect(inspector.details.string.contains("Dropped sample"), "Inspect the dropped source")
        try expect(PasteboardInspector.controller(for: board, autosaveName: nil) === inspector
                   && inspector.details.string.contains("Dropped sample"), "Reopening preserves the current inspection")
        inspector.showClipboard()
        inspector.showDroppedItems()
        try expect(inspector.details.string.isEmpty, "Switch sources without reading a payload")
        inspector.inspectSelected()
        await inspector.inspection?.value
        try expect(inspector.details.string.contains("Dropped sample"), "Return to a valid dropped source")
        drop.clearContents()
        inspector.inspectSelected()
        await inspector.inspection?.value
        try expect(!inspector.details.string.contains("Dropped sample"), "Discard stale dropped data")
        inspector.showClipboard()
        board.clearContents()
        board.setString("Replacement sample", forType: .string)
        inspector.inspectSelected()
        await inspector.inspection?.value
        try expect(!inspector.details.string.contains("Replacement sample"), "A source change requires a fresh selection")
        inspector.inspectSelected()
        await inspector.inspection?.value
        try expect(inspector.details.string.contains("Replacement sample"), "Refresh reads only after confirmation")
        try await checkInspectorPreview(inspector, root: root, board: board, drop: drop)
        try await checkInspectorMedia(inspector, root: root, board: board, drop: drop)
        inspector.inspectSelected()
        let pending = inspector.inspection
        window.close()
        await pending?.value
        try expect(inspector.preview == nil && inspector.inspection == nil, "Close clears any outstanding inspection")
        let reopened = PasteboardInspector.controller(for: board, autosaveName: nil)
        defer { reopened.close() }
        try expect(reopened !== inspector && reopened.details.string.isEmpty, "Closing releases the active inspection")
        print("PASS standalone pasteboard viewer, lazy reads, resizing, drops, reuse and close")
    }

    private static func checkInspectorPrompts(_ inspector: PasteboardInspector, root: NSView, board: NSPasteboard,
                                               drop: NSPasteboard, formats: NSScrollView) throws {
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        func shows(_ text: String) -> Bool {
            root.layoutSubtreeIfNeeded()
            return descendants(root).compactMap { $0 as? NSTextField }.contains {
                !$0.isHiddenOrHasHiddenAncestor && $0.stringValue.contains(text) && $0.frame.height > 0
            }
        }
        try expect(shows(uiText("The clipboard is empty")) && shows(uiText("Copy something, then click Refresh.")),
                   "Show an empty clipboard with a refresh hint")
        inspector.showDroppedItems()
        try expect(shows(uiText("No dropped items")) && shows(uiText("Drag files, images, or text onto the format list.")),
                   "Show a distinct drag prompt")

        let first = NSPasteboardItem(), second = NSPasteboardItem(), provider = InspectorDataProvider()
        let longType = NSPasteboard.PasteboardType("dev.openclipboard.inspector.a-long-identifier-for-a-narrow-window")
        try expect(first.setDataProvider(provider, forTypes: [longType, .init("example.custom-type")])
                   && second.setDataProvider(provider, forTypes: [.init("example.another-type")])
                   && board.writeObjects([first, second]), "Prepare two items with different numbers of types")
        inspector.showClipboard()
        root.layoutSubtreeIfNeeded()
        try expect(inspector.table.numberOfRows == 3 && shows(uiText("Inspect a format")),
                   "Each item exposes all its formats without opening one")
        var wrapsIdentifier = false
        for (index, count) in [2, 2, 1].enumerated() {
            let cell = inspector.table.view(atColumn: 0, row: index, makeIfNecessary: true) as? NSTableCellView
            let item = settingsText("Item %lld", Int64(index == 2 ? 2 : 1))
            let types = count == 1 ? uiText("1 type") : uiText("%lld types", Int64(count))
            try expect(cell?.accessibilityLabel()?.contains(item + " · " + types) == true,
                       "Announce the item and its own type count for every row")
            if let title = cell?.textField, title.stringValue == longType.rawValue {
                wrapsIdentifier = title.lineBreakMode == .byCharWrapping && cell?.toolTip == longType.rawValue
            }
        }
        try expect(wrapsIdentifier && !provider.wasRead, "Keep the full type identifier without requesting data")

        let drag = InspectorDrag(drop)
        let hint = uiText("Release to inspect formats")
        try expect(formats.draggingEntered(drag) == .copy && shows(hint) && inspector.table.accessibilityHelp() == hint,
                   "Show an accessible release cue without changing the source")
        drag.draggingSourceOperationMask = .move
        try expect(formats.draggingUpdated(drag).isEmpty && !shows(hint) && !formats.performDragOperation(drag)
                   && inspector.table.numberOfRows == 3, "Refuse moves and keep the current source")
        drag.draggingSourceOperationMask = .copy
        _ = formats.draggingEntered(drag)
        formats.draggingExited(drag)
        try expect(!shows(hint) && !provider.wasRead, "Exiting a drag restores the previous format summary")
        board.clearContents()
        board.setString("Untouched", forType: .string)
        try expect(formats.draggingEntered(drag) == .copy && formats.performDragOperation(drag) && !shows(hint),
                   "Accept a local promised drag and clear the release prompt")
        try expect(shows(settingsText("1 item · Change #%lld", Int64(drop.changeCount))) && !provider.wasRead,
                   "Restore a single-item summary without reading the dropped data")
        print("PASS inspector empty states, per-item type counts, deferred providers and drag feedback")
    }

    private static func checkInspectorPreview(_ inspector: PasteboardInspector, root: NSView,
                                              board: NSPasteboard, drop: NSPasteboard) async throws {
        let plist = try PropertyListSerialization.data(fromPropertyList: ["title": "星光", "pinned": true,
            "tags": ["work", "personal"], "bytes": Data([0x01, 0x02])] as [String: Any], format: .binary, options: 0)
        let type = NSPasteboard.PasteboardType("com.apple.property-list")
        let count = board.changeCount
        drop.setData(plist, forType: type)
        try expect(inspector.showDrop(drop), "Accept a binary plist")
        inspector.inspectSelected()
        await inspector.inspection?.value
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
        await inspector.inspection?.value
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
    private(set) var onMainThread = false
    var wasRead: Bool { lock.withLock { requested } }

    func pasteboard(_ pasteboard: NSPasteboard?, item: NSPasteboardItem, provideDataForType type: NSPasteboard.PasteboardType) {
        lock.withLock { requested = true; onMainThread = Thread.isMainThread }
        item.setData(Data([0x01, 0x02]), forType: type)
    }
}

extension HistoryNavigationChecks {
    private static func checkInspectorMedia(_ inspector: PasteboardInspector, root: NSView,
                                            board: NSPasteboard, drop: NSPasteboard) async throws {
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        func button(_ title: String) throws -> NSButton {
            guard let result = descendants(root).compactMap({ $0 as? NSButton }).first(where: {
                ($0.title == settingsText(title) || $0.toolTip == settingsText(title)) && !$0.isHiddenOrHasHiddenAncestor
            }) else { throw Failure(message: "Missing viewer button " + title) }
            return result
        }
        func load(_ bytes: Data, type: NSPasteboard.PasteboardType) async throws {
            drop.clearContents()
            try expect(drop.setData(bytes, forType: type) && inspector.showDrop(drop), "Inspect private drop")
            inspector.inspectSelected()
            await inspector.inspection?.value
            root.layoutSubtreeIfNeeded()
        }
        let change = board.changeCount
        let sample = try bitmap(width: 2048, height: 512)
        let alternate = try bitmap(width: 200, height: 300, tiff: true)
        let item = NSPasteboardItem()
        item.setData(sample.data, forType: .png)
        item.setData(alternate.data, forType: .tiff)
        item.setData(Data(), forType: MacClipboard.concealedType)
        drop.clearContents()
        try expect(drop.writeObjects([item]) && inspector.showDrop(drop), "Advertise two independent bitmaps")
        inspector.inspectSelected()
        let pending = inspector.inspection
        inspector.table.selectRowIndexes(IndexSet(integer: 1), byExtendingSelection: false)
        await pending?.value
        try expect(pending?.isCancelled == true && inspector.preview == nil && inspector.details.string.isEmpty,
                   "Changing selected format invalidates the pending decode")
        inspector.inspectSelected()
        await inspector.inspection?.value
        try expect(inspector.preview?.artwork?.image.width == 200 && inspector.preview?.artwork?.image.height == 300,
                   "Inspect the exact selected TIFF, even when PNG is first")
        inspector.table.selectRowIndexes(IndexSet(integer: 0), byExtendingSelection: false)
        inspector.inspectSelected()
        await inspector.inspection?.value
        root.layoutSubtreeIfNeeded()
        let picture = descendants(root).compactMap { $0 as? NSImageView }.first { $0.image?.size.width == 1600 }
        try expect(picture?.image?.size == NSSize(width: 1600, height: 400) && picture?.isHidden == false
                   && (picture?.frame.width ?? 0) > 100 && inspector.details.string.isEmpty
                   && inspector.preview?.byteCount == sample.data.count && board.changeCount == change,
                   "Bound the preview, release the TIFF and preserve both source boards")
        let raw = try button("Raw Bytes")
        raw.performClick(nil)
        try expect(picture?.image == nil && inspector.details.string.contains("89 50 4E 47"),
                   "Switch the selected image to its original bytes")
        inspector.copyPreview()
        try expect(board.string(forType: .string) == inspector.preview?.raw && board.types?.contains(MacClipboard.concealedType) == true,
                   "Hex copy must keep the sensitive marker")
        raw.performClick(nil)
        inspector.copyPreview()
        try expect(board.data(forType: .tiff).flatMap(NSBitmapImageRep.init(data:))?.pixelsWide == 1600
                   && board.types?.contains(MacClipboard.concealedType) == true, "Copy only the rendered image")
        try await load(Data([0, 1, 2, 3]), type: .png)
        try expect(picture?.image == nil && !raw.isEnabled && inspector.details.string.contains("00 01 02 03"),
                   "Bad images stay raw and release the previous bitmap")
        print("PASS inspector exact image format, resize, byte toggle, copy, concealment and cancellation")

        let pdf = PDFDocument()
        for bounds in [NSRect(x: 0, y: 0, width: 160, height: 80), NSRect(x: 0, y: 0, width: 90, height: 120)] {
            let page = NSView(frame: bounds)
            let data = page.dataWithPDF(inside: page.bounds)
            guard let decoded = PDFDocument(data: data)?.page(at: 0) else { throw Failure(message: "Missing page") }
            pdf.insert(decoded, at: pdf.pageCount)
        }
        guard let bytes = pdf.dataRepresentation() else { throw Failure(message: "Missing PDF") }
        try await load(bytes, type: .pdf)
        let next = try button("Next Page")
        let previous = try button("Previous Page")
        try expect(!previous.isEnabled && next.isEnabled && inspector.preview?.artwork?.image.height == 800
                   && inspector.preview?.artwork?.pageCount == 2, "Begin with page one")
        next.performClick(nil)
        await inspector.inspection?.value
        try expect(previous.isEnabled && !next.isEnabled && inspector.preview?.artwork?.image.width == 1200
                   && inspector.preview?.artwork?.page == 2, "Render the selected PDF page only")
        raw.performClick(nil)
        try expect(inspector.details.string.contains("%PDF"), "Inspect the PDF bytes from page two")
        raw.performClick(nil)
        try expect(inspector.preview?.artwork?.page == 2, "Raw bytes toggle retains the PDF page")
        for (key, page) in [(kVK_LeftArrow, 1), (kVK_RightArrow, 2)] {
            let character = page == 1 ? "\u{f702}" : "\u{f703}"
            let event = NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: [], timestamp: 0,
                windowNumber: inspector.window!.windowNumber, context: nil, characters: character,
                charactersIgnoringModifiers: character, isARepeat: false, keyCode: UInt16(key))!
            inspector.table.keyDown(with: event)
            await inspector.inspection?.value
            try expect(inspector.table.selectedRow == 0 && inspector.preview?.artwork?.page == page,
                       "Arrow keys in the format table turn PDF pages without switching formats")
        }
        drop.clearContents()
        previous.performClick(nil)
        await inspector.inspection?.value
        try expect(inspector.preview == nil && inspector.table.numberOfRows == 0 && picture?.image == nil,
                   "A changed drag cannot supply a page of a different PDF")
        print("PASS inspector PDF pages, aspect ratios, raw bytes and source change during paging")

        let file = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString + ".icns")
        try await load(Data(file.absoluteString.utf8), type: .fileURL)
        try expect(inspector.preview?.destination == file && !descendants(root).contains { $0 is FileClipPreview },
                   "Inspecting a file URL must not open or read a file")
        try button("Quick Look").performClick(nil)
        root.layoutSubtreeIfNeeded()
        try expect(descendants(root).contains { $0 is FileClipPreview }, "Quick Look requires an explicit action")
        raw.performClick(nil)
        try expect(!descendants(root).contains { $0 is FileClipPreview }, "Raw mode releases Quick Look")
        let web = "https://example.invalid/abc?q=1"
        try await load(Data(web.utf8), type: .URL)
        let open = try button("Open in Browser")
        try expect(inspector.preview?.destination?.absoluteString == web && inspector.details.string.contains(web)
                   && open.isEnabled, "Offer a browser action without contacting a website")
        for text in ["file://remote.invalid/tmp/x", "file:///tmp/a%00b", "x-callback-url:abc", web + " other"] {
            let item = InspectorPreview(data: Data(text.utf8), type: .URL)
            try expect(item.destination == nil && item.decoded == text, "Invalid or non-web URLs are plain data")
        }
        try expect(InspectorPreview(data: Data(web.utf8), type: .string).destination == nil,
                   "Plain text is not an actionable URL representation")
        print("PASS inspector local file opt-in, web URL actions and inert malformed addresses")
    }
}
