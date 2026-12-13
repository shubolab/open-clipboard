import AppKit
import ClipboardCore

@MainActor
enum RichTextPreview {
    private static let rtf = NSPasteboard.PasteboardType.rtf.rawValue
    private static let rtfd = NSPasteboard.PasteboardType.rtfd.rawValue
    private static let html = NSPasteboard.PasteboardType.html.rawValue
    private static let textLimit = 1_048_576
    private static let excerptLength = 320
    private static let excerptRepresentationBytes = 32 * 1024
    static let maximumSearchableRTFDBytes = excerptRepresentationBytes
    // The encoded plist also contains type names and any alternate pasteboard representations.
    static let maximumExcerptPayloadBytes = 96 * 1024

    // Cocoa wraps these RTFD references with an extra group and a 0xAC placeholder.
    private static let attachmentReference = NSRegularExpression(
        #"\{\{\\NeXTGraphic[^{}]*\}\u00AC\}|\{\\NeXTGraphic[^{}]*\}"#, options: .caseInsensitive)
    private static let embeddedResource = NSRegularExpression(#"\\(?:bin|pict|object|objdata|nextgraphic|field)(?![a-z])"#,
                                                              options: .caseInsensitive)

    static func decode(_ payload: ClipboardPayload) -> NSAttributedString? {
        for item in payload.items {
            if let attachmentRich = item.representations.first(where: { $0.type == rtfd }),
               attachmentRich.data.count <= 4 * textLimit,
               let result = NSAttributedString(rtfd: attachmentRich.data, documentAttributes: nil),
               (1...textLimit).contains(result.length) {
                return result
            }
            if let rich = item.representations.first(where: { $0.type == rtf }),
               rich.data.count <= textLimit,
               let result = NSAttributedString(rtf: rich.data, documentAttributes: nil),
               (1...textLimit).contains(result.length) {
                return result
            }
            if let web = item.representations.first(where: { $0.type == html }),
               let result = ClipboardHTMLText.withBody(of: web.data, { body in
                   var formatter = HTMLPreviewFormatter()
                   return formatter.render(body)
               }) {
                return result
            }
        }
        return nil
    }

    static func excerpt(_ payload: ClipboardPayload) -> NSAttributedString? {
        for item in payload.items {
            for type in [rtfd, rtf, html] {
                guard let representation = item.representations.first(where: { $0.type == type }),
                      representation.data.count <= excerptRepresentationBytes else { continue }
                let attributed: NSAttributedString?
                switch type {
                case rtfd:
                    attributed = decodeTextOnlyRTFD(representation.data)
                case rtf:
                    attributed = decodeExcerptRTF(representation.data, removesAttachmentReferences: false)
                default:
                    attributed = ClipboardHTMLText.withBody(of: representation.data) { body in
                        var formatter = HTMLPreviewFormatter(excerptLimit: excerptLength)
                        return formatter.render(body)
                    }
                }
                if let attributed, let excerpt = cardText(attributed) { return excerpt }
            }
        }
        return nil
    }

    static func searchText(inRTFD data: Data) -> String? {
        guard let document = decodeTextOnlyRTFD(data) else { return nil }
        let text = EditableClipText.plainText(document)
        return text.isEmpty ? nil : text
    }

    private static func decodeTextOnlyRTFD(_ data: Data) -> NSAttributedString? {
        guard data.count <= maximumSearchableRTFDBytes else { return nil }
        let wrapper = FileWrapper(serializedRepresentation: data)
        let text = wrapper?.fileWrappers?["TXT.rtf"]?.regularFileContents
        return text.flatMap { decodeExcerptRTF($0, removesAttachmentReferences: true) }
    }

    private static func decodeExcerptRTF(_ data: Data, removesAttachmentReferences: Bool) -> NSAttributedString? {
        guard data.count <= excerptRepresentationBytes, let source = String(data: data, encoding: .isoLatin1)
        else { return nil }
        let text = removesAttachmentReferences
            ? attachmentReference.stringByReplacingMatches(in: source, range: NSRange(source.startIndex..., in: source),
                                                           withTemplate: "")
            : source
        guard embeddedResource.firstMatch(in: text, range: NSRange(text.startIndex..., in: text)) == nil,
              let contents = text.data(using: .isoLatin1) else { return nil }
        return NSAttributedString(rtf: contents, documentAttributes: nil)
    }

    private static func cardText(_ source: NSAttributedString) -> NSAttributedString? {
        let result = NSMutableAttributedString()
        let contents = source.string
        let prefix = contents.prefixFittingUTF16Limit(excerptLength)
        let text = contents as NSString
        source.enumerateAttributes(in: NSRange(location: 0, length: prefix.utf16.count)) { attributes, range, _ in
            var style: [NSAttributedString.Key: Any] = [:]
            if let font = attributes[.font] as? NSFont {
                style[.font] = NSFontManager.shared.convert(font, toSize: min(14, max(10, font.pointSize)))
            }
            for key: NSAttributedString.Key in [.foregroundColor, .backgroundColor, .underlineStyle, .strikethroughStyle] {
                style[key] = attributes[key]
            }
            let value = text.substring(with: range).replacingOccurrences(of: "\u{FFFC}", with: "")
            result.append(NSAttributedString(string: value, attributes: style))
        }
        guard !result.string.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { return nil }
        return result.copy() as? NSAttributedString
    }
}

private extension NSRegularExpression {
    convenience init(_ pattern: String, options: Options) {
        try! self.init(pattern: pattern, options: options)
    }
}

private extension String {
    func prefixFittingUTF16Limit(_ limit: Int) -> Substring {
        var units = 0
        return prefix { character in
            units += String(character).utf16.count
            return units <= limit
        }
    }
}

@MainActor
private struct HTMLPreviewFormatter {
    private static let blockElements: Set<String> = [
        "address", "article", "blockquote", "dd", "div", "dl", "dt", "figcaption", "figure", "h1", "h2", "h3",
        "h4", "h5", "h6", "li", "ol", "p", "pre", "section", "table", "tr", "ul"
    ]
    private static let undisplayedElements: Set<String> = ClipboardHTMLText.hiddenElements.union([
        "iframe", "noscript", "object", "svg"
    ])
    private static let textLimit = 1_048_576

    private let result = NSMutableAttributedString()
    private var fonts: [FontStyle: NSFont] = [:]
    private var atLineStart = true
    private var pendingSpace = false
    private let excerptLimit: Int?

    init(excerptLimit: Int? = nil) {
        self.excerptLimit = excerptLimit
    }

    mutating func render(_ body: XMLElement) -> NSAttributedString? {
        visit(body, style: Style(), depth: 0)
        let text = result.string as NSString
        var end = text.length
        while end > 0, text.character(at: end - 1) == 10 { end -= 1 }
        guard end > 0 else { return nil }
        return result.attributedSubstring(from: NSRange(location: 0, length: end))
    }

    private mutating func visit(_ node: XMLNode, style: Style, depth: Int, listMarker: String? = nil) {
        guard depth <= 64, result.length < (excerptLimit ?? Self.textLimit) else { return }
        if node.kind == .text, let value = node.stringValue {
            appendText(value, style: style)
            return
        }
        guard let element = node as? XMLElement, let name = element.localName?.lowercased(),
              !Self.undisplayedElements.contains(name), element.attribute(forName: "hidden") == nil else { return }

        let style = style.applying(element, named: name)
        if style.hidden { return }
        if name == "br" {
            lineBreak(style, explicit: true)
            return
        }
        if name == "img" {
            if let alternative = element.attribute(forName: "alt")?.stringValue {
                appendText(alternative, style: style)
            }
            return
        }

        let isBlock = Self.blockElements.contains(name)
        if isBlock { lineBreak(style) }
        if let listMarker {
            append(listMarker, style: style)
            // A paragraph at the start of a list item begins after the marker on the same line.
            atLineStart = true
        }
        var number = 1
        var firstCell = true
        for child in element.children ?? [] {
            if let excerptLimit, result.length >= excerptLimit { break }
            let childName = child.localName?.lowercased()
            var marker: String?
            if childName == "li", name == "ol" || name == "ul" {
                marker = name == "ol" ? "\(number). " : "• "
                number += 1
            }
            if name == "tr", childName == "td" || childName == "th" {
                if !firstCell { append("\t", style: style) }
                firstCell = false
            }
            visit(child, style: style, depth: depth + 1, listMarker: marker)
        }
        if isBlock { lineBreak(style) }
    }

    private mutating func appendText(_ value: String, style: Style) {
        if style.preformatted {
            append(value, style: style)
            return
        }
        let words = value.split(whereSeparator: Self.isHTMLSpace)
        guard !words.isEmpty else {
            if !value.isEmpty { pendingSpace = true }
            return
        }
        if !atLineStart, pendingSpace || value.first.map(Self.isHTMLSpace) == true { append(" ", style: style) }
        append(words.joined(separator: " "), style: style)
        pendingSpace = value.last.map(Self.isHTMLSpace) == true
    }

    private static func isHTMLSpace(_ character: Character) -> Bool {
        switch character {
        case " ", "\t", "\n", "\r", "\r\n", "\u{0C}": return true
        default: return false
        }
    }

    private mutating func lineBreak(_ style: Style, explicit: Bool = false) {
        if explicit || !atLineStart { append("\n", style: style) }
        pendingSpace = false
    }

    private mutating func append(_ value: String, style: Style) {
        let contents = excerptLimit.map { String(value.prefixFittingUTF16Limit($0 - result.length)) } ?? value
        guard let last = contents.last, contents.utf16.count <= Self.textLimit - result.length else { return }
        let font = fonts[style.font] ?? style.font.makeFont()
        fonts[style.font] = font
        var attributes: [NSAttributedString.Key: Any] = [.font: font, .foregroundColor: style.color ?? NSColor.textColor]
        if let background = style.background { attributes[.backgroundColor] = background }
        if let link = style.link { attributes[.link] = link }
        if style.underlined { attributes[.underlineStyle] = NSUnderlineStyle.single.rawValue }
        if style.struck { attributes[.strikethroughStyle] = NSUnderlineStyle.single.rawValue }
        result.append(NSAttributedString(string: contents, attributes: attributes))
        atLineStart = last.isNewline
    }
}

private struct FontStyle: Hashable {
    var size: CGFloat = 14
    var bold = false
    var italic = false
    var monospaced = false

    @MainActor
    func makeFont() -> NSFont {
        let weight: NSFont.Weight = bold ? .bold : .regular
        let base = monospaced ? NSFont.monospacedSystemFont(ofSize: size, weight: weight) :
            NSFont.systemFont(ofSize: size, weight: weight)
        return italic ? NSFontManager.shared.convert(base, toHaveTrait: .italicFontMask) : base
    }
}

private struct Style {
    var font = FontStyle()
    var underlined = false
    var struck = false
    var preformatted = false
    var hidden = false
    var color: NSColor?
    var background: NSColor?
    var link: URL?

    func applying(_ element: XMLElement, named name: String) -> Self {
        var result = self
        switch name {
        case "b", "strong", "th": result.font.bold = true
        case "i", "em", "cite": result.font.italic = true
        case "u", "ins": result.underlined = true
        case "s", "strike", "del": result.struck = true
        case "pre":
            result.font.monospaced = true
            result.preformatted = true
        case "code", "kbd", "samp", "tt": result.font.monospaced = true
        case "mark": result.background = .systemYellow
        case "h1", "h2", "h3", "h4", "h5", "h6":
            result.font.bold = true
            result.font.size = CGFloat(26 - 2 * (name.last?.wholeNumberValue ?? 1))
        case "a":
            if let value = element.attribute(forName: "href")?.stringValue,
               let url = URL(string: value), let host = url.host, !host.isEmpty,
               let scheme = url.scheme?.lowercased(), scheme == "https" || scheme == "http" {
                result.link = url
                result.underlined = true
            }
        default: break
        }
        if let color = element.attribute(forName: "color")?.stringValue.flatMap(Self.cssColor) { result.color = color }
        if let background = element.attribute(forName: "bgcolor")?.stringValue.flatMap(Self.cssColor) {
            result.background = background
        }
        if let declarations = element.attribute(forName: "style")?.stringValue {
            result.applyCSS(declarations)
        }
        return result
    }

    private mutating func applyCSS(_ declarations: String) {
        for declaration in declarations.split(separator: ";") {
            let parts = declaration.split(separator: ":", maxSplits: 1)
            guard parts.count == 2 else { continue }
            let key = parts[0].trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
            let value = parts[1].trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
            switch key {
            case "font-weight":
                if let weight = Int(value) { font.bold = weight >= 600 }
                else if value == "bold" || value == "bolder" { font.bold = true }
                else if value == "normal" || value == "lighter" { font.bold = false }
            case "font-style":
                if value == "italic" || value.hasPrefix("oblique") { font.italic = true }
                else if value == "normal" { font.italic = false }
            case "text-decoration", "text-decoration-line":
                underlined = value.contains("underline")
                struck = value.contains("line-through")
            case "font-size":
                if let amount = Double(value.dropLast(2)), amount.isFinite, value.hasSuffix("px") || value.hasSuffix("pt") {
                    let points = value.hasSuffix("px") ? amount * 0.75 : amount
                    font.size = min(48, max(6, CGFloat((points * 2).rounded() / 2)))
                }
            case "color": color = Self.cssColor(value) ?? color
            case "background-color": background = Self.cssColor(value) ?? background
            case "white-space": preformatted = ["pre", "pre-wrap", "break-spaces"].contains(value)
            case "display": hidden = value == "none"
            default: break
            }
        }
    }

    private static func cssColor(_ raw: String) -> NSColor? {
        let value = raw.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        if value.hasPrefix("#") {
            let hex = value.dropFirst()
            guard let number = UInt32(hex, radix: 16) else { return nil }
            if hex.count == 3 {
                return NSColor(srgbRed: CGFloat(number >> 8) / 15, green: CGFloat((number >> 4) & 15) / 15,
                               blue: CGFloat(number & 15) / 15, alpha: 1)
            }
            if hex.count == 6 {
                return NSColor(srgbRed: CGFloat(number >> 16) / 255, green: CGFloat((number >> 8) & 255) / 255,
                               blue: CGFloat(number & 255) / 255, alpha: 1)
            }
        }
        if value.hasPrefix("rgb("), value.hasSuffix(")") {
            let components = value.dropFirst(4).dropLast().split(separator: ",", omittingEmptySubsequences: false)
            let channels = components.compactMap {
                UInt8($0.trimmingCharacters(in: .whitespaces))
            }
            if components.count == 3, channels.count == 3 {
                return NSColor(srgbRed: CGFloat(channels[0]) / 255, green: CGFloat(channels[1]) / 255,
                               blue: CGFloat(channels[2]) / 255, alpha: 1)
            }
        }
        switch value {
        case "black": return .black
        case "white": return .white
        case "red": return .red
        case "green": return NSColor(srgbRed: 0, green: 128.0 / 255, blue: 0, alpha: 1)
        case "blue": return .blue
        case "yellow": return .yellow
        case "gray", "grey": return .gray
        default: return nil
        }
    }
}
