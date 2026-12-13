import CSQLite
import Foundation

/// The same binary property list used by the archive and PropertyListDecoder.
/// Large bodies stay in their original Data buffers until SQLite consumes them.
struct PayloadInsert {
    private let parts: [Data]
    let count: Int

    init(_ payload: ClipboardPayload) throws {
        if payload.byteCount > 512 * 1024, let plan = BinaryPayloadPlan(payload) {
            parts = plan.parts
            count = plan.count
        } else {
            let bytes = try HistoryStore.encodePayload(payload)
            parts = [bytes]
            count = bytes.count
        }
    }

    static func insertEncoded(_ encoded: Data, id: Int64, into database: SQLiteConnection) throws {
        let insert = try database.statement("INSERT INTO clip_payloads(clip_id, data) VALUES (?, ?)", [.integer(id)])
        try insert.runWithBorrowedBlob(encoded, at: 2)
    }

    /// Always runs inside the caller's transaction. The row, indexes and
    /// payload are committed together only after the final write succeeds.
    func write(id: Int64, to database: SQLiteConnection) throws {
        if parts.count == 1 { return try Self.insertEncoded(parts[0], id: id, into: database) }
        try database.run("INSERT INTO clip_payloads(clip_id, data) VALUES (?, zeroblob(?))",
                         [.integer(id), .integer(Int64(count))])
        var handle: OpaquePointer?
        try database.check(sqlite3_blob_open(database.handle, "main", "clip_payloads", "data", id, 1, &handle))
        guard let handle else { throw HistoryStoreError.unreadablePayload }
        do {
            var offset: Int32 = 0
            for part in parts where !part.isEmpty {
                try part.withUnsafeBytes { bytes in
                    try database.check(sqlite3_blob_write(handle, bytes.baseAddress, Int32(bytes.count), offset))
                }
                offset += Int32(part.count)
            }
            guard offset == count else { throw HistoryStoreError.unreadablePayload }
        } catch {
            sqlite3_blob_close(handle)
            throw error
        }
        try database.check(sqlite3_blob_close(handle))
    }
}

/// Only the fixed shape accepted by BinaryPayloadRanges is streamed. Object
/// references are 16-bit, offsets are 32-bit, and all integers are big-endian.
/// Accumulate consecutive metadata in one buffer between data bodies.
private struct BinaryPayloadPlan {
    var parts = [Data]()
    var count = 0
    private var metadata = Data("bplist00".utf8)
    private var offsets = Data()

    init?(_ payload: ClipboardPayload) {
        guard (1...256).contains(payload.items.count), payload.byteCount <= Int(Int32.max) - 2_097_152 else { return nil }
        let itemsKey = string("items"), formatsKey = string("representations")
        let typeKey = string("type"), dataKey = string("data")
        var items = [UInt16]()
        var typeBudget = 256 * 1024
        for item in payload.items {
            guard (1...32).contains(item.representations.count) else { return nil }
            var formats = [UInt16]()
            for format in item.representations {
                let type = format.type
                typeBudget -= type.utf8.count
                guard typeBudget >= 0, (1...1024).contains(type.utf8.count), !type.utf8.contains(0) else { return nil }
                let name = string(type)
                let body = object(0x40, length: format.data.count)
                if !format.data.isEmpty {
                    parts.append(metadata)
                    parts.append(format.data)
                    count += metadata.count + format.data.count
                    metadata = Data()
                }
                formats.append(dictionary([typeKey, dataKey, name, body]))
            }
            let list = array(formats)
            items.append(dictionary([formatsKey, list]))
        }
        let list = array(items)
        let root = dictionary([itemsKey, list])
        let table = count + metadata.count
        metadata.append(offsets)
        metadata.append(contentsOf: [0, 0, 0, 0, 0, 0, 4, 2])
        metadata.appendInteger(UInt64(offsets.count / 4))
        metadata.appendInteger(UInt64(root))
        metadata.appendInteger(UInt64(table))
        parts.append(metadata)
        count += metadata.count
    }

    private mutating func object(_ kind: UInt8, length: Int) -> UInt16 {
        let reference = UInt16(offsets.count / 4)
        offsets.appendInteger(UInt32(count + metadata.count))
        if length < 15 {
            metadata.append(kind | UInt8(length))
        } else {
            metadata.append(contentsOf: [kind | 15, 0x12])
            metadata.appendInteger(UInt32(length))
        }
        return reference
    }

    private mutating func string(_ value: String) -> UInt16 {
        if value.utf8.allSatisfy({ $0 < 128 }) {
            let reference = object(0x50, length: value.utf8.count)
            metadata.append(contentsOf: value.utf8)
            return reference
        }
        let reference = object(0x60, length: value.utf16.count)
        for unit in value.utf16 { metadata.appendInteger(unit) }
        return reference
    }

    private mutating func array(_ values: [UInt16]) -> UInt16 {
        let reference = object(0xa0, length: values.count)
        for value in values { metadata.appendInteger(value) }
        return reference
    }

    private mutating func dictionary(_ keysThenValues: [UInt16]) -> UInt16 {
        let reference = object(0xd0, length: keysThenValues.count / 2)
        for value in keysThenValues { metadata.appendInteger(value) }
        return reference
    }
}

private extension Data {
    mutating func appendInteger<T: FixedWidthInteger>(_ number: T) {
        Swift.withUnsafeBytes(of: number.bigEndian) { append(contentsOf: $0) }
    }
}
