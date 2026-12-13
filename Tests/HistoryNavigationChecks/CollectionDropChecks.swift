import AppKit
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkVisibleDropTargets() throws {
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
