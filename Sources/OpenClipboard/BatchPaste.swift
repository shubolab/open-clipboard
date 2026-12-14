import AppKit
import ClipboardCore

enum PlainTextListStyle: CaseIterable, Sendable {
    case withoutBullet, dash, star, numbered
}

@MainActor
enum BatchPaste {
    private nonisolated static let richTypes = [NSPasteboard.PasteboardType.rtfd, .rtf, .html].map(\.rawValue)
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
        return text.count == 1 ? text[0] : text.joined(separator: "\n")
    }

    /// Scan one item at a time. The submenu only detects existing markers.
    /// The final action writes UTF-8 directly into a single pasteboard representation.
    struct TextList {
        let style: PlainTextListStyle?
        private var remainingBytes: Int
        private var result = Data()
        private var lineNumber = 1
        private var concealed = false
        private var marked = false

        init(style: PlainTextListStyle? = nil, maximumBytes: Int = maximumTextListBytes) {
            self.style = style
            remainingBytes = min(maximumBytes, maximumTextListBytes)
        }

        var styles: [PlainTextListStyle] {
            marked ? [.withoutBullet] : [.dash, .star, .numbered]
        }

        var payload: ClipboardPayload? {
            guard style != nil, !result.isEmpty else { return nil }
            var formats = [ClipboardRepresentation(type: NSPasteboard.PasteboardType.string.rawValue, data: result)]
            if concealed { formats.append(.init(type: MacClipboard.concealedType.rawValue, data: Data())) }
            return ClipboardPayload(items: [.init(representations: formats)])
        }

        mutating func append(_ source: ClipboardPayload, cancellation: HistorySearchCancellation?) -> Bool {
            guard !source.items.isEmpty else { return false }
            for item in source.items {
                guard cancellation?.isCancelled != true else { return false }
                if item.representations.contains(where: { ClipReference.isPrivacyMarker($0.type) }) {
                    concealed = true
                }
                let complete = autoreleasepool {
                    guard let text = plainText(.init(items: [item])), !text.isEmpty else { return false }
                    if style == nil && marked { return true }
                    // An ending newline already finishes the row. Do not add a second
                    // line break for the boundary between two selected records.
                    let end = visitListLines(in: text, cancellation: cancellation) { line in
                        defer { lineNumber += 1 }
                        let trimmed = line.isEmpty ? "" : line.trimmingCharacters(in: .whitespacesAndNewlines)
                        if let style { return write(trimmed, style: style) }
                        marked = bulletPrefix(in: trimmed, lineNumber: lineNumber) != nil
                        return !marked
                    }
                    return end || (style == nil && marked)
                }
                guard complete else { return false }
            }
            return cancellation?.isCancelled != true
        }

        private mutating func write(_ trimmed: String, style: PlainTextListStyle) -> Bool {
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
    }

    nonisolated static func textList(for ids: [Int64], in store: HistoryStore, limit: Int,
                                     style: PlainTextListStyle? = nil,
                                     cancellation: HistorySearchCancellation) throws -> TextList? {
        guard !ids.isEmpty else { return nil }
        var list = TextList(style: style)
        let complete = try store.visitPayloads(for: ids, maximumEncodedBytes: limit, cancellation: cancellation,
            projecting: { _, types, sizes, read in
                if types.contains(NSPasteboard.PasteboardType.URL.rawValue) ||
                    types.contains(where: LinkTitles.webURLsWithTitles.contains) {
                    return try ClipReference.link.item(types: types, sizes: sizes, read: read)
                }
                // A group can advertise a string for its first bookmark only.
                let primary = types.firstIndex(of: NSPasteboard.PasteboardType.string.rawValue)
                    ?? types.firstIndex(of: NSPasteboard.PasteboardType.URL.rawValue)
                let indices = types.indices.filter {
                    if ClipReference.isPrivacyMarker(types[$0]) || LinkTitles.webURLsWithTitles.contains(types[$0]) { return true }
                    if let primary { return $0 == primary }
                    return EditableClipText.accepts(types[$0])
                }
                return try ClipboardItem(representations: indices.map { .init(type: types[$0], data: try read($0)) })
            }) { source in
                let input: ClipboardPayload
                if isNativeLinkGroup(source) {
                    guard let text = linkTextPayload(source) else { throw PasteSelectionLoader.PreparationError.textList }
                    input = text
                } else { input = source }
                guard list.append(input, cancellation: cancellation) else {
                    if cancellation.isCancelled { throw CancellationError() }
                    throw PasteSelectionLoader.PreparationError.textList
                }
            }
        return complete ? list : nil
    }

    nonisolated static func textListStyles(for payload: ClipboardPayload,
                                          cancellation: HistorySearchCancellation? = nil) -> [PlainTextListStyle] {
        var list = TextList()
        return list.append(payload, cancellation: cancellation) ? list.styles : []
    }

    nonisolated static func textListPayload(_ payload: ClipboardPayload, style: PlainTextListStyle,
                                            cancellation: HistorySearchCancellation? = nil,
                                            maximumBytes: Int = maximumTextListBytes) -> ClipboardPayload? {
        var list = TextList(style: style, maximumBytes: maximumBytes)
        return list.append(payload, cancellation: cancellation) ? list.payload : nil
    }

    nonisolated private static func visitListLines(in text: String, cancellation: HistorySearchCancellation? = nil,
                                                   _ visit: (Substring) -> Bool) -> Bool {
        // Count blank source lines, but treat CRLF as one line ending.
        let scalars = text.unicodeScalars
        let newlines = CharacterSet.newlines
        var lineStart = scalars.startIndex
        var scanned = 0
        var index = lineStart
        while index != scalars.endIndex {
            scanned &+= 1
            if scanned & 0x3fff == 0 && cancellation?.isCancelled == true { return false }
            let end = index
            let scalar = scalars[index]
            scalars.formIndex(after: &index)
            guard newlines.contains(scalar) else { continue }
            guard visit(text[lineStart..<end]) else { return false }
            if scalar == "\r", index != scalars.endIndex, scalars[index] == "\n" {
                scalars.formIndex(after: &index)
            }
            lineStart = index
        }
        return lineStart == scalars.endIndex || visit(text[lineStart...])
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

    /// Use the same rules for an in-memory item and a large item still in SQLite.
    /// A nil result asks the caller to preserve the entire original item.
    nonisolated static func plainTextItem(types: [String], read: (Int) throws -> Data) rethrows -> ClipboardItem? {
        guard !types.contains(NSPasteboard.PasteboardType.fileURL.rawValue),
              !types.contains(ClipPresentation.legacyFileType) else { return nil }
        let string = NSPasteboard.PasteboardType.string.rawValue
        let concealed = MacClipboard.concealedType.rawValue
        func representation(_ index: Int) throws -> ClipboardRepresentation {
            try ClipboardRepresentation(type: types[index], data: read(index))
        }
        func single(_ index: Int) throws -> ClipboardPayload {
            try ClipboardPayload(items: [.init(representations: [representation(index)])])
        }
        let text: String?
        if let index = types.firstIndex(where: LinkTitles.webURLsWithTitles.contains),
           let group = try LinkTitles.webKitGroup(in: single(index)) {
            // Even a damaged bookmark group takes precedence over its first URL.
            text = group.text
        } else {
            guard types.contains(where: richTypes.contains) else { return nil }
            let primary = types.firstIndex(of: string) ?? types.firstIndex(of: NSPasteboard.PasteboardType.URL.rawValue)
            if let primary, let value = try ClipPresentation.plainText(single(primary)) {
                text = value
            } else {
                let indices = types.indices.filter { EditableClipText.accepts(types[$0]) }
                let item = try ClipboardItem(representations: indices.map(representation))
                text = plainText(.init(items: [item]))
            }
        }
        guard let text, !text.isEmpty else { return nil }
        var result = [ClipboardRepresentation(type: string, data: Data(text.utf8))]
        for index in types.indices where types[index] == concealed {
            result.append(try representation(index))
        }
        if result.count == 1 && types.contains(where: ClipReference.isPrivacyMarker) {
            result.append(.init(type: concealed, data: Data()))
        }
        return ClipboardItem(representations: result)
    }

    private nonisolated static func linkTextPayload(_ payload: ClipboardPayload) -> ClipboardPayload? {
        guard let text = ClipPresentation.linkText(payload), !text.isEmpty else { return nil }
        var formats = [ClipboardRepresentation(type: NSPasteboard.PasteboardType.string.rawValue, data: Data(text.utf8))]
        if ClipReference.isConcealed(payload) {
            formats.append(.init(type: MacClipboard.concealedType.rawValue, data: Data()))
        }
        return ClipboardPayload(items: [.init(representations: formats)])
    }

    nonisolated static func isNativeLinkGroup(_ payload: ClipboardPayload) -> Bool {
        payload.items.count > 1 && payload.items.allSatisfy { item in
            item.representations.contains {
                $0.type == NSPasteboard.PasteboardType.URL.rawValue || LinkTitles.webURLsWithTitles.contains($0.type)
            }
        }
    }

    static func preferringPlainText(_ payload: ClipboardPayload, kind: ClipKind? = nil) -> ClipboardPayload {
        if kind == .link || (kind == nil && isNativeLinkGroup(payload)) {
            return linkTextPayload(payload) ?? payload
        }
        return ClipboardPayload(items: payload.items.map { item in
            let formats = item.representations
            return plainTextItem(types: formats.map(\.type)) { formats[$0].data } ?? item
        })
    }

    static func concatenateText(_ payloads: [ClipboardPayload]) -> ClipboardPayload? {
        guard payloads.count > 1, payloads.allSatisfy({ !$0.items.isEmpty }) else { return nil }
        var items: [ClipboardItem] = []
        for payload in payloads {
            if isNativeLinkGroup(payload) {
                guard let text = linkTextPayload(payload) else { return nil }
                items.append(contentsOf: text.items)
            } else {
                items.append(contentsOf: payload.items)
            }
        }
        let concealed = MacClipboard.concealedType.rawValue
        let isConcealed = items.contains { $0.representations.contains { ClipReference.isPrivacyMarker($0.type) } }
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
