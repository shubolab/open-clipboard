import Foundation

/// A preview keeps the paths and a slot for each original pasteboard item.
/// Opening a group does not read its image attachments or pin a WAL reader.
package struct FilePreviewSource: Sendable {
    package let references: ClipboardPayload
    package let images: [FilePreviewImage?]
}

/// Optional slots in large groups need only a pointer for files without a snapshot.
package final class FilePreviewImage: Sendable {
    fileprivate let store: ObjectIdentifier
    fileprivate let entry: ClipSummary
    fileprivate let version: HistoryStore.ContextVersion
    fileprivate let item: Int
    fileprivate let format: Int
    fileprivate let type: String
    fileprivate let size: Int

    fileprivate init(store: HistoryStore, entry: ClipSummary, version: HistoryStore.ContextVersion,
                     item: Int, format: Int, type: String, size: Int) {
        self.store = ObjectIdentifier(store)
        self.entry = entry
        self.version = version
        self.item = item
        self.format = format
        self.type = type
        self.size = size
    }
}

extension HistoryStore {
    private static let filePreviewByteLimit = 4 * 1_024 * 1_024
    private static let legacyFilePreviewLimit = 1_024 * 1_024

    package func filePreviewSource(for entry: ClipSummary,
                                   acceptsImage: (String, Int) -> Bool) throws -> FilePreviewSource? {
        guard entry.kind == .file else { return nil }
        var images: [FilePreviewImage?] = []
        let references = try previewFormats(for: entry, matching: nil, selecting: { item, types, sizes, _, version in
            func isReference(_ index: Int) -> Bool {
                types[index] == "public.file-url" || types[index] == "NSFilenamesPboardType"
            }
            let paths = types.indices.filter(isReference)
            // A retained Finder image belongs to a single modern file URL.
            // A legacy list may represent many files, with no image-to-path map.
            var image: FilePreviewImage?
            if let file = types.firstIndex(of: "public.file-url"), file == types.lastIndex(of: "public.file-url"),
               let format = types.indices.first(where: {
                   !isReference($0) && (1...Self.filePreviewByteLimit).contains(sizes[$0])
                       && acceptsImage(types[$0], sizes[$0])
               }) {
                image = FilePreviewImage(store: self, entry: entry, version: version,
                                         item: item, format: format, type: types[format], size: sizes[format])
            }
            images.append(image)
            return paths
        }, maximumBytes: Self.filePreviewByteLimit, maximumLegacyBytes: Self.legacyFilePreviewLimit)
        guard let references else { return nil }
        return FilePreviewSource(references: references, images: images)
    }

    /// Reopen the original item only if the displayed path needs its fallback.
    /// Revalidate both the payload and format position before reading any bytes.
    package func filePreviewImage(_ image: FilePreviewImage) throws -> ClipboardRepresentation? {
        guard image.store == ObjectIdentifier(self) else { return nil }
        let payload = try previewFormats(for: image.entry, matching: image.version, selecting: { item, types, sizes, _, _ in
            guard item == image.item else { return [] }
            guard types.indices.contains(image.format), types[image.format] == image.type,
                  sizes[image.format] == image.size else { return nil }
            return [image.format]
        }, maximumBytes: Self.filePreviewByteLimit, maximumLegacyBytes: Self.legacyFilePreviewLimit)
        return payload?.items[image.item].representations.first
    }
}
