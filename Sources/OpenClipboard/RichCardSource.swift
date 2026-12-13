import AppKit
import ClipboardCore

enum RichCardSource {
    static let maximumRepresentationBytes = 32 * 1024
    static let maximumExcerptPayloadBytes = 96 * 1024
    static let types = [NSPasteboard.PasteboardType.rtfd, .rtf, .html].map(\.rawValue)

    static func read(_ entry: ClipSummary, in store: HistoryStore) throws -> ClipboardPayload? {
        guard !Task.isCancelled, entry.kind == .richText || entry.kind == .link else { return nil }
        let payload: ClipboardPayload?
        if entry.byteCount <= maximumExcerptPayloadBytes {
            // Keep the single-query path for small clips, including legacy payloads.
            payload = try store.payload(for: entry.id, maximumEncodedBytes: maximumExcerptPayloadBytes)
        } else {
            // A short snippet can share a pasteboard item with a multi-megabyte TIFF.
            payload = try store.previewFormats(for: entry, including: { type, count in
                count <= maximumRepresentationBytes && types.contains(type)
            }, maximumBytes: maximumExcerptPayloadBytes)
        }
        return Task.isCancelled ? nil : payload
    }
}
