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
}

extension HistoryStore {
    private func readPreview<T>(for entry: ClipSummary,
                                _ work: (PayloadBlob, ContextVersion) throws -> T?) throws -> T? {
        try Task.checkCancellation()
        let reader = try synchronized { try databaseReader(cancellation: nil) }
        guard let version = try contextVersion(for: entry, on: reader) else { return nil }
        let blob = try PayloadBlob(reader: reader, id: entry.id)
        guard let value = try work(blob, version) else { return nil }
        try Task.checkCancellation()
        return try synchronized {
            try contextVersion(for: entry, on: connection) == version ? value : nil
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
        let stride = TextPreviewPage.byteLimit
        guard entry.kind == .text || entry.kind == .richText, entry.byteCount > stride else { return nil }
        return try readPreview(for: entry) { blob, version in
            if let current, current.id != entry.id || current.version != version { return nil }
            guard let items = try blob.formats(), items.count == 1,
                  let range = items[0].first(where: { $0.type == "public.utf8-plain-text" })?.range,
                  range.count > stride else { return nil }

            var shift = current?.shift ?? 0
            var firstIndex = 0
            if current == nil, let query, let offset = try Self.previewMatch(in: blob, range: range, query: query) {
                // Keep a complete match and some preceding context on screen,
                // even if the match crosses the normal 64 KiB boundary.
                var start = max(0, offset - 4_096)
                // Avoid a leading sliver, including a cut inside the first scalar.
                if start % stride < 4_096 { start -= start % stride }
                shift = (stride - start % stride) % stride
                firstIndex = (start + shift) / stride
            }
            let count = (range.count + shift + stride - 1) / stride
            let target = index ?? current?.index ?? firstIndex
            guard (0..<count).contains(target) else { return nil }
            let lower = try Self.previewBoundary(in: blob, range: range, offset: target * stride - shift)
            let upper = try Self.previewBoundary(in: blob, range: range, offset: (target + 1) * stride - shift)
            guard lower < upper, let text = String(data: try blob.data(lower..<upper), encoding: .utf8) else { return nil }
            return TextPreviewPage(text: text, index: target, count: count, id: entry.id, version: version, shift: shift)
        }
    }

    private static func previewMatch(in blob: PayloadBlob, range: Range<Int>, query: String) throws -> Int? {
        let words = searchTerms(query).prefix(16).map(String.init)
        guard let longest = words.map({ $0.utf8.count }).max() else { return nil }
        return try scanText(blob, range: range, termBytes: longest) { text, offset, _ in
            var first: String.Index?
            for word in words {
                if Task.isCancelled { return nil }
                guard let match = matchRange(in: text, term: word) else { continue }
                first = min(first ?? text.endIndex, match.lowerBound)
                if first == text.startIndex { break }
            }
            return first.map { offset + text[..<$0].utf8.count }
        }
    }

    /// Derive both sides of each cut from the same small window. Back up
    /// over continuation bytes and composed sequences (including CRLF and
    /// emoji). For unbounded combining runs the scalar boundary still makes
    /// progress and never loses or duplicates original bytes.
    private static func previewBoundary(in blob: PayloadBlob, range: Range<Int>, offset: Int) throws -> Int {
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
