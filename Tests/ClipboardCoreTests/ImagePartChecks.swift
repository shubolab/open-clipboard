import ClipboardCore
import Foundation

extension ClipboardCoreChecks {
    func testImageParts(_ directory: URL) throws {
        struct Failure: Error { let line: Int }
        func check(_ value: Bool, line: Int = #line) throws {
            if !value { throw Failure(line: line) }
        }
        let url = directory.appendingPathComponent("stream.sqlite")
        let store = try HistoryStore(url: url)
        let first = ClipboardRepresentation(type: "public.png", data: Data(repeating: 27, count: 4_200))
        let second = ClipboardRepresentation(type: "public.tiff", data: Data(repeating: 45, count: 700_000))
        let payload = ClipboardPayload(items: [.init(representations: [first, second])])
        let id = try store.record(.init(kind: .image, title: "Image", payload: payload))
        guard let layout = try store.payloadLayout(for: id, maximumEncodedBytes: 800_000),
              let parts = try store.imageParts(for: id, matching: layout)?.first,
              let last = parts.last else { throw Failure(line: #line) }
        func promisedFirst() throws -> Data? {
            try store.representationData(for: id, item: 0, format: 0, type: first.type,
                                         byteCount: first.data.count, matching: layout)
        }
        try check(try promisedFirst() == first.data)
        try check(try store.representationData(for: id, item: 0, format: 0, type: first.type,
                                               byteCount: first.data.count, maximumEncodedBytes: 8_192) == nil)
        try check(try store.representationData(for: id, item: 0, format: 0, type: second.type,
                                               byteCount: first.data.count) == nil)
        try check(try store.representationData(for: id, item: 0, format: 0, type: first.type,
                                               byteCount: first.data.count + 1) == nil)
        for index in [-1, 2, Int.max] {
            try check(try store.representationData(for: id, item: index, format: 0, type: first.type,
                                                   byteCount: first.data.count) == nil)
            try check(try store.representationData(for: id, item: 0, format: index, type: first.type,
                                                   byteCount: first.data.count, matching: layout) == nil)
        }
        try check(parts.map(\.type) == [first.type, second.type] && last.byteCount == second.data.count)
        var tail = Data(count: 17)
        let read = try tail.withUnsafeMutableBytes { try last.read(at: 699_998, into: $0) }
        try check(read == 2 && tail.prefix(2) == second.data.suffix(2) && tail.dropFirst(2) == Data(count: 15))
        for offset in [-1, second.data.count, Int.max] {
            try check(try tail.withUnsafeMutableBytes { try last.read(at: offset, into: $0) } == 0)
        }
        // The original snapshot must keep working without holding the writer lock.
        try store.stageDeletion([id])
        try check(try store.imageParts(for: id) == nil)
        try check(try promisedFirst() == nil)
        try check(try store.undoDeletion())
        try check(try promisedFirst() == first.data)
        try check(try store.imageParts(for: id, matching: layout) != nil)
        let replacement = ClipboardRepresentation(type: first.type, data: Data(repeating: 89, count: first.data.count))
        try check(try store.replaceImage(replacement, id: id, ifUnchanged: payload))
        try check(try promisedFirst() == nil)
        try check(try store.imageParts(for: id, matching: layout) == nil)
        try check(try store.imageParts(for: id)?.first?.first?.data() == replacement.data)
        try check(try parts[0].data() == first.data)
        try store.delete(id)
        try check(try store.imageParts(for: id) == nil)
        try check(try last.data() == second.data)
        let other = try store.record(.init(kind: .text, title: "Other", payload: payload))
        try check(try store.imageParts(for: other) == nil)
        try check(try store.representationData(for: other, item: 0, format: 1, type: second.type,
                                               byteCount: second.data.count) == second.data)
        try check(try store.representationData(for: other, item: 0, format: 0, type: first.type,
                                               byteCount: first.data.count, matching: layout) == nil)

        // Legacy records can exceed the fast parser's 32-format limit.
        let legacy = ClipboardPayload(items: [.init(representations: Array(repeating: first, count: 32) + [second])])
        let oldID = try store.record(.init(kind: .other, title: "Legacy", payload: legacy))
        try check(try store.payloadLayout(for: oldID, maximumEncodedBytes: .max) == nil)
        try check(try store.representationData(for: oldID, item: 0, format: 32, type: second.type,
                                               byteCount: second.data.count) == second.data)
        try check(try store.representationData(for: oldID, item: 0, format: 31, type: second.type,
                                               byteCount: second.data.count) == nil)
    }
}
