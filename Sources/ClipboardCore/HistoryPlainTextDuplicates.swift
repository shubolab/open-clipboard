import Foundation

extension HistoryStore {
    func matchingPlainTextClip(_ draft: ClipDraft) throws -> SQLiteStatement? {
        guard draft.kind == .text, let primary = PlainTextRepeat.primary(in: draft.payload) else { return nil }
        // SQLite counts Unicode scalars here, not grapheme clusters. Keep
        // substr on both sides for its handling of embedded NUL characters.
        // 256 bytes include the first 64 complete scalars of any valid input.
        let prefix = String(decoding: primary.prefix(256), as: UTF8.self).unicodeScalars.prefix(64)
        let matches = try connection.statement("""
            SELECT c.id, c.title, typeof(p.data) IN ('blob', 'text')
            FROM clips c JOIN clip_payloads p ON p.clip_id = c.id
            WHERE c.kind = 'text' AND c.excerpt IS NOT NULL
                AND substr(c.excerpt, 1, 64) = substr(?, 1, 64)
                AND c.id NOT IN (SELECT clip_id FROM quarantined_payloads)
            ORDER BY c.created_at DESC, c.id DESC
            """, [.text(String(prefix))])
        // Delay full validation until at least one stored excerpt matches.
        guard try matches.next(), let text = PlainTextRepeat(draft.payload) else { return nil }
        repeat {
            let id = matches.integer(0)
            guard matches.integer(2) != 0 else {
                try quarantinePayload(id: id)
                continue
            }
            let blob = try PayloadBlob(reader: connection, id: id)
            if let items = try blob.formats() {
                if try text.matches(items, in: blob) { return matches }
                continue
            }
            // Keep compatibility with older encodings and quarantine only
            // when the ordinary decoder also rejects the stored data.
            let data = try blob.data(0..<blob.size)
            guard let payload = try? Self.decodePayload(data) else {
                try quarantinePayload(id: id)
                continue
            }
            guard let candidate = PlainTextRepeat(payload) else { continue }
            if candidate.utf8 == text.utf8 && candidate.concealed == text.concealed { return matches }
        } while try matches.next()
        return nil
    }
}

private struct PlainTextRepeat {
    let utf8: Data
    let concealed: Data?

    static func primary(in payload: ClipboardPayload) -> Data? {
        guard payload.items.count == 1, let item = payload.items.first,
              let primary = item.representations.first, primary.type == "public.utf8-plain-text",
              !primary.data.isEmpty else { return nil }
        return primary.data
    }

    init?(_ payload: ClipboardPayload) {
        guard let primary = Self.primary(in: payload) else { return nil }
        var validated = false
        var marker: Data?
        for representation in payload.items[0].representations.dropFirst() {
            switch representation.type {
            case "public.utf8-plain-text":
                guard representation.data == primary else { return nil }
            case "public.utf16-plain-text", "public.utf16-external-plain-text":
                let data = representation.data
                guard Self.matchesUTF16(primary, type: representation.type, count: data.count, read: { range in
                    data[(data.startIndex + range.lowerBound)..<(data.startIndex + range.upperBound)]
                }) else { return nil }
                validated = true
            case "org.nspasteboard.ConcealedType":
                guard marker == nil else { return nil }
                marker = representation.data
            default:
                return nil
            }
        }
        guard validated || Self.visitText(primary, { _ in true }) else { return nil }
        utf8 = primary
        concealed = marker
    }

    func matches(_ items: [[BinaryPayloadRanges.Format]], in blob: PayloadBlob) throws -> Bool {
        guard items.count == 1, let first = items[0].first, first.type == "public.utf8-plain-text",
              try blob.equals(first.range, utf8) else { return false }
        var foundMarker = false
        for format in items[0].dropFirst() {
            switch format.type {
            case "public.utf8-plain-text":
                guard try blob.equals(format.range, utf8) else { return false }
            case "public.utf16-plain-text", "public.utf16-external-plain-text":
                let base = format.range.lowerBound
                guard try Self.matchesUTF16(utf8, type: format.type, count: format.range.count, read: { range in
                    try blob.data((base + range.lowerBound)..<(base + range.upperBound))
                }) else { return false }
            case "org.nspasteboard.ConcealedType":
                guard !foundMarker, let concealed, try blob.equals(format.range, concealed) else { return false }
                foundMarker = true
            default:
                return false
            }
        }
        return foundMarker == (concealed != nil)
    }

    // Validate the incoming bytes once, not every stored log that happens to
    // start with the same heading. Cuts always fall between Unicode scalars.
    private static func visitText(_ data: Data, _ visit: (String) throws -> Bool) rethrows -> Bool {
        var start = data.startIndex
        while start < data.endIndex {
            var end = min(start + 65_536, data.endIndex)
            while end < data.endIndex, end > start, data[end] & 0xc0 == 0x80 { end -= 1 }
            guard end > start, let text = String(data: data[start..<end], encoding: .utf8),
                  try visit(text) else { return false }
            start = end
        }
        return true
    }

    // Encode complete scalars from the primary instead of decoding a full
    // alternate or splitting a surrogate pair between consecutive reads.
    private static func matchesUTF16(_ utf8: Data, type: String, count: Int,
                                     read: (Range<Int>) throws -> Data) rethrows -> Bool {
        guard count >= 2, count.isMultiple(of: 2) else { return false }
        let header = try read(0..<2)
        let encoding: String.Encoding
        var offset = 0
        if header.starts(with: [0xff, 0xfe]) {
            encoding = .utf16LittleEndian
            offset = 2
        } else if header.starts(with: [0xfe, 0xff]) {
            encoding = .utf16BigEndian
            offset = 2
        } else if type == "public.utf16-external-plain-text" {
            encoding = .utf16BigEndian
        } else {
            encoding = UInt16(littleEndian: 1) == 1 ? .utf16LittleEndian : .utf16BigEndian
        }
        let matches = try visitText(utf8) { chunk in
            guard let bytes = chunk.data(using: encoding), bytes.count <= count - offset else { return false }
            let start = offset
            offset += bytes.count
            return try read(start..<offset) == bytes
        }
        return matches && offset == count
    }
}
