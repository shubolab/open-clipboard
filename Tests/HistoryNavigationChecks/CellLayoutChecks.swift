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
        try store.setPinned(true, entryIDs: [id])
        guard let pinned = try store.entry(for: id) else { throw CocoaError(.fileReadCorruptFile) }
        try store.rename(id, title: "Notes")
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
                   && card.layer?.cornerRadius == 15 && card.layer?.cornerCurve == .circular,
                   "List card insets and circular corners")
        let icon = card.subviews.compactMap { $0 as? NSImageView }.first { !$0.isHidden }
        try expect(icon?.frame == NSRect(x: 20, y: 24, width: 32, height: 32),
                   "Rich rows center a 32-point source icon")
        let body = try label(text, in: card)
        let time = try label(date, in: card)
        try expect(time.frame.width >= time.fittingSize.width, "A numeric date includes field padding and fits untruncated")
        try expect(body.maximumNumberOfLines == 2 && body.frame.minX == 67 && body.frame.maxX == 310
                   && time.frame.maxX == 310 && time.frame.minY == 10 && !time.frame.intersects(body.frame),
                   "Only headings reserve a column beside the date")
        let bodyFrame = body.frame
        cell.setCandidateShortcut("⌘ 1")
        cell.layoutSubtreeIfNeeded()
        let number = try label("⌘ 1", in: card)
        try expect(body.frame == bodyFrame && !body.frame.intersects(number.frame) && card.bounds.contains(number.frame),
                   "A quick paste number beneath a two-line clip should not rewrap the text")
        // Resizing the panel with the sidebar closed keeps the text aligned
        // with the other rows. Only the right-hand controls follow the edge.
        for width: CGFloat in [324, 320, 360] {
            cell.frame.size.width = width
            cell.layoutSubtreeIfNeeded()
            try expect(card.frame == NSRect(x: 15, y: 5, width: width - 30, height: 80)
                       && icon?.frame == NSRect(x: 20, y: 24, width: 32, height: 32)
                       && body.frame.minX == 67 && time.frame.maxX == card.bounds.maxX - 20
                       && number.frame.minX == card.bounds.maxX - 40
                       && !body.frame.intersects(number.frame) && !time.frame.intersects(body.frame),
                       "Rich card geometry and quick paste hint at panel width \(width)")
        }
        cell.setCandidateShortcut(nil)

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
        try checkNarrowCards(named: named)
        try checkCandidateWidths(in: store)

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
        guard let preview else { throw Failure(message: "Missing image view") }
        try expect(!preview.isHidden && gridBody.isHidden, "The image replaces the body text")
        try expect(preview.frame.midX == item.view.bounds.midX && preview.frame.midY == item.view.bounds.midY
                   && preview.frame.minX >= 20 && preview.frame.minY >= 20
                   && !preview.frame.intersects(gridTime.frame) && !preview.frame.intersects(gridHint.frame),
                   "Grid thumbnails remain centered between the date and the candidate hint")
        item.update(named, image: NSImage(size: NSSize(width: 110, height: 48)))
        item.view.layoutSubtreeIfNeeded()
        try expect(abs(preview.frame.midX - item.view.bounds.midX) < 0.01
                   && abs(preview.frame.midY - item.view.bounds.midY - 3) < 0.01
                   && !preview.frame.intersects(gridTitle.frame), "A title shifts the centered image down three points")
        try checkClippedThumbnail(item, preview: preview, pinned: named)
        try checkClippedThumbnail(item, preview: preview, pinned: pinned)
        item.view.frame.size = NSSize(width: 160, height: 165)
        item.setCandidateShortcut("⌘ 0")
        item.update(plain, image: nil, excerpt: NSAttributedString(string: "Styled"))
        item.view.layoutSubtreeIfNeeded()
        try expect(preview.isHidden && !gridBody.isHidden && gridBody.stringValue == "Styled",
                   "Reused grid items replace previous thumbnails with rich text")
        let png = ClipboardRepresentation(type: NSPasteboard.PasteboardType.png.rawValue, data: Data([1]))
        let imageID = try store.record(.init(kind: .image, title: "Image preview",
                                              payload: .init(items: [.init(representations: [png])]),
                                              createdAt: named.createdAt))
        guard let photo = try store.entry(for: imageID) else { throw CocoaError(.fileReadCorruptFile) }
        try checkPlainListThumbnail(photo: photo, text: plain, image: image)
        try checkVisibleTimestamps(named: named, photo: photo, image: image)
        try checkFilePaths(store: store)
        try checkThumbnailTasks(store: store, text: plain)
        print("PASS candidate card layout, titles, dates, shortcuts, selection and reuse")
    }

    private static func checkNarrowCards(named: ClipSummary) throws {
        let clock = named.createdAt.formatted(date: .omitted, time: .shortened)
        let date = named.createdAt.formatted(date: .numeric, time: .omitted)
        let image = NSImage(size: NSSize(width: 110, height: 48))
        let thumbnails: [NSImage?] = [nil, image]
        let row = HistoryCell()
        let tile = HistoryCard()
        guard let listCard = row.subviews.first else { throw Failure(message: "Missing list card") }
        for style in HistoryPanelStyle.allCases {
            let grid = style == .grid
            let card = grid ? tile.view : listCard
            // The sidebar takes 143 pt, plus 30 pt for both card margins.
            // Exercise both sides of the source-icon size change and reuse
            // the same row after the sidebar is collapsed.
            let widths: [CGFloat] = grid ? [110, 140, 142, 146, 160]
                : [147, 151, 187, 207, 208, 209, 210, 247, 248, 289, 290, 294, 330]
            for width in widths {
                if grid { card.frame.size = NSSize(width: width, height: width + 5) }
                else { row.frame.size = NSSize(width: width + 30, height: 90) }
                for thumbnail in thumbnails {
                    if grid { tile.update(named, image: thumbnail) }
                    else { row.update(named, rich: style == .rich, thumbnail: thumbnail) }
                    for (stamp, now, clipped) in [(date, Date.now, false), (clock, named.createdAt, true)] {
                        let cut = clipped ? card.frame.height - 53 : 0
                        if grid {
                            tile.refreshTimestamp(now: now)
                            tile.setCandidateShortcut("⌘ 1", bottomInset: cut)
                            card.layoutSubtreeIfNeeded()
                        } else {
                            row.refreshTimestamp(now: now)
                            row.setCandidateShortcut("⌘ 1", bottomInset: cut)
                            row.layoutSubtreeIfNeeded()
                        }
                        let visible = card.subviews.filter { !$0.isHidden }
                        let labels = visible.compactMap { $0 as? NSTextField }
                        let images = visible.compactMap { $0 as? NSImageView }
                        guard let title = labels.first(where: { $0.stringValue == named.title }),
                              let time = labels.first(where: { $0.stringValue == stamp }),
                              let shortcut = labels.first(where: { $0.stringValue == "⌘ 1" }) else {
                            throw Failure(message: "Missing labels at \(width) pt in \(style)")
                        }
                        try expect(title.frame.width >= (grid ? 30 : 42) && time.frame.width >= time.fittingSize.width
                                   && shortcut.frame.maxY <= card.bounds.maxY - cut,
                                   "Readable title, timestamp and visible shortcut at \(width) pt in \(style)")
                        let icons = images.filter { $0.image !== image }
                        try expect(icons.count == (style == .rich ? 2 : 1),
                                   "Keep the pin and only show a source icon in rich rows")
                        if !grid, width >= 290 {
                            let left: CGFloat = style == .rich ? 67 : 20
                            try expect(title.frame.minX == left && time.frame.maxX == width - 20,
                                       "Consistent title and date insets at \(width) pt in \(style)")
                        }
                        if let thumbnail {
                            let frame = images.first(where: { $0.image === thumbnail })?.frame ?? .zero
                            try expect(frame.height >= (grid && clipped ? 4 : 8) && frame.maxY <= card.bounds.maxY - cut
                                       && abs(frame.width * 48 - frame.height * 110) < 0.01,
                                       "Visible, proportional thumbnail at \(width) pt in \(style): \(frame)")
                        }
                        for (index, view) in visible.enumerated() {
                            try expect(!view.frame.isEmpty && card.bounds.contains(view.frame)
                                       && !visible.dropFirst(index + 1).contains { view.frame.intersects($0.frame) },
                                       "No collisions at \(width) pt in \(style): \(visible.map(\.frame))")
                        }
                    }
                }
            }
        }
    }

    private static func checkClippedThumbnail(_ item: HistoryCard, preview: NSImageView, pinned: ClipSummary) throws {
        let labels = item.view.subviews.compactMap { $0 as? NSTextField }
        let icons = item.view.subviews.compactMap { $0 as? NSImageView }.filter { $0 !== preview }
        for width: CGFloat in [110, 160] {
            item.view.frame.size = NSSize(width: width, height: width + 5)
            for size in [NSSize(width: 40, height: 40), NSSize(width: 110, height: 48),
                         NSSize(width: 48, height: 110)] {
                item.update(pinned, image: NSImage(size: size))
                var previous: NSRect?
                for visibleHeight in stride(from: 53, through: width + 5, by: 1) {
                    item.setCandidateShortcut("⌘ 1", bottomInset: item.view.bounds.height - visibleHeight)
                    item.view.layoutSubtreeIfNeeded()
                    let frame = preview.frame
                    let visible = NSRect(x: 0, y: 0, width: width, height: visibleHeight)
                    try expect(!preview.isHidden && min(frame.width, frame.height) >= (visibleHeight == 80 ? 10 : 1)
                               && visible.contains(frame) && abs(frame.width * size.height - frame.height * size.width) < 0.01,
                               "A clipped grid thumbnail stays visible at its original aspect ratio: \(frame) in \(visible)")
                    try expect(!labels.contains { !$0.isHidden && $0.frame.intersects(frame) }
                               && !icons.contains { !$0.isHidden && $0.frame.intersects(frame) },
                               "Clipped thumbnails clear the title, date, pin and shortcut")
                    if let previous {
                        try expect(abs(frame.midX - previous.midX) <= 4 && abs(frame.midY - previous.midY) <= 4,
                                   "Scrolling one point keeps the preview near its former location: \(previous) to \(frame)")
                    }
                    previous = frame
                }
            }
        }
    }

    private static func checkFilePaths(store: HistoryStore) throws {
        let cell = HistoryCell()
        func body() -> String? {
            cell.subviews.first?.subviews.compactMap { $0 as? NSTextField }
                .first { !$0.isHidden && $0.maximumNumberOfLines == 2 }?.stringValue
        }
        cell.frame = NSRect(x: 0, y: 0, width: 360, height: 90)
        func file(_ paths: [String]) throws -> ClipSummary {
            let values = paths.map { path in
                ClipboardItem(representations: [.init(type: NSPasteboard.PasteboardType.fileURL.rawValue,
                    data: Data(URL(fileURLWithPath: path).absoluteString.utf8))])
            }
            let caption = paths.count == 1 ? "draft.md" : "draft.md and 1 more"
            let id = try store.record(.init(kind: .file, title: caption, text: paths.joined(separator: "\n"),
                                             payload: .init(items: values)))
            return try store.entry(for: id)!
        }
        let paths = ["/example/notes/draft.md", "/example/archive/draft.md"]
        for path in paths {
            let single = try file([path])
            cell.update(single, rich: true, thumbnail: nil)
            cell.layoutSubtreeIfNeeded()
            try expect(body() == path && cell.toolTip?.contains(path) == true, "Distinguish same-name files in rich rows")
            cell.update(single, rich: false, thumbnail: nil)
            cell.layoutSubtreeIfNeeded()
            try expect(body() == single.title, "Compact rows retain just the file name")
        }
        for name in ["report-A.pdf", "report-B.pdf", "复盘-📌-第十版.pdf"] {
            let path = "/example/" + String(repeating: "archive/", count: 80) + "2026/December/" + name
            let single = try file([path])
            cell.update(single, rich: true, thumbnail: nil)
            cell.setCandidateShortcut("⌘ 1", bottomInset: 25)
            cell.layoutSubtreeIfNeeded()
            try expect(body()?.hasPrefix(name + "\n") == true && body()?.hasSuffix("/2026/December") == true,
                       "A long path leaves the file name and nearest parent visible")
            try expect(cell.accessibilityLabel() == path && cell.toolTip?.contains(path) == true,
                       "The complete path remains accessible")
        }
        let group = try file(paths)
        cell.update(group, rich: true, thumbnail: nil)
        cell.layoutSubtreeIfNeeded()
        try expect(body() == group.title, "A multi-file row keeps the file count")

        func renamed(_ clip: ClipSummary) throws -> ClipSummary {
            try store.rename(clip.id, title: "Field notes")
            return try store.entry(for: clip.id)!
        }
        let item = HistoryCard()
        item.view.frame = NSRect(x: 0, y: 0, width: 160, height: 165)
        cell.setCandidateShortcut(nil)
        func checkCaption(_ clip: ClipSummary, _ expected: String) throws {
            cell.update(clip, rich: false, thumbnail: nil)
            cell.layoutSubtreeIfNeeded()
            item.update(clip, image: nil)
            item.view.layoutSubtreeIfNeeded()
            let labels = item.view.subviews.compactMap { $0 as? NSTextField }.filter { !$0.isHidden }.map(\.stringValue)
            try expect(body() == expected && labels.contains(expected) && labels.contains("Field notes"),
                       "A custom title keeps the file caption in both compact and grid views")
        }
        let folder = "/example/" + String(repeating: "archive/", count: 80)
        let single = try renamed(file([folder + "report-📌.pdf"]))
        try checkCaption(single, "report-📌.pdf")
        try checkCaption(renamed(file(["/example/a\nb.pdf"])), "a\nb.pdf")
        cell.update(single, rich: true, thumbnail: nil)
        cell.layoutSubtreeIfNeeded()
        try expect(body()?.hasPrefix("report-📌.pdf\n") == true && cell.toolTip?.contains(folder) == true,
                   "A renamed rich file row retains its abbreviated path and full tooltip")

        let batch = try renamed(group)
        let caption = uiText("%lld items", Int64(2)) + " · draft.md"
        try checkCaption(batch, caption)
        cell.update(batch, rich: true, thumbnail: nil)
        cell.layoutSubtreeIfNeeded()
        try expect(body() == caption, "A renamed batch keeps the count and first filename in rich rows")
        let large = try renamed(file((1...10).map { folder + "report-\($0).pdf" }))
        let count = large.text?.split(whereSeparator: \.isNewline).count ?? 0
        try expect((2..<10).contains(count), "The file group should exceed the stored excerpt")
        try checkCaption(large, uiText("%lld+ items", Int64(count)) + " · report-1.pdf")
    }

    private static func checkThumbnailTasks(store: HistoryStore, text: ClipSummary) throws {
        guard let canvas = CGContext(data: nil, width: 440, height: 240, bitsPerComponent: 8, bytesPerRow: 1760,
                                     space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue),
              let image = canvas.makeImage(),
              let png = NSBitmapImageRep(cgImage: image).representation(using: .png, properties: [:])
        else { throw Failure(message: "Cannot create thumbnail fixture") }
        let id = try store.record(.init(kind: .image, title: "Landscape", payload: .init(items: [
            .init(representations: [.init(type: NSPasteboard.PasteboardType.png.rawValue, data: png)])
        ])))
        let photo = try store.entry(for: id)!
        let decoder = HistoryThumbnailDecoder()
        let card = HistoryCard()
        card.view.frame = NSRect(x: 0, y: 0, width: 160, height: 165)
        func thumbnail() -> NSImage? {
            card.view.subviews.compactMap { $0 as? NSImageView }.first { !$0.isHidden }?.image
        }
        func waitFor(_ condition: () -> Bool) throws {
            let deadline = ContinuousClock.now + .seconds(12)
            while !condition() {
                if ContinuousClock.now > deadline { throw Failure(message: "Thumbnail task did not complete") }
                RunLoop.main.run(until: Date(timeIntervalSinceNow: 0.01))
            }
        }
        var waiting: CheckedContinuation<NSImage?, Never>?
        var completed = false
        card.update(photo, image: nil, loadThumbnail: { _ in
            let result = await withCheckedContinuation { waiting = $0 }
            completed = true
            return result
        })
        try waitFor { waiting != nil }
        card.prepareForReuse()
        card.update(text, image: nil)
        waiting?.resume(returning: NSImage(size: NSSize(width: 1, height: 1)))
        try waitFor { completed }
        try expect(thumbnail() == nil, "A late thumbnail cannot replace text in a recycled grid card")
        var requested = [Int64]()
        card.update(photo, image: nil, loadThumbnail: { id in
            requested.append(id)
            return await decoder.decode(id, in: store)
        })
        try expect(requested.isEmpty && thumbnail() == nil, "Configuring the image card does not synchronously read the payload")
        try waitFor { thumbnail() != nil }
        try expect(requested == [id] && thumbnail()?.size == NSSize(width: 220, height: 120),
                   "A visible image gets its bounded preview from the SQLite payload")
    }

    private static func checkVisibleTimestamps(named: ClipSummary, photo: ClipSummary, image: NSImage) throws {
        let date = named.createdAt.formatted(date: .numeric, time: .omitted)
        let clock = named.createdAt.formatted(date: .omitted, time: .shortened)
        let tomorrow = Calendar.current.date(byAdding: .day, value: 1, to: named.createdAt)!
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        for style in HistoryPanelStyle.allCases {
            let history = HistoryWindow()
            guard let window = history.window, let root = window.contentView,
                  let table = descendants(root).compactMap({ $0 as? NSTableView }).first(where: { $0.doubleAction != nil }),
                  let grid = descendants(root).compactMap({ $0 as? NSCollectionView }).first
            else { throw Failure(message: "Missing history controls") }
            window.alphaValue = 0
            window.ignoresMouseEvents = true
            window.setContentSize(NSSize(width: 446, height: 460))
            var reads = 0, thumbnails = 0
            history.resolveStyle = { _ in style }
            history.onFilter = { _, _, _, _ in reads += 1; return [named, photo] }
            history.onThumbnail = { _ in thumbnails += 1; return image }
            history.navigate(.all, search: style == .rich ? "Notes" : "")
            window.orderBack(nil)
            defer { window.orderOut(nil) }
            root.layoutSubtreeIfNeeded()
            func card(_ row: Int) -> NSView? {
                if style == .grid { return grid.item(at: IndexPath(item: row, section: 0))?.view }
                return table.view(atColumn: 0, row: row, makeIfNecessary: true)
            }
            guard let first = card(0), let second = card(1), thumbnails > 0 else {
                throw Failure(message: "Missing timestamp fixtures in \(style)")
            }
            let labels = [first, second].flatMap(descendants).compactMap { $0 as? NSTextField }
                .filter { !$0.isHidden && $0.stringValue == date }
            let requests = (reads, thumbnails)
            let tip = first.toolTip
            history.updateCandidateModifiers(.command)
            history.refreshVisibleTimestamps(now: named.createdAt)
            root.layoutSubtreeIfNeeded()
            try expect(labels.count == 2 && labels.allSatisfy { $0.stringValue == clock }
                       && history.candidateShortcut(at: 0) == "⌘ 1" && history.selectedEntries() == [named],
                       "A date change restores the clock on existing \(style) cards without changing selection")

            var saved = false
            history.beginTitleEditing(named) { _ in saved = true }
            guard let field = descendants(root).compactMap({ $0 as? NSTextField }).first(where: {
                $0.placeholderString == settingsText("Clip title")
            }), let host = field.superview, let editor = field.currentEditor() else {
                throw Failure(message: "Missing inline title editor in \(style)")
            }
            editor.string = "Unsaved"
            history.refreshVisibleTimestamps(now: tomorrow)
            root.layoutSubtreeIfNeeded()
            let expected = style == .grid
                ? (grid.item(at: IndexPath(item: 0, section: 0)) as? HistoryCard)?.titleEditorFrame(in: host)
                : (first as? HistoryCell)?.titleEditorFrame(in: host)
            try expect(field.frame == expected && field.currentEditor() === editor && editor.string == "Unsaved" && !saved,
                       "The inline title editor follows the new date width and keeps its draft in \(style)")
            try expect(labels.allSatisfy { $0.stringValue == date && $0.frame.width >= $0.fittingSize.width }
                       && first.toolTip == tip && tip?.contains("Fixture") == true
                       && card(0) === first && card(1) === second && (reads, thumbnails) == requests,
                       "Midnight updates existing labels without requesting history or previews in \(style)")
        }
        print("PASS visible timestamps across midnight, preserved selection, previews and active inline title edit")
    }

    private static func checkPlainListThumbnail(photo: ClipSummary, text: ClipSummary, image: NSImage) throws {
        let history = HistoryWindow()
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        guard let window = history.window, let root = window.contentView,
              let table = descendants(root).compactMap({ $0 as? NSTableView }).first(where: { $0.doubleAction != nil })
        else { throw Failure(message: "Missing candidate list") }
        history.resolveStyle = { _ in .compact }
        history.onFilter = { _, _, _, _ in [photo, text] }
        var previewsEnabled = true
        var requested = Set<Int64>()
        history.onThumbnail = { entry in
            requested.insert(entry.id)
            return previewsEnabled ? image : nil
        }
        history.navigate(.all)
        window.alphaValue = 0
        window.ignoresMouseEvents = true
        window.orderFront(nil)
        defer { window.orderOut(nil) }
        for enabled in [true, false, true] {
            previewsEnabled = enabled
            root.layoutSubtreeIfNeeded()
            history.reloadVisiblePreviews()
            root.layoutSubtreeIfNeeded()
            guard let row = table.view(atColumn: 0, row: 0, makeIfNecessary: true) as? HistoryCell,
                  table.view(atColumn: 0, row: 1, makeIfNecessary: true) != nil
            else { throw Failure(message: "Missing visible candidate rows") }
            row.layoutSubtreeIfNeeded()
            let views = descendants(row)
            let images = views.compactMap { $0 as? NSImageView }.filter { !$0.isHidden }
            let showsTitle = views.compactMap { $0 as? NSTextField }.contains { !$0.isHidden && $0.stringValue == photo.title }
            try expect(requested == [photo.id] && showsTitle == !enabled, "Only images request thumbnails, with a text fallback")
            try expect(enabled ? images.count == 1 && images.first?.image === image : images.isEmpty,
                       "Plain rows show the thumbnail without a source icon and refresh as memory pressure changes")
        }
    }
}
