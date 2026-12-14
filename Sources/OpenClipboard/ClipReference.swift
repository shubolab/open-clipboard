import AppKit
import ClipboardCore
import UniformTypeIdentifiers

/// Paths and link conversions do not need Finder thumbnails, browser icons,
/// or the other rich representations copied alongside a URL.
enum ClipReference: Sendable {
    case file, link

    // Imported payloads can predate the conversion to the standard concealment marker.
    static func isPrivacyMarker(_ type: String) -> Bool {
        MacClipboard.concealedTypes.contains(.init(type))
    }

    static func isConcealed(_ payload: ClipboardPayload) -> Bool {
        payload.items.contains { item in
            item.representations.contains { isPrivacyMarker($0.type) }
        }
    }

    private static func fileFormat(_ type: String) -> Bool {
        isPrivacyMarker(type) || type == NSPasteboard.PasteboardType.fileURL.rawValue || type == ClipPresentation.legacyFileType
    }

    private static func isMetadata(_ type: String) -> Bool {
        isPrivacyMarker(type) || type == LinkTitles.urlName
    }

    private static let referenceLimit = 1_048_576

    static func linkIndices(_ types: [String], _ sizes: [Int], single: Bool, requireCompleteText: Bool = false) -> [Int]? {
        let url = NSPasteboard.PasteboardType.URL.rawValue
        let string = NSPasteboard.PasteboardType.string.rawValue
        let native = types.contains(url) || types.contains(where: LinkTitles.webURLsWithTitles.contains)
        let plain = types.firstIndex(of: string) ?? (native ? nil : types.firstIndex {
            !isMetadata($0) && UTType($0)?.conforms(to: .plainText) == true
        })
        let rich = native || plain != nil ? nil : types.firstIndex(of: NSPasteboard.PasteboardType.rtf.rawValue)
        var selected: [Int] = []
        for index in types.indices {
            let type = types[index], bytes = sizes[index]
            if type == url {
                guard bytes > 0, bytes <= 8_192 else { return nil }
            } else if LinkTitles.webURLsWithTitles.contains(type) {
                // A rejected list must never reveal just its compatibility URL.
                guard bytes > 0, bytes <= LinkTitles.maximumWebKitBytes else { return nil }
            } else if type == LinkTitles.urlName || (native && index == plain) {
                if bytes > LinkTitles.maximumURLNameBytes {
                    // A menu may omit a long description. An exact rule for the
                    // entire group must account for every item's description.
                    if requireCompleteText && !single { return nil }
                    continue
                }
            } else if index == plain {
                // With no native URL the text itself is the destination.
                guard bytes > 0, (single && !requireCompleteText) || bytes <= 8_192 else { return nil }
            } else if index == rich {
                guard bytes <= referenceLimit else { return nil }
            } else if !isPrivacyMarker(type) {
                continue
            }
            selected.append(index)
        }
        return selected.contains(where: { !isMetadata(types[$0]) }) ? selected : nil
    }

    func item(types: [String], sizes: [Int], read: (Int) throws -> Data) throws -> ClipboardItem? {
        let indices: [Int]
        switch self {
        case .file:
            indices = types.indices.filter { Self.fileFormat(types[$0]) }
            guard indices.contains(where: { !Self.isMetadata(types[$0]) }) else { return nil }
        case .link:
            // Returning nil asks the loader to read the whole original item.
            // Keep an unreadable link's position so the conversion fails as a unit.
            indices = Self.linkIndices(types, sizes, single: true) ?? []
        }
        return try ClipboardItem(representations: indices.map { index in
            ClipboardRepresentation(type: types[index], data: try read(index))
        })
    }

    static func read(_ entry: ClipSummary, in store: HistoryStore, forMenu: Bool = false) throws -> ClipboardPayload? {
        if entry.kind == .link { return try readLink(entry, in: store, preview: false) }
        guard entry.kind == .file else { return nil }
        if entry.byteCount > 64 * 1024 {
            if let payload = try store.previewFormats(for: entry, including: { type, _ in
                fileFormat(type)
            }, maximumBytes: referenceLimit),
               payload.items.allSatisfy({ $0.representations.contains { !isMetadata($0.type) } }) {
                return payload
            }
        }
        // An explicit open can still resolve older formats outside the binary schema.
        return try store.payload(for: entry.id, maximumEncodedBytes: forMenu ? referenceLimit : nil)
    }

    static func readLinkForPreview(_ entry: ClipSummary, in store: HistoryStore,
                                   requireCompleteText: Bool = false) throws -> ClipboardPayload? {
        try readLink(entry, in: store, preview: true, requireCompleteText: requireCompleteText)
    }

    private static func readLink(_ entry: ClipSummary, in store: HistoryStore, preview: Bool,
                                 requireCompleteText: Bool = false) throws -> ClipboardPayload? {
        guard entry.kind == .link else { return nil }
        return try store.previewFormats(for: entry, selecting: { types, sizes, single in
            linkIndices(types, sizes, single: single, requireCompleteText: requireCompleteText)
        }, maximumBytes: referenceLimit, singleItemLimit: preview && !requireCompleteText ? 7 * referenceLimit : nil,
           maximumLegacyBytes: referenceLimit)
    }
}
