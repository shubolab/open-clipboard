import Foundation

/// A byte view of all plain-text items joined with a single LF, including
/// empty items. Only the requested slice is copied out of the snapshot.
struct TextPreviewSource {
    private struct Part {
        let start: Int
        let bytes: Range<Int>
        var end: Int { start + bytes.count }
    }

    private let blob: PayloadBlob
    private let parts: [Part]
    let range: Range<Int>

    init?(blob: PayloadBlob) throws {
        guard let items = try blob.formats(), !items.isEmpty else { return nil }
        var parts: [Part] = []
        parts.reserveCapacity(items.count)
        var offset = 0
        for item in items {
            try Task.checkCancellation()
            // A missing plain representation needs the regular rich-text
            // decoder. Skipping the item would produce an incomplete preview.
            guard let text = item.first(where: { $0.type == "public.utf8-plain-text" }) else { return nil }
            if !parts.isEmpty { offset += 1 }
            parts.append(Part(start: offset, bytes: text.range))
            offset += text.range.count
        }
        self.blob = blob
        self.parts = parts
        range = 0..<offset
    }

    func data(_ range: Range<Int>) throws -> Data {
        guard range.lowerBound >= 0, range.upperBound <= self.range.upperBound else {
            throw HistoryStoreError.unreadablePayload
        }
        try Task.checkCancellation()
        guard !range.isEmpty else { return Data() }
        // A slice starting exactly at a part's end starts on its separator.
        var low = 0, high = parts.count
        while low < high {
            let mid = (low + high) / 2
            if parts[mid].end < range.lowerBound { low = mid + 1 }
            else { high = mid }
        }
        var result = Data(count: range.count)
        try result.withUnsafeMutableBytes { (buffer: UnsafeMutableRawBufferPointer) in
            for part in parts[low...] {
                try Task.checkCancellation()
                let start = max(part.start, range.lowerBound)
                let end = min(part.end, range.upperBound)
                if start < end {
                    let source = part.bytes.lowerBound + (start - part.start)
                    let target = (start - range.lowerBound)..<(end - range.lowerBound)
                    try blob.read(source..<(source + target.count),
                                  to: UnsafeMutableRawBufferPointer(rebasing: buffer[target]))
                }
                guard part.end < range.upperBound else { break }
                buffer[part.end - range.lowerBound] = 0x0a
            }
        }
        return result
    }
}
