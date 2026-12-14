import CSQLite
import Foundation

/// Pick the same file for the search card and the initial preview. Prefer
/// more of the query, then hits in the filename, then clipboard order.
package struct FileSearchMatch {
    private let words: [String]
    package private(set) var path: String?
    private var score = (0, 0)

    package init(_ query: String) {
        words = HistoryStore.searchTerms(query).prefix(16).map(String.init)
    }

    @discardableResult
    package mutating func include(_ candidate: String) -> Bool {
        guard !words.isEmpty, candidate.hasPrefix("/"), candidate.utf8.count <= 16_384 else { return false }
        let name = HistoryStore.fold((candidate as NSString).lastPathComponent)
        let full = HistoryStore.fold(candidate)
        var hits = 0, filenameHits = 0
        for word in words {
            if full.contains(word) { hits += 1 }
            if name.contains(word) { filenameHits += 1 }
        }
        guard (hits, filenameHits) > score else { return false }
        score = (hits, filenameHits)
        path = candidate
        return true
    }

    package var isComplete: Bool { score.1 == words.count }
}

extension HistoryStore {
    /// Resolve one visible search hit off the UI thread. The folded search
    /// index cannot supply either the original characters or their offsets.
    package func searchContext(for entry: ClipSummary, term: String) throws -> String? {
        try Task.checkCancellation()
        guard [.text, .richText, .link, .file].contains(entry.kind),
              term.utf8.count <= 4_096, term.contains(where: { !$0.isWhitespace }) else { return nil }
        do {
            guard let reader = try ifAvailable({ try databaseReader(cancellation: nil) }),
                  let version = try contextVersion(for: entry, on: reader) else { return nil }
            try Task.checkCancellation()
            let result = try originalContext(for: entry, term: term, on: reader)
            try Task.checkCancellation()
            guard let result else { return nil }
            // A same-length edit in the middle of a large clip can leave both
            // its summary and its sampled fingerprint unchanged.
            return try ifAvailable {
                guard try contextVersion(for: entry, on: connection) == version else { return nil }
                try Task.checkCancellation()
                return result
            }
        } catch HistoryStoreError.sqlite(let code, _) where code == SQLITE_BUSY || code == SQLITE_LOCKED {
            return nil
        } catch HistoryStoreError.unreadablePayload {
            return nil
        }
    }

    struct ContextVersion: Equatable, Sendable {
        let fingerprint: Int64
        let revision: String?
    }

    func contextVersion(for entry: ClipSummary, on database: SQLiteConnection,
                        matching expected: ContextVersion? = nil) throws -> ContextVersion? {
        let row = try database.statement("""
            SELECT \(Self.summaryColumns), c.fingerprint, l.revision FROM clips c
            LEFT JOIN clip_payload_layouts l ON l.clip_id = c.id
            WHERE c.id = ? AND \(Self.visible)
            """, [.integer(entry.id)])
        guard try row.next() else { return nil }
        let version = ContextVersion(fingerprint: row.integer(11), revision: row.text(12))
        if let expected {
            // A pinned preview can outlive a rename, pin or reuse. Validate
            // the payload it opened, including same-size edits to its middle.
            guard version == expected, row.text(1) == entry.kind.rawValue,
                  row.integer(8) == Int64(entry.byteCount) else { return nil }
            if version.revision == nil, row.text(3) != entry.text { return nil }
        } else {
            guard try summary(row) == entry else { return nil }
        }
        return version
    }

    private func originalContext(for entry: ClipSummary, term: String, on reader: SQLiteConnection) throws -> String? {
        if entry.kind == .link {
            // The local link-group parser supplies a bounded original body.
            // Its plain-text fallback may contain only the first URL.
            let fields = try reader.statement("""
                SELECT body_mode, body FROM clip_pastenow_fields
                WHERE clip_id = ? AND imported = 0 AND body_mode IN (1, 3)
                """, [.integer(entry.id)])
            if try fields.next(), let text = fields.integer(0) == PasteNowBodyMode.excerpt.rawValue
                ? entry.text : fields.text(1), let hit = Self.context(in: text, term: term, first: true, last: true) {
                return hit
            }
        }

        let blob = try PayloadBlob(reader: reader, id: entry.id)
        guard let items = try blob.formats() else { return nil }
        // Imported compatibility fields may still contain just the first label.
        // Recover original spelling for a later hit without loading any icon.
        if entry.kind == .link, let provider = ifAvailable({ groupedLinkTextProvider }),
           let payload = try Self.linkGroupPayload(items, from: blob), let text = provider(payload),
           let hit = Self.context(in: text, term: term, first: true, last: true) {
            return hit
        }
        if entry.kind == .file {
            // A file search needs all the terms to choose among similarly
            // named paths. Never decode image snapshots or plain fallbacks.
            var match = FileSearchMatch(term)
            var budget = 4 * 1_048_576
            for item in items {
                try Task.checkCancellation()
                // Prefer native URLs even if a very large compatibility list
                // precedes them. Resolve that list only when no URL was usable.
                var foundURL = false
                for type in ["public.file-url", "NSFilenamesPboardType"] {
                    for format in item where format.type == type {
                        guard format.range.count <= budget else { return match.path }
                        budget -= format.range.count
                        let reference = ClipboardRepresentation(type: type, data: try blob.data(format.range))
                        var candidate = match
                        let valid = try Self.visitLegacyFilePaths([reference]) { path in
                            try Task.checkCancellation()
                            foundURL = true
                            candidate.include(path)
                            return !candidate.isComplete
                        }
                        if valid { match = candidate }
                        if match.isComplete { return match.path }
                        if type == "NSFilenamesPboardType" { break }
                    }
                    if foundURL { break }
                }
            }
            return match.path
        }
        for item in items {
            guard let plain = item.first(where: { $0.type == "public.utf8-plain-text" }) else { continue }
            if let result = try Self.context(in: blob, range: plain.range, term: term) { return result }
        }
        return nil
    }

    private static func context(in blob: PayloadBlob, range: Range<Int>, term: String) throws -> String? {
        try scanText(range: range, termBytes: term.utf8.count, read: { try blob.data($0) }) { text, offset, last in
            context(in: text, term: term, first: offset == 0, last: last)
        }
    }

    static func scanText<T>(range: Range<Int>, termBytes: Int, backwards: Bool = false,
                            read: (Range<Int>) throws -> Data,
                            find: (String, Int, Bool) -> T?) throws -> T? {
        // Overlap includes room for width/diacritic variations, the match
        // and its surrounding graphemes, even when a scalar straddles a read.
        let overlap = 4_096 + 8 * min(4_096, termBytes)
        var lower = range.lowerBound, upper = range.upperBound
        while lower < upper {
            try Task.checkCancellation()
            let start = backwards ? max(lower, upper - TextPreviewPage.byteLimit) : lower
            let end = backwards ? upper : min(lower + TextPreviewPage.byteLimit, upper)
            let last = start == lower && end == upper
            let bytes = try read(start..<(end == upper ? end : end + 1))
            var first = 0
            var count = end - start
            if start > lower {
                while first < count, bytes[first] & 0xc0 == 0x80 { first += 1 }
            } else if end < upper {
                while count > 0, bytes[count] & 0xc0 == 0x80 { count -= 1 }
            }
            guard first < count, let text = String(data: bytes[first..<count], encoding: .utf8) else { return nil }
            let offset = start + first - range.lowerBound
            #if canImport(Darwin)
            let result = autoreleasepool { find(text, offset, last) }
            #else
            let result = find(text, offset, last)
            #endif
            if let result { return result }
            guard !last, count - first > overlap else { break }
            if backwards {
                var next = first + overlap
                while next > first, bytes[next] & 0xc0 == 0x80 { next -= 1 }
                upper = start + next
            } else {
                var next = count - overlap
                while next < count, bytes[next] & 0xc0 == 0x80 { next += 1 }
                lower = start + next
            }
        }
        return nil
    }

    static func matchRange(in text: String, term: String, backwards: Bool = false) -> Range<String.Index>? {
        let source = text as NSString
        var options: NSString.CompareOptions = [.caseInsensitive, .diacriticInsensitive, .widthInsensitive]
        if backwards { options.insert(.backwards) }
        let hit = source.range(of: term, options: options,
                               range: NSRange(location: 0, length: source.length), locale: Locale(identifier: "en_US_POSIX"))
        guard hit.location != NSNotFound, hit.length > 0 else { return nil }
        return Range(source.rangeOfComposedCharacterSequences(for: hit), in: text)
    }

    private static func context(in text: String, term: String, first: Bool, last: Bool) -> String? {
        guard let match = matchRange(in: text, term: term) else { return nil }
        let lower = text.index(match.lowerBound, offsetBy: -6, limitedBy: text.startIndex) ?? text.startIndex
        let upper = text.index(match.upperBound, offsetBy: 160, limitedBy: text.endIndex) ?? text.endIndex
        // Retry near the boundary in the next window with its complete suffix.
        guard first || lower > text.startIndex, last || upper < text.endIndex else { return nil }
        let slice = text[lower..<upper]
        guard slice.utf8.count <= 16_384 else { return nil }
        let prefix = first && lower == text.startIndex ? "" : "…"
        let suffix = last && upper == text.endIndex ? "" : "…"
        return prefix + String(slice) + suffix
    }
}
