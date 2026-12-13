import AppKit
import ClipboardCore

enum PlainTextListStyle: CaseIterable, Sendable {
    case withoutBullet, dash, star, numbered
}

@MainActor
enum BatchPaste {
    private static let richTypes = [NSPasteboard.PasteboardType.rtfd, .rtf, .html].map(\.rawValue)
    private nonisolated static let maximumTextListBytes = 32 * 1_024 * 1_024

    nonisolated static func plainText(_ payload: ClipboardPayload, requiringEveryItem: Bool = true) -> String? {
        let text = payload.items.compactMap { item -> String? in
            let clip = ClipboardPayload(items: [item])
            // A browser may advertise HTML for just its first bookmark.
            // An incomplete group must not fall back to that fragment.
            if let group = LinkTitles.webKitGroup(in: clip) { return group.text }
            if let text = ClipPresentation.plainText(clip) ?? ClipboardHTMLText.pasteText(in: item) { return text }
            guard let formatted = EditableClipText.readRTF(item.representations, maximumBytes: 4 * 1024 * 1024) else { return nil }
            let text = EditableClipText.plainText(formatted)
            return text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty ? nil : text
        }
        guard !text.isEmpty, !requiringEveryItem || text.count == payload.items.count else { return nil }
        return text.joined(separator: "\n")
    }

    /// The list submenu and the final conversion need the same text formats,
    /// even if the source application also supplied a large image.
    nonisolated static func textListSource(for id: Int64, in store: HistoryStore,
                                          limit: Int = .max, cancellation: HistorySearchCancellation) throws -> ClipboardPayload? {
        if cancellation.isCancelled { throw CancellationError() }
        if let layout = try store.payloadLayout(for: id, maximumEncodedBytes: limit) {
            if cancellation.isCancelled { throw CancellationError() }
            return try store.payload(matching: layout, including: EditableClipText.accepts)
        }
        // Older, small and file-based records may not have a layout index.
        return try store.payloads(for: [id], maximumEncodedBytes: limit, cancellation: cancellation)?.first
    }

    nonisolated static func textListStyles(for payload: ClipboardPayload,
                                          cancellation: HistorySearchCancellation? = nil) -> [PlainTextListStyle] {
        guard cancellation?.isCancelled != true, let text = plainText(payload) else { return [] }
        let reachedEnd = visitListLines(in: text, cancellation: cancellation) { line, lineNumber in
            line.isEmpty || bulletPrefix(in: line.trimmingCharacters(in: .whitespacesAndNewlines), lineNumber: lineNumber) == nil
        }
        guard cancellation?.isCancelled != true else { return [] }
        return reachedEnd ? [.dash, .star, .numbered] : [.withoutBullet]
    }

    // Build the pasteboard representation on the reader queue. This avoids a
    // second large string and UTF-8 conversion on the main thread.
    nonisolated static func textListPayload(_ payload: ClipboardPayload, style: PlainTextListStyle,
                                            cancellation: HistorySearchCancellation? = nil,
                                            maximumBytes: Int = maximumTextListBytes) -> ClipboardPayload? {
        guard cancellation?.isCancelled != true, let text = plainText(payload) else { return nil }
        var result = Data()
        var remainingBytes = min(maximumBytes, maximumTextListBytes)
        let reachedEnd = visitListLines(in: text, cancellation: cancellation) { line, lineNumber in
            let trimmed = line.isEmpty ? "" : line.trimmingCharacters(in: .whitespacesAndNewlines)
            if trimmed.isEmpty && style != .withoutBullet { return true }
            let prefix: String
            var body = trimmed[...]
            switch style {
            case .withoutBullet:
                prefix = ""
                if let bullet = bulletPrefix(in: trimmed, lineNumber: lineNumber) {
                    body = trimmed.dropFirst(bullet.count)
                }
            case .dash:
                prefix = "- "
            case .star:
                prefix = "* "
            case .numbered:
                prefix = "\(lineNumber). "
            }
            let lineBytes = prefix.utf8.count + body.utf8.count + 1
            guard lineBytes <= remainingBytes else { return false }
            remainingBytes -= lineBytes
            result.append(contentsOf: prefix.utf8)
            result.append(contentsOf: body.utf8)
            result.append(10)
            return true
        }
        guard reachedEnd, cancellation?.isCancelled != true else { return nil }
        var formats = [ClipboardRepresentation(type: NSPasteboard.PasteboardType.string.rawValue, data: result)]
        let concealed = MacClipboard.concealedType.rawValue
        if payload.items.contains(where: { $0.representations.contains { $0.type == concealed } }) {
            formats.append(.init(type: concealed, data: Data()))
        }
        return ClipboardPayload(items: [.init(representations: formats)])
    }

    nonisolated private static func visitListLines(in text: String, cancellation: HistorySearchCancellation? = nil,
                                                   _ visit: (Substring, Int) -> Bool) -> Bool {
        // Count blank source lines, but treat CRLF as one line ending.
        let scalars = text.unicodeScalars
        let newlines = CharacterSet.newlines
        var lineStart = scalars.startIndex
        var lineNumber = 1
        var scanned = 0
        var index = lineStart
        while index != scalars.endIndex {
            scanned &+= 1
            if scanned & 0x3fff == 0 && cancellation?.isCancelled == true { return false }
            let end = index
            let scalar = scalars[index]
            scalars.formIndex(after: &index)
            guard newlines.contains(scalar) else { continue }
            guard visit(text[lineStart..<end], lineNumber) else { return false }
            if scalar == "\r", index != scalars.endIndex, scalars[index] == "\n" {
                scalars.formIndex(after: &index)
            }
            lineStart = index
            lineNumber += 1
        }
        return lineStart == scalars.endIndex || visit(text[lineStart...], lineNumber)
    }

    nonisolated private static func bulletPrefix(in line: String, lineNumber: Int) -> String? {
        if let first = line.utf8.first, (48...57).contains(first) {
            let number = "\(lineNumber). "
            return line.hasPrefix(number) ? number : nil
        }
        // A checkbox uses the same dash prefix and leaves its checkbox text after removal.
        if line.hasPrefix("- ") { return "- " }
        if line.hasPrefix("* ") { return "* " }
        return nil
    }

    static func preferringPlainText(_ payload: ClipboardPayload) -> ClipboardPayload {
        ClipboardPayload(items: payload.items.map { item in
            let formats = item.representations
            let clip = ClipboardPayload(items: [item])
            let group = LinkTitles.webKitGroup(in: clip)
            guard formats.contains(where: { richTypes.contains($0.type) }) || group != nil,
                  !formats.contains(where: { $0.type == NSPasteboard.PasteboardType.fileURL.rawValue
                      || $0.type == ClipPresentation.legacyFileType }),
                  let text = group?.text ?? plainText(clip), !text.isEmpty else { return item }
            let plain = ClipboardRepresentation(type: NSPasteboard.PasteboardType.string.rawValue, data: Data(text.utf8))
            let concealed = formats.filter { $0.type == MacClipboard.concealedType.rawValue }
            return ClipboardItem(representations: [plain] + concealed)
        })
    }

    static func concatenateText(_ payloads: [ClipboardPayload]) -> ClipboardPayload? {
        guard payloads.count > 1, payloads.allSatisfy({ !$0.items.isEmpty }) else { return nil }
        let items = payloads.flatMap(\.items)
        let concealed = MacClipboard.concealedType.rawValue
        let isConcealed = items.contains { $0.representations.contains { $0.type == concealed } }
        if !items.contains(where: { $0.representations.contains { richTypes.contains($0.type) } }) {
            // Join directly in the representation we write to the pasteboard. Long plain-text
            // selections do not need an attributed string or the rich-text conversion buffer.
            var bytes = Data()
            for (index, item) in items.enumerated() {
                guard let text = ClipPresentation.plainText(ClipboardPayload(items: [item])),
                      text.utf8.count <= maximumTextListBytes - bytes.count - (index == 0 ? 0 : 1) else { return nil }
                if index > 0 { bytes.append(10) }
                bytes.append(contentsOf: text.utf8)
            }
            var formats = [ClipboardRepresentation(type: NSPasteboard.PasteboardType.string.rawValue, data: bytes)]
            if isConcealed { formats.append(.init(type: concealed, data: Data())) }
            return ClipboardPayload(items: [.init(representations: formats)])
        }
        let richBytesLimit = 4 * 1024 * 1024
        let result = NSMutableAttributedString()
        var styled = false
        var richBytesRemaining = richBytesLimit
        var textBytesRemaining = richBytesLimit
        for (index, item) in items.enumerated() {
            let clip = ClipboardPayload(items: [item])
            let text: NSAttributedString
            if let group = LinkTitles.webKitGroup(in: clip) {
                guard let plain = group.text else { return nil }
                text = NSAttributedString(string: plain)
            } else if let source = richTypes.lazy.compactMap({ type in item.representations.first { $0.type == type } }).first {
                guard source.data.count <= richBytesRemaining,
                      let attributed = EditableClipText(payload: clip, maximumBytes: richBytesRemaining,
                                                        allowsHTMLFormatting: true).formattedText else { return nil }
                text = attributed
                richBytesRemaining -= source.data.count
                styled = true
            } else {
                guard let plain = ClipPresentation.plainText(clip) else { return nil }
                text = NSAttributedString(string: plain)
            }

            let separatorBytes = index == 0 ? 0 : 1
            let textBytes = text.string.utf8.count
            guard textBytes <= textBytesRemaining - separatorBytes else { return nil }
            textBytesRemaining -= textBytes + separatorBytes
            if index > 0 { result.append(NSAttributedString(string: "\n")) }
            result.append(text)
        }

        var plain = result.string
        var formats: [ClipboardRepresentation] = []
        if styled {
            guard let rich = EditableClipText.encode(result), rich.data.count <= richBytesLimit else { return nil }
            if rich.type == NSPasteboard.PasteboardType.rtfd.rawValue { plain = EditableClipText.plainText(result) }
            formats.append(rich)
        }
        formats.append(.init(type: NSPasteboard.PasteboardType.string.rawValue, data: Data(plain.utf8)))
        if isConcealed {
            formats.append(ClipboardRepresentation(type: concealed, data: Data()))
        }
        return ClipboardPayload(items: [ClipboardItem(representations: formats)])
    }
}
