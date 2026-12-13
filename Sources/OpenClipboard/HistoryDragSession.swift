import AppKit
import ClipboardCore

/// AppKit asks for one writer per row or card. Expand multi-item records
/// when the view creates the session, before AppKit publishes its pasteboard.
final class HistoryDragGroup: NSObject, NSPasteboardWriting {
    private let writers: [NSPasteboardWriting]

    static func writer(for writers: [NSPasteboardWriting]) -> NSPasteboardWriting? {
        writers.count > 1 ? HistoryDragGroup(writers) : writers.first
    }

    @MainActor
    static func selection(_ ids: [Int64], in store: HistoryStore, maximumItems: Int? = nil) -> NSPasteboardWriting? {
        let limit = maximumItems ?? HistoryWindow.maximumBatchSelection
        guard ids.count > 1, ids.count <= limit, Set(ids).count == ids.count else { return nil }
        return store.ifAvailable {
            var batch: [NSPasteboardWriting] = []
            batch.reserveCapacity(ids.count)
            let complete = try? store.visitPayloads(for: ids) { clip, inline in
                let items = HistoryDrag.writers(for: clip, inline: inline, store: store, remaining: limit - batch.count)
                guard !items.isEmpty else { return false }
                batch.append(contentsOf: items)
                return true
            }
            return complete == true ? writer(for: batch) : nil
        }
    }

    private init(_ writers: [NSPasteboardWriting]) {
        self.writers = writers
    }

    func writableTypes(for pasteboard: NSPasteboard) -> [NSPasteboard.PasteboardType] {
        writers[0].writableTypes(for: pasteboard)
    }

    func pasteboardPropertyList(forType type: NSPasteboard.PasteboardType) -> Any? {
        writers[0].pasteboardPropertyList(forType: type)
    }

    @MainActor
    static func expand(_ items: [NSDraggingItem]) -> [NSDraggingItem] {
        items.flatMap { item -> [NSDraggingItem] in
            guard let group = item.item as? HistoryDragGroup else { return [item] }
            // A newly created item starts with a zero frame, but assigning
            // that value to another NSDraggingItem raises NSRangeException.
            let frame = item.draggingFrame
            return group.writers.enumerated().map { index, writer in
                let child = NSDraggingItem(pasteboardWriter: writer)
                child.draggingFrame = frame.isEmpty ? NSRect(origin: frame.origin, size: NSSize(width: 1, height: 1)) : frame
                // One drag preview per group. Additional payloads
                // shouldn't duplicate the card's image or decode extra images.
                if index == 0 { child.imageComponentsProvider = item.imageComponentsProvider }
                return child
            }
        }
    }
}

final class HistoryTableView: NSTableView {
    var onContextMenu: ((Int, Bool) -> NSMenu?)?

    override func menu(for event: NSEvent) -> NSMenu? {
        guard let onContextMenu else { return super.menu(for: event) }
        let row = row(at: convert(event.locationInWindow, from: nil))
        guard row >= 0 else { return nil }
        return onContextMenu(row, event.modifierFlags.contains(.option))
    }

    override func beginDraggingSession(with items: [NSDraggingItem], event: NSEvent,
                                       source: NSDraggingSource) -> NSDraggingSession {
        super.beginDraggingSession(with: HistoryDragGroup.expand(items), event: event, source: source)
    }
}

final class HistoryGridView: NSCollectionView {
    var onDoubleClick: ((Int) -> Void)?

    // A selected, draggable item can consume the release while AppKit
    // tracks it. Handle the second press as NSTableView.doubleAction does.
    override func mouseDown(with event: NSEvent) {
        if event.clickCount == 2, !event.modifierFlags.contains(.control), let onDoubleClick,
           let index = indexPathForItem(at: convert(event.locationInWindow, from: nil)) {
            onDoubleClick(index.item)
            return
        }
        super.mouseDown(with: event)
    }

    override func beginDraggingSession(with items: [NSDraggingItem], event: NSEvent,
                                       source: NSDraggingSource) -> NSDraggingSession {
        super.beginDraggingSession(with: HistoryDragGroup.expand(items), event: event, source: source)
    }
}
