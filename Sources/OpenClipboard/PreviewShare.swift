import AppKit
import ClipboardCore
import UniformTypeIdentifiers

enum PreviewShareError: LocalizedError {
    case unavailable, incomplete, tooLarge, stagingFull

    var errorDescription: String? {
        switch self {
        case .unavailable: return uiText("This clip has no content that can be shared.")
        case .incomplete: return uiText("One or more items are unavailable. Nothing was shared.")
        case .tooLarge: return uiText("Preview sharing is limited to 32 MB per clip.")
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

    static func prepare(
        entry: ClipSummary, payload: ClipboardPayload, keeping activeDirectories: Set<URL>,
        stagingRoot: URL = FileManager.default.temporaryDirectory.appendingPathComponent("dev.openclipboard.app.preview-share", isDirectory: true)
    ) throws -> Self {
        if entry.kind == .link, let group = LinkTitles.linkGroup(in: payload) {
            guard let destinations = group.destinations, let text = group.text else { throw PreviewShareError.incomplete }
            // Share the labels and addresses as one ordered text. Keep the original
            // URLs available to consumers that work directly with URL objects.
            return Self(urls: destinations.map(\.url), stagingDirectory: nil, linkText: text)
        }
        let parts = try Self.parts(for: entry, payload: payload)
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

    private static func attachments(in payload: ClipboardPayload) throws -> [Part] {
        var parts: [Part] = []
        for item in payload.items {
            let single = ClipboardPayload(items: [item])
            let files = ClipPresentation.fileURLs(single)
            let missing: PreviewShareError = payload.items.count > 1 || files.count > 1 ? .incomplete : .unavailable
            let references = item.representations.filter { $0.type == UTType.fileURL.identifier }
            guard references.count <= files.count else { throw missing }
            if !files.isEmpty, files.allSatisfy({ FileManager.default.fileExists(atPath: $0.path) }) {
                parts.append(contentsOf: files.map(Part.original))
                continue
            }
            // Only a single file reference can be paired with this item's snapshot.
            // A legacy list with a missing path must never collapse into one image.
            guard files.count <= 1 else { throw missing }
            let snapshot = files.count == 1 ? FinderImageSnapshot.image(in: item) : nil
            guard let image = snapshot ?? ClipPresentation.imageRepresentation(single),
                  !image.data.isEmpty else { throw missing }
            parts.append(.staged(image.data, UTType(image.type)?.preferredFilenameExtension ?? "bin"))
        }
        return parts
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
