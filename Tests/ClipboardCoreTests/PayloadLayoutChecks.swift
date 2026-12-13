import ClipboardCore
import CSQLite
import Foundation

func payloadLayoutChecks() throws {
    struct Failure: Error { let line: Int }
    func check(_ condition: Bool, line: Int = #line) throws {
        guard condition else { throw Failure(line: line) }
    }
    func require<T>(_ value: T?, line: Int = #line) throws -> T {
        guard let value else { throw Failure(line: line) }
        return value
    }
    let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
    try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: false,
                                             attributes: [.posixPermissions: 0o700])
    defer { try? FileManager.default.removeItem(at: directory) }
    let url = directory.appendingPathComponent("history.sqlite")
    let store = try HistoryStore(url: url)
    func textDraft(_ value: String) -> ClipDraft {
        let plain = ClipboardRepresentation(type: "public.utf8-plain-text", data: Data(value.utf8))
        return .init(kind: .text, title: "Fixture", text: value, payload: .init(items: [.init(representations: [plain])]))
    }
    func layout(_ id: Int64) throws -> ClipboardPayloadLayout? {
        let row = try require(store.entry(for: id))
        return try store.payloadLayout(for: id, maximumEncodedBytes: row.byteCount)
    }

    // The threshold is raw data size, while the read limit bounds the entire encoded payload.
    let boundary = try store.record(textDraft(String(repeating: "a", count: 4_096)))
    try check(try layout(boundary) == nil)
    let side = String(repeating: "x", count: 2_048)
    let before = textDraft(side + "A" + side)
    let id = try store.record(before)
    let size = try require(store.entry(for: id)).byteCount
    try check(try store.payloadLayout(for: id, maximumEncodedBytes: size - 1) == nil)
    let original = try require(layout(id))
    try check(original.id == id && original.items.map { $0.map(\.byteCount) } == [[4_097]])
    try check(try store.payload(matching: original) == before.payload)

    // Only the unsampled middle byte differs. Size, kind and sampled fingerprint are identical.
    let after = side + "B" + side
    let reopened = try HistoryStore(url: url)
    try check(try reopened.payload(matching: original) == before.payload)
    try check(try reopened.editText(after, id: id, ifUnchanged: before.payload))
    try check(try store.entry(for: id)?.byteCount == size)
    try check(try store.payload(matching: original) == nil)
    let current = try require(layout(id))
    try check(try store.payload(matching: current) == textDraft(after).payload)
    try store.stageDeletion([id])
    try check(try store.payloadLayout(for: id, maximumEncodedBytes: size) == nil)
    try check(try store.payload(matching: current) == nil)
    try check(try store.undoDeletion())
    try check(try store.payload(matching: current) == textDraft(after).payload)
    try check(try store.editText("small", id: id))
    try check(try layout(id) == nil)
    try check(try store.payload(matching: current) == nil)

    let png = ClipboardRepresentation(type: "public.png", data: Data(repeating: 1, count: 8_192))
    let tag = ClipboardRepresentation(type: "org.nspasteboard.ConcealedType", data: Data())
    let tiff = ClipboardRepresentation(type: "public.tiff", data: Data(repeating: 2, count: 48))
    let multi = ClipboardPayload(items: [.init(representations: [png, tag]), .init(representations: [tiff])])
    let groupID = try store.record(.init(kind: .image, title: "Two images", payload: multi))
    let group = try require(layout(groupID))
    try check(group.items.map { $0.map(\.type) } == [[png.type, tag.type], [tiff.type]])
    try check(group.items.map { $0.map(\.byteCount) } == [[8_192, 0], [48]])
    try check(try reopened.payload(matching: group) == multi)

    let image = ClipboardPayload(items: [.init(representations: [png, tag])])
    let imageID = try store.record(.init(kind: .image, title: "Image", payload: image))
    let oldImage = try require(layout(imageID))
    let replacement = ClipboardRepresentation(type: png.type, data: Data(repeating: 3, count: png.data.count))
    try check(try store.replaceImage(replacement, id: imageID, ifUnchanged: image))
    try check(try store.payload(matching: oldImage) == nil)
    let newImage = try require(layout(imageID))
    try check(try store.payload(matching: newImage)?.items.first?.representations == [replacement, tag])

    // Simulate an older writer which only knows clip_payloads and cannot refresh the layout.
    var db: OpaquePointer?
    defer { sqlite3_close(db) }
    try check(sqlite3_open_v2(url.path, &db, SQLITE_OPEN_READWRITE, nil) == SQLITE_OK)
    let oldWriter = try store.record(textDraft(String(repeating: "r", count: 5_000)))
    let previous = try require(layout(oldWriter))
    let rewrite = "UPDATE clip_payloads SET data = data WHERE clip_id = \(oldWriter)"
    try check(sqlite3_exec(db, rewrite, nil, nil, nil) == SQLITE_OK)
    try check(try layout(oldWriter) == nil)
    try check(try store.payload(matching: previous) == nil)
    try check(try store.payload(for: oldWriter)?.byteCount == 5_000)

    // Resolving file paths and saved snapshots requires the original multi-format data.
    let file = directory.appendingPathComponent("source.png")
    let paths = try PropertyListSerialization.data(fromPropertyList: [file.path], format: .binary, options: 0)
    for reference in [ClipboardRepresentation(type: "public.file-url", data: Data(file.absoluteString.utf8)),
                      ClipboardRepresentation(type: "NSFilenamesPboardType", data: paths)] {
        let payload = ClipboardPayload(items: [.init(representations: [reference, png])])
        let fileID = try store.record(.init(kind: .file, title: "File", payload: payload))
        try check(try layout(fileID) == nil)
        try check(try store.payload(for: fileID) == payload)
    }

    _ = try store.resetHistory(defaultLists: [:])
    try check(try reopened.payload(matching: group) == nil)
    try check(try reopened.payload(matching: newImage) == nil)
    var statement: OpaquePointer?
    defer { sqlite3_finalize(statement) }
    try check(sqlite3_prepare_v2(db, "SELECT 1 FROM clip_payload_layouts LIMIT 1", -1, &statement, nil) == SQLITE_OK)
    try check(sqlite3_step(statement) == SQLITE_DONE)
}
