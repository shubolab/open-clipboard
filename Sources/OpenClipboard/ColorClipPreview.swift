import AppKit
import ClipboardCore

enum ColorClipPresentation {
    static func nativeColor(in payload: ClipboardPayload) -> ClipboardHexColor? {
        let type = NSPasteboard.PasteboardType.color.rawValue
        guard let bytes = payload.items.lazy.flatMap(\.representations).first(where: { $0.type == type })?.data,
              !bytes.isEmpty, bytes.count <= 65_536,
              let color = try? NSKeyedUnarchiver.unarchivedObject(ofClass: NSColor.self, from: bytes),
              let rgb = color.usingColorSpace(.sRGB) else { return nil }
        let components = [rgb.redComponent, rgb.greenComponent, rgb.blueComponent, rgb.alphaComponent]
        guard components.allSatisfy(\.isFinite) else { return nil }
        let rounded = components.map { UInt8((min(1, max(0, $0)) * 255).rounded()) }
        return ClipboardHexColor(red: rounded[0], green: rounded[1], blue: rounded[2], alpha: rounded[3])
    }

    static func swatch(for entry: ClipSummary) -> ClipboardHexColor? {
        guard entry.kind == .color else { return nil }
        if let value = entry.text.flatMap(ClipboardHexColor.init(text:)) { return value }
        return entry.hasCustomTitle ? nil : ClipboardHexColor(text: entry.title)
    }

    static func color(_ value: ClipboardHexColor) -> NSColor {
        NSColor(srgbRed: CGFloat(value.red) / 255, green: CGFloat(value.green) / 255,
                blue: CGFloat(value.blue) / 255, alpha: CGFloat(value.alpha) / 255)
    }
}

@MainActor
final class ColorClipPreview: NSView {
    let captionTextView: NSTextView?

    init(color: ClipboardHexColor, caption: NSScrollView, frame: NSRect) {
        captionTextView = caption.documentView as? NSTextView
        super.init(frame: frame)
        let sample = ColorSwatchView(color: color)
        for child in [sample, caption] {
            child.translatesAutoresizingMaskIntoConstraints = false
            addSubview(child)
        }
        NSLayoutConstraint.activate([
            sample.topAnchor.constraint(equalTo: topAnchor, constant: 14),
            sample.leadingAnchor.constraint(equalTo: leadingAnchor, constant: 14),
            sample.trailingAnchor.constraint(equalTo: trailingAnchor, constant: -14),
            sample.bottomAnchor.constraint(equalTo: caption.topAnchor, constant: -8),
            caption.leadingAnchor.constraint(equalTo: leadingAnchor),
            caption.trailingAnchor.constraint(equalTo: trailingAnchor),
            caption.bottomAnchor.constraint(equalTo: bottomAnchor),
            caption.heightAnchor.constraint(equalToConstant: 72),
        ])
    }

    required init?(coder: NSCoder) { nil }
}

@MainActor
private final class ColorSwatchView: NSView {
    private let fill: NSColor
    private let backingPattern: NSColor?

    init(color: ClipboardHexColor) {
        fill = ColorClipPresentation.color(color)
        backingPattern = color.alpha < 255 ? Self.checkerboard : nil
        super.init(frame: .zero)
        setAccessibilityElement(true)
        setAccessibilityRole(.image)
        setAccessibilityLabel(color.hexString)
        toolTip = color.hexString
    }

    required init?(coder: NSCoder) { nil }

    override func draw(_ dirtyRect: NSRect) {
        super.draw(dirtyRect)
        let swatch = NSBezierPath(roundedRect: bounds.insetBy(dx: 0.5, dy: 0.5), xRadius: 8, yRadius: 8)
        if let backingPattern {
            backingPattern.setFill()
            swatch.fill()
        }
        fill.setFill()
        swatch.fill()
        NSColor.separatorColor.setStroke()
        swatch.lineWidth = 1
        swatch.stroke()
    }

    private static let checkerboard: NSColor = {
        let pattern = NSImage(size: NSSize(width: 16, height: 16), flipped: false) { rect in
            NSColor(calibratedWhite: 0.94, alpha: 1).setFill()
            rect.fill()
            NSColor(calibratedWhite: 0.72, alpha: 1).setFill()
            NSRect(x: 0, y: 0, width: 8, height: 8).fill()
            NSRect(x: 8, y: 8, width: 8, height: 8).fill()
            return true
        }
        return NSColor(patternImage: pattern)
    }()
}
