import AppKit
import ClipboardCore

@MainActor
struct EditableClipText {
    private static let rtf = NSPasteboard.PasteboardType.rtf.rawValue
    private static let rtfd = NSPasteboard.PasteboardType.rtfd.rawValue
    private static let html = NSPasteboard.PasteboardType.html.rawValue

    let formattedText: NSAttributedString?
    let usesHTMLFormatting: Bool
    let requiresConversion: Bool
    let concealed: Bool

    init(payload: ClipboardPayload?, maximumBytes: Int, allowsHTMLFormatting: Bool = false) {
        let formats = payload?.items.flatMap(\.representations) ?? []
        let rich = formats.filter { [Self.rtfd, Self.rtf, Self.html].contains($0.type) }
        concealed = formats.contains { $0.type == MacClipboard.concealedType.rawValue }
        let decoded = payload?.items.count == 1
            ? Self.read(rich, maximumBytes: maximumBytes, allowsHTMLFormatting: allowsHTMLFormatting) : nil
        formattedText = decoded?.text
        usesHTMLFormatting = decoded?.isHTML == true
        requiresConversion = !rich.isEmpty && formattedText == nil
    }

    private static func read(_ formats: [ClipboardRepresentation], maximumBytes: Int,
                             allowsHTMLFormatting: Bool) -> (text: NSAttributedString, isHTML: Bool)? {
        // RTFD carries file attachments. If it is present, opening RTF instead could discard them.
        if let source = formats.first(where: { $0.type == rtfd }) {
            guard source.data.count <= maximumBytes else { return nil }
            return NSAttributedString(rtfd: source.data, documentAttributes: nil).map { ($0, false) }
        }
        if let source = formats.first(where: { $0.type == rtf }) {
            guard source.data.count <= maximumBytes else { return nil }
            return NSAttributedString(rtf: source.data, documentAttributes: nil).map { ($0, false) }
        }
        guard allowsHTMLFormatting, let source = formats.first(where: { $0.type == html }),
              source.data.count <= maximumBytes else { return nil }
        // The bounded offline renderer imports supported styles without loading referenced resources.
        let payload = ClipboardPayload(items: [ClipboardItem(representations: [source])])
        return RichTextPreview.decode(payload).map { ($0, true) }
    }

    static func plainText(_ contents: NSAttributedString) -> String {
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
