import AppKit
import ClipboardCore

enum PlainTextListStyle: CaseIterable {
    case withoutBullet, dash, star, numbered
}

@MainActor
enum BatchPaste {
    private static let richTypes = [NSPasteboard.PasteboardType.rtfd, .rtf, .html].map(\.rawValue)
    private static let maximumTextListBytes = 32 * 1_024 * 1_024

    static func plainText(_ payload: ClipboardPayload, requiringEveryItem: Bool = true) -> String? {
        let text = payload.items.compactMap { item -> String? in
            let clip = ClipboardPayload(items: [item])
            if let text = ClipPresentation.plainText(clip) ?? ClipboardHTMLText.pasteText(in: item) { return text }
            guard let formatted = EditableClipText(payload: clip, maximumBytes: 4 * 1024 * 1024).formattedText else { return nil }
            let text = EditableClipText.plainText(formatted)
            return text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty ? nil : text
        }
        guard !text.isEmpty, !requiringEveryItem || text.count == payload.items.count else { return nil }
        return text.joined(separator: "\n")
    }

    static func textListStyles(for payload: ClipboardPayload) -> [PlainTextListStyle] {
        guard let text = plainText(payload) else { return [] }
        let reachedEnd = visitListLines(in: text) { line, lineNumber in
            line.isEmpty || bulletPrefix(in: line.trimmingCharacters(in: .whitespacesAndNewlines), lineNumber: lineNumber) == nil
        }
        return reachedEnd ? [.dash, .star, .numbered] : [.withoutBullet]
    }

    static func textList(_ payload: ClipboardPayload, style: PlainTextListStyle) -> String? {
        guard let text = plainText(payload) else { return nil }
        var result = ""
        var remainingBytes = maximumTextListBytes
        let reachedEnd = visitListLines(in: text) { line, lineNumber in
            let trimmed = line.isEmpty ? "" : line.trimmingCharacters(in: .whitespacesAndNewlines)
            if trimmed.isEmpty && style != .withoutBullet { return true }
            let prefix: String
            let body: String
            switch style {
            case .withoutBullet:
                prefix = ""
                let bullet = bulletPrefix(in: trimmed, lineNumber: lineNumber)
                body = bullet.map { trimmed.replacingOccurrences(of: $0, with: "") } ?? trimmed
            case .dash:
                prefix = "- "
                body = trimmed
            case .star:
                prefix = "* "
                body = trimmed
            case .numbered:
                prefix = "\(lineNumber). "
                body = trimmed
            }
            let lineBytes = prefix.utf8.count + body.utf8.count + 1
            guard lineBytes <= remainingBytes else { return false }
            remainingBytes -= lineBytes
            result.append(prefix)
            result.append(body)
            result.append("\n")
            return true
        }
        return reachedEnd ? result : nil
    }

    private static func visitListLines(in text: String, _ visit: (Substring, Int) -> Bool) -> Bool {
        // Splitting on individual scalars keeps empty components, even between CR and LF.
        let scalars = text.unicodeScalars
        let newlines = CharacterSet.newlines
        var lineStart = scalars.startIndex
        var lineNumber = 1
        for index in scalars.indices where newlines.contains(scalars[index]) {
            guard visit(text[lineStart..<index], lineNumber) else { return false }
            lineStart = scalars.index(after: index)
            lineNumber += 1
        }
        return visit(text[lineStart...], lineNumber)
    }

    private static func bulletPrefix(in line: String, lineNumber: Int) -> String? {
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
            guard formats.contains(where: { richTypes.contains($0.type) }),
                  !formats.contains(where: { $0.type == NSPasteboard.PasteboardType.fileURL.rawValue
                      || $0.type == ClipPresentation.legacyFileType }),
                  let text = plainText(ClipboardPayload(items: [item])), !text.isEmpty else { return item }
            let plain = ClipboardRepresentation(type: NSPasteboard.PasteboardType.string.rawValue, data: Data(text.utf8))
            let concealed = formats.filter { $0.type == MacClipboard.concealedType.rawValue }
            return ClipboardItem(representations: [plain] + concealed)
        })
    }

    static func concatenateText(_ payloads: [ClipboardPayload]) -> ClipboardPayload? {
        guard payloads.count > 1, payloads.allSatisfy({ !$0.items.isEmpty }) else { return nil }
        let items = payloads.flatMap(\.items)
        let richBytesLimit = 4 * 1024 * 1024
        let result = NSMutableAttributedString()
        var styled = false
        var richBytesRemaining = richBytesLimit
        var textBytesRemaining = richBytesLimit
        let concealed = MacClipboard.concealedType.rawValue
        for (index, item) in items.enumerated() {
            let clip = ClipboardPayload(items: [item])
            let text: NSAttributedString
            if let source = richTypes.lazy.compactMap({ type in item.representations.first { $0.type == type } }).first {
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
        if items.contains(where: { $0.representations.contains { $0.type == concealed } }) {
            formats.append(ClipboardRepresentation(type: concealed, data: Data()))
        }
        return ClipboardPayload(items: [ClipboardItem(representations: formats)])
    }
}
