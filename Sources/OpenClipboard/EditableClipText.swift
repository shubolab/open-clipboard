import AppKit
import ClipboardCore
import UniformTypeIdentifiers

enum ClipEditError: LocalizedError {
    case changedClip, incompleteText

    var errorDescription: String? {
        switch self {
        case .changedClip:
            return settingsText("This clip changed or was removed. Copy your edits before closing the window.")
        case .incompleteText:
            return settingsText("Some content could not be converted to text. The original clip was left unchanged.")
        }
    }
}

@MainActor
struct EditableClipText {
    nonisolated private static let rtf = NSPasteboard.PasteboardType.rtf.rawValue
    nonisolated private static let rtfd = NSPasteboard.PasteboardType.rtfd.rawValue
    nonisolated private static let html = NSPasteboard.PasteboardType.html.rawValue

    let formattedText: NSAttributedString?
    let usesHTMLFormatting: Bool
    let requiresConversion: Bool
    let concealed: Bool

    init(payload: ClipboardPayload?, maximumBytes: Int, allowsHTMLFormatting: Bool = false) {
        self.init(prepared: Preparation(payload: payload, maximumBytes: maximumBytes, allowsHTMLFormatting: allowsHTMLFormatting))
    }

    // The reader hands off the immutable attributed string once. HTML uses
    // AppKit's font and color APIs and is rendered only for a current request.
    struct Preparation {
        let formatted: NSAttributedString?
        let web: ClipboardRepresentation?
        let hasRichText: Bool
        let concealed: Bool

        init(payload: ClipboardPayload?, maximumBytes: Int, allowsHTMLFormatting: Bool) {
            let formats = payload?.items.flatMap(\.representations) ?? []
            let native = formats.contains { $0.type == rtfd || $0.type == rtf }
            let htmlSource = formats.first { $0.type == html }
            hasRichText = native || htmlSource != nil
            concealed = formats.contains { ClipReference.isPrivacyMarker($0.type) }
            // A bookmark group can carry HTML for its first URL only.
            let single = payload?.items.count == 1 && payload.flatMap(LinkTitles.webKitGroup(in:)) == nil
            formatted = single && native ? readRTF(formats, maximumBytes: maximumBytes) : nil
            if single, !native, allowsHTMLFormatting, let htmlSource, htmlSource.data.count <= maximumBytes {
                web = htmlSource
            } else {
                web = nil
            }
        }
    }

    init(prepared: Preparation) {
        let web = prepared.web.flatMap { RichTextPreview.decode(.init(items: [.init(representations: [$0])])) }
        formattedText = prepared.formatted ?? web
        usesHTMLFormatting = web != nil
        requiresConversion = prepared.hasRichText && formattedText == nil
        concealed = prepared.concealed
    }

    nonisolated static func accepts(_ type: String) -> Bool {
        switch type {
        case rtf, rtfd, html, NSPasteboard.PasteboardType.string.rawValue, NSPasteboard.PasteboardType.URL.rawValue,
             NSPasteboard.PasteboardType.color.rawValue, MacClipboard.concealedType.rawValue:
            return true
        default:
            return LinkTitles.webURLsWithTitles.contains(type) || UTType(type)?.conforms(to: .plainText) == true
        }
    }

    /// The list excerpt can end in the middle of the original text. Only a complete
    /// conversion may be used as the starting point of a replacement clip.
    func initialText(for payload: ClipboardPayload?, kind: ClipKind?) throws -> String {
        guard let payload else { return "" }
        if let formattedText { return Self.plainText(formattedText) }
        return try Self.completeText(for: payload, kind: kind)
    }

    nonisolated static func completeText(for payload: ClipboardPayload, kind: ClipKind?) throws -> String {
        if kind == .link, let group = LinkTitles.linkGroup(in: payload) {
            guard let text = group.text else { throw ClipEditError.incompleteText }
            return text
        }
        let text = BatchPaste.plainText(payload)
        if kind == .color, payload.items.count == 1, text?.isEmpty != false,
           let value = ColorClipPresentation.nativeColor(in: payload) { return value.hexString }
        guard let text else { throw ClipEditError.incompleteText }
        return text
    }

    nonisolated static func saveText(_ payload: ClipboardPayload, kind: ClipKind, to url: URL) throws {
        let text = try completeText(for: payload, kind: kind)
        try text.write(to: url, atomically: true, encoding: .utf8)
    }

    nonisolated static func readRTF(_ formats: [ClipboardRepresentation], maximumBytes: Int) -> NSAttributedString? {
        // RTFD carries file attachments. If it is present, opening RTF instead could discard them.
        if let source = formats.first(where: { $0.type == rtfd }) {
            guard !source.data.isEmpty, source.data.count <= maximumBytes else { return nil }
            return NSAttributedString(rtfd: source.data, documentAttributes: nil)
        }
        if let source = formats.first(where: { $0.type == rtf }) {
            guard !source.data.isEmpty, source.data.count <= maximumBytes else { return nil }
            return NSAttributedString(rtf: source.data, documentAttributes: nil)
        }
        return nil
    }

    nonisolated static func plainText(_ contents: NSAttributedString) -> String {
        contents.string.replacingOccurrences(of: "\u{FFFC}", with: "")
    }

    static func encode(_ contents: NSAttributedString) -> ClipboardRepresentation? {
        let range = NSRange(location: 0, length: contents.length)
        var hasAttachment = false
        contents.enumerateAttribute(.attachment, in: range) { attachment, _, stop in
            if attachment != nil {
                hasAttachment = true
                stop.pointee = true
            }
        }
        let format: NSAttributedString.DocumentType = hasAttachment ? .rtfd : .rtf
        guard let data = try? contents.data(from: range, documentAttributes: [.documentType: format]) else { return nil }
        return ClipboardRepresentation(type: hasAttachment ? rtfd : rtf, data: data)
    }
}
