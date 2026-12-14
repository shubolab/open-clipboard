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

    func accepts(_ type: String) -> Bool {
        if Self.isPrivacyMarker(type) { return true }
        switch self {
        case .file:
            return type == NSPasteboard.PasteboardType.fileURL.rawValue || type == ClipPresentation.legacyFileType
        case .link:
            return type == NSPasteboard.PasteboardType.URL.rawValue || type == LinkTitles.urlName
                || LinkTitles.webURLsWithTitles.contains(type)
                || type == NSPasteboard.PasteboardType.string.rawValue || UTType(type)?.conforms(to: .plainText) == true
        }
    }

    private static func isMetadata(_ type: String) -> Bool {
        isPrivacyMarker(type) || type == LinkTitles.urlName
    }

    func item(types: [String], sizes: [Int], read: (Int) throws -> Data) throws -> ClipboardItem? {
        let indices = types.indices.filter {
            accepts(types[$0]) && (types[$0] != LinkTitles.urlName || sizes[$0] <= LinkTitles.maximumURLNameBytes)
        }
        guard indices.contains(where: { !Self.isMetadata(types[$0]) }) else { return nil }
        return try ClipboardItem(representations: indices.map { index in
            ClipboardRepresentation(type: types[index], data: try read(index))
        })
    }

    static func read(_ entry: ClipSummary, in store: HistoryStore, forMenu: Bool = false) throws -> ClipboardPayload? {
        guard entry.kind == .file || entry.kind == .link else { return nil }
        let budget = 1_048_576
        if entry.byteCount > 64 * 1024 {
            let selection: Self = entry.kind == .file ? .file : .link
            if let payload = try store.previewFormats(for: entry, including: { type, bytes in
                selection.accepts(type) && (type != LinkTitles.urlName || bytes <= LinkTitles.maximumURLNameBytes)
            }, maximumBytes: budget),
               payload.items.allSatisfy({ $0.representations.contains { !isMetadata($0.type) } }) {
                return payload
            }
        }
        // An explicit open can still resolve older formats outside the binary schema.
        return try store.payload(for: entry.id, maximumEncodedBytes: forMenu ? budget : nil)
    }
}
