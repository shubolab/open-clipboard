import AppKit
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkPreviewMatchHighlights() throws {
        func background(_ view: NSTextView, at offset: Int) -> NSColor? {
            view.layoutManager?.temporaryAttribute(.backgroundColor, atCharacterIndex: offset,
                                                    effectiveRange: nil) as? NSColor
        }

        let frame = NSRect(x: 0, y: 0, width: 440, height: 220)
        let text = NSTextView(frame: frame)
        text.isEditable = false
        let prefix = "👨‍👩‍👧‍👦 "
        let first = "Cafe\u{301}４２"
        let value = prefix + first + " 预算 CAFE42"
        let offset = prefix.utf16.count
        let middle = offset + first.utf16.count + 1
        let last = value.utf16.count - 6
        text.textStorage?.setAttributedString(NSAttributedString(string: value, attributes: [
            .foregroundColor: NSColor.systemPurple, .backgroundColor: NSColor.systemGray,
            .font: NSFont.monospacedSystemFont(ofSize: 12, weight: .regular)
        ]))
        // TextKit installs fallback fonts for emoji and full-width characters
        // on first layout. Compare the same laid-out text before and after a jump.
        if let container = text.textContainer { text.layoutManager?.ensureLayout(for: container) }
        let source = NSAttributedString(attributedString: text.attributedString())
        let selection = NSRange(location: offset, length: first.utf16.count)
        text.setSelectedRange(selection)
        PreviewTextMatches.apply("预算  cafe42\nCAFÉ42", to: text, reveal: false)
        guard let active = background(text, at: offset), let other = background(text, at: middle) else {
            throw Failure(message: "Missing preview highlights on folded text or later keywords")
        }
        try expect(active != other && background(text, at: last) == other && background(text, at: 0) == nil
                   && (offset..<(middle - 1)).allSatisfy { background(text, at: $0) == active },
                   "Highlight complete UTF-16 spans and start in document order regardless of term order")
        try expect(PreviewTextMatches.move(in: text, backwards: true) && background(text, at: last) == active
                   && PreviewTextMatches.move(in: text, backwards: false) && background(text, at: offset) == active
                   && PreviewTextMatches.move(in: text, backwards: false) && background(text, at: middle) == active,
                   "Previous and next wrap across distinct matches")
        try expect(text.selectedRange() == selection && text.attributedString().isEqual(to: source),
                   "Finding a match leaves selection, syntax colors and copyable attributes unchanged")
        PreviewTextMatches.apply(nil, to: text)
        try expect(background(text, at: offset) == nil && background(text, at: middle) == nil
                   && background(text, at: last) == nil && !PreviewTextMatches.move(in: text, backwards: true),
                   "Clearing the query also clears match navigation")
        let terms = (1...16).map { "unused\($0)" } + ["预算"]
        PreviewTextMatches.apply(terms.joined(separator: " "), to: text, reveal: false)
        try expect(!PreviewTextMatches.move(in: text, backwards: false), "Use the same 16 terms as the candidate card")

        let adaptive = AdaptiveRichTextView(frame: frame)
        adaptive.appearance = NSAppearance(named: .darkAqua)
        adaptive.setPreview(source)
        adaptive.setSelectedRange(selection)
        PreviewTextMatches.apply("cafe42", to: adaptive, reveal: false)
        PreviewTextMatches.move(in: adaptive, backwards: false)
        adaptive.adaptsToDarkAppearance = false
        if let container = adaptive.textContainer { adaptive.layoutManager?.ensureLayout(for: container) }
        try expect(background(adaptive, at: last) == active && background(adaptive, at: offset) == other
                   && adaptive.attributedString().isEqual(to: source) && adaptive.selectedRange() == selection,
                   "Rich text appearance changes preserve the current match, original colors and selection")
        adaptive.setPreview(NSAttributedString(string: "new"))
        try expect(!PreviewTextMatches.move(in: adaptive, backwards: false), "Replacing rich text discards old ranges")

        text.string = String(repeating: "x", count: 300)
        PreviewTextMatches.apply("x", to: text, reveal: false)
        try expect(background(text, at: 299) == nil && PreviewTextMatches.move(in: text, backwards: true)
                   && background(text, at: 299) == active && PreviewTextMatches.move(in: text, backwards: false)
                   && background(text, at: 0) == active, "Limit painted matches while keeping the entire text navigable")

        text.string = "head" + String(repeating: " ", count: 48_000) + "tail"
        PreviewTextMatches.apply("head", to: text, reveal: false)
        PreviewTextMatches.apply("tail", to: text, reveal: false)
        let deadline = Date().addingTimeInterval(2)
        while background(text, at: 48_004) == nil && Date() < deadline {
            RunLoop.main.run(until: Date().addingTimeInterval(0.01))
        }
        try expect(background(text, at: 48_004) == active && background(text, at: 0) == nil,
                   "Only the newest background search can decorate long previews")
        print("PASS preview match highlights, navigation, selection, rich appearance and long searches")
    }
}
