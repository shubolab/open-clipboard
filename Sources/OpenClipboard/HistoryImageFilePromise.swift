import AppKit
import ClipboardCore
import UniformTypeIdentifiers

final class HistoryImageFilePromise: NSFilePromiseProvider {
    private let item: NSPasteboardItem
    private let file: PromisedImageFile

    init?(representation: ClipboardRepresentation, clipID: Int64, item: NSPasteboardItem) {
        guard !representation.data.isEmpty, let type = UTType(representation.type), type.conforms(to: .data),
              let fileExtension = type.preferredFilenameExtension else { return nil }
        self.item = item
        self.file = PromisedImageFile(name: uiText("Clipboard Image %lld.%@", clipID, fileExtension),
                                     data: representation.data)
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
        if item.types.contains(type) { return [] }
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
    private let data: Data

    init(name: String, data: Data) {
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
            try data.write(to: url, options: .withoutOverwriting)
            completionHandler(nil)
        } catch {
            completionHandler(error)
        }
    }
}
