import AppKit
@testable import OpenClipboard

extension HistoryNavigationChecks {
    private static func checkHistoryDropTypes() throws {
        let history = HistoryWindow()
        defer { history.dismiss() }
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        guard let root = history.window?.contentView else { throw Failure(message: "Missing drop targets") }
        let views = descendants(root)
        guard let table = views.compactMap({ $0 as? HistoryTableView }).first,
              let grid = views.compactMap({ $0 as? HistoryGridView }).first,
              let sidebar = views.compactMap({ $0 as? NSTableView }).first(where: { $0 !== table }),
              let tabs = views.compactMap({ $0 as? HistoryCollectionStrip }).first else {
            throw Failure(message: "Missing list, grid, sidebar or tab strip")
        }
        typealias Format = NSPasteboard.PasteboardType
        let required: Set<Format> = [
            .fileURL, .URL, .string, .tiff, .png, .rtf, .html, .rtfd, .pdf, .color, .tabularText,
            Format(ClipPresentation.legacyFileType), Format("public.jpeg"), Format("public.heic"),
            Format("com.compuserve.gif"), Format("org.webmproject.webp"), Format(LinkTitles.webURLsWithTitles[0])
        ]
        let metadata: Set<Format> = [.multipleTextSelection, Format(LinkTitles.urlName), MacClipboard.concealedType]
        let promises = NSFilePromiseReceiver.readableDraggedTypes.map { Format($0) }
        let accepted = Set(MacClipboard.historyDropTypes)
        try expect(accepted.count == MacClipboard.historyDropTypes.count && accepted.isDisjoint(with: metadata)
                   && accepted.isDisjoint(with: promises), "Do not invite metadata-only or promised-file drops")
        for view in [table, grid, sidebar, tabs] as [NSView] {
            let registered = Set(view.registeredDraggedTypes)
            try expect(required.isSubset(of: registered) && registered.contains(HistoryWindow.historyEntryDragType),
                       "Missing clip formats for \(type(of: view)): \(required.subtracting(registered))")
        }
        let board = NSPasteboard.withUniqueName()
        defer { board.releaseGlobally() }
        let paths = ["/tmp/first.txt", "/tmp/文档.pdf"]
        let legacy = Format(ClipPresentation.legacyFileType)
        try expect(board.setPropertyList(paths, forType: legacy), "Write a legacy Finder drag")
        let drop = ClipDrag(board: board, location: .zero)
        var received: [String] = []
        history.onDrop = { source, _, _ in
            guard let draft = MacClipboard.draft(from: source, maximumBytes: 32_768) else { return false }
            received = ClipPresentation.fileURLs(draft.payload).map(\.path)
            return draft.kind == .file
        }
        try expect(history.tableView(table, acceptDrop: drop, row: 0, dropOperation: .above) && received == paths,
                   "A file-list drop reaches the native list delegate in source order")
        print("PASS drop formats across history targets, legacy file lists and exclusion of promise metadata")
    }

    static func checkVisibleDropTargets() throws {
        try checkHistoryDropTypes()
        let strip = HistoryCollectionStrip(frame: NSRect(x: 0, y: 0, width: 560, height: 26))
        let window = NSWindow(contentRect: strip.bounds, styleMask: .borderless, backing: .buffered, defer: false)
        window.contentView?.addSubview(strip)
        let target = HistoryFilter.list(77)
        let sections = HistoryCollectionLayout().sections(lists: [], extras: true, order: [])
            + [HistorySection(filter: target, title: "Fixture", symbol: "folder")]
        strip.update(sections: sections, selected: .all)
        strip.layoutSubtreeIfNeeded()
        let document = strip.documentView!
        func lastTab() -> NSButton? {
            document.subviews.compactMap { $0 as? NSButton }.first { $0.tag == sections.count - 1 }
        }
        try expect(lastTab() != nil, "The last tab is initially visible")
        let titleWidth = ceil(("Fixture" as NSString).size(withAttributes: [.font: NSFont.systemFont(ofSize: 13)]).width)
        try expect(lastTab()?.font?.pointSize == 13 && lastTab()?.frame.size == NSSize(width: titleWidth + 16, height: 26),
                   "Group labels have eight points on each side in the 26-point tab strip")
        let frame = lastTab()!.frame
        strip.setFrameSize(NSSize(width: frame.minX + 8, height: 26))
        strip.layoutSubtreeIfNeeded()
        try expect(lastTab() == nil, "Hide a sliver of the next tab at the edge")

        let board = NSPasteboard.withUniqueName()
        defer { board.releaseGlobally() }
        board.setString("fixture", forType: .string)
        var destination: HistoryFilter?
        strip.acceptsDrop = { $0 == target }
        strip.onDrop = { _, filter in destination = filter; return true }
        func drag(at x: CGFloat) -> ClipDrag {
            ClipDrag(board: board, location: document.convert(NSPoint(x: x, y: frame.midY), to: nil))
        }
        let hidden = drag(at: frame.minX + 4)
        try expect(strip.draggingUpdated(hidden).isEmpty && !strip.performDragOperation(hidden) && destination == nil,
                   "A hidden tab cannot receive a clip in the empty strip margin")
        strip.update(sections: sections, selected: target)
        strip.layoutSubtreeIfNeeded()
        try expect(lastTab() != nil && strip.contentView.bounds.contains(frame), "Selecting a hidden tab reveals it")
        let visible = drag(at: frame.midX)
        try expect(strip.draggingUpdated(visible) == .copy && strip.performDragOperation(visible) && destination == target,
                   "A revealed tab accepts drops again")
        print("PASS hidden tab refuses clip drops and accepts them once revealed")
    }
}

@MainActor
private final class ClipDrag: NSObject, NSDraggingInfo {
    let draggingPasteboard: NSPasteboard
    let draggingLocation: NSPoint
    var draggingSourceOperationMask: NSDragOperation { .copy }
    var draggingDestinationWindow: NSWindow? { nil }
    var draggedImageLocation: NSPoint { draggingLocation }
    nonisolated var draggedImage: NSImage? { nil }
    var draggingSource: Any? { nil }
    var draggingSequenceNumber: Int { 1 }
    var draggingFormation: NSDraggingFormation = .default
    var animatesToDestination = false
    var numberOfValidItemsForDrop = 1
    var springLoadingHighlight: NSSpringLoadingHighlight { .none }

    init(board: NSPasteboard, location: NSPoint) {
        draggingPasteboard = board
        draggingLocation = location
    }

    func slideDraggedImage(to screenPoint: NSPoint) {}
    nonisolated override func namesOfPromisedFilesDropped(atDestination dropDestination: URL) -> [String]? { nil }
    func resetSpringLoading() {}
    func enumerateDraggingItems(options: NSDraggingItemEnumerationOptions, for view: NSView?,
                                classes: [AnyClass], searchOptions: [NSPasteboard.ReadingOptionKey: Any],
                                using block: (NSDraggingItem, Int, UnsafeMutablePointer<ObjCBool>) -> Void) {}
}

extension HistoryNavigationChecks {
    static func checkDragSession() throws {
        let board = NSPasteboard.withUniqueName()
        defer { board.releaseGlobally() }
        func writer(_ id: Int64, _ name: String) -> NSPasteboardItem {
            let item = NSPasteboardItem()
            item.setString(String(id), forType: HistoryWindow.historyEntryDragType)
            item.setString(name, forType: .string)
            return item
        }
        let first = writer(52, "A"), second = writer(52, "B"), third = writer(8, "C")
        guard let merged = HistoryDragGroup.writer(for: [first, second]) else {
            throw Failure(message: "Missing combined writer")
        }
        let card = NSDraggingItem(pasteboardWriter: merged)
        let frame = NSRect(x: 8, y: 6, width: 145, height: 80)
        card.setDraggingFrame(frame, contents: NSImage(size: frame.size))
        let plain = NSDraggingItem(pasteboardWriter: third)
        let expanded = HistoryDragGroup.expand([card, plain])
        try expect(expanded.count == 3 && expanded[0].draggingFrame == frame && expanded[1].draggingFrame == frame
                   && expanded[0].imageComponents?.count == 1 && expanded[1].imageComponentsProvider == nil
                   && expanded[2] === plain, "One preview per card and one item per original file")
        board.clearContents()
        try expect(board.writeObjects(expanded.compactMap { $0.item as? NSPasteboardWriting }),
                   "Write the expanded items to the private drag board")
        try expect(HistoryWindow.draggedEntryIDs(in: board) == [52, 8],
                   "Keep a merged clip as one member, with selection order intact")
        let draft = MacClipboard.draft(from: board, maximumBytes: 3)
        try expect(draft?.payload.items.count == 3 && MacClipboard.draft(from: board, maximumBytes: 2) == nil,
                   "Reject a drop that would silently lose the last item")
        board.clearContents()
        let untagged = NSPasteboardItem()
        untagged.setString("outside", forType: .string)
        try expect(board.writeObjects([writer(8, "inside"), untagged]) && HistoryWindow.draggedEntryIDs(in: board) == nil,
                   "Do not move a partial set of internal clip IDs")
        board.clearContents()
        let images = [UInt8(1), 2].map { value -> NSPasteboardItem in
            let item = NSPasteboardItem()
            item.setData(Data(repeating: value, count: 6), forType: .png)
            return item
        }
        try expect(board.writeObjects(images) && MacClipboard.draft(from: board, maximumBytes: 8) == nil
                   && MacClipboard.draft(from: board, maximumBytes: 12)?.payload.items.count == 2,
                   "Multiple images must fit together even if the first one fits alone")
        print("PASS drag session expansion, internal ID validation and all-or-nothing drop limits")
    }
}
