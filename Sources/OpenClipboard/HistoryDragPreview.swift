import AppKit

/// A drag may outlive its source row. Capture only the displayed text, icon
/// and thumbnail, never the reusable view or a full clipboard payload.
struct HistoryDragPreview {
    let appearance: NSAppearance
    let background: NSColor?
    let heading: Label?
    let body: Label?
    let icon: Picture?
    let thumbnail: Picture?

    // The card and the drawing handler are both flipped. Keep the original
    // text insets and line limits even though the drag omits the date and keys.
    struct Label {
        let frame: NSRect
        let text: NSAttributedString
        let lines: Int
        let lineBreakMode: NSLineBreakMode

        @MainActor init?(_ field: NSTextField) {
            guard !field.isHidden, !field.frame.isEmpty, let cell = field.cell else { return nil }
            let title = cell.titleRect(forBounds: field.bounds).intersection(field.bounds)
            guard !title.isEmpty else { return nil }
            frame = title.offsetBy(dx: field.frame.minX, dy: field.frame.minY)
            text = NSAttributedString(attributedString: field.attributedStringValue)
            lines = field.lineBreakMode == .byTruncatingTail ? 1 : field.maximumNumberOfLines
            lineBreakMode = cell.truncatesLastVisibleLine ? .byTruncatingTail : field.lineBreakMode
        }

        func draw() {
            // AppKit can draw a drag image after the original cell was reused.
            // Keep this layout local to the draw, including its highlight ranges.
            let container = NSTextContainer(size: frame.size)
            container.lineFragmentPadding = 0
            container.maximumNumberOfLines = lines
            container.lineBreakMode = lineBreakMode
            let storage = NSTextStorage(attributedString: text)
            let layout = NSLayoutManager()
            storage.addLayoutManager(layout)
            defer { storage.removeLayoutManager(layout) }
            layout.addTextContainer(container)
            let glyphs = layout.glyphRange(for: container)
            NSGraphicsContext.saveGraphicsState()
            NSBezierPath(rect: frame).addClip()
            layout.drawBackground(forGlyphRange: glyphs, at: frame.origin)
            layout.drawGlyphs(forGlyphRange: glyphs, at: frame.origin)
            NSGraphicsContext.restoreGraphicsState()
        }
    }

    struct Picture {
        let frame: NSRect
        let image: NSImage
        let tint: NSColor?

        @MainActor init?(_ view: NSImageView?) {
            guard let view, !view.isHidden, !view.frame.isEmpty, let source = view.image else { return nil }
            frame = view.frame
            if source.isTemplate, let configuration = view.symbolConfiguration {
                image = source.withSymbolConfiguration(configuration) ?? source
            } else {
                image = source
            }
            tint = source.isTemplate ? view.contentTintColor : nil
        }

        func draw() {
            guard image.size.width > 0, image.size.height > 0 else { return }
            let scale = min(frame.width / image.size.width, frame.height / image.size.height)
            let size = NSSize(width: image.size.width * scale, height: image.size.height * scale)
            let target = NSRect(x: frame.midX - size.width / 2, y: frame.midY - size.height / 2,
                                width: size.width, height: size.height)
            let context = NSGraphicsContext.current?.cgContext
            if tint != nil { context?.beginTransparencyLayer(auxiliaryInfo: nil) }
            image.draw(in: target, from: .zero, operation: .sourceOver, fraction: 1, respectFlipped: true, hints: nil)
            if let tint, let context {
                tint.setFill()
                frame.fill(using: .sourceIn)
                context.endTransparencyLayer()
            }
        }
    }

    @MainActor
    func component(frame: NSRect) -> NSDraggingImageComponent {
        let image = NSImage(size: frame.size, flipped: true) { rect in
            appearance.performAsCurrentDrawingAppearance { draw(in: rect) }
            return true
        }
        let component = NSDraggingImageComponent(key: .icon)
        component.frame = frame
        component.contents = image
        return component
    }

    private func draw(in rect: NSRect) {
        let shape = NSBezierPath(roundedRect: rect.insetBy(dx: 1, dy: 1), xRadius: 14, yRadius: 14)
        (background ?? NSColor.controlBackgroundColor).setFill()
        shape.fill()
        NSGraphicsContext.saveGraphicsState()
        shape.addClip()
        icon?.draw()
        heading?.draw()
        body?.draw()
        thumbnail?.draw()
        NSGraphicsContext.restoreGraphicsState()
        NSColor.controlAccentColor.setStroke()
        shape.lineWidth = 2
        shape.stroke()
    }
}
