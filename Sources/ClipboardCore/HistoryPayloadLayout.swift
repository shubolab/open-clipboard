import Foundation

/// Identity and size needed to offer a clip to another app. No title, source
/// application, or potentially long text excerpt is needed for a transfer.
package struct ClipboardPayloadReference {
    package let id: Int64
    package let kind: ClipKind
    package let byteCount: Int

    package init(_ entry: ClipSummary) {
        self.init(id: entry.id, kind: entry.kind, byteCount: entry.byteCount)
    }

    fileprivate init(id: Int64, kind: ClipKind, byteCount: Int) {
        self.id = id
        self.kind = kind
        self.byteCount = byteCount
    }
}

/// The types offered by a large clip, in original item and representation order.
/// The revision identifies a specific write, even across connections and edits
/// which leave the size and sampled fingerprint unchanged.
public struct ClipboardPayloadLayout: Sendable {
    public struct Format: Codable, Sendable {
        public let type: String
        public let byteCount: Int
    }

    public let items: [[Format]]
    public let id: Int64
    let revision: String
    let limit: Int

    fileprivate static let maximumSize = 65_536

    func matches(_ parts: [[BinaryPayloadRanges.Format]]) -> Bool {
        parts.count == items.count && zip(parts, items).allSatisfy { formats, expected in
            formats.count == expected.count && zip(formats, expected).allSatisfy {
                $0.type == $1.type && $0.range.count == $1.byteCount
            }
        }
    }

    fileprivate static func supports(_ items: [[Format]], limit: Int) -> Bool {
        guard (1...256).contains(items.count) else { return false }
        return items.allSatisfy { formats in
            (1...32).contains(formats.count) && formats.allSatisfy {
                // File drags need real paths up front to check availability
                // and expand legacy lists into individual pasteboard items.
                (1...1_024).contains($0.type.utf8.count) && $0.type != "public.file-url"
                    && $0.type != "NSFilenamesPboardType" && $0.byteCount >= 0 && $0.byteCount <= limit
            }
        }
    }
}

extension HistoryStore {
    /// Batch short clips into the same query as their metadata. Limit temporary
    /// payload storage to 128 × 4 KiB, even for a selection of thousands.
    package func visitPayloads(for ids: [Int64], _ visit: (ClipboardPayloadReference, ClipboardPayload?) -> Bool) throws -> Bool {
        try synchronized {
            let size = 128
            for start in stride(from: 0, to: ids.count, by: size) {
                let batch = ids[start...].prefix(size)
                let query = try connection.statement("""
                    SELECT c.id, c.kind, c.bytes, CASE WHEN c.bytes <= 4096 AND length(p.data) <= c.bytes THEN p.data END
                    FROM clips c JOIN clip_payloads p ON p.clip_id = c.id
                    WHERE c.id IN (\(Self.placeholders(batch.count))) AND \(Self.visible)
                    """, batch.map(SQLiteValue.integer))
                var records = [Int64: (ClipboardPayloadReference, Data?)](minimumCapacity: batch.count)
                while try query.next() {
                    guard let kind = query.text(1).flatMap(ClipKind.init(rawValue:)), query.integer(2) >= 0 else { return false }
                    let id = query.integer(0)
                    records[id] = (.init(id: id, kind: kind, byteCount: Int(query.integer(2))), query.blob(3))
                }
                for id in batch {
                    guard let (reference, data) = records[id] else { return false }
                    if reference.byteCount <= 4_096 && data == nil { return false }
                    guard visit(reference, try data.map(Self.decodePayload)) else { return false }
                }
            }
            return true
        }
    }

    // Invalidate the layout even if an older build edits the payload. Existing
    // rows without a layout keep using the ordinary read path with no backfill.
    static let payloadLayoutSchema = """
        CREATE TABLE IF NOT EXISTS clip_payload_layouts (
            clip_id INTEGER PRIMARY KEY REFERENCES clip_payloads(clip_id) ON DELETE CASCADE,
            revision TEXT NOT NULL,
            formats BLOB NOT NULL
        );
        CREATE TRIGGER IF NOT EXISTS invalidate_payload_layout AFTER UPDATE OF data ON clip_payloads
        BEGIN
            DELETE FROM clip_payload_layouts WHERE clip_id = OLD.clip_id;
        END;
        """

    func indexPayloadLayout(_ payload: ClipboardPayload, id: Int64) throws {
        guard payload.items.count <= 256, payload.items.allSatisfy({ $0.representations.count <= 32 }),
              payload.byteCount > 4_096 else { return }
        let items = payload.items.map { item in
            item.representations.map { ClipboardPayloadLayout.Format(type: $0.type, byteCount: $0.data.count) }
        }
        guard ClipboardPayloadLayout.supports(items, limit: .max),
              let formats = try? JSONEncoder().encode(items),
              formats.count <= ClipboardPayloadLayout.maximumSize else { return }
        try connection.run("INSERT INTO clip_payload_layouts(clip_id, revision, formats) VALUES (?, ?, ?)",
                           [.integer(id), .text(UUID().uuidString), .blob(formats)])
    }

    public func payloadLayout(for id: Int64, maximumEncodedBytes limit: Int) throws -> ClipboardPayloadLayout? {
        try synchronized {
            let query = try connection.statement("""
                SELECT l.revision, l.formats FROM clip_payload_layouts l JOIN clips c ON c.id = l.clip_id
                WHERE c.id = ? AND c.bytes <= ? AND length(l.formats) <= ? AND \(Self.visible)
                """, [.integer(id), .integer(Int64(limit)), .integer(Int64(ClipboardPayloadLayout.maximumSize))])
            guard try query.next(), let revision = query.text(0), let formats = query.blob(1),
                  let items = try? JSONDecoder().decode([[ClipboardPayloadLayout.Format]].self, from: formats),
                  ClipboardPayloadLayout.supports(items, limit: limit) else { return nil }
            return ClipboardPayloadLayout(items: items, id: id, revision: revision, limit: limit)
        }
    }

    public func payload(matching layout: ClipboardPayloadLayout) throws -> ClipboardPayload? {
        let data: Data? = try synchronized {
            let query = try connection.statement("""
                SELECT p.data FROM clips c JOIN clip_payload_layouts l ON l.clip_id = c.id
                    JOIN clip_payloads p ON p.clip_id = c.id
                WHERE c.id = ? AND l.revision = ? AND length(p.data) <= ? AND \(Self.visible)
                """, [.integer(layout.id), .text(layout.revision), .integer(Int64(layout.limit))])
            return try query.next() ? query.blob(0) : nil
        }
        guard let data else { return nil }
        return try Self.decodePayload(data)
    }

    /// Load a subset of pasteboard formats from a single read snapshot. Keep
    /// empty items so a partial conversion cannot silently drop a page.
    public func payload(matching layout: ClipboardPayloadLayout,
                        including accepts: (String) -> Bool) throws -> ClipboardPayload? {
        let reader = try synchronized { try databaseReader(cancellation: nil) }
        guard let blob = try openPayloadBlob(on: reader, id: layout.id, imageOnly: false,
                                             matching: layout) else { return nil }
        guard let parts = try blob.formats() else {
            let original = try Self.decodePayload(blob.data(0..<blob.size))
            return ClipboardPayload(items: original.items.map { item in
                ClipboardItem(representations: item.representations.filter { accepts($0.type) })
            })
        }
        guard layout.matches(parts) else { return nil }
        return try ClipboardPayload(items: parts.map { formats in
            try ClipboardItem(representations: formats.compactMap { format in
                guard accepts(format.type) else { return nil }
                return ClipboardRepresentation(type: format.type, data: try blob.data(format.range))
            })
        })
    }
}
