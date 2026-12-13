import Foundation

extension HistoryStore {
    func matchingPlainTextClip(_ draft: ClipDraft) throws -> SQLiteStatement? {
        guard draft.kind == .text, let text = PlainTextRepeat(draft.payload) else { return nil }
        let matches = try connection.statement("""
            SELECT c.id, c.title, p.data
            FROM clips c JOIN clip_payloads p ON p.clip_id = c.id
            WHERE c.kind = 'text' AND c.excerpt IS NOT NULL
                AND substr(c.excerpt, 1, 64) = substr(?, 1, 64)
                AND c.id NOT IN (SELECT clip_id FROM quarantined_payloads)
            ORDER BY c.created_at DESC, c.id DESC
            """, [.text(text.value)])
        while try matches.next() {
            guard let data = matches.blob(2) else { continue }
            guard let payload = try? Self.decodePayload(data) else {
                try quarantinePayload(id: matches.integer(0))
                continue
            }
            guard let candidate = PlainTextRepeat(payload) else { continue }
            if candidate.utf8 == text.utf8 && candidate.concealed == text.concealed { return matches }
        }
        return nil
    }
}

private struct PlainTextRepeat {
    let utf8: Data
    let value: String
    let concealed: Data?

    init?(_ payload: ClipboardPayload) {
        guard payload.items.count == 1, let item = payload.items.first,
              let primary = item.representations.first, primary.type == "public.utf8-plain-text",
              !primary.data.isEmpty, let value = String(data: primary.data, encoding: .utf8) else { return nil }
        var marker: Data?
        for representation in item.representations.dropFirst() {
            switch representation.type {
            case "public.utf8-plain-text":
                guard representation.data == primary.data else { return nil }
            case "public.utf16-plain-text", "public.utf16-external-plain-text":
                guard let alternate = String(data: representation.data, encoding: Self.utf16Encoding(for: representation)),
                      alternate.utf8.elementsEqual(primary.data) else { return nil }
            case "org.nspasteboard.ConcealedType":
                guard marker == nil else { return nil }
                marker = representation.data
            default:
                return nil
            }
        }
        self.utf8 = primary.data
        self.value = value
        concealed = marker
    }

    private static func utf16Encoding(for representation: ClipboardRepresentation) -> String.Encoding {
        if representation.type == "public.utf16-external-plain-text"
            || representation.data.starts(with: [0xFF, 0xFE]) || representation.data.starts(with: [0xFE, 0xFF]) {
            return .utf16
        }
        return UInt16(littleEndian: 1) == 1 ? .utf16LittleEndian : .utf16BigEndian
    }
}
