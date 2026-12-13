import AppKit
import ClipboardCore
import libxml2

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
               let result = HTMLPreviewFormatter.render(web.data) {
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
                    attributed = HTMLPreviewFormatter.render(representation.data, excerptLimit: excerptLength)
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
        var attributes: NSDictionary?
        guard let document = NSAttributedString(rtf: contents, documentAttributes: &attributes) else { return nil }
        // RTF can put the editor's canvas on the document instead of its runs.
        // Fill only the excerpt, preserving any explicit inline highlights.
        guard let canvas = attributes?[NSAttributedString.DocumentAttributeKey.backgroundColor] as? NSColor
        else { return document }
        let result = NSMutableAttributedString(attributedString: document)
        let range = NSRange(location: 0, length: min(document.length, excerptLength))
        document.enumerateAttribute(.backgroundColor, in: range) { color, span, _ in
            if color == nil { result.addAttribute(.backgroundColor, value: canvas, range: span) }
        }
        return result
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
        // A list card shows only two lines. Skip entirely blank leading lines
        // while retaining the first code line's indentation and styling.
        let rendered = result.string as NSString
        let first = rendered.rangeOfCharacter(from: CharacterSet.whitespacesAndNewlines.inverted)
        guard first.location != NSNotFound else { return nil }
        let start = rendered.lineRange(for: first).location
        return result.attributedSubstring(from: NSRange(location: start, length: result.length - start))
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
    private var pendingSpace: Style?
    private var preservedLength = 0
    private let excerptLimit: Int?

    // Foundation's HTML tidy step collapses spaces before CSS is available.
    // Walk the system HTML parser's tree directly. All node pointers are
    // borrowed for this render only. No web view or external assets are used.
    static func render(_ data: Data, excerptLimit: Int? = nil) -> NSAttributedString? {
        guard data.count <= 256 * 1024,
              let source = String(data: data, encoding: .utf8) ?? String(data: data, encoding: .utf16)
        else { return nil }
        let flags = HTML_PARSE_NONET.rawValue | HTML_PARSE_NODEFDTD.rawValue | HTML_PARSE_NOERROR.rawValue
            | HTML_PARSE_NOWARNING.rawValue | HTML_PARSE_COMPACT.rawValue | HTML_PARSE_IGNORE_ENC.rawValue
        let length = Int32(source.utf8.count)
        guard let document = source.withCString({ htmlReadMemory($0, length, nil, "UTF-8", Int32(flags)) })
        else { return nil }
        defer { xmlFreeDoc(document) }
        guard let root = xmlDocGetRootElement(document) else { return nil }
        var formatter = HTMLPreviewFormatter(excerptLimit: excerptLimit)
        formatter.visit(root, style: Style(), depth: 0)
        return formatter.finishedText()
    }

    private func finishedText() -> NSAttributedString? {
        let text = result.string as NSString
        var end = text.length
        while end > preservedLength, text.character(at: end - 1) == 10 { end -= 1 }
        guard end > 0 else { return nil }
        return result.attributedSubstring(from: NSRange(location: 0, length: end))
    }

    private mutating func visit(_ node: xmlNodePtr, style: Style, depth: Int, listMarker: String? = nil) {
        guard depth <= 64, result.length < (excerptLimit ?? Self.textLimit) else { return }
        if node.pointee.type == XML_TEXT_NODE, let content = node.pointee.content {
            appendText(String(cString: content), style: style)
            return
        }
        guard node.pointee.type == XML_ELEMENT_NODE else { return }
        let element = PreviewElement(node: node)
        let name = String(cString: node.pointee.name)
        guard !Self.undisplayedElements.contains(name), element.attribute("hidden") == nil else { return }

        let style = style.applying(element, named: name)
        if style.hidden { return }
        if name == "br" {
            lineBreak(style, explicit: true)
            return
        }
        if name == "img" {
            if let alternative = element.attribute("alt") {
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
        var next = node.pointee.children
        while let child = next {
            if result.length >= (excerptLimit ?? Self.textLimit) { break }
            next = child.pointee.next
            let needsName = name == "ol" || name == "ul" || name == "tr"
            let childName = needsName && child.pointee.type == XML_ELEMENT_NODE ? String(cString: child.pointee.name) : ""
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
        guard !value.isEmpty else { return }
        if style.preformatted {
            if let pendingSpace, !atLineStart, value.first?.isNewline != true { append(" ", style: pendingSpace) }
            pendingSpace = nil
            append(value, style: style)
            preservedLength = result.length
            return
        }
        let words = value.split(whereSeparator: Self.isHTMLSpace)
        guard !words.isEmpty else {
            if pendingSpace == nil { pendingSpace = style }
            return
        }
        if !atLineStart, pendingSpace != nil || value.first.map(Self.isHTMLSpace) == true {
            append(" ", style: pendingSpace ?? style)
        }
        append(words.joined(separator: " "), style: style)
        pendingSpace = value.last.map(Self.isHTMLSpace) == true ? style : nil
    }

    private static func isHTMLSpace(_ character: Character) -> Bool {
        switch character {
        case " ", "\t", "\n", "\r", "\r\n", "\u{0C}": return true
        default: return false
        }
    }

    private mutating func lineBreak(_ style: Style, explicit: Bool = false) {
        if explicit || !atLineStart { append("\n", style: style) }
        if explicit && style.preformatted { preservedLength = result.length }
        pendingSpace = nil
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

private struct PreviewElement {
    let node: xmlNodePtr

    func attribute(_ name: String) -> String? {
        guard let value = xmlGetProp(node, name) else { return nil }
        defer { xmlFree(value) }
        return String(cString: value)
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

    func applying(_ element: PreviewElement, named name: String) -> Self {
        var result = self
        // Resolve this element's background once, after all local declarations.
        // A transparent child lets the ancestor's color show through.
        result.background = nil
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
            if let value = element.attribute("href"),
               let url = URL(string: value), let host = url.host, !host.isEmpty,
               let scheme = url.scheme?.lowercased(), scheme == "https" || scheme == "http" {
                result.link = url
                result.underlined = true
            }
        default: break
        }
        if let color = element.attribute("color").flatMap(Self.cssColor) { result.color = color }
        if let background = element.attribute("bgcolor").flatMap(Self.cssColor) {
            result.background = background
        }
        if let declarations = element.attribute("style") {
            result.applyCSS(declarations, inheriting: self)
        }
        result.background = Self.visibleBackground(result.background, over: background)
        return result
    }

    private static func visibleBackground(_ fill: NSColor?, over base: NSColor?) -> NSColor? {
        guard let fill, fill.alphaComponent > 0 else { return base }
        guard fill.alphaComponent < 1, let base = base?.usingColorSpace(.sRGB),
              let top = fill.usingColorSpace(.sRGB) else { return fill }
        let remaining = base.alphaComponent * (1 - top.alphaComponent)
        let alpha = top.alphaComponent + remaining
        func channel(_ front: CGFloat, _ back: CGFloat) -> CGFloat {
            (front * top.alphaComponent + back * remaining) / alpha
        }
        return NSColor(srgbRed: channel(top.redComponent, base.redComponent),
                       green: channel(top.greenComponent, base.greenComponent),
                       blue: channel(top.blueComponent, base.blueComponent), alpha: alpha)
    }

    // Keep separators inside strings and functions (including data URLs) opaque.
    private static func cssParts(_ source: String, separatedBy separator: Character) -> [Substring] {
        var quote: Character?
        var escaped = false
        var depth = 0
        return source.split(whereSeparator: { character in
            if escaped { escaped = false }
            else if character == "\\" { escaped = true }
            else if let closing = quote {
                if character == closing { quote = nil }
            } else if character == "'" || character == "\"" { quote = character }
            else if character == "(" { depth += 1 }
            else if character == ")" { depth = max(0, depth - 1) }
            else if depth == 0 && character == separator { return true }
            return false
        })
    }

    private mutating func applyCSS(_ declarations: String, inheriting parent: Self) {
        guard declarations.utf8.count <= 8192 else { return }
        for declaration in Self.cssParts(declarations, separatedBy: ";") {
            let parts = declaration.split(separator: ":", maxSplits: 1, omittingEmptySubsequences: false)
            guard parts.count == 2, parts[0].utf8.count <= 64, parts[1].utf8.count <= 1024 else { continue }
            let key = parts[0].trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
            let value = parts[1].trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
            switch key {
            case "font-family":
                if value == "inherit" { font.monospaced = parent.font.monospaced }
                else if let fixed = Self.isMonospaced(value) { font.monospaced = fixed }
            case "font-weight":
                if let weight = Int(value), (1...1000).contains(weight) { font.bold = weight >= 600 }
                else if value == "bold" || value == "bolder" { font.bold = true }
                else if value == "normal" || value == "lighter" { font.bold = false }
            case "font-style":
                if value == "italic" || value.hasPrefix("oblique") { font.italic = true }
                else if value == "normal" { font.italic = false }
            case "text-decoration", "text-decoration-line":
                underlined = value.contains("underline")
                struck = value.contains("line-through")
            case "font-size":
                if let amount = Double(value.dropLast(2)), amount.isFinite, amount > 0,
                   value.hasSuffix("px") || value.hasSuffix("pt") {
                    let points = value.hasSuffix("px") ? amount * 0.75 : amount
                    font.size = min(48, max(6, CGFloat((points * 2).rounded() / 2)))
                }
            case "color": color = value == "inherit" ? parent.color : Self.cssColor(value) ?? color
            case "background", "background-color":
                if value == "inherit" || value == "none" && key == "background" { background = nil }
                else if let fill = Self.cssColor(value) { background = fill }
            case "white-space":
                switch value {
                case "pre", "pre-wrap", "break-spaces": preformatted = true
                case "normal", "nowrap": preformatted = false
                case "inherit": preformatted = parent.preformatted
                default: break
                }
            case "display": hidden = value == "none"
            default: break
            }
        }
    }

    // Use system fonts only. Never resolve CSS font names or fetch font resources.
    private static func isMonospaced(_ value: String) -> Bool? {
        guard !value.contains("(") else { return nil }
        for family in cssParts(value, separatedBy: ",") {
            var name = family.trimmingCharacters(in: .whitespacesAndNewlines)
            if let quote = name.first, quote == "'" || quote == "\"", name.last == quote {
                name = String(name.dropFirst().dropLast())
            }
            switch name {
            case "monospace", "ui-monospace", "sfmono-regular", "sf mono", "menlo", "monaco", "consolas",
                 "courier", "courier new", "andale mono", "liberation mono", "dejavu sans mono", "source code pro",
                 "fira code", "jetbrains mono", "cascadia code", "cascadia mono", "inconsolata", "roboto mono":
                return true
            case "serif", "sans-serif", "system-ui", "-apple-system", "ui-sans-serif", "ui-serif",
                 "helvetica", "helvetica neue", "arial", "times", "times new roman":
                return false
            default: continue
            }
        }
        return nil
    }

    private static func cssColor(_ raw: String) -> NSColor? {
        guard raw.utf8.count <= 128 else { return nil }
        let value = raw.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        if value.hasPrefix("#"), let hex = ClipboardHexColor(text: value) {
            return ColorClipPresentation.color(hex)
        }
        if value.hasPrefix("rgb(") || value.hasPrefix("rgba("), value.hasSuffix(")") {
            return rgb(value.dropFirst(value.hasPrefix("rgb(") ? 4 : 5).dropLast())
        }
        switch value {
        case "transparent": return .clear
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

    private static func rgb(_ source: Substring) -> NSColor? {
        guard !source.isEmpty else { return nil }
        var channels: [Substring]
        var opacity: Substring = "1"
        if source.contains(",") {
            channels = source.split(separator: ",", maxSplits: 4, omittingEmptySubsequences: false)
            if channels.count == 4 { opacity = channels.removeLast() }
        } else {
            let parts = source.split(separator: "/", maxSplits: 1, omittingEmptySubsequences: false)
            if parts.count == 2 { opacity = parts[1] }
            channels = parts[0].split(maxSplits: 3, whereSeparator: \.isWhitespace)
        }
        func component(_ token: Substring, scale: Double) -> CGFloat? {
            let text = token.trimmingCharacters(in: .whitespacesAndNewlines)
            let percent = text.hasSuffix("%")
            let number = text.dropLast(percent ? 1 : 0)
            guard !number.contains("x"), let value = Double(number), value.isFinite else { return nil }
            let fraction = value / (percent ? 100 : scale)
            return (0...1).contains(fraction) ? CGFloat(fraction) : nil
        }
        guard channels.count == 3, let red = component(channels[0], scale: 255),
              let green = component(channels[1], scale: 255), let blue = component(channels[2], scale: 255),
              let alpha = component(opacity, scale: 1) else { return nil }
        return NSColor(srgbRed: red, green: green, blue: blue, alpha: alpha)
    }
}
