import AppKit
import Carbon
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkLiftedCard(rows: [ClipSummary]) throws {
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        for style in HistoryPanelStyle.allCases {
            let history = HistoryWindow()
            for action in ["tableView:draggingSession:willBeginAtPoint:forRowIndexes:",
                           "tableView:draggingSession:endedAtPoint:operation:",
                           "collectionView:draggingSession:willBeginAtPoint:forItemsAtIndexPaths:",
                           "collectionView:draggingSession:endedAtPoint:dragOperation:"] {
                try expect(history.responds(to: NSSelectorFromString(action)), "AppKit must see \(action)")
            }
            guard let window = history.window, let root = window.contentView,
                  let table = descendants(root).compactMap({ $0 as? HistoryTableView }).first,
                  let grid = descendants(root).compactMap({ $0 as? HistoryGridView }).first else {
                throw Failure(message: "Missing drag views")
            }
            defer { history.dismiss() }
            window.alphaValue = 0
            window.ignoresMouseEvents = true
            var page = Array(rows.prefix(10))
            history.onFilter = { _, _, _, _ in page }
            history.resolveStyle = { _ in style }
            history.present(anchor: .centered, lists: [], startIn: .all)
            root.layoutSubtreeIfNeeded()
            func card(_ row: Int) throws -> NSView {
                let result = style == .grid ? grid.item(at: IndexPath(item: row, section: 0))?.view
                    : table.view(atColumn: 0, row: row, makeIfNecessary: true)?.subviews.first
                guard let result else { throw Failure(message: "Missing source card in \(style)") }
                return result
            }
            func press(_ row: Int) throws {
                let view = try card(row)
                let location = view.convert(NSPoint(x: view.bounds.midX, y: view.bounds.midY), to: nil)
                let event = NSEvent.mouseEvent(with: .leftMouseDown, location: location, modifierFlags: [], timestamp: 0,
                    windowNumber: window.windowNumber, context: nil, eventNumber: 0, clickCount: 1, pressure: 1)!
                _ = history.handlePanelEvent(event)
            }
            func writer(_ row: Int) -> NSPasteboardWriting? {
                if style == .grid { return history.collectionView(grid, pasteboardWriterForItemAt: IndexPath(item: row, section: 0)) }
                return history.tableView(table, pasteboardWriterForRow: row)
            }
            var requests = [[Int64]]()
            history.onDrag = { entry in requests.append([entry.id]); return NSPasteboardItem() }
            history.onDragSelection = { ids in requests.append(ids); return NSPasteboardItem() }
            try expect(history.selectContextTarget(at: 2), "Select a card")
            let move = NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: [.shift, .control],
                timestamp: 0, windowNumber: window.windowNumber, context: nil, characters: "p",
                charactersIgnoringModifiers: "p", isARepeat: false, keyCode: UInt16(kVK_ANSI_P))!
            _ = history.handleKey(move)
            try press(2)
            guard let pending = history.pasteContext else { throw Failure(message: "Missing drag paste context") }
            try expect(writer(1) == nil && writer(2) != nil && requests == [[rows[1].id, rows[2].id]],
                       "Lift the card under the mouse while preserving document order in \(style)")
            let origin = try card(2), neighbor = try card(1)
            try expect(origin.alphaValue == 1 && history.pasteContext == pending,
                       "Preparing a writer alone never hides the source or invalidates a payload read")
            history.beginClipDrag(rows: IndexSet([0, 1, 2]), sequence: 7)
            try expect(history.pasteContext?.ids == pending.ids && history.pasteContext?.focus != pending.focus,
                       "Starting a drag revokes an older paste with the same selection in \(style)")
            try expect(origin.alphaValue == 0 && neighbor.alphaValue == 1, "Leave just the origin slot empty")
            history.endClipDrag(sequence: 6)
            try expect(origin.alphaValue == 0, "Ignore an obsolete drag completion")
            page.insert(rows[12], at: 0)
            history.refresh()
            root.layoutSubtreeIfNeeded()
            let replacement = try card(2), shifted = try card(3)
            try expect(replacement.alphaValue == 1 && shifted.alphaValue == 0, "A new copy cannot hide the wrong clip")
            history.endClipDrag(sequence: 7)
            try expect(shifted.alphaValue == 1, "Drop and cancellation restore the original slot")
            try press(1)
            page.removeFirst()
            history.refresh()
            root.layoutSubtreeIfNeeded()
            try expect(writer(1) == nil && requests.count == 1, "Never drag a replacement after mouse-down")
            history.beginClipDrag(rows: IndexSet([1]), sequence: 8)
            let replaced = try card(1)
            try expect(replaced.alphaValue == 1, "A stale drag cannot hide the replacement after a refresh")
            try press(0)
            history.beginClipDrag(at: 0, sequence: 9)
            let first = try card(0)
            try expect(first.alphaValue == 0, "The next press can lift the first card")
            history.dismiss()
            try expect(first.alphaValue == 1, "Dismissing a picker mid-drag restores the card")
        }
        print("PASS mouse-down drag anchor, single source gap, replacement, cancellation and reopening in all layouts")
    }

    private static func checkDragContent(_ named: ClipSummary) throws {
        let row = HistoryCell()
        row.frame = NSRect(x: 0, y: 0, width: 210, height: 90)
        guard let card = row.subviews.first else { throw Failure(message: "Missing narrow drag card") }
        func pixels() throws -> Data {
            guard let image = row.draggingImageComponents.first?.contents as? NSImage,
                  let data = image.tiffRepresentation else { throw Failure(message: "Missing drag rendering") }
            return data
        }
        row.update(named, rich: true, thumbnail: nil)
        let plain = try pixels()
        for term in ["Notes", "One"] {
            row.update(named, rich: true, thumbnail: nil, search: HistoryCardSearch(term))
            let marked = try pixels()
            try expect(marked != plain, "Keep the visible search highlight on \(term) during a drag")
        }
        let fields = card.subviews.compactMap { $0 as? NSTextField }
        guard let title = fields.first(where: { $0.stringValue == "Notes" }),
              let body = fields.first(where: { $0.stringValue.contains("One") }),
              let heading = HistoryDragPreview.Label(title), let text = HistoryDragPreview.Label(body),
              let icon = card.subviews.compactMap({ $0 as? NSImageView }).first(where: {
                  !$0.isHidden && $0.frame.midX < card.bounds.midX
              })
        else { throw Failure(message: "Missing narrow card contents") }
        try expect(title.frame.contains(heading.frame) && body.frame.contains(text.frame)
                   && heading.lines == 1 && text.lines == 2 && text.lineBreakMode == .byTruncatingTail,
                   "Keep the narrow title and two-line text at their own positions")

        let sample = NSImage(size: NSSize(width: 20, height: 20), flipped: true) { rect in
            NSColor(srgbRed: 1, green: 0, blue: 1, alpha: 1).setFill()
            rect.fill()
            return true
        }
        icon.image = sample
        guard let bitmap = NSBitmapImageRep(data: try pixels()),
              let color = bitmap.colorAt(x: Int(icon.frame.midX / card.bounds.width * CGFloat(bitmap.pixelsWide)),
                                         y: bitmap.pixelsHigh / 2)?.usingColorSpace(.sRGB)
        else { throw Failure(message: "Missing source icon sample") }
        // Drawing and sampling a TIFF can cross the display's color profile.
        try expect(icon.frame.width == 22 && min(color.redComponent, color.blueComponent) - color.greenComponent > 0.5,
                   "A narrow card keeps its small source icon at the original inset")

        row.setCandidateShortcut("⌘ 1", bottomInset: 12)
        row.update(named, rich: true, thumbnail: sample)
        row.layoutSubtreeIfNeeded()
        guard let art = card.subviews.compactMap({ $0 as? NSImageView }).first(where: { $0.image === sample }),
              let picture = HistoryDragPreview.Picture(art)
        else { throw Failure(message: "Missing positioned thumbnail") }
        try expect(picture.frame == art.frame && HistoryDragPreview.Label(body) == nil,
                   "A thumbnail keeps the space reserved for the shortcut and replaces the body")

        func code(_ source: String) throws -> Data {
            let excerpt = NSAttributedString(string: source, attributes: [
                .font: NSFont.monospacedSystemFont(ofSize: 12, weight: .regular),
                .foregroundColor: NSColor.white, .backgroundColor: NSColor.black
            ])
            row.update(named, rich: true, thumbnail: nil, excerpt: excerpt)
            return try pixels()
        }
        row.setCandidateShortcut(nil)
        row.frame.size.width = 360
        let original = try code("let a = 1\nlet b = 2\nlet c = 3")
        let hidden = try code("let a = 1\nlet b = 2\nlet c = 4")
        let visible = try code("let a = 1\nlet b = 4\nlet c = 3")
        try expect(original == hidden && original != visible,
                   "Dragging code keeps exactly the two displayed lines")
    }

    static func checkDragPresentation() throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        func clip(_ strings: [String]) throws -> Int64 {
            let items = strings.map { ClipboardItem(representations: [
                .init(type: NSPasteboard.PasteboardType.string.rawValue, data: Data($0.utf8))
            ]) }
            return try store.record(.init(kind: .text, title: strings[0], text: strings[0], payload: .init(items: items)))
        }
        let single = try clip(["One line of text"])
        let pair = try clip(["Two", "Three"])
        try store.setPinned(true, id: single)
        try store.rename(single, title: "Notes")
        guard let named = try store.entry(for: single), let other = try store.entry(for: pair) else {
            throw Failure(message: "Missing drag source")
        }
        func preview(_ components: [NSDraggingImageComponent], frame: NSRect) throws -> NSImage {
            guard components.count == 1, components[0].frame == frame,
                  let image = components[0].contents as? NSImage, image.size == frame.size else {
                throw Failure(message: "Drag the card without row padding")
            }
            return image
        }
        func check(_ first: NSImage, _ second: NSImage) throws {
            guard let data = first.tiffRepresentation, let bitmap = NSBitmapImageRep(data: data),
                  let corner = bitmap.colorAt(x: 0, y: 0), let center = bitmap.colorAt(x: bitmap.pixelsWide / 2, y: bitmap.pixelsHigh / 2)
            else { throw Failure(message: "Missing preview pixels") }
            try expect(corner.alphaComponent == 0 && center.alphaComponent > 0.98,
                       "The drag card has rounded corners and a solid background")
            try expect(data == second.tiffRepresentation, "Quick keys and cell reuse must not change a drag image")
        }
        for rich in [true, false] {
            let row = HistoryCell()
            row.frame = NSRect(x: 0, y: 0, width: 360, height: 90)
            row.update(named, rich: rich, thumbnail: nil)
            let card = NSRect(x: 15, y: 5, width: 330, height: 80)
            let before = try preview(row.draggingImageComponents, frame: card)
            _ = before.tiffRepresentation
            row.setCandidateShortcut("⌘ 1")
            let after = try preview(row.draggingImageComponents, frame: card)
            row.prepareForReuse()
            row.update(other, rich: rich, thumbnail: nil)
            try check(before, after)
        }
        let grid = HistoryCard()
        grid.view.frame = NSRect(x: 0, y: 0, width: 160, height: 165)
        grid.update(named, image: nil)
        let before = try preview(grid.draggingImageComponents, frame: grid.view.bounds)
        grid.setCandidateShortcut("⌘ 9")
        try check(before, preview(grid.draggingImageComponents, frame: grid.view.bounds))
        try checkDragContent(named)
        print("PASS solid rounded drag snapshots in all three layouts survive cell reuse without shortcut labels")

        let board = NSPasteboard.withUniqueName()
        defer { board.releaseGlobally() }
        let selection = [pair, single]
        try expect(HistoryDragGroup.selection(selection, in: store, maximumItems: 2) == nil,
                   "Count native drag items after expansion and reject an oversized group as a whole")
        guard let writer = HistoryDragGroup.selection(selection, in: store, maximumItems: 3) else {
            throw Failure(message: "Missing batch drag writer")
        }
        let items = HistoryDragGroup.expand([NSDraggingItem(pasteboardWriter: writer)])
        try expect(board.writeObjects(items.compactMap { $0.item as? NSPasteboardWriting })
                   && board.pasteboardItems?.compactMap { $0.string(forType: .string) } == ["Two", "Three", "One line of text"]
                   && HistoryWindow.draggedEntryIDs(in: board) == selection,
                   "A combined selection must expand in display order including all grouped items")
        let locked = DispatchSemaphore(value: 0), release = DispatchSemaphore(value: 0), done = DispatchSemaphore(value: 0)
        DispatchQueue.global().async {
            _ = store.ifAvailable {
                locked.signal()
                return release.wait(timeout: .now() + 3)
            }
            done.signal()
        }
        try expect(locked.wait(timeout: .now() + 3) == .success, "Lock the test store")
        let start = ContinuousClock.now
        let blocked = HistoryDragGroup.selection(selection, in: store)
        let duration = start.duration(to: .now)
        release.signal()
        try expect(done.wait(timeout: .now() + 3) == .success && blocked == nil && duration < .seconds(1),
                   "Never queue a drag behind a writer")
        try store.delete(single)
        try expect(HistoryDragGroup.selection(selection, in: store) == nil
                   && HistoryDragGroup.selection([pair, pair], in: store) == nil, "Reject partial or duplicate selections")
        let across = try (0..<130).map { try clip(["Record \($0)"]) }.reversed()
        guard let large = HistoryDragGroup.selection(Array(across), in: store) else {
            throw Failure(message: "Missing multi-batch writers")
        }
        let expanded = HistoryDragGroup.expand([NSDraggingItem(pasteboardWriter: large)])
        board.clearContents()
        try expect(board.writeObjects(expanded.compactMap { $0.item as? NSPasteboardWriting })
                   && HistoryWindow.draggedEntryIDs(in: board) == Array(across), "Retain order across short-clip batches")
        try store.delete(across.last!)
        try expect(HistoryDragGroup.selection(Array(across), in: store) == nil, "Never publish just the first batch")
        print("PASS grouped selection order, busy database and expired drag source")
    }
}
