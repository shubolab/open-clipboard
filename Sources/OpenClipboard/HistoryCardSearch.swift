import AppKit
import ClipboardCore

typealias HistoryContextRequest = @MainActor (ClipSummary, String) async -> String?

/// Presentation only. Actions, drag writers and editors always use the original clip.
struct HistoryCardSearch {
    /// Retain only the card-sized text. Prefer the original wording when a
    /// short URL, path or title fits, even after shrinking and growing a cell.
    struct Alternative {
        let original: String?
        let compact: String
        let file: Bool

        init(_ original: String?, compact: String, file: Bool = false) {
            self.original = original.flatMap { $0 != compact && $0.utf16.count <= 512 ? $0 : nil }
            self.compact = compact
            self.file = file
        }
    }

    /// A prepared match belongs to a visible cell, not to the history store.
    /// Keep only the last measurement as the user scrolls or resizes the panel.
    final class Match {
        private let original: NSAttributedString?
        let compact: NSAttributedString
        private let hit: NSRange
        private let split: Int?
        private let nameHit: NSRange?
        private var last: (size: NSSize, lines: Int, value: NSAttributedString)?

        fileprivate init?(search: HistoryCardSearch, original: NSAttributedString?,
                          compact: NSAttributedString, file: Bool = false) {
            let text = compact.string as NSString
            guard let hit = search.firstMatch(in: text) else { return nil }
            self.original = original
            self.compact = compact
            self.hit = hit
            let divider = file ? text.range(of: "/\n").location : NSNotFound
            if divider != NSNotFound, divider >= NSMaxRange(hit), divider + 2 < text.length {
                split = divider
                nameHit = search.firstMatch(in: text.substring(from: divider + 2) as NSString)
            } else {
                split = nil
                nameHit = nil
            }
        }

        func fitting(width: CGFloat, height: CGFloat, lines: Int) -> NSAttributedString {
            let size = NSSize(width: floor(width) - 5, height: floor(height))
            if let last, last.size == size && last.lines == lines { return last.value }
            let value = measure(size, lines: lines)
            last = (size, lines, value)
            return value
        }

        private func measure(_ size: NSSize, lines: Int) -> NSAttributedString {
            guard size.width > 0, size.height > 0 else { return compact }
            if let original, fits(original, in: size, lines: lines) { return original }
            if fits(compact, in: size, lines: lines) { return compact }
            if let split {
                // A long matched directory must not consume the filename's line.
                let name = compact.attributedSubstring(from: NSRange(location: split + 2, length: compact.length - split - 2))
                let folder = compact.attributedSubstring(from: NSRange(location: 0, length: split))
                let filename = nameHit.map { focused(name, around: $0, width: size.width) } ?? name
                if lines == 1 || size.height < 2 * lineHeight(compact) {
                    return nameHit == nil ? focused(folder, around: hit, width: size.width) : filename
                }
                let divider = NSAttributedString(string: "/\n", attributes: compact.attributes(at: split, effectiveRange: nil))
                let heading = focused(folder, around: hit, width: size.width - ceil(divider.size().width), singleLine: true)
                let result = NSMutableAttributedString(attributedString: heading)
                result.append(divider)
                result.append(filename)
                return result
            }
            return focused(compact, around: hit, width: size.width)
        }

        private func lineHeight(_ value: NSAttributedString) -> CGFloat {
            let font = value.attribute(.font, at: 0, effectiveRange: nil) as? NSFont ?? .systemFont(ofSize: NSFont.systemFontSize)
            return ceil(font.ascender - font.descender + font.leading)
        }

        private func fits(_ value: NSAttributedString, in size: NSSize, lines: Int) -> Bool {
            if !value.string.contains(where: \.isNewline), ceil(value.size().width) <= size.width { return true }
            guard lines > 1 else { return false }
            let bounds = value.boundingRect(with: NSSize(width: size.width, height: .greatestFiniteMagnitude),
                                            options: [.usesLineFragmentOrigin, .usesFontLeading])
            return ceil(bounds.height) <= min(size.height, CGFloat(lines) * lineHeight(value))
        }

        // The ordinary excerpt has already bounded the prefix to a few
        // characters. Measure those glyphs in their actual fonts, avoiding
        // truncation in the middle of emoji and combining sequences.
        private func focused(_ value: NSAttributedString, around range: NSRange, width: CGFloat,
                             singleLine: Bool = false) -> NSAttributedString {
            if singleLine && ceil(value.size().width) <= width { return value }
            let text = value.string as NSString
            let match = value.attributedSubstring(from: range)
            let end = NSMaxRange(range)
            let font = value.attribute(.font, at: range.location, effectiveRange: nil) as? NSFont
            let dots = NSAttributedString(string: "…", attributes: [.font: font ?? .systemFont(ofSize: NSFont.systemFontSize)])
            let reserve = ceil(dots.size().width)
            let trailing = end < value.length ? reserve : 0
            let prefixWidth = width - ceil(match.size().width) - trailing
            guard prefixWidth >= 0 else { return match }
            var start = range.location
            if start > 0 {
                let prefix = value.attributedSubstring(from: NSRange(location: 0, length: start))
                if ceil(prefix.size().width) <= prefixWidth, !prefix.string.contains(where: \.isNewline) {
                    start = 0
                } else {
                    var space = prefixWidth - reserve
                    while space > 0 && start > 0 {
                        let prior = text.rangeOfComposedCharacterSequence(at: start - 1)
                        let glyph = value.attributedSubstring(from: prior)
                        space -= ceil(glyph.size().width)
                        guard space >= 0, !glyph.string.contains(where: \.isNewline) else { break }
                        start = prior.location
                    }
                }
            }
            if start == 0 && !singleLine { return value }
            let result = NSMutableAttributedString()
            if start > 0 && prefixWidth >= reserve { result.append(dots) }
            let limit = singleLine ? end : value.length
            result.append(value.attributedSubstring(from: NSRange(location: start, length: limit - start)))
            if singleLine && end < value.length { result.append(dots) }
            return result
        }
    }

    private func firstMatch(in text: NSString) -> NSRange? {
        terms.compactMap { first($0, in: text) }.min { $0.location < $1.location }
    }

    func match(_ source: Alternative, font: NSFont, ink: NSColor) -> Match? {
        Match(search: self, original: source.original.map { label($0, font: font, ink: ink) },
              compact: label(source.compact, font: font, ink: ink), file: source.file)
    }

    func match(_ styled: NSAttributedString) -> Match? {
        let compact = marked(styled, reposition: true)
        let original = compact.string != styled.string && styled.length <= 512 ? marked(styled) : nil
        return Match(search: self, original: original, compact: compact)
    }

    private let terms: [String]
    let query: String
    let load: HistoryContextRequest?
    private static let locale = Locale(identifier: "en_US_POSIX")
    private static let options: NSString.CompareOptions = [.caseInsensitive, .diacriticInsensitive, .widthInsensitive]

    init?(_ query: String, load: HistoryContextRequest? = nil) {
        guard !query.isEmpty else { return nil }
        // Keep per-cell rendering bounded even when the user pastes an essay into search.
        terms = HistoryStore.searchTerms(query).prefix(16).map(String.init)
        guard !terms.isEmpty else { return nil }
        self.query = String(decoding: query.utf8.prefix(4_096), as: UTF8.self)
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
        guard load != nil else { return nil }
        // Older link imports can keep the original short excerpt while
        // additional addresses are available only through the search index.
        let text = entry.text ?? ""
        guard entry.kind == .link || text.utf8.count >= 4096 else { return nil }
        // A later file can match more terms than the first, even when
        // every word occurs somewhere in the first few paths.
        if entry.kind == .file { return text.hasPrefix("/") ? query : nil }
        guard [.text, .richText, .link].contains(entry.kind) else { return nil }
        return terms.first { first($0, in: heading as NSString) == nil && first($0, in: text as NSString) == nil }
    }

    func matchingFile(in paths: String) -> String? {
        var match = FileSearchMatch(query)
        for (index, part) in paths.components(separatedBy: "\n/").enumerated() {
            match.include(index == 0 ? part : "/" + part)
            if match.isComplete { break }
        }
        return match.path
    }

    func fileCaption(_ path: String, in paths: String, truncated: Bool) -> String {
        let name = (path as NSString).lastPathComponent
        let count = paths.components(separatedBy: "\n/").count
        let suffix = count > 1 ? " · " + uiText(truncated ? "%lld+ items" : "%lld items", Int64(count)) : ""
        let parent = (path as NSString).deletingLastPathComponent
        // A filename alone cannot distinguish e.g. "April/Report.pdf"
        // from "May/Report.pdf" when the user searches for "May pdf".
        for term in terms where first(term, in: name as NSString) == nil {
            guard let hit = first(term, in: path as NSString),
                  let range = Range(hit, in: path) else { continue }
            if NSMaxRange(hit) > parent.utf16.count { return snippet(path) + suffix }
            let before = path[..<range.lowerBound]
            let after = path[range.upperBound...]
            let start = before.lastIndex(of: "/").map { path.index(after: $0) } ?? path.startIndex
            let end = after.firstIndex(of: "/") ?? path.endIndex
            let folder = String(path[start..<end])
            return snippet(folder, heading: true) + "/\n" + snippet(name) + suffix
        }
        return snippet(name) + suffix
    }

    func matches(_ value: String) -> Bool {
        terms.contains { first($0, in: value as NSString) != nil }
    }

    // The header is one line. In a two-line card, several short lines
    // before a hit can hide it even when it is close to the beginning.
    private func start(in source: NSString, heading: Bool) -> Int {
        guard let hit = firstMatch(in: source)?.location, hit > 0 else { return 0 }
        let text = source.substring(to: hit)
        if text.count <= (heading ? 5 : 15), !text.contains(where: \.isNewline) { return 0 }
        let tail = text.suffix(heading ? 3 : 6)
        let prefix = tail.lastIndex(where: \.isNewline).map { tail[tail.index(after: $0)...] } ?? tail
        guard !prefix.allSatisfy(\.isWhitespace) else { return hit }
        // Avoid starting with "…lack" when the short word "Slack" fits.
        // Do not walk back through an entire identifier or a long URL.
        func isWord(_ c: Character) -> Bool { c.isASCII && (c.isLetter || c.isNumber || c == "_") }
        var length = prefix.utf16.count
        if let first = prefix.first, isWord(first) {
            let previous = text[..<prefix.startIndex].suffix(10).reversed().prefix(while: isWord)
            if previous.count < 10 { length += previous.count }
        }
        return hit - length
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
