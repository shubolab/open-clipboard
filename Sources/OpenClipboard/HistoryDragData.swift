import AppKit
import ClipboardCore
import CryptoKit

/// A drag may include thousands of selected rows. Keep at most a small clip
/// inline, and retain only the identity of each larger format until requested.
enum HistoryDragData: Sendable {
    case inline(Data)
    case indexed(HistoryStore, ClipboardPayloadLayout, item: Int, format: Int)
    case stored(HistoryStore, id: Int64, limit: Int, item: Int, format: Int, type: String,
                size: Int, digest: SHA256.Digest)

    init(_ value: ClipboardRepresentation, in source: ClipboardItem, at index: Int,
         entry: ClipboardPayloadReference, store: HistoryStore?) {
        // File URLs synthesized from old filename lists aren't stored as
        // individual formats. Preserve their expanded URLs as drag metadata.
        guard let store, let format = source.representations.firstIndex(of: value) else {
            self = .inline(value.data)
            return
        }
        self = .stored(store, id: entry.id, limit: entry.byteCount, item: index, format: format,
                       type: value.type, size: value.data.count, digest: SHA256.hash(data: value.data))
    }

    func read() throws -> Data {
        try autoreleasepool {
            switch self {
            case .inline(let data): return data
            case let .indexed(store, layout, item, format):
                guard layout.items.indices.contains(item), layout.items[item].indices.contains(format) else {
                    throw CocoaError(.fileReadCorruptFile)
                }
                let expected = layout.items[item][format]
                guard let bytes = try store.representationData(for: layout.id, item: item, format: format,
                                                               type: expected.type, byteCount: expected.byteCount,
                                                               matching: layout) else {
                    throw CocoaError(.fileReadNoSuchFile)
                }
                return bytes
            case let .stored(store, id, limit, item, format, type, size, digest):
                guard let bytes = try store.representationData(for: id, item: item, format: format,
                                                               type: type, byteCount: size, maximumEncodedBytes: limit) else {
                    throw CocoaError(.fileReadNoSuchFile)
                }
                // Without an indexed revision, even same-size edits need a full byte check.
                guard SHA256.hash(data: bytes) == digest else { throw CocoaError(.fileReadCorruptFile) }
                return bytes
            }
        }
    }
}

/// Preserve the original format order, even when the first type is promised.
/// Only IDs, privacy markers, expanded URLs and small clips need eager data.
final class HistoryDragWriter: NSObject, NSPasteboardWriting {
    let immediate = NSPasteboardItem()
    private var formats: [NSPasteboard.PasteboardType] = []
    private var deferred: [NSPasteboard.PasteboardType: HistoryDragData] = [:]

    var types: [NSPasteboard.PasteboardType] { formats + immediate.types.filter { !formats.contains($0) } }
    var hasDeferredData: Bool { !deferred.isEmpty }

    func add(_ data: HistoryDragData, forType type: NSPasteboard.PasteboardType) -> Bool {
        if !formats.contains(type) { formats.append(type) }
        switch data {
        case .inline(let bytes):
            deferred.removeValue(forKey: type)
            return immediate.setData(bytes, forType: type)
        case .stored, .indexed:
            deferred[type] = data
            return true
        }
    }

    func writableTypes(for pasteboard: NSPasteboard) -> [NSPasteboard.PasteboardType] { types }

    func writingOptions(forType type: NSPasteboard.PasteboardType,
                        pasteboard: NSPasteboard) -> NSPasteboard.WritingOptions {
        deferred[type] == nil ? [] : .promised
    }

    func pasteboardPropertyList(forType type: NSPasteboard.PasteboardType) -> Any? {
        if let data = deferred[type] { return try? data.read() }
        return immediate.pasteboardPropertyList(forType: type)
    }
}
