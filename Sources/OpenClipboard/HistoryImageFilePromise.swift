import AppKit
import ClipboardCore
import UniformTypeIdentifiers

@MainActor
enum HistoryDrag {
    private typealias Format = (type: String, byteCount: Int, data: HistoryDragData)

    static func writers(for entry: ClipSummary, store: HistoryStore) -> [NSPasteboardWriting] {
        writers(for: ClipboardPayloadReference(entry), inline: nil, store: store, remaining: HistoryWindow.maximumBatchSelection)
    }

    static func writers(for entry: ClipboardPayloadReference, inline: ClipboardPayload?, store: HistoryStore,
                        remaining: Int) -> [NSPasteboardWriting] {
        autoreleasepool {
            guard remaining > 0 else { return [] }
            if let inline { return writers(for: entry, payload: inline, store: nil, remaining: remaining) }
            // Selecting a large batch should only read format metadata. A file
            // reference or an older record still needs native format expansion.
            if entry.byteCount > 4_096,
               let layout = try? store.payloadLayout(for: entry.id, maximumEncodedBytes: entry.byteCount) {
                guard layout.items.count <= remaining else { return [] }
                let concealed = layout.items.contains { item in
                    item.contains { MacClipboard.concealedTypes.contains(.init($0.type)) }
                }
                var writers: [NSPasteboardWriting] = []
                for (index, source) in layout.items.enumerated() {
                    let formats: [Format] = source.enumerated().map { offset, format in
                        (format.type, format.byteCount, .indexed(store, layout, item: index, format: offset))
                    }
                    guard let item = writer(for: entry, index: index, formats: formats, concealed: concealed) else { return [] }
                    writers.append(item)
                }
                return writers
            }
            guard let payload = try? store.payload(for: entry.id, maximumEncodedBytes: entry.byteCount) else { return [] }
            return writers(for: entry, payload: payload, store: payload.byteCount > 4_096 ? store : nil, remaining: remaining)
        }
    }

    static func writers(for entry: ClipSummary, payload: ClipboardPayload,
                        store: HistoryStore? = nil) -> [NSPasteboardWriting] {
        writers(for: ClipboardPayloadReference(entry), payload: payload, store: store, remaining: HistoryWindow.maximumBatchSelection)
    }

    private static func writers(for entry: ClipboardPayloadReference, payload: ClipboardPayload,
                                store: HistoryStore?, remaining: Int) -> [NSPasteboardWriting] {
        guard payload.items.count <= remaining else { return [] }
        let concealed = payload.items.contains { item in
            item.representations.contains { MacClipboard.concealedTypes.contains(.init($0.type)) }
        }
        var writers: [NSPasteboardWriting] = []
        for (index, source) in payload.items.enumerated() {
            // Use the same legacy file-list expansion and missing-file fallback as ordinary paste.
            let snapshotType = FinderImageSnapshot.image(in: source)?.type
            let items = MacClipboard.nativeRepresentations(for: source, maximumItems: remaining - writers.count)
            guard !items.isEmpty else { return [] }
            for native in items {
                let formats: [Format] = native.map { format in
                    (format.type, format.data.count, HistoryDragData(format, in: source, at: index, entry: entry, store: store))
                }
                guard let item = writer(for: entry, index: writers.count, formats: formats, concealed: concealed,
                                        snapshotType: snapshotType) else { return [] }
                writers.append(item)
            }
        }
        return writers
    }

    private static func writer(for entry: ClipboardPayloadReference, index: Int, formats: [Format], concealed: Bool,
                               snapshotType: String? = nil) -> NSPasteboardWriting? {
        let item = HistoryDragWriter()
        for format in formats {
            let type = NSPasteboard.PasteboardType(format.type)
            guard !format.type.isEmpty, format.byteCount > 0 || type == .string,
                  !MacClipboard.concealedTypes.contains(type), type != HistoryWindow.historyEntryDragType
            else { continue }
            guard item.add(format.data, forType: type) else { return nil }
        }
        // A marker-only item must not silently truncate a grouped drag.
        guard !item.types.isEmpty, item.immediate.setString(String(entry.id), forType: HistoryWindow.historyEntryDragType)
        else { return nil }
        if concealed, !item.immediate.setData(Data(), forType: MacClipboard.concealedType) { return nil }

        let image = entry.kind == .image
            ? formats.first { $0.type == NSPasteboard.PasteboardType.png.rawValue }
                ?? formats.first { ClipPresentation.isImageType($0.type) }
            : formats.first { $0.type == snapshotType }
        if !item.types.contains(.fileURL), let image, image.byteCount > 0,
           let promise = HistoryImageFilePromise(type: image.type, data: image.data, clipID: entry.id,
                                                 index: index, item: item) {
            return promise
        }
        if item.hasDeferredData { return item }
        return item.immediate
    }
}

final class HistoryImageFilePromise: NSFilePromiseProvider {
    private let item: HistoryDragWriter
    private let file: PromisedImageFile

    init?(type identifier: String, data: HistoryDragData, clipID: Int64, index: Int, item: HistoryDragWriter) {
        guard let type = UTType(identifier), type.conforms(to: .data),
              let fileExtension = type.preferredFilenameExtension else { return nil }
        self.item = item
        let suffix = index == 0 ? fileExtension : "\(index + 1).\(fileExtension)"
        self.file = PromisedImageFile(name: uiText("Clipboard Image %lld.%@", clipID, suffix), data: data)
        super.init()
        fileType = type.identifier
        delegate = file
    }

    override func writableTypes(for pasteboard: NSPasteboard) -> [NSPasteboard.PasteboardType] {
        let promised = super.writableTypes(for: pasteboard)
        return promised + item.types.filter { !promised.contains($0) }
    }

    override func writingOptions(forType type: NSPasteboard.PasteboardType,
                                 pasteboard: NSPasteboard) -> NSPasteboard.WritingOptions {
        if item.types.contains(type) { return item.writingOptions(forType: type, pasteboard: pasteboard) }
        return super.writingOptions(forType: type, pasteboard: pasteboard)
    }

    override func pasteboardPropertyList(forType type: NSPasteboard.PasteboardType) -> Any? {
        if item.types.contains(type) { return item.pasteboardPropertyList(forType: type) }
        return super.pasteboardPropertyList(forType: type)
    }
}

private final class PromisedImageFile: NSObject, NSFilePromiseProviderDelegate {
    private static let queue: OperationQueue = {
        let queue = OperationQueue()
        queue.qualityOfService = .utility
        queue.maxConcurrentOperationCount = 2
        return queue
    }()

    private let name: String
    private let data: HistoryDragData

    init(name: String, data: HistoryDragData) {
        self.name = name
        self.data = data
    }

    func filePromiseProvider(_ filePromiseProvider: NSFilePromiseProvider, fileNameForType fileType: String) -> String {
        name
    }

    func operationQueue(for filePromiseProvider: NSFilePromiseProvider) -> OperationQueue {
        Self.queue
    }

    func filePromiseProvider(_ filePromiseProvider: NSFilePromiseProvider, writePromiseTo url: URL,
                             completionHandler: @escaping (Error?) -> Void) {
        do {
            try data.read().write(to: url, options: .withoutOverwriting)
            completionHandler(nil)
        } catch {
            completionHandler(error)
        }
    }
}
