import AppKit
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    private static func checkMergedRichCards(in store: HistoryStore) throws {
        func text(_ value: String, type: String = "public.utf8-plain-text") -> ClipboardRepresentation {
            .init(type: type, data: Data(value.utf8))
        }
        let alpha = "https://alpha.test", beta = "https://beta.test"
        let html = text("<b>Beta</b>", type: "public.html")
        let attachment = ClipboardRepresentation(type: "public.tiff", data: Data(repeating: 0, count: 1_048_576))
        func bookmarks(_ urls: [String]) throws -> ClipboardRepresentation {
            let data = try PropertyListSerialization.data(fromPropertyList: [urls, urls], format: .binary, options: 0)
            return .init(type: LinkTitles.webURLsWithTitles[0], data: data)
        }
        func record(_ kind: ClipKind, _ body: String, _ items: [[ClipboardRepresentation]]) throws -> ClipSummary {
            let payload = ClipboardPayload(items: items.map { ClipboardItem(representations: $0) })
            let id = try store.record(.init(kind: kind, title: "Group", text: body, payload: payload))
            guard let entry = try store.entry(for: id) else { throw Failure(message: "Missing merged card") }
            return entry
        }
        let joined = alpha + "\n" + beta
        let groups = try [
            record(.richText, "Alpha\nBeta", [[text("Alpha")], [html]]),
            record(.richText, "Beta\nAlpha", [[html, attachment], [text("Alpha")]]),
            record(.link, joined, [[text(alpha, type: "public.url")], [text(beta, type: "public.url"), html]]),
            record(.link, joined, [[bookmarks([alpha, beta]), html, attachment]])
        ]
        let search = HistoryCardSearch("alpha beta")
        for entry in groups {
            let selected = try RichCardSource.read(entry, in: store)
            try expect(selected == nil, "Do not style a combined excerpt from an individual item")
            let row = HistoryCell(), tile = HistoryCard()
            row.update(entry, rich: true, thumbnail: nil, search: search)
            tile.update(entry, image: nil, search: search)
            let cards: [NSView] = [row.subviews[0], tile.view]
            for card in cards {
                let fields = card.subviews.compactMap { $0 as? NSTextField }
                guard let body = fields.first(where: { !$0.isHidden && $0.stringValue == entry.text })?.attributedStringValue
                else { throw Failure(message: "Missing merged body in a rich card") }
                for term in ["alpha", "beta"] {
                    let hit = (body.string as NSString).range(of: term, options: .caseInsensitive)
                    try expect(hit.location != NSNotFound && body.attribute(.backgroundColor, at: hit.location,
                                                                          effectiveRange: nil) != nil,
                               "Keep search highlights in both items")
                }
            }
        }
        let one = try record(.link, beta, [[bookmarks([beta]), html, attachment]])
        guard let payload = try RichCardSource.read(one, in: store) else { throw Failure(message: "Missing link style") }
        try expect(payload.byteCount < 4_096 && RichTextPreview.excerpt(payload)?.string == "Beta",
                   "A single bookmark keeps its own rich text without loading alternate image data")
        print("PASS rich list and grid preserve joined text and highlights for multi-item and WebKit clips")
    }

    static func checkRichCards() throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        try checkMergedRichCards(in: store)
        let source = NSMutableAttributedString(string: "let n = 42", attributes: [
            .font: NSFont(name: "Menlo-Regular", size: 13) ?? NSFont.monospacedSystemFont(ofSize: 13, weight: .regular),
            .foregroundColor: NSColor.cyan
        ])
        source.addAttribute(.foregroundColor, value: NSColor.green, range: NSRange(location: 0, length: 3))
        // A code editor can export a document background without any highlighted text ranges.
        let rtf = try source.data(from: NSRange(location: 0, length: source.length), documentAttributes: [
            .documentType: NSAttributedString.DocumentType.rtf, .backgroundColor: NSColor.black
        ])
        let payload = ClipboardPayload(items: [.init(representations: [
            .init(type: NSPasteboard.PasteboardType.rtf.rawValue, data: rtf)
        ])])
        let id = try store.record(.init(kind: .richText, title: "Code", text: "Loading", payload: payload))
        let other = try store.record(.init(kind: .text, title: "Notes", text: "Notes", payload: .init(items: [
            .init(representations: [.init(type: NSPasteboard.PasteboardType.string.rawValue, data: Data("Notes".utf8))])
        ])))
        guard let rich = try store.entry(for: id), let plain = try store.entry(for: other),
              let excerpt = RichTextPreview.excerpt(payload), excerpt.string == source.string else {
            throw Failure(message: "Missing RTF code excerpt")
        }
        let original = NSAttributedString(attributedString: excerpt)
        let mixed = NSMutableAttributedString(string: "Read this", attributes: [.foregroundColor: NSColor.black])
        mixed.addAttribute(.backgroundColor, value: NSColor.yellow, range: NSRange(location: 5, length: 4))

        func waitFor(_ condition: () -> Bool) throws {
            let deadline = ContinuousClock.now + .seconds(12)
            while !condition() {
                if ContinuousClock.now > deadline { throw Failure(message: "Rich text task did not complete") }
                RunLoop.main.run(until: Date(timeIntervalSinceNow: 0.01))
            }
        }

        for grid in [false, true] {
            let row = HistoryCell()
            row.frame = NSRect(x: 0, y: 0, width: 360, height: 90)
            let item = HistoryCard()
            item.view.frame = NSRect(x: 0, y: 0, width: 160, height: 165)
            guard let view = grid ? item.view : row.subviews.first else { throw Failure(message: "Missing card") }
            view.appearance = NSAppearance(named: .aqua)
            let hint = "⌘ 1"
            func update(_ entry: ClipSummary, excerpt: NSAttributedString? = nil, load: HistoryExcerptRequest? = nil) {
                if grid {
                    item.update(entry, image: nil, excerpt: excerpt, loadExcerpt: load)
                    item.setCandidateShortcut(hint)
                    item.view.layoutSubtreeIfNeeded()
                } else {
                    row.update(entry, rich: true, thumbnail: nil, excerpt: excerpt, loadExcerpt: load)
                    row.setCandidateShortcut(hint)
                    row.layoutSubtreeIfNeeded()
                }
            }
            func label(_ text: String) -> NSTextField? {
                view.subviews.compactMap { $0 as? NSTextField }.first { !$0.isHidden && $0.stringValue == text }
            }
            func background() -> NSColor? {
                guard let color = view.layer?.backgroundColor else { return nil }
                return NSColor(cgColor: color)?.usingColorSpace(.sRGB)
            }
            func numberColor() -> NSColor? {
                var color: NSColor?
                view.effectiveAppearance.performAsCurrentDrawingAppearance {
                    color = label(hint)?.textColor?.usingColorSpace(.sRGB)
                }
                return color
            }
            func checkCode() throws {
                guard let card = background(), let number = numberColor(),
                      let body = label(source.string)?.attributedStringValue else {
                    throw Failure(message: "Missing code, shortcut or card color")
                }
                try expect(card.alphaComponent > 0.99 && max(card.redComponent, card.greenComponent, card.blueComponent) < 0.05
                           && min(number.redComponent, number.greenComponent, number.blueComponent) > 0.9,
                           "RTF document black fills the card and its shortcut remains legible")
                let keyword = body.attributes(at: 0, effectiveRange: nil)
                let suffix = body.attributes(at: body.length - 1, effectiveRange: nil)
                guard let green = (keyword[.foregroundColor] as? NSColor)?.usingColorSpace(.sRGB),
                      let cyan = (suffix[.foregroundColor] as? NSColor)?.usingColorSpace(.sRGB) else {
                    throw Failure(message: "Missing syntax colors")
                }
                try expect((keyword[.font] as? NSFont)?.isFixedPitch == true && green.greenComponent > 0.9
                           && green.blueComponent < 0.1 && cyan.greenComponent > 0.9 && cyan.blueComponent > 0.9
                           && excerpt.isEqual(to: original), "Keep monospace and bright syntax colors without editing cached text")
            }

            update(plain)
            guard let base = background(), let baseNumber = numberColor() else { throw Failure(message: "Missing plain card") }
            update(rich, excerpt: excerpt)
            try checkCode()
            update(rich, excerpt: mixed)
            let shown = label(mixed.string)?.attributedStringValue
            try expect(background() == base && numberColor() == baseNumber
                       && shown?.attribute(.backgroundColor, at: 0, effectiveRange: nil) == nil
                       && shown?.attribute(.backgroundColor, at: 5, effectiveRange: nil) != nil,
                       "A bright local highlight stays on its own words")

            var waiting: CheckedContinuation<Void, Never>?
            var cancelled: Bool?
            update(rich, load: { _ in
                await withCheckedContinuation { waiting = $0 }
                cancelled = Task.isCancelled
                return excerpt
            })
            try waitFor { waiting != nil }
            if grid { item.prepareForReuse() }
            update(plain)
            waiting?.resume()
            try waitFor { cancelled != nil }
            try expect(cancelled == true && label("Notes") != nil && background() == base && numberColor() == baseNumber,
                       "Late rich text cannot overwrite a reused card or tint its shortcut")

            var requested = [Int64]()
            update(rich, load: { entry in
                requested.append(entry.id)
                return excerpt
            })
            try expect(requested.isEmpty && label("Loading") != nil, "Show plain text before the asynchronous read")
            try waitFor { label(source.string) != nil }
            try expect(requested == [id], "Request only the visible excerpt")
            try checkCode()
            if grid { item.prepareForReuse() } else { row.prepareForReuse() }
            update(plain)
            try expect(label("Notes") != nil && background() == base && numberColor() == baseNumber,
                       "Reusing a code card restores the ordinary background and shortcut")
        }
        print("PASS rich list and grid code colors, local highlights, asynchronous updates and reuse")
    }
}
