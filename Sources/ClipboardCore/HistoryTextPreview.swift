import Foundation

/// A page holds only its displayed text and enough information to reopen the
/// same revision. No read transaction stays open while a preview is pinned.
public struct TextPreviewPage: Sendable {
    package static let byteLimit = 64 * 1024
    public let text: String
    public let index: Int
    public let count: Int
    public var hasPrevious: Bool { index > 0 }
    public var hasNext: Bool { index + 1 < count }
    fileprivate let id: Int64
    fileprivate let version: HistoryStore.ContextVersion
    fileprivate let shift: Int
    package let start: Int

    fileprivate func displayRange(for hit: Range<Int>) -> NSRange? {
        guard hit.lowerBound >= start, hit.upperBound <= start + text.utf8.count else { return nil }
        let lower = text.utf8.index(text.startIndex, offsetBy: hit.lowerBound - start)
        let upper = text.utf8.index(lower, offsetBy: hit.count)
        return NSRange(lower..<upper, in: text)
    }
}

extension HistoryStore {
    private func readPreview<T>(for entry: ClipSummary, from current: TextPreviewPage? = nil,
                                _ work: (PayloadBlob, ContextVersion) throws -> T?) throws -> T? {
        try Task.checkCancellation()
        if let current, current.id != entry.id { return nil }
        let reader = try synchronized { try databaseReader(cancellation: nil) }
        guard let version = try contextVersion(for: entry, on: reader, matching: current?.version) else { return nil }
        let blob = try PayloadBlob(reader: reader, id: entry.id)
        guard let value = try work(blob, version) else { return nil }
        try Task.checkCancellation()
        return try synchronized {
            try contextVersion(for: entry, on: connection, matching: current?.version) == version ? value : nil
        }
    }

    /// Check the total before fetching any data. A clip may have a small HTML
    /// or RTF representation and a very large alternate image of the same text.
    package func previewFormats(for entry: ClipSummary, including allows: (String, Int) -> Bool,
                                maximumBytes: Int) throws -> ClipboardPayload? {
        try readPreview(for: entry) { blob, _ in
            guard maximumBytes >= 0, let items = try blob.formats() else { return nil }
            let selected = items.map { $0.filter { allows($0.type, $0.range.count) } }
            var remaining = maximumBytes
            for item in selected {
                for format in item {
                    remaining -= format.range.count
                    if remaining < 0 { return nil }
                }
            }
            guard selected.contains(where: { !$0.isEmpty }) else { return nil }
            return try ClipboardPayload(items: selected.map { formats in
                try ClipboardItem(representations: formats.map { format in
                    try Task.checkCancellation()
                    return ClipboardRepresentation(type: format.type, data: try blob.data(format.range))
                })
            })
        }
    }

    public func textPreviewPage(for entry: ClipSummary, query: String? = nil,
                                 from current: TextPreviewPage? = nil, index: Int? = nil) throws -> TextPreviewPage? {
        // Repeated items may share a data object in the binary plist. Its
        // encoded size is not an upper bound on the joined preview length.
        guard entry.kind == .text || entry.kind == .richText else { return nil }
        return try readPreview(for: entry, from: current) { blob, version in
            guard let source = try TextPreviewSource(blob: blob), source.range.count > TextPreviewPage.byteLimit else { return nil }
            if current == nil, let query,
               let hit = try Self.previewMatch(in: source, range: source.range, query: query, backwards: false) {
                let layout = Self.previewLayout(around: hit.lowerBound)
                return try Self.page(in: source, id: entry.id, version: version, shift: layout.shift, index: index ?? layout.index)
            }
            return try Self.page(in: source, id: entry.id, version: version,
                                 shift: current?.shift ?? 0, index: index ?? current?.index ?? 0)
        }
    }

    /// Continue from the displayed UTF-16 hit. The source is byte-addressed and
    /// only the matched page is decoded for display. A missing result indicates
    /// a stale preview, whereas a missing highlight means no body term matched.
    package func textPreviewMatch(for entry: ClipSummary, query: String, from current: TextPreviewPage,
                                  after active: NSRange?, backwards: Bool) throws -> (page: TextPreviewPage, hit: NSRange?)? {
        try readPreview(for: entry, from: current) { blob, version in
            guard let source = try TextPreviewSource(blob: blob) else { return nil }
            let edge: Int
            if let active {
                guard let range = Range(active, in: current.text) else { return nil }
                let position = backwards ? range.lowerBound : range.upperBound
                edge = current.start + current.text[..<position].utf8.count
            } else {
                edge = current.start + (backwards ? current.text.utf8.count : 0)
            }
            let end = source.range.upperBound
            guard (0...end).contains(edge) else { return nil }
            let before = 0..<edge, after = edge..<end
            for scope in (backwards ? [before, after] : [after, before]) where !scope.isEmpty {
                guard let hit = try Self.previewMatch(in: source, range: scope, query: query, backwards: backwards) else {
                    continue
                }
                if let range = current.displayRange(for: hit) { return (current, range) }
                let stride = TextPreviewPage.byteLimit
                let index = (hit.lowerBound + current.shift) / stride
                if let page = try Self.page(in: source, id: entry.id, version: version, shift: current.shift, index: index),
                   let range = page.displayRange(for: hit) { return (page, range) }
                // A hit spanning a cut needs a new boundary. Leave all other
                // jumps on the existing grid so arrow navigation stays stable.
                let layout = Self.previewLayout(around: hit.lowerBound)
                guard let page = try Self.page(in: source, id: entry.id, version: version,
                                               shift: layout.shift, index: layout.index),
                      let range = page.displayRange(for: hit) else { return nil }
                return (page, range)
            }
            return (current, nil)
        }
    }

    private static func previewLayout(around offset: Int) -> (shift: Int, index: Int) {
        let stride = TextPreviewPage.byteLimit
        // Keep some preceding context and avoid a sliver before the first cut.
        var start = max(0, offset - 4_096)
        if start % stride < 4_096 { start -= start % stride }
        let shift = (stride - start % stride) % stride
        return (shift, (start + shift) / stride)
    }

    private static func page(in source: TextPreviewSource, id: Int64, version: ContextVersion,
                             shift: Int, index: Int) throws -> TextPreviewPage? {
        let stride = TextPreviewPage.byteLimit
        let count = (source.range.count + shift + stride - 1) / stride
        guard (0..<count).contains(index) else { return nil }
        let lower = try previewBoundary(in: source, range: source.range, offset: index * stride - shift)
        let upper = try previewBoundary(in: source, range: source.range, offset: (index + 1) * stride - shift)
        guard lower < upper, let text = String(data: try source.data(lower..<upper), encoding: .utf8) else { return nil }
        return TextPreviewPage(text: text, index: index, count: count, id: id, version: version, shift: shift, start: lower)
    }

    private static func previewMatch(in source: TextPreviewSource, range: Range<Int>,
                                     query: String, backwards: Bool) throws -> Range<Int>? {
        let words = searchTerms(query).prefix(16).map(String.init)
        guard let longest = words.map({ $0.utf8.count }).max() else { return nil }
        return try scanText(range: range, termBytes: longest, backwards: backwards, read: source.data) { text, offset, last in
            var best: Range<String.Index>?
            for word in words {
                if Task.isCancelled { return nil }
                guard let hit = matchRange(in: text, term: word, backwards: backwards) else { continue }
                if let previous = best {
                    // Prefer the nearest hit, then the longest at a shared edge.
                    let earlier = (hit.lowerBound, previous.upperBound) < (previous.lowerBound, hit.upperBound)
                    let later = (hit.upperBound, previous.lowerBound) > (previous.upperBound, hit.lowerBound)
                    if !(backwards ? later : earlier) { continue }
                }
                best = hit
            }
            guard let best else { return nil }
            let start = text[..<best.lowerBound].utf8.count
            let end = start + text[best].utf8.count
            if !last {
                // Retry the edge of the buffer with context on both sides.
                let margin = 2_048 + 4 * min(4_096, longest)
                if backwards ? end <= margin : start >= text.utf8.count - margin { return nil }
            }
            let base = offset + range.lowerBound
            return (base + start)..<(base + end)
        }
    }

    /// Derive both sides of each cut from the same small window. Back up
    /// over continuation bytes and composed sequences (including CRLF and
    /// emoji). For unbounded combining runs the scalar boundary still makes
    /// progress and never loses or duplicates original bytes.
    private static func previewBoundary(in blob: TextPreviewSource, range: Range<Int>, offset: Int) throws -> Int {
        if offset <= 0 { return range.lowerBound }
        if offset >= range.count { return range.upperBound }
        let cut = range.lowerBound + offset
        let lower = max(range.lowerBound, cut - 4_096)
        let upper = min(range.upperBound, cut + 4_096)
        let bytes = try blob.data(lower..<upper)
        var start = 0
        while start < bytes.count, bytes[start] & 0xc0 == 0x80 { start += 1 }
        var scalar = cut - lower
        while scalar > 0, bytes[scalar] & 0xc0 == 0x80 { scalar -= 1 }
        guard start <= scalar else { throw HistoryStoreError.unreadablePayload }
        let text = String(decoding: bytes[start...], as: UTF8.self)
        let position = text.utf8.index(text.startIndex, offsetBy: scalar - start)
        if let boundary = text.indices.last(where: { $0 <= position }), boundary > text.startIndex || lower == range.lowerBound {
            let result = lower + start + text.utf8.distance(from: text.startIndex, to: boundary)
            if result > range.lowerBound { return result }
        }
        return lower + scalar
    }
}
