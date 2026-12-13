import AppKit
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkCellLayout() throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let text = "A long first line that wraps and has a second line.\nAnother paragraph."
        let representation = ClipboardRepresentation(type: "public.utf8-plain-text", data: Data(text.utf8))
        let id = try store.record(ClipDraft(kind: .text, title: text, text: text, sourceApp: "Fixture",
                                            payload: .init(items: [.init(representations: [representation])]),
                                            createdAt: Date(timeIntervalSince1970: 1_600_000_000)))
        guard let plain = try store.entry(for: id) else { throw CocoaError(.fileReadCorruptFile) }
        try store.rename(id, title: "Notes")
        try store.setPinned(true, entryIDs: [id])
        guard let named = try store.entry(for: id) else { throw CocoaError(.fileReadCorruptFile) }
        let date = plain.createdAt.formatted(date: .numeric, time: .omitted)

        func label(_ value: String, in view: NSView) throws -> NSTextField {
            let fields = view.subviews.compactMap { $0 as? NSTextField }
            guard let match = fields.first(where: { !$0.isHidden && $0.stringValue == value }) else {
                throw NSError(domain: "CellLayoutChecks", code: 1,
                              userInfo: [NSLocalizedDescriptionKey: "Missing visible label for \(value)"])
            }
            return match
        }

        let cell = HistoryCell()
        cell.frame = NSRect(x: 0, y: 0, width: 360, height: 90)
        cell.update(plain, rich: true, thumbnail: nil)
        cell.layoutSubtreeIfNeeded()
        guard let card = cell.subviews.first else { throw CocoaError(.fileReadUnknown) }
        try expect(card.frame == NSRect(x: 15, y: 5, width: 330, height: 80)
                   && card.layer?.cornerRadius == 15 && card.layer?.cornerCurve == .continuous,
                   "List card insets and continuous corners")
        let icon = card.subviews.compactMap { $0 as? NSImageView }.first { !$0.isHidden }
        try expect(icon?.frame == NSRect(x: 20, y: 24, width: 32, height: 32),
                   "Rich rows center a 32-point source icon")
        let body = try label(text, in: card)
        let time = try label(date, in: card)
        try expect(time.frame.width >= time.fittingSize.width, "A numeric date includes field padding and fits untruncated")
        try expect(body.maximumNumberOfLines == 2 && body.frame.minX == 67 && body.frame.maxX == 310
                   && time.frame.maxX == 310 && time.frame.minY == 10 && !time.frame.intersects(body.frame),
                   "Only headings reserve a column beside the date")

        cell.update(named, rich: false, thumbnail: nil)
        cell.setCandidateShortcut("⌘ 1")
        cell.layoutSubtreeIfNeeded()
        let title = try label("Notes", in: card)
        let hint = try label("⌘ 1", in: card)
        let pin = card.subviews.compactMap { $0 as? NSImageView }.first { !$0.isHidden }
        try expect(icon?.isHidden == true && title.frame.minX == 20 && title.frame.maxX == time.frame.minX - 20
                   && body.frame.minX == 20 && body.frame.minY == title.frame.maxY + 5,
                   "Plain rows hide source icons and separate headings from their text")
        try expect(pin != nil && pin?.frame.intersects(hint.frame) == false
                   && pin?.frame.intersects(body.frame) == false && !body.frame.intersects(hint.frame),
                   "Pin, candidate key and two-line content fit together")
        try expect(cell.bounds.contains(cell.titleEditorFrame(in: cell)), "Inline title editor stays inside its row")

        let item = HistoryCard()
        item.view.frame = NSRect(x: 0, y: 0, width: 160, height: 165)
        item.update(named, image: nil)
        item.setCandidateShortcut("⌘ 0")
        item.isSelected = true
        item.view.layoutSubtreeIfNeeded()
        let gridBody = try label(text, in: item.view)
        let gridTime = try label(date, in: item.view)
        let gridTitle = try label("Notes", in: item.view)
        let gridHint = try label("⌘ 0", in: item.view)
        try expect(item.view.layer?.borderWidth == 2 && gridBody.maximumNumberOfLines == 7
                   && gridBody.frame.minX == 15 && !gridBody.frame.intersects(gridHint.frame)
                   && !gridTitle.frame.intersects(gridTime.frame), "Grid headings, wrapping, shortcut and outline")
        let image = NSImage(size: NSSize(width: 40, height: 40))
        item.update(plain, image: image)
        item.view.layoutSubtreeIfNeeded()
        let preview = item.view.subviews.compactMap { $0 as? NSImageView }.first { $0.image === image }
        try expect(preview?.isHidden == false && gridBody.isHidden, "The image replaces the body text")
        item.update(plain, image: nil, excerpt: NSAttributedString(string: "Styled"))
        item.view.layoutSubtreeIfNeeded()
        try expect(preview?.isHidden == true && !gridBody.isHidden && gridBody.stringValue == "Styled",
                   "Reused grid items replace previous thumbnails with rich text")
        print("PASS candidate card layout, titles, dates, shortcuts, selection and reuse")
    }
}
