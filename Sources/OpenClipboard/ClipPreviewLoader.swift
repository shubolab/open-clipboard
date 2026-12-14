import AppKit
import ClipboardCore

// A single worker serves the quick preview and pinned windows. It keeps no
// cache and releases the original image before handing the thumbnail to AppKit.
actor ClipPreviewLoader {
    static let shared = ClipPreviewLoader()

    enum ImageGroup: Sendable {
        // Keep the revision rather than retaining every encoded image for
        // the lifetime of a pinned preview. Older clips have no layout.
        case indexed(HistoryStore, ClipboardPayloadLayout)
        case embedded([ClipboardRepresentation?])

        static func indexedGroup(for entry: ClipSummary, in store: HistoryStore) throws -> Self? {
            guard entry.kind == .image, entry.byteCount > 4_096,
                  let layout = try store.payloadLayout(for: entry.id, maximumEncodedBytes: entry.byteCount),
                  layout.items.count > 1 else { return nil }
            return .indexed(store, layout)
        }

        static func images(in payload: ClipboardPayload) -> [ClipboardRepresentation?] {
            payload.items.map { ClipPresentation.imageRepresentation(.init(items: [$0])) }
        }

        var count: Int {
            switch self {
            case .indexed(_, let layout): return layout.items.count
            case .embedded(let images): return images.count
            }
        }

        func representation(at index: Int) throws -> ClipboardRepresentation? {
            guard (0..<count).contains(index) else { return nil }
            switch self {
            case .indexed(let store, let layout):
                guard let payload = try store.payload(matching: layout),
                      payload.items.count == layout.items.count else { return nil }
                return ClipPresentation.imageRepresentation(.init(items: [payload.items[index]]))
            case .embedded(let images): return images[index]
            }
        }
    }

    enum ImagePage {
        case image(NSImage), pdf(Data), unavailable
    }

    func thumbnail(for frame: ClipboardRepresentation) -> NSImage? {
        guard !Task.isCancelled else { return nil }
        return autoreleasepool { Self.render(frame) }
    }

    private static func render(_ frame: ClipboardRepresentation) -> NSImage? {
        if frame.type == NSPasteboard.PasteboardType.tiff.rawValue,
           let image = try? TIFFCardThumbnail(data: frame.data).image(maxPixelSize: 1600) {
            return image
        }
        guard !Task.isCancelled else { return nil }
        return ClipPresentation.thumbnail(frame, maxPixelSize: 1600, prefersHDR: true)
    }

    private func thumbnail(for part: ClipboardImagePart) -> NSImage? {
        if part.type == NSPasteboard.PasteboardType.tiff.rawValue,
           let image = try? TIFFCardThumbnail(part).image(maxPixelSize: 1600) {
            return image
        }
        guard !Task.isCancelled else { return nil }
        return ClipPresentation.thumbnail(part, maxPixelSize: 1600, prefersHDR: true)
    }

    func fileThumbnail(for entry: FilePreviewGroup.Entry) -> NSImage? {
        autoreleasepool {
            guard !Task.isCancelled, let snapshot = try? entry.readSnapshot() else { return nil }
            if snapshot.type == "public.svg-image" {
                return FinderImageSnapshot.svgPreview(snapshot.data, maxPixelSize: 1600)
            }
            return thumbnail(for: snapshot)
        }
    }

    func page(in group: ImageGroup, at index: Int) -> ImagePage {
        autoreleasepool {
            guard !Task.isCancelled, (0..<group.count).contains(index) else { return .unavailable }
            if case .indexed(let store, let layout) = group,
               let items = try? store.imageParts(for: layout.id, matching: layout) {
                guard let part = ClipPresentation.imagePart(items[index]), !Task.isCancelled else { return .unavailable }
                if part.type == NSPasteboard.PasteboardType.pdf.rawValue {
                    guard let data = try? part.data() else { return .unavailable }
                    return .pdf(data)
                }
                guard let image = thumbnail(for: part) else { return .unavailable }
                return .image(image)
            }
            guard !Task.isCancelled, let frame = try? group.representation(at: index),
                  !Task.isCancelled else { return .unavailable }
            if frame.type == NSPasteboard.PasteboardType.pdf.rawValue { return .pdf(frame.data) }
            guard let image = thumbnail(for: frame) else { return .unavailable }
            return .image(image)
        }
    }

    struct Content {
        static let textPreviewLimit = 1_048_576
        let entry: ClipSummary
        let payload: ClipboardPayload
        let image: NSImage?
        let combinedText: String?
        let imageGroup: ImageGroup?
        let files: FilePreviewGroup?
        let query: String?
        let textPage: TextPreviewPage?
        let pageStore: HistoryStore?

        init(entry: ClipSummary, payload: ClipboardPayload, imageGroup: ImageGroup? = nil,
             renderedImage: NSImage? = nil, query: String? = nil, textPage: TextPreviewPage? = nil,
             pageStore: HistoryStore? = nil, fileGroup: FilePreviewGroup? = nil) {
            self.entry = entry
            self.query = query
            self.textPage = textPage
            self.pageStore = pageStore
            files = fileGroup ?? (entry.kind == .file ? FilePreviewGroup(payload: payload, query: query) : nil)
            if entry.kind == .file {
                self.imageGroup = nil
                combinedText = files == nil ? uiText("The complete file list could not be previewed.") : nil
                self.payload = ClipboardPayload(items: [])
                image = nil
                return
            }
            if entry.kind == .image, imageGroup != nil || payload.items.count > 1 {
                self.imageGroup = imageGroup ?? .embedded(ImageGroup.images(in: payload))
                combinedText = nil
                self.payload = ClipboardPayload(items: [])
                image = nil
                return
            }
            self.imageGroup = nil
            if entry.kind == .link, let group = LinkTitles.linkGroup(in: payload) {
                // Never load one bookmark as a web page on behalf of the group.
                combinedText = group.text ?? NSLocalizedString("Preview unavailable for this format.", comment: "No clipboard preview")
                self.payload = ClipboardPayload(items: [])
                image = nil
                return
            }
            if payload.items.count > 1, entry.kind.canEditText {
                // Decoding a single rich representation would hide all its siblings.
                combinedText = Self.previewText(payload.items)
                self.payload = ClipboardPayload(items: [])
                image = nil
                return
            }
            combinedText = nil
            if let renderedImage {
                image = renderedImage
            } else if entry.kind == .image, let source = ClipPresentation.imageRepresentation(payload),
               source.type != NSPasteboard.PasteboardType.pdf.rawValue {
                image = ClipPreviewLoader.render(source)
            } else {
                image = nil
            }
            // PDFView needs the PDF itself. A failed decode can still have a
            // useful text representation to show instead.
            self.payload = image == nil ? payload : ClipboardPayload(items: [])
        }

        private static func previewText(_ items: [ClipboardItem]) -> String {
            var result = ""
            for (index, item) in items.enumerated() {
                guard let part = autoreleasepool(invoking: { BatchPaste.plainText(.init(items: [item])) }) else {
                    return NSLocalizedString("Preview unavailable for this format.", comment: "No clipboard preview")
                }
                if index > 0 { result.append("\n") }
                // One extra byte tells the text view to show its truncation notice.
                let remaining = textPreviewLimit + 1 - result.utf8.count
                if part.utf8.count >= remaining {
                    result.append(String(decoding: part.utf8.prefix(remaining), as: UTF8.self))
                    break
                }
                result.append(part)
            }
            return result
        }
    }

    func loadPage(for entry: ClipSummary, in store: HistoryStore, from page: TextPreviewPage,
                  index: Int) throws -> TextPreviewPage? {
        try autoreleasepool {
            try store.textPreviewPage(for: entry, from: page, index: index)
        }
    }

    func loadMatch(for entry: ClipSummary, in store: HistoryStore, query: String, from page: TextPreviewPage,
                   after active: NSRange?, backwards: Bool) throws -> (page: TextPreviewPage, hit: NSRange?)? {
        try autoreleasepool {
            try store.textPreviewMatch(for: entry, query: query, from: page, after: active, backwards: backwards)
        }
    }

    private static func previewFormat(_ type: String, count: Int) -> Bool {
        switch type {
        case NSPasteboard.PasteboardType.rtfd.rawValue: return count <= 4 * Content.textPreviewLimit
        case NSPasteboard.PasteboardType.rtf.rawValue: return count <= Content.textPreviewLimit
        case NSPasteboard.PasteboardType.html.rawValue: return count <= 256 * 1024
        case NSPasteboard.PasteboardType.fileURL.rawValue, ClipPresentation.legacyFileType: return true
        default: return EditableClipText.accepts(type)
        }
    }

    func load(_ id: Int64, in store: HistoryStore, query: String? = nil) throws -> Content? {
        try autoreleasepool {
            guard !Task.isCancelled, let entry = try store.entry(for: id), !Task.isCancelled else { return nil }
            if entry.kind == .link {
                guard let payload = try ClipReference.readLinkForPreview(entry, in: store) else { return nil }
                return Content(entry: entry, payload: payload, query: query)
            }
            if entry.kind == .file {
                let group = try FilePreviewGroup.read(entry, in: store, query: query)
                guard !Task.isCancelled else { return nil }
                return Content(entry: entry, payload: .init(items: []), query: query, fileGroup: group)
            }
            if entry.byteCount > TextPreviewPage.byteLimit, [.text, .richText].contains(entry.kind) {
                if let page = try store.textPreviewPage(for: entry, query: query) {
                    return Content(entry: entry, payload: .init(items: []), query: query, textPage: page, pageStore: store)
                }
                if let payload = try store.previewFormats(for: entry, including: Self.previewFormat,
                                                           maximumBytes: 7 * Content.textPreviewLimit) {
                    return Content(entry: entry, payload: payload, query: query)
                }
            }
            if let group = try ImageGroup.indexedGroup(for: entry, in: store) {
                return Content(entry: entry, payload: .init(items: []), imageGroup: group)
            }
            if entry.kind == .image, entry.byteCount > ClipPresentation.inlineImageLimit,
               let items = try store.imageParts(for: id), items.count == 1,
               let part = ClipPresentation.imagePart(items[0]), !Task.isCancelled {
                if part.type == NSPasteboard.PasteboardType.pdf.rawValue {
                    let pdf = ClipboardRepresentation(type: part.type, data: try part.data())
                    return Content(entry: entry, payload: .init(items: [.init(representations: [pdf])]))
                }
                if let image = thumbnail(for: part) {
                    return Content(entry: entry, payload: .init(items: []), renderedImage: image)
                }
            }
            guard !Task.isCancelled, let payload = try store.payload(for: id),
                  !Task.isCancelled else { return nil }
            // A small encoded payload can repeat the same bytes in many items.
            if entry.byteCount <= TextPreviewPage.byteLimit, payload.items.count > 1,
               payload.byteCount + payload.items.count - 1 > TextPreviewPage.byteLimit,
               let page = try store.textPreviewPage(for: entry, query: query) {
                return Content(entry: entry, payload: .init(items: []), query: query, textPage: page, pageStore: store)
            }
            return Content(entry: entry, payload: payload, query: query)
        }
    }
}
