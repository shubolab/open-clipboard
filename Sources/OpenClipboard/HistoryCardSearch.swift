import AppKit
import ClipboardCore

typealias HistoryContextRequest = @MainActor (ClipSummary, String) async -> String?

/// Presentation only. Actions, drag writers and editors always use the original clip.
struct HistoryCardSearch {
    /// Keep short URLs and titles intact when they fit. No measurement
    /// of very long or unrelated text is needed while scrolling.
    struct Alternative {
        let original: String
        let compact: String

        init?(_ original: String, compact: String) {
            guard original != compact, original.utf16.count <= 512 else { return nil }
            self.original = original
            self.compact = compact
        }

        func fitting(width: CGFloat, height: CGFloat, lines: Int, font: NSFont) -> String {
            let available = width - 5
            guard available > 0 else { return compact }
            let attributes: [NSAttributedString.Key: Any] = [.font: font]
            let value = original as NSString
            if value.size(withAttributes: attributes).width <= available,
               !original.contains(where: \.isNewline) { return original }
            guard lines > 1 else { return compact }
            let bounds = value.boundingRect(with: NSSize(width: available, height: .greatestFiniteMagnitude),
                                            options: [.usesLineFragmentOrigin, .usesFontLeading], attributes: attributes)
            let lineHeight = ceil(font.ascender - font.descender + font.leading)
            return ceil(bounds.height) <= min(height, CGFloat(lines) * lineHeight) ? original : compact
        }
    }

    private let terms: [String]
    let load: HistoryContextRequest?
    private static let locale = Locale(identifier: "en_US_POSIX")
    private static let options: NSString.CompareOptions = [.caseInsensitive, .diacriticInsensitive, .widthInsensitive]

    init?(_ query: String, load: HistoryContextRequest? = nil) {
        guard !query.isEmpty else { return nil }
        // Keep per-cell rendering bounded even when the user pastes an essay into search.
        terms = HistoryStore.searchTerms(query).prefix(16).map(String.init)
        guard !terms.isEmpty else { return nil }
        self.load = load
    }

    private func first(_ term: String, in text: NSString, from start: Int = 0) -> NSRange? {
        guard start < text.length else { return nil }
        let range = text.range(of: term, options: Self.options,
                               range: NSRange(location: start, length: text.length - start), locale: Self.locale)
        guard range.location != NSNotFound, range.length > 0 else { return nil }
        return text.rangeOfComposedCharacterSequences(for: range)
    }

    func missingTerm(in entry: ClipSummary, heading: String) -> String? {
        guard load != nil, [.text, .richText, .link].contains(entry.kind),
              let text = entry.text, text.utf8.count >= 4096 else { return nil }
        return terms.first { first($0, in: heading as NSString) == nil && first($0, in: text as NSString) == nil }
    }

    func matches(_ value: String) -> Bool {
        terms.contains { first($0, in: value as NSString) != nil }
    }

    // The header is one line. In a two-line card, several short lines
    // before a hit can hide it even when it is close to the beginning.
    private func start(in source: NSString, heading: Bool) -> Int {
        guard let hit = terms.compactMap({ first($0, in: source)?.location }).min(), hit > 0 else { return 0 }
        let text = source.substring(to: hit)
        if text.count <= (heading ? 5 : 15), !text.contains(where: \.isNewline) { return 0 }
        let tail = text.suffix(heading ? 3 : 6)
        let prefix = tail.lastIndex(where: \.isNewline).map { tail[tail.index(after: $0)...] } ?? tail
        return prefix.allSatisfy(\.isWhitespace) ? hit : hit - prefix.utf16.count
    }

    func snippet(_ value: String, heading: Bool = false) -> String {
        let source = value as NSString
        let offset = start(in: source, heading: heading)
        guard offset > 0 else { return String(value.prefix(512)) }
        return "…" + String(source.substring(from: offset).prefix(512))
    }

    /// Work on a copy of the prepared text so dark-mode adaptation, syntax
    /// colors and original emphasis stay intact outside the matched spans.
    func marked(_ original: NSAttributedString, reposition: Bool = false) -> NSAttributedString {
        let offset = reposition ? start(in: original.string as NSString, heading: false) : 0
        let result = NSMutableAttributedString(attributedString: original)
        if offset > 0 { result.replaceCharacters(in: NSRange(location: 0, length: offset), with: "…") }
        let text = result.string as NSString
        var remaining = 32
        for word in terms {
            var start = 0
            while remaining > 0, let range = first(word, in: text, from: start) {
                result.addAttributes([.backgroundColor: NSColor(srgbRed: 1, green: 0.85, blue: 0.32, alpha: 1),
                                      .foregroundColor: NSColor.black], range: range)
                start = NSMaxRange(range)
                remaining -= 1
            }
        }
        return result
    }

    func label(_ text: String, font: NSFont, ink: NSColor) -> NSAttributedString {
        marked(NSAttributedString(string: text, attributes: [.font: font, .foregroundColor: ink]))
    }
}
