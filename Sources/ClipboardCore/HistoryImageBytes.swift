import CSQLite
import Foundation

/// A read-only handle valid for the current database snapshot. Never cache
/// this across requests, which must see subsequent edits and deletions.
final class PayloadBlob {
    let reader: SQLiteConnection
    let handle: OpaquePointer
    let size: Int

    init(reader: SQLiteConnection, id: Int64) throws {
        self.reader = reader
        var blob: OpaquePointer?
        try reader.check(sqlite3_blob_open(reader.handle, "main", "clip_payloads", "data", id, 0, &blob))
        guard let blob else { throw HistoryStoreError.unreadablePayload }
        handle = blob
        size = Int(sqlite3_blob_bytes(blob))
    }

    deinit { sqlite3_blob_close(handle) }

    func read(_ range: Range<Int>, to buffer: UnsafeMutableRawBufferPointer) throws {
        guard range.lowerBound >= 0, range.upperBound <= size, range.count <= buffer.count else {
            throw HistoryStoreError.unreadablePayload
        }
        if range.isEmpty { return }
        try reader.check(sqlite3_blob_read(handle, buffer.baseAddress, Int32(range.count), Int32(range.lowerBound)))
    }

    func data(_ range: Range<Int>, cancellation: HistorySearchCancellation? = nil) throws -> Data {
        guard range.lowerBound >= 0, range.upperBound <= size else { throw HistoryStoreError.unreadablePayload }
        try cancellation?.checkCancellation()
        var bytes = Data(count: range.count)
        try bytes.withUnsafeMutableBytes { buffer in
            let chunk = 1024 * 1024
            guard let cancellation, range.count > chunk else { return try read(range, to: buffer) }
            for start in stride(from: 0, to: range.count, by: chunk) {
                try cancellation.checkCancellation()
                let end = min(start + chunk, range.count)
                try read((range.lowerBound + start)..<(range.lowerBound + end),
                         to: UnsafeMutableRawBufferPointer(rebasing: buffer[start..<end]))
            }
        }
        return bytes
    }

    func formats(cancellation: HistorySearchCancellation? = nil) throws -> [[BinaryPayloadRanges.Format]]? {
        try BinaryPayloadRanges.read(size: size) { range in
            try Task.checkCancellation()
            return try self.data(range, cancellation: cancellation)
        }
    }

    /// A fingerprint only selects candidates. Compare every byte without
    /// materializing a second copy of the original representation.
    func equals(_ range: Range<Int>, _ data: Data) throws -> Bool {
        guard range.count == data.count else { return false }
        if data.isEmpty { return true }
        let size = min(range.count, 64 * 1024)
        var buffer = Data(count: size)
        return try data.withUnsafeBytes { (source: UnsafeRawBufferPointer) in
            try buffer.withUnsafeMutableBytes { target in
                for offset in stride(from: 0, to: range.count, by: size) {
                    let count = min(size, range.count - offset)
                    let start = range.lowerBound + offset
                    try read(start..<(start + count), to: target)
                    if memcmp(target.baseAddress!, source.baseAddress!.advanced(by: offset), count) != 0 { return false }
                }
                return true
            }
        }
    }

    func matches(_ payload: ClipboardPayload) throws -> Bool? {
        guard let items = try formats() else { return nil }
        guard items.count == payload.items.count else { return false }
        for (formats, item) in zip(items, payload.items) {
            guard formats.count == item.representations.count else { return false }
            for (format, value) in zip(formats, item.representations) {
                guard format.type == value.type, try equals(format.range, value.data) else { return false }
            }
        }
        return true
    }

    func payload(id: Int64, cancellation: HistorySearchCancellation,
                 projecting: HistoryStore.ItemProjection) throws -> ClipboardPayload? {
        guard let items = try formats(cancellation: cancellation) else {
            let encoded = try data(0..<size, cancellation: cancellation)
            try cancellation.checkCancellation()
            return try? HistoryStore.decodePayload(encoded)
        }
        // A binary plist can refer to the same data object more than once.
        // A conversion can also inspect a format and then request the original.
        var cached: [Range<Int>: Data] = [:]
        return try ClipboardPayload(items: items.map { formats in
            try cancellation.checkCancellation()
            func load(_ index: Int) throws -> Data {
                try cancellation.checkCancellation()
                guard formats.indices.contains(index) else { throw HistoryStoreError.unreadablePayload }
                let range = formats[index].range
                if let bytes = cached[range] { return bytes }
                let bytes = try data(range, cancellation: cancellation)
                cached[range] = bytes
                return bytes
            }
            if let projected = try projecting(id, formats.map(\.type), formats.map(\.range.count), load) { return projected }
            return try ClipboardItem(representations: formats.indices.map { index in
                ClipboardRepresentation(type: formats[index].type, data: try load(index))
            })
        })
    }
}

public final class ClipboardImagePart {
    private let blob: PayloadBlob
    private let range: Range<Int>
    public let type: String
    public var byteCount: Int { range.count }

    fileprivate init(blob: PayloadBlob, format: BinaryPayloadRanges.Format) {
        self.blob = blob
        type = format.type
        range = format.range
    }

    public func read(at offset: Int, into buffer: UnsafeMutableRawBufferPointer) throws -> Int {
        guard offset >= 0, offset < byteCount else { return 0 }
        let start = range.lowerBound + offset
        let count = min(range.upperBound - start, buffer.count)
        try blob.read(start..<(start + count), to: buffer)
        return count
    }

    public func data() throws -> Data { try blob.data(range) }
}

extension HistoryStore {
    /// Reads only the binary plist structure. No payload data is materialized
    /// until the consumer asks for bytes of a specific representation.
    public func imageParts(for id: Int64, matching layout: ClipboardPayloadLayout? = nil) throws -> [[ClipboardImagePart]]? {
        guard !Task.isCancelled, layout == nil || layout?.id == id else { return nil }
        let reader = try synchronized { try databaseReader(cancellation: nil) }
        guard let blob = try openPayloadBlob(on: reader, id: id, imageOnly: true, matching: layout),
              let formats = try blob.formats() else { return nil }
        if let layout, !layout.matches(formats) { return nil }
        return formats.map { $0.map { ClipboardImagePart(blob: blob, format: $0) } }
    }

    /// Fulfill one promised format. The caller must also check the original
    /// digest for older clips that have no indexed revision.
    public func representationData(for id: Int64, item: Int, format: Int, type: String, byteCount: Int,
                                   maximumEncodedBytes limit: Int = .max,
                                   matching layout: ClipboardPayloadLayout? = nil) throws -> Data? {
        guard !Task.isCancelled, item >= 0, format >= 0, byteCount >= 0, byteCount <= limit else { return nil }
        if let layout {
            guard layout.id == id, layout.items.indices.contains(item),
                  layout.items[item].indices.contains(format),
                  layout.items[item][format].type == type, layout.items[item][format].byteCount == byteCount
            else { return nil }
        }
        // A short-lived drag read can use the existing connection and its
        // pending deletion table. Never open a new WAL reader per format.
        let result: (data: Data, needsDecoding: Bool)? = try synchronized {
            guard let blob = try openPayloadBlob(on: connection, id: id, imageOnly: false,
                                                 maximumEncodedBytes: limit, matching: layout) else { return nil }
            guard let items = try blob.formats() else {
                // Legacy encodings and unusually large format tables still
                // use the original decoder, outside the writer lock.
                return (try blob.data(0..<blob.size), true)
            }
            guard items.indices.contains(item), items[item].indices.contains(format) else { return nil }
            let part = items[item][format]
            guard part.type == type, part.range.count == byteCount else { return nil }
            return (try blob.data(part.range), false)
        }
        guard let result else { return nil }
        if !result.needsDecoding { return result.data }
        let items = try Self.decodePayload(result.data).items
        guard items.indices.contains(item), items[item].representations.indices.contains(format) else { return nil }
        let part = items[item].representations[format]
        return part.type == type && part.data.count == byteCount ? part.data : nil
    }

    func openPayloadBlob(on reader: SQLiteConnection, id: Int64, imageOnly: Bool,
                                 maximumEncodedBytes limit: Int = .max,
                                 matching layout: ClipboardPayloadLayout?) throws -> PayloadBlob? {
        let query = try reader.statement("""
            SELECT length(p.data), l.revision, c.kind FROM clips c
            JOIN clip_payloads p ON p.clip_id = c.id
            LEFT JOIN clip_payload_layouts l ON l.clip_id = c.id
            WHERE c.id = ? AND \(Self.visible)
            """, [.integer(id)])
        guard try query.next(), query.integer(0) <= Int64(limit),
              !imageOnly || query.text(2) == ClipKind.image.rawValue else { return nil }
        if let layout {
            guard query.text(1) == layout.revision, query.integer(0) <= Int64(layout.limit) else { return nil }
        }
        // Keep the SELECT active until the blob handle pins the same snapshot.
        return try withExtendedLifetime(query) { try PayloadBlob(reader: reader, id: id) }
    }
}
