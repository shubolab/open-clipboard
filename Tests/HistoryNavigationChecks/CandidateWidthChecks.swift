import AppKit
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    // A matching attributed range can still sit beyond the last displayed
    // line, or be replaced by the ellipsis on that line.
    private static func displays(_ characters: NSRange, in field: NSTextField) -> Bool {
        guard let cell = field.cell, !field.bounds.isEmpty else { return false }
        let width = min(field.bounds.width, cell.titleRect(forBounds: field.bounds).width)
        let container = NSTextContainer(size: NSSize(width: width, height: ceil(field.bounds.height)))
        container.lineFragmentPadding = 0
        container.maximumNumberOfLines = field.maximumNumberOfLines
        container.lineBreakMode = cell.truncatesLastVisibleLine ? .byTruncatingTail : field.lineBreakMode
        let storage = NSTextStorage(attributedString: field.attributedStringValue)
        let layout = NSLayoutManager()
        storage.addLayoutManager(layout)
        defer { storage.removeLayoutManager(layout) }
        layout.addTextContainer(container)
        let visible = layout.glyphRange(for: container)
        let hit = layout.glyphRange(forCharacterRange: characters, actualCharacterRange: nil)
        guard hit.length > 0, NSIntersectionRange(visible, hit) == hit else { return false }
        for glyph in hit.location..<NSMaxRange(hit) {
            let omitted = layout.truncatedGlyphRange(inLineFragmentForGlyphAt: glyph)
            if omitted.location != NSNotFound && NSLocationInRange(glyph, omitted) { return false }
        }
        return true
    }

    static func checkCandidateWidths(in store: HistoryStore) throws {
        let row = HistoryCell()
        guard let card = row.subviews.first else { throw Failure(message: "Missing candidate card") }
        func resize(_ width: CGFloat) throws {
            row.frame.size = NSSize(width: width + 30, height: 90)
            row.layoutSubtreeIfNeeded()
            try expect(card.bounds.width == width, "Expected a \(width)-point card")
        }
        func record(_ text: String, kind: ClipKind = .text, heading: String? = nil) throws -> ClipSummary {
            let value = kind == .file ? URL(fileURLWithPath: text, isDirectory: false).absoluteString : text
            let format = kind == .file ? "public.file-url" : "public.utf8-plain-text"
            let item = ClipboardItem(representations: [.init(type: format, data: Data(value.utf8))])
            let id = try store.record(.init(kind: kind, title: "Fixture", text: text, payload: .init(items: [item]),
                                            createdAt: Date(timeIntervalSince1970: 1_600_000_000)))
            if let heading { try store.rename(id, title: heading) }
            guard let entry = try store.entry(for: id) else { throw Failure(message: "Missing candidate fixture") }
            return entry
        }
        func field(_ term: String) throws -> NSTextField {
            let labels = card.subviews.compactMap { $0 as? NSTextField }
            guard let result = labels.first(where: { !$0.isHidden && $0.stringValue.contains(term) }) else {
                throw Failure(message: "Missing \(term) at \(card.bounds.width) pt in \(labels.map(\.stringValue))")
            }
            return result
        }
        let prefix = "一二三四五六七八九十甲乙丙丁戊"
        let named = try record(prefix + "目标", heading: "一二三四五标题")
        row.update(named, rich: true, thumbnail: nil)
        func widths(at width: CGFloat) throws -> (heading: CGFloat, body: CGFloat) {
            try resize(width)
            return try (field("标题").frame.width, field("目标").frame.width)
        }
        var before = try widths(at: 206)
        for width in 207...291 {
            let after = try widths(at: CGFloat(width))
            try expect(after.heading >= before.heading && after.body >= before.body,
                       "Widening a rich list to \(width) pt must not shrink its title or body from \(before) to \(after)")
            before = after
        }

        func check(_ entry: ClipSummary, terms: [String], excerpt: NSAttributedString? = nil) throws {
            let original = excerpt.map { NSAttributedString(attributedString: $0) }
            let search = HistoryCardSearch(terms.joined(separator: " "))
            row.update(entry, rich: true, thumbnail: nil, excerpt: excerpt, search: search)
            // Resize the existing result, without reloading its clip or repeating the search.
            for width: CGFloat in [520, 294, 290, 147, 520] {
                try resize(width)
                for term in terms {
                    let label = try field(term)
                    let value = label.attributedStringValue
                    let hit = (value.string as NSString).range(of: term)
                    try expect(displays(hit, in: label),
                               "\(term) is clipped in \(label.frame) at \(width) pt: \(value.string)")
                    try expect((hit.location..<NSMaxRange(hit)).allSatisfy {
                        value.attribute(.backgroundColor, at: $0, effectiveRange: nil) != nil
                    }, "The entire match must be highlighted, including combined characters")
                    let font = value.attribute(.font, at: hit.location, effectiveRange: nil) as? NSFont
                    if let original {
                        let source = (original.string as NSString).range(of: term)
                        let expected = original.attribute(.font, at: source.location, effectiveRange: nil) as? NSFont
                        try expect(font != nil && font == expected && excerpt?.isEqual(to: original) == true,
                                   "Resizing must preserve rich typography and the cached original")
                    } else {
                        try expect(font?.pointSize == NSFont.systemFontSize, "Keep normal label sizes at \(width) pt")
                    }
                    if width == 520 {
                        let full = entry.title.contains(term) ? entry.title : entry.text
                        try expect(value.string == full, "Restore the full text when space returns for \(term)")
                    }
                }
            }
            let stored = try store.entry(for: entry.id)
            try expect(stored == entry, "Changing card width must leave the original title and body intact")
        }
        try check(named, terms: ["标题", "目标"])
        let mixed = try record("本周的会议纪要整理好了，已经发到 Slack 的设计频道。")
        row.update(mixed, rich: true, thumbnail: nil, search: HistoryCardSearch("设计"))
        try resize(187)
        let phrase = try field("设计")
        let context = (phrase.stringValue as NSString).range(of: "Slack 的设计")
        try expect(context.location != NSNotFound && displays(context, in: phrase),
                   "Keep the short word before the match when the full phrase fits")
        let path = "/预算" + prefix + "项目文件归档/报告.pdf"
        try check(record(path, kind: .file), terms: ["预算", "报告"])
        let emoji = "👩🏽‍💻"
        try check(record(prefix + emoji), terms: [emoji])
        let code = prefix + "MATCH!"
        let styled = NSAttributedString(string: code, attributes: [
            .font: NSFont.monospacedSystemFont(ofSize: 12, weight: .medium), .foregroundColor: NSColor.orange
        ])
        try check(record(code, kind: .richText), terms: ["MATCH"], excerpt: styled)
        print("PASS visible matches in narrow cards, full-width restoration, rich text and source icon resizing")
    }
}
