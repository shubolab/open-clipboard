import AppKit
import ClipboardCore
import UniformTypeIdentifiers

enum PreviewShareError: LocalizedError {
    case unavailable, tooLarge, stagingFull

    var errorDescription: String? {
        switch self {
        case .unavailable: return uiText("This clip has no content that can be shared.")
        case .tooLarge: return uiText("Preview sharing is limited to 32 MB per clip.")
        case .stagingFull: return uiText("Too many temporary sharing files are open.")
        }
    }
}

struct PreviewShareItem: Sendable {
    static let maximumBytes = 32 * 1_024 * 1_024
    private static let abandonedLifetime: TimeInterval = 24 * 60 * 60
    private static let maximumStagedItems = 8

    let url: URL
    let stagingDirectory: URL?

    static func prepare(
        entry: ClipSummary, payload: ClipboardPayload, keeping activeDirectories: Set<URL>,
        stagingRoot: URL = FileManager.default.temporaryDirectory.appendingPathComponent("dev.openclipboard.app.preview-share", isDirectory: true)
    ) throws -> Self {
        if entry.kind == .link, let text = ClipPresentation.linkText(payload),
           let url = URL(string: text), url.scheme != nil, !url.isFileURL {
            return Self(url: url, stagingDirectory: nil)
        }
        let manager = FileManager.default
        if let file = ClipPresentation.fileURLs(payload).first(where: { manager.fileExists(atPath: $0.path) }) {
            return Self(url: file, stagingDirectory: nil)
        }

        let data: Data
        let suffix: String
        if let image = ClipPresentation.imageRepresentation(payload) {
            data = image.data
            suffix = UTType(image.type)?.preferredFilenameExtension ?? "bin"
        } else if entry.kind != .file,
                  let text = ClipPresentation.plainText(payload) ?? payload.items.lazy.compactMap(ClipboardHTMLText.pasteText(in:)).first {
            guard text.utf8.count <= maximumBytes else { throw PreviewShareError.tooLarge }
            data = Data(text.utf8)
            suffix = "txt"
        } else {
            throw PreviewShareError.unavailable
        }
        guard data.count <= maximumBytes else { throw PreviewShareError.tooLarge }
        let directory = try makeStagingDirectory(in: stagingRoot, keeping: activeDirectories)
        let forbidden = CharacterSet(charactersIn: "/:\\").union(.controlCharacters)
        let name = String(decoding: entry.title.utf8.prefix(160), as: UTF8.self)
        let stem = name.components(separatedBy: forbidden).joined(separator: " ")
            .trimmingCharacters(in: .whitespacesAndNewlines.union(CharacterSet(charactersIn: ".")))
        let url = directory.appendingPathComponent(stem.isEmpty ? "Clip" : stem).appendingPathExtension(suffix)
        do {
            try data.write(to: url, options: .atomic)
            return Self(url: url, stagingDirectory: directory)
        } catch {
            try? manager.removeItem(at: directory)
            throw error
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
        let picker = NSSharingServicePicker(items: [item.url])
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
