import AppKit
import ClipboardCore
import UniformTypeIdentifiers

/// Paths and link conversions do not need Finder thumbnails, browser icons,
/// or the other rich representations copied alongside a URL.
enum ClipReference: Sendable {
    case file, link

    func accepts(_ type: String) -> Bool {
        if type == MacClipboard.concealedType.rawValue { return true }
        switch self {
        case .file:
            return type == NSPasteboard.PasteboardType.fileURL.rawValue || type == ClipPresentation.legacyFileType
        case .link:
            return type == NSPasteboard.PasteboardType.URL.rawValue || LinkTitles.webURLsWithTitles.contains(type)
                || type == NSPasteboard.PasteboardType.string.rawValue || UTType(type)?.conforms(to: .plainText) == true
        }
    }

    func item(types: [String], read: (Int) throws -> Data) throws -> ClipboardItem? {
        let indices = types.indices.filter { accepts(types[$0]) }
        guard indices.contains(where: { types[$0] != MacClipboard.concealedType.rawValue }) else { return nil }
        return try ClipboardItem(representations: indices.map { index in
            try ClipboardRepresentation(type: types[index], data: read(index))
        })
    }

    static func read(_ entry: ClipSummary, in store: HistoryStore, forMenu: Bool = false) throws -> ClipboardPayload? {
        guard entry.kind == .file || entry.kind == .link else { return nil }
        let budget = 1_048_576
        if entry.byteCount > 64 * 1024 {
            let selection: Self = entry.kind == .file ? .file : .link
            if let payload = try store.previewFormats(for: entry, including: { type, _ in selection.accepts(type) },
                                                      maximumBytes: budget),
               payload.items.allSatisfy({ $0.representations.contains { $0.type != MacClipboard.concealedType.rawValue } }) {
                return payload
            }
        }
        // An explicit open can still resolve older formats outside the binary schema.
        return try store.payload(for: entry.id, maximumEncodedBytes: forMenu ? budget : nil)
    }
}
