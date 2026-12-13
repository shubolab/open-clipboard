import AppKit

@MainActor
final class AdaptiveRichTextView: NSTextView {
    private var original: NSAttributedString?
    private var renderedDarkAppearance: NSAppearance.Name?

    var adaptsToDarkAppearance = true {
        didSet {
            if oldValue != adaptsToDarkAppearance { updateRichTextAppearance() }
        }
    }

    func setPreview(_ contents: NSAttributedString) {
        PreviewTextMatches.apply(nil, to: self)
        original = contents
        renderedDarkAppearance = nil
        updateRichTextAppearance(force: true)
    }

    override func viewDidChangeEffectiveAppearance() {
        super.viewDidChangeEffectiveAppearance()
        updateRichTextAppearance()
    }

    override func writeSelection(to pasteboard: NSPasteboard, type: NSPasteboard.PasteboardType) -> Bool {
        let richText = type == .rtf || type.rawValue == "NeXT Rich Text Format v1.0 pasteboard type"
        let richTextWithAttachments = type == .rtfd || type.rawValue == "NeXT RTFD pasteboard type"
        guard richText || richTextWithAttachments, let original, renderedDarkAppearance != nil else {
            return super.writeSelection(to: pasteboard, type: type)
        }

        let fragments = selectedRanges.map(\.rangeValue).filter {
            $0.length > 0 && $0.location <= original.length && $0.length <= original.length - $0.location
        }
        guard let first = fragments.first else { return false }
        let source: NSAttributedString
        let range: NSRange
        if fragments.count == 1 {
            source = original
            range = first
        } else {
            let selection = NSMutableAttributedString(attributedString: original.attributedSubstring(from: first))
            for fragment in fragments.dropFirst() {
                selection.append(NSAttributedString(string: "\n"))
                selection.append(original.attributedSubstring(from: fragment))
            }
            source = selection
            range = NSRange(location: 0, length: selection.length)
        }
        let data = richTextWithAttachments
            ? source.rtfd(from: range, documentAttributes: [:])
            : source.rtf(from: range, documentAttributes: [:])
        guard let data else { return false }
        return pasteboard.setData(data, forType: type)
    }

    private func updateRichTextAppearance(force: Bool = false) {
        guard let original else { return }
        let appearance = effectiveAppearance
        let useDark = adaptsToDarkAppearance && appearance.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua
        let darkAppearance = useDark ? appearance.name : nil
        guard force || renderedDarkAppearance != darkAppearance else { return }
        renderedDarkAppearance = darkAppearance

        let selection = selectedRanges
        let scrollOrigin = enclosingScrollView?.contentView.bounds.origin
        var text = original
        if useDark {
            appearance.performAsCurrentDrawingAppearance {
                text = RichTextDarkAppearance.adapt(original)
            }
        }
        textStorage?.setAttributedString(text)
        PreviewTextMatches.refresh(in: self)
        selectedRanges = selection
        if let scrollOrigin, let scroll = enclosingScrollView {
            scroll.contentView.scroll(to: scrollOrigin)
            scroll.reflectScrolledClipView(scroll.contentView)
        }
    }
}

enum RichTextDarkAppearance {
    static func adapt(_ source: NSAttributedString) -> NSAttributedString {
        let rendered = NSMutableAttributedString(attributedString: source)
        let canvas = RGB(NSColor.textBackgroundColor) ?? RGB(red: 0.12, green: 0.12, blue: 0.12)
        let text = RGB(NSColor.textColor) ?? .white

        source.enumerateAttributes(in: NSRange(location: 0, length: source.length)) { attributes, range, _ in
            let background: RGB
            if let color = attributes[.backgroundColor] as? NSColor, let resolved = RGB(color) {
                let visible = resolved.over(canvas)
                if visible.luminance <= 0.35 {
                    background = visible
                } else if visible.hasStrongHue {
                    // Keep the meaning of a colored highlight while bringing it onto the dark canvas.
                    background = canvas.blended(toward: visible, fraction: 0.38)
                    rendered.addAttribute(.backgroundColor, value: background.color, range: range)
                } else {
                    rendered.removeAttribute(.backgroundColor, range: range)
                    background = canvas
                }
            } else {
                if attributes[.backgroundColor] != nil { rendered.removeAttribute(.backgroundColor, range: range) }
                background = canvas
            }

            let foreground = (attributes[.foregroundColor] as? NSColor).flatMap(RGB.init)
            if let corrected = (foreground ?? text).correctedForContrast(against: background) {
                rendered.addAttribute(.foregroundColor, value: corrected, range: range)
            } else if foreground == nil {
                rendered.addAttribute(.foregroundColor, value: NSColor.textColor, range: range)
            }
        }
        return rendered
    }
}

// A single opaque canvas can extend to the card edges. Mixed or translucent
// highlights stay attached to their own characters.
struct RichTextCardAppearance {
    let text: NSAttributedString
    let background: NSColor?
    let foreground: NSColor?

    init(_ original: NSAttributedString, adaptForDarkMode: Bool) {
        let source = adaptForDarkMode ? RichTextDarkAppearance.adapt(original) : original
        guard let canvas = Self.uniformCanvas(in: original),
              !adaptForDarkMode || canvas.luminance <= 0.35 else {
            text = source
            background = nil
            foreground = nil
            return
        }
        let ink: NSColor = canvas.luminance > 0.179 ? .black : .white
        foreground = ink
        background = canvas.color
        let range = NSRange(location: 0, length: source.length)
        let rendered = NSMutableAttributedString(attributedString: source)
        rendered.removeAttribute(.backgroundColor, range: range)
        source.enumerateAttribute(.foregroundColor, in: range) { value, span, _ in
            guard let color = value as? NSColor, let rgb = RGB(color) else {
                rendered.addAttribute(.foregroundColor, value: ink, range: span)
                return
            }
            if let corrected = rgb.correctedForContrast(against: canvas) {
                rendered.addAttribute(.foregroundColor, value: corrected, range: span)
            }
        }
        text = rendered
    }

    private static func uniformCanvas(in source: NSAttributedString) -> RGB? {
        let string = source.string as NSString
        var canvas: RGB?
        var monospaced = true
        source.enumerateAttributes(in: NSRange(location: 0, length: source.length)) { attributes, span, stop in
            guard let color = attributes[.backgroundColor] as? NSColor,
                  let rgb = RGB(color), rgb.alpha == 1, canvas == nil || canvas == rgb else {
                if string.substring(with: span).trimmingCharacters(in: .whitespacesAndNewlines).isEmpty { return }
                canvas = nil
                stop.pointee = true
                return
            }
            canvas = rgb
            if (attributes[.font] as? NSFont)?.isFixedPitch != true { monospaced = false }
        }
        guard let canvas, canvas.luminance <= 0.35 || monospaced else { return nil }
        return canvas
    }
}

private struct RGB: Equatable {
    static let white = RGB(red: 1, green: 1, blue: 1)
    private static let minimumContrast: CGFloat = 4.5

    let red: CGFloat
    let green: CGFloat
    let blue: CGFloat
    let alpha: CGFloat

    init(red: CGFloat, green: CGFloat, blue: CGFloat, alpha: CGFloat = 1) {
        self.red = min(max(red, 0), 1)
        self.green = min(max(green, 0), 1)
        self.blue = min(max(blue, 0), 1)
        self.alpha = min(max(alpha, 0), 1)
    }

    init?(_ color: NSColor) {
        guard let standard = color.usingColorSpace(.sRGB) else { return nil }
        self.init(red: standard.redComponent, green: standard.greenComponent,
                  blue: standard.blueComponent, alpha: standard.alphaComponent)
    }

    var luminance: CGFloat {
        0.2126 * Self.linear(red) + 0.7152 * Self.linear(green) + 0.0722 * Self.linear(blue)
    }

    var hasStrongHue: Bool { max(red, green, blue) - min(red, green, blue) >= 0.25 }

    var color: NSColor { NSColor(srgbRed: red, green: green, blue: blue, alpha: alpha) }

    func over(_ background: RGB) -> RGB {
        background.blended(toward: self, fraction: alpha)
    }

    func correctedForContrast(against background: RGB) -> NSColor? {
        let visible = over(background)
        let foreground = visible.luminance
        let backdrop = background.luminance
        let contrast = (max(foreground, backdrop) + 0.05) / (min(foreground, backdrop) + 0.05)
        guard contrast < Self.minimumContrast else { return nil }
        let whiteContrast = 1.05 / (backdrop + 0.05)
        let blackContrast = (backdrop + 0.05) / 0.05
        let towardWhite = whiteContrast >= blackContrast
        let neutral: CGFloat = towardWhite ? 1 : 0
        let needed = towardWhite
            ? min(1, Self.minimumContrast * (backdrop + 0.05) - 0.05 + 0.001)
            : max(0, (backdrop + 0.05) / Self.minimumContrast - 0.05 - 0.001)
        // In linear RGB, a neutral blend changes luminance by the same fractional amount.
        let fraction = (needed - foreground) / (neutral - foreground)
        func adjust(_ value: CGFloat) -> CGFloat {
            let linear = Self.linear(value)
            let corrected = linear + (neutral - linear) * fraction
            return corrected <= 0.0031308 ? 12.92 * corrected : 1.055 * pow(corrected, 1 / 2.4) - 0.055
        }
        return NSColor(srgbRed: adjust(visible.red), green: adjust(visible.green),
                       blue: adjust(visible.blue), alpha: 1)
    }

    private static func linear(_ component: CGFloat) -> CGFloat {
        component <= 0.04045 ? component / 12.92 : pow((component + 0.055) / 1.055, 2.4)
    }

    func blended(toward end: RGB, fraction: CGFloat) -> RGB {
        RGB(red: red + (end.red - red) * fraction,
            green: green + (end.green - green) * fraction,
            blue: blue + (end.blue - blue) * fraction)
    }
}
