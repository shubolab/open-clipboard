import ClipboardCore
import Darwin
import Foundation
import UniformTypeIdentifiers

enum ImageGroupExport {
    struct Unavailable: LocalizedError {
        var errorDescription: String? { uiText("Some images are unavailable. Nothing was saved.") }
    }

    private enum Image {
        case part(ClipboardImagePart)
        case inline(ClipboardRepresentation)

        var type: String {
            switch self {
            case .part(let part): return part.type
            case .inline(let image): return image.type
            }
        }

        func write(to file: URL) throws {
            switch self {
            case .inline(let image):
                guard !image.data.isEmpty else { throw Unavailable() }
                try image.data.write(to: file, options: .withoutOverwriting)
            case .part(let part):
                guard part.byteCount > 0 else { throw Unavailable() }
                try Data().write(to: file, options: .withoutOverwriting)
                let handle = try FileHandle(forWritingTo: file)
                defer { try? handle.close() }
                var buffer = Data(count: min(part.byteCount, 256 * 1024))
                var offset = 0
                while offset < part.byteCount {
                    let count = try buffer.withUnsafeMutableBytes { try part.read(at: offset, into: $0) }
                    guard count > 0 else { throw Unavailable() }
                    try handle.write(contentsOf: buffer.prefix(count))
                    offset += count
                }
                try handle.close()
            }
        }
    }

    // Check the revision again only after the user has chosen a destination.
    static func save(_ group: ClipPreviewLoader.ImageGroup, in folder: URL) throws -> URL {
        let images: [Image?]
        switch group {
        case .indexed(let store, let layout):
            if let items = try store.imageParts(for: layout.id, matching: layout) {
                images = items.map { ClipPresentation.imagePart($0).map(Image.part) }
            } else {
                guard let payload = try store.payload(matching: layout),
                      payload.items.count == group.count else { throw Unavailable() }
                images = ClipPreviewLoader.ImageGroup.images(in: payload).map { $0.map(Image.inline) }
            }
        case .embedded(let entries):
            images = entries.map { $0.map(Image.inline) }
        }
        guard images.count > 1 else { throw Unavailable() }
        let files = FileManager.default
        let staging = folder.appendingPathComponent(".\(UUID().uuidString)", isDirectory: true)
        try files.createDirectory(at: staging, withIntermediateDirectories: false, attributes: [.posixPermissions: 0o700])
        var published = false
        defer { if !published { try? files.removeItem(at: staging) } }
        let digits = max(3, String(images.count).count)
        for (offset, image) in images.enumerated() {
            guard let image else { throw Unavailable() }
            let ext = UTType(image.type)?.preferredFilenameExtension ?? "image"
            guard !ext.isEmpty, ext.allSatisfy({ $0.isLetter || $0.isNumber }) else { throw Unavailable() }
            let filename = String(format: "%0*d", Int32(digits), Int32(offset + 1)) + "." + ext
            try image.write(to: staging.appendingPathComponent(filename))
        }

        // An exclusive rename on the same volume publishes the entire set at once.
        let title = uiText("Clipboard Images")
        for number in 1...1_000 {
            let name = number == 1 ? title : "\(title) \(number)"
            let target = folder.appendingPathComponent(name, isDirectory: true)
            let status = staging.withUnsafeFileSystemRepresentation { source in
                target.withUnsafeFileSystemRepresentation { destination -> Int32 in
                    guard let source, let destination else { return EINVAL }
                    return renamex_np(source, destination, UInt32(RENAME_EXCL)) == 0 ? 0 : errno
                }
            }
            if status == EEXIST || status == ENOTEMPTY { continue }
            guard status == 0 else { throw POSIXError(POSIXErrorCode(rawValue: status) ?? .EIO) }
            published = true
            return target
        }
        throw CocoaError(.fileWriteFileExists)
    }
}
