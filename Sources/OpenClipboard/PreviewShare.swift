import AppKit
import ClipboardCore
import UniformTypeIdentifiers

enum PreviewShareError: LocalizedError {
    case unavailable, incomplete, tooLarge, stagingFull

    var errorDescription: String? {
        switch self {
        case .unavailable: return uiText("This clip has no content that can be shared.")
        case .incomplete: return uiText("One or more items are unavailable. Nothing was shared.")
        case .tooLarge: return uiText("The data needed to prepare this share exceeds 32 MiB.")
        case .stagingFull: return uiText("Too many temporary sharing files are open.")
        }
    }
}

struct PreviewShareItem: Sendable {
    static let maximumBytes = 32 * 1_024 * 1_024
    private static let abandonedLifetime: TimeInterval = 24 * 60 * 60
    private static let maximumStagedItems = 8

    private enum Part {
        case original(URL)
        case staged(Data, String)
    }

    let urls: [URL]
    let stagingDirectory: URL?
    private var linkText: String? = nil

    var sharingItems: [Any] {
        if let linkText { return [linkText] }
        return urls
    }

    private static var defaultStagingRoot: URL {
        FileManager.default.temporaryDirectory.appendingPathComponent("dev.openclipboard.app.preview-share", isDirectory: true)
    }

    static func prepare(
        entryID: Int64, in store: HistoryStore, keeping activeDirectories: Set<URL>,
        stagingRoot: URL = defaultStagingRoot
    ) throws -> Self {
        guard let entry = try store.entry(for: entryID) else { throw PreviewShareError.unavailable }
        // Alternate representations can dwarf the reference being shared.
        // Charge only the attachments that will actually leave the app.
        if entry.kind == .link {
            guard let links = try ClipReference.readLinkForPreview(entry, in: store) else {
                throw PreviewShareError.unavailable
            }
            return try prepare(entry: entry, payload: links, keeping: activeDirectories, stagingRoot: stagingRoot)
        }
        if entry.kind == .file,
           let source = try store.fileAttachmentSource(for: entry, selectingImage: attachmentIndex) {
            let parts = try attachments(in: source.references, deferred: (store, source.images))
            return try stage(parts, entry: entry, keeping: activeDirectories, stagingRoot: stagingRoot)
        }
        // Older, non-indexable payloads retain the bounded full-read path.
        guard entry.byteCount <= maximumBytes else { throw PreviewShareError.tooLarge }
        guard let payload = try store.payload(for: entryID, maximumEncodedBytes: maximumBytes) else {
            throw PreviewShareError.unavailable
        }
        return try prepare(entry: entry, payload: payload, keeping: activeDirectories, stagingRoot: stagingRoot)
    }

    static func prepare(
        entry: ClipSummary, payload: ClipboardPayload, keeping activeDirectories: Set<URL>,
        stagingRoot: URL = defaultStagingRoot
    ) throws -> Self {
        if entry.kind == .link, let group = LinkTitles.linkGroup(in: payload) {
            guard let destinations = group.destinations, let text = group.text else { throw PreviewShareError.incomplete }
            guard text.utf8.count <= maximumBytes else { throw PreviewShareError.tooLarge }
            // Share the labels and addresses as one ordered text. Keep the original
            // URLs available to consumers that work directly with URL objects.
            return Self(urls: destinations.map(\.url), stagingDirectory: nil, linkText: text)
        }
        let parts = try Self.parts(for: entry, payload: payload)
        return try stage(parts, entry: entry, keeping: activeDirectories, stagingRoot: stagingRoot)
    }

    private static func stage(_ parts: [Part], entry: ClipSummary, keeping activeDirectories: Set<URL>,
                              stagingRoot: URL) throws -> Self {
        var remaining = maximumBytes
        for case let .staged(data, _) in parts {
            guard data.count <= remaining else { throw PreviewShareError.tooLarge }
            remaining -= data.count
        }

        let forbidden = CharacterSet(charactersIn: "/:\\").union(.controlCharacters)
        let name = String(decoding: entry.title.utf8.prefix(160), as: UTF8.self)
        let stem = name.components(separatedBy: forbidden).joined(separator: " ")
            .trimmingCharacters(in: .whitespacesAndNewlines.union(CharacterSet(charactersIn: ".")))
        let base = stem.isEmpty ? "Clip" : stem
        var directory: URL?
        do {
            let urls = try parts.enumerated().map { index, part -> URL in
                switch part {
                case .original(let file):
                    return file
                case let .staged(data, suffix):
                    let folder = try directory ?? makeStagingDirectory(in: stagingRoot, keeping: activeDirectories)
                    directory = folder
                    let filename = parts.count == 1 ? base : "\(base) \(index + 1)"
                    let url = folder.appendingPathComponent(filename).appendingPathExtension(suffix)
                    try data.write(to: url, options: .atomic)
                    return url
                }
            }
            return Self(urls: urls, stagingDirectory: directory)
        } catch {
            if let directory { try? FileManager.default.removeItem(at: directory) }
            throw error
        }
    }

    private static func parts(for entry: ClipSummary, payload: ClipboardPayload) throws -> [Part] {
        let combinesText = payload.items.count > 1 && entry.kind.canEditText
        if !combinesText, entry.kind == .link, let text = ClipPresentation.linkText(payload),
           let url = URL(string: text), url.scheme != nil, !url.isFileURL {
            return [.original(url)]
        }
        if !combinesText, payload.items.contains(where: { item in
            item.representations.contains {
                $0.type == UTType.fileURL.identifier || $0.type == ClipPresentation.legacyFileType
                    || ClipPresentation.isImageType($0.type)
            }
        }) {
            return try attachments(in: payload)
        }
        guard entry.kind != .file, let text = try? EditableClipText.completeText(for: payload, kind: entry.kind) else {
            throw PreviewShareError.unavailable
        }
        guard text.utf8.count <= maximumBytes else { throw PreviewShareError.tooLarge }
        return [.staged(Data(text.utf8), "txt")]
    }

    private static func attachmentIndex(_ types: [String], _ sizes: [Int]) -> Int? {
        if types.contains(UTType.fileURL.identifier), let snapshot = types.indices.first(where: {
            FinderImageSnapshot.acceptsImage(types[$0], sizes[$0])
        }) { return snapshot }
        return types.firstIndex(of: UTType.png.identifier) ?? types.firstIndex(where: ClipPresentation.isImageType)
    }

    private static func attachments(in payload: ClipboardPayload,
                                    deferred: (HistoryStore, [FilePreviewImage?])? = nil) throws -> [Part] {
        var originals = [URL?]()
        var missingItems = [Int]()
        var pathBudget = maximumBytes
        let missing: PreviewShareError = payload.items.count > 1 ? .incomplete : .unavailable
        for (index, item) in payload.items.enumerated() {
            var files = [URL]()
            if item.representations.contains(where: {
                $0.type == UTType.fileURL.identifier || $0.type == ClipPresentation.legacyFileType
            }) {
                // A small legacy property list can repeat one path many times.
                let complete = ClipPresentation.visitFileURLs(in: item.representations, requiringComplete: true) { url in
                    pathBudget -= url.path.utf8.count
                    guard pathBudget >= 0, originals.count + files.count < 10_000 else { return false }
                    files.append(url)
                    return true
                }
                let references = item.representations.filter { $0.type == UTType.fileURL.identifier }
                guard complete, references.count <= files.count else { throw missing }
            }
            if !files.isEmpty, files.allSatisfy({ FileManager.default.fileExists(atPath: $0.path) }) {
                originals.append(contentsOf: files.map(Optional.some))
                continue
            }
            // Only a single file reference can be paired with this item's snapshot.
            // A legacy list with a missing path must never collapse into one image.
            guard files.count <= 1 else { throw PreviewShareError.incomplete }
            originals.append(nil)
            missingItems.append(index)
        }
        let images: [ClipboardRepresentation]
        if let (store, slots) = deferred {
            var remaining = maximumBytes
            let requests = try missingItems.map { index -> FilePreviewImage in
                guard slots.indices.contains(index), let image = slots[index], image.size > 0 else { throw missing }
                guard image.size <= remaining else { throw PreviewShareError.tooLarge }
                remaining -= image.size
                return image
            }
            guard let loaded = try store.filePreviewImages(requests, maximumBytes: maximumBytes) else { throw missing }
            images = loaded
        } else {
            images = try missingItems.map { index in
                let formats = payload.items[index].representations
                guard let choice = attachmentIndex(formats.map(\.type), formats.map { $0.data.count }) else { throw missing }
                return formats[choice]
            }
        }
        var pending = images.makeIterator()
        return try originals.map { url in
            if let url { return .original(url) }
            guard let image = pending.next(), !image.data.isEmpty else { throw missing }
            return .staged(image.data, UTType(image.type)?.preferredFilenameExtension ?? "bin")
        }
    }

    func discardStagedFile() {
        if let stagingDirectory { try? FileManager.default.removeItem(at: stagingDirectory) }
    }

    private static func makeStagingDirectory(in root: URL, keeping activeDirectories: Set<URL>) throws -> URL {
        let manager = FileManager.default
        let permissions: [FileAttributeKey: Any] = [.posixPermissions: 0o700]
        try manager.createDirectory(at: root, withIntermediateDirectories: true, attributes: permissions)
        let keys: Set<URLResourceKey> = [.isDirectoryKey, .isSymbolicLinkKey, .contentModificationDateKey]
        let rootProperties = try root.resourceValues(forKeys: keys)
        guard rootProperties.isDirectory == true, rootProperties.isSymbolicLink != true else { throw PreviewShareError.unavailable }
        try manager.setAttributes(permissions, ofItemAtPath: root.path)

        let expiration = Date().addingTimeInterval(-abandonedLifetime)
        let activePaths = Set(activeDirectories.map { $0.resolvingSymlinksInPath().path })
        let entries = try manager.contentsOfDirectory(at: root, includingPropertiesForKeys: Array(keys))
        var remaining = 0
        for directory in entries where UUID(uuidString: directory.lastPathComponent) != nil {
            guard let properties = try? directory.resourceValues(forKeys: keys), properties.isDirectory == true,
                  properties.isSymbolicLink != true else { continue }
            if let modified = properties.contentModificationDate, modified < expiration,
               !activePaths.contains(directory.resolvingSymlinksInPath().path),
               (try? manager.removeItem(at: directory)) != nil { continue }
            remaining += 1
        }
        guard remaining < maximumStagedItems else { throw PreviewShareError.stagingFull }
        let directory = root.appendingPathComponent(UUID().uuidString, isDirectory: true)
        try manager.createDirectory(at: directory, withIntermediateDirectories: false, attributes: permissions)
        return directory
    }
}

@MainActor
final class PreviewShare: NSObject, NSSharingServicePickerDelegate, NSSharingServiceDelegate {
    private let item: PreviewShareItem
    private var picker: NSSharingServicePicker?
    private var onPickerChange: ((NSSharingServicePicker?) -> Void)?
    private var onFinish: (() -> Void)?
    private var choseService = false

    var stagingDirectory: URL? { item.stagingDirectory }

    init(item: PreviewShareItem, onFinish: @escaping () -> Void) {
        self.item = item
        self.onFinish = onFinish
    }

    func show(relativeTo anchor: NSView, rect: NSRect? = nil,
              onPickerChange: ((NSSharingServicePicker?) -> Void)? = nil) {
        guard picker == nil, onFinish != nil else { return }
        let picker = NSSharingServicePicker(items: item.sharingItems)
        picker.delegate = self
        self.picker = picker
        self.onPickerChange = onPickerChange
        onPickerChange?(picker)
        picker.show(relativeTo: rect ?? anchor.bounds, of: anchor, preferredEdge: .minY)
    }

    nonisolated func sharingServicePicker(_ picker: NSSharingServicePicker, delegateFor service: NSSharingService) -> (any NSSharingServiceDelegate)? {
        self
    }

    nonisolated func sharingServicePicker(_ picker: NSSharingServicePicker, didChoose service: NSSharingService?) {
        let selected = service != nil
        let pickerID = ObjectIdentifier(picker)
        DispatchQueue.main.async { [weak self] in
            guard let self, let active = self.picker, ObjectIdentifier(active) == pickerID else { return }
            self.pickerDidClose()
            if selected { self.choseService = true }
            else if !self.choseService { self.finish() }
        }
    }

    func sharingService(_ service: NSSharingService, didShareItems items: [Any]) {
        finish()
    }

    func sharingService(_ service: NSSharingService, didFailToShareItems items: [Any], error: any Error) {
        finish()
    }

    // History navigation can resume when the menu closes. The service may
    // still be reading the staged file until its completion callback.
    private func pickerDidClose() {
        let notify = onPickerChange
        onPickerChange = nil
        notify?(nil)
    }

    private func finish() {
        guard let onFinish else { return }
        self.onFinish = nil
        pickerDidClose()
        picker = nil
        item.discardStagedFile()
        onFinish()
    }
}
