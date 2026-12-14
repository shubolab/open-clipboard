import AppKit
import ClipboardCore

enum RichCardSource {
    static let maximumRepresentationBytes = 32 * 1024
    static let maximumExcerptPayloadBytes = 96 * 1024
    static let types = [NSPasteboard.PasteboardType.rtfd, .rtf, .html].map(\.rawValue)

    static func read(_ entry: ClipSummary, in store: HistoryStore) throws -> ClipboardPayload? {
        guard !Task.isCancelled, entry.kind == .richText || entry.kind == .link else { return nil }
        let payload: ClipboardPayload?
        if entry.byteCount <= 4_096 {
            // Avoid opening a separate SQLite reader for tiny clips.
            payload = try store.payload(for: entry.id, maximumEncodedBytes: 4_096)
        } else {
            payload = try store.previewFormats(for: entry, selecting: { names, sizes, single in
                guard single else { return nil }
                var indices = names.indices.filter { sizes[$0] <= maximumRepresentationBytes && types.contains(names[$0]) }
                guard !indices.isEmpty else { return nil }
                if let links = names.firstIndex(where: LinkTitles.webURLsWithTitles.contains) {
                    guard sizes[links] <= LinkTitles.maximumWebKitBytes else { return nil }
                    indices.append(links)
                }
                return indices
            }, maximumBytes: maximumExcerptPayloadBytes, maximumLegacyBytes: maximumExcerptPayloadBytes)
        }
        // A single item's styled text would replace the combined excerpt and
        // its search hits. WebKit can put several bookmarks in just one item.
        guard !Task.isCancelled, let payload, payload.items.count == 1,
              LinkTitles.webKitGroup(in: payload) == nil else { return nil }
        return payload
    }
}
