import ClipboardCore
import CSQLite
import Foundation

extension ClipboardCoreChecks {
    func testLargeCaptureDuplicates(_ directory: URL) throws {
        let url = directory.appendingPathComponent("large.sqlite")
        let store = try HistoryStore(url: url)
        let side = String(repeating: "a", count: 384 * 1024)
        func text(_ middle: String, title: String) -> ClipDraft {
            let value = side + middle + side
            let format = ClipboardRepresentation(type: "public.utf8-plain-text", data: Data(value.utf8))
            return .init(kind: .text, title: title, text: value, sourceApp: title,
                         payload: .init(items: [.init(representations: [format])]))
        }
        let first = text("甲", title: "First")
        let other = text("乙", title: "Second")
        let ids = try store.recordCaptured([first, other])
        try checkCapture(ids.count == 2 && ids[0] != ids[1])
        try store.rename(ids[0], title: "My notes")
        try store.stageDeletion([ids[0]])
        let recopy = text("甲", title: "Recopied")
        try checkCapture(try store.recordCaptured([recopy]) == [ids[0]])
        try store.commitDeletion()
        let row = try store.entry(for: ids[0])
        try checkCapture(row?.hasCustomTitle == true && row?.title == "My notes" && row?.sourceApp == "Recopied")
        try checkCapture(try store.payload(for: ids[1]) == other.payload)

        // The sampled ends and first image are identical. Only an interior byte of the second image changes.
        let png = ClipboardRepresentation(type: "public.png", data: Data(repeating: 7, count: 128 * 1024))
        func images(_ byte: UInt8) -> ClipDraft {
            var bytes = Data(repeating: 5, count: 896 * 1024)
            bytes[bytes.count / 2] = byte
            let tiff = ClipboardRepresentation(type: "public.tiff", data: bytes)
            return .init(kind: .image, title: "Pair", payload: .init(items: [
                .init(representations: [png]), .init(representations: [tiff])
            ]))
        }
        let a = images(1), b = images(2)
        let pair = try store.recordCaptured([a, b, a])
        try checkCapture(pair.count == 3 && pair[0] != pair[1] && pair[2] == pair[0])
        let reopened = try HistoryStore(url: url)
        try checkCapture(try reopened.recordCaptured([b, a]) == [pair[1], pair[0]])
        try checkCapture(try reopened.payload(for: pair[1]) == b.payload)
        try checkCapture(try reopened.usageStatistics().newClips == 4)
    }

    func testLargePlainTextAlternates(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("alternates.sqlite"))
        // A surrogate pair crosses 64 KiB in native UTF-16. The next emoji crosses 64 KiB in UTF-8.
        let head = String(repeating: "x", count: 32_767) + "📋" + String(repeating: "y", count: 32_764) + "📝"
        let tail = String(repeating: "z", count: 220_000)
        let body = head + "A" + tail
        let different = head + "B" + tail
        let primary = ClipboardRepresentation(type: "public.utf8-plain-text", data: Data(body.utf8))
        let nativeEncoding: String.Encoding = UInt16(littleEndian: 1) == 1 ? .utf16LittleEndian : .utf16BigEndian
        guard let utf16 = body.data(using: nativeEncoding), let bigEndian = body.data(using: .utf16BigEndian),
              let changed = different.data(using: nativeEncoding) else { throw CaptureFailure(line: #line) }
        let native = ClipboardRepresentation(type: "public.utf16-plain-text", data: utf16)
        let external = ClipboardRepresentation(type: "public.utf16-external-plain-text", data: Data([0xfe, 0xff]) + bigEndian)
        func draft(_ extras: [ClipboardRepresentation]) -> ClipDraft {
            .init(kind: .text, title: "Notes", text: body,
                  payload: .init(items: [.init(representations: [primary] + extras)]))
        }
        // Conflicting alternates share length, prefix and suffix with the primary.
        let wrongUTF16 = ClipboardRepresentation(type: native.type, data: changed)
        let wrongUTF8 = ClipboardRepresentation(type: primary.type, data: Data(different.utf8))
        let original = draft([external])
        let ids = try store.recordCaptured([original, draft([wrongUTF16]), draft([wrongUTF8])])
        try checkCapture(Set(ids).count == 3)
        let id = ids[0]
        let repeats = try store.recordCaptured([draft([]), draft([native]), draft([primary])])
        try checkCapture(repeats == [id, id, id])
        try checkCapture(try store.payload(for: id) == original.payload)
        try checkCapture(try store.record(draft([wrongUTF16])) == ids[1])
        try checkCapture(try store.record(draft([wrongUTF8])) == ids[2])

        let type = "org.nspasteboard.ConcealedType"
        let markers = [Data(), Data([1]), Data([2])].map { ClipboardRepresentation(type: type, data: $0) }
        let privateIDs = try store.recordCaptured(markers.map { draft([native, $0]) })
        try checkCapture(Set(privateIDs).count == markers.count && !privateIDs.contains(id))
        try checkCapture(try store.recordCaptured(markers.map { draft([$0]) }) == privateIDs)
        try checkCapture(try store.record(draft([])) == id)
    }

    func testLargeCaptureBinaryLayout(_ directory: URL) throws {
        let url = directory.appendingPathComponent("formats.sqlite")
        let store = try HistoryStore(url: url)
        // Exercise short and extended lengths on both sides of each integer width.
        let sizes = [0, 1, 2, 14, 15, 16, 31, 32, 127, 128, 255, 256, 257, 65_535, 65_536, 65_537]
        let formats = sizes.map { size in
            let data = Data(repeating: UInt8(size % 251 + 1), count: size)
            return ClipboardRepresentation(type: "example.format.\(size)", data: data)
        }
        var body = Data(repeating: 0xad, count: 576 * 1024 + 1)
        body[0] = 1
        body[65_535] = 2
        body[65_536] = 3
        body[body.count - 1] = 4
        let large = ClipboardRepresentation(type: "example.剪贴板.📋", data: body)
        let shared = ClipboardRepresentation(type: "example.shared", data: formats[14].data)
        let payload = ClipboardPayload(items: [.init(representations: formats),
                                               .init(representations: [large, shared, formats[0]])])
        let draft = ClipDraft(kind: .other, title: "Multiple formats", payload: payload)
        let ids = try store.recordCaptured([draft])
        guard let id = ids.first else { throw CaptureFailure(line: #line) }

        func storedBytes() throws -> Data {
            var db: OpaquePointer?
            var blob: OpaquePointer?
            defer {
                sqlite3_blob_close(blob)
                sqlite3_close(db)
            }
            try checkCapture(sqlite3_open_v2(url.path, &db, SQLITE_OPEN_READONLY, nil) == SQLITE_OK)
            try checkCapture(sqlite3_blob_open(db, "main", "clip_payloads", "data", id, 0, &blob) == SQLITE_OK)
            let length = sqlite3_blob_bytes(blob)
            var bytes = Data(count: Int(length))
            let status = bytes.withUnsafeMutableBytes { sqlite3_blob_read(blob, $0.baseAddress, length, 0) }
            try checkCapture(status == SQLITE_OK)
            return bytes
        }
        let bytes = try storedBytes()
        try checkCapture(try store.entry(for: id)?.byteCount == bytes.count)
        try checkCapture(try store.payload(for: id, maximumEncodedBytes: bytes.count - 1) == nil)
        try checkCapture(try store.payload(for: id, maximumEncodedBytes: bytes.count) == payload)
        try checkCapture(try PropertyListDecoder().decode(ClipboardPayload.self, from: bytes) == payload)
        guard let items = try BinaryPayloadRanges.read(size: bytes.count, read: { bytes[$0] }) else {
            throw CaptureFailure(line: #line)
        }
        try checkCapture(items.count == payload.items.count)
        for (parts, item) in zip(items, payload.items) {
            try checkCapture(parts.count == item.representations.count)
            for (part, format) in zip(parts, item.representations) {
                try checkCapture(part.type == format.type && bytes[part.range] == format.data)
            }
        }
        let archive = directory.appendingPathComponent("formats.ocarchive")
        try store.exportArchive(to: archive)
        let imported = try HistoryStore(url: directory.appendingPathComponent("imported.sqlite"))
        try imported.importArchive(from: archive)
        let restored = try imported.entries()
        guard restored.count == 1, let row = restored.first else { throw CaptureFailure(line: #line) }
        try checkCapture(try imported.payload(for: row.id) == payload)
        try checkCapture(try imported.recordCaptured([draft]) == [row.id])
    }

    func testLargeCaptureLegacyPayloads(_ directory: URL) throws {
        let url = directory.appendingPathComponent("legacy.sqlite")
        let store = try HistoryStore(url: url)
        let format = ClipboardRepresentation(type: "public.png", data: Data(repeating: 9, count: 640 * 1024))
        let payload = ClipboardPayload(items: [.init(representations: [format])])
        let draft = ClipDraft(kind: .image, title: "Image", payload: payload)
        let id = try store.record(draft)
        // Extra dictionary keys are accepted by Codable but outside the indexed binary layout.
        let fields: [String: Any] = ["type": format.type, "data": format.data]
        let legacy: [String: Any] = ["items": [["representations": [fields]]], "previousVersion": 1]
        let encoded = try PropertyListSerialization.data(fromPropertyList: legacy, format: .binary, options: 0)
        try checkCapture(try PropertyListDecoder().decode(ClipboardPayload.self, from: encoded) == payload)
        try checkCapture(try BinaryPayloadRanges.read(size: encoded.count) { encoded[$0] } == nil)
        var db: OpaquePointer?
        defer { sqlite3_close(db) }
        try checkCapture(sqlite3_open_v2(url.path, &db, SQLITE_OPEN_READWRITE, nil) == SQLITE_OK)
        try encoded.withUnsafeBytes { bytes in
            var statement: OpaquePointer?
            defer { sqlite3_finalize(statement) }
            let sql = "UPDATE clip_payloads SET data = ? WHERE clip_id = \(id)"
            try checkCapture(sqlite3_prepare_v2(db, sql, -1, &statement, nil) == SQLITE_OK)
            try checkCapture(sqlite3_bind_blob(statement, 1, bytes.baseAddress, Int32(bytes.count), nil) == SQLITE_OK)
            try checkCapture(sqlite3_step(statement) == SQLITE_DONE)
        }
        let resize = "UPDATE clips SET bytes = \(encoded.count) WHERE id = \(id)"
        try checkCapture(sqlite3_exec(db, resize, nil, nil, nil) == SQLITE_OK)
        try checkCapture(try store.recordCaptured([draft]) == [id])
        try checkCapture(try store.entry(for: id)?.byteCount == encoded.count)

        // Damage only the stored bytes. Matching metadata must not admit this row as a duplicate.
        let corrupt = "UPDATE clip_payloads SET data = zeroblob(length(data)) WHERE clip_id = \(id)"
        try checkCapture(sqlite3_exec(db, corrupt, nil, nil, nil) == SQLITE_OK)
        let replacement = try store.record(draft)
        try checkCapture(replacement != id)
        try checkCapture(try store.entry(for: id) == nil)
        try checkCapture(try store.payload(for: replacement) == payload)
    }
}

private struct CaptureFailure: Error { let line: Int }

private func checkCapture(_ condition: Bool, line: Int = #line) throws {
    guard condition else { throw CaptureFailure(line: line) }
}
