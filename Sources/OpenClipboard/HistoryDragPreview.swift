import AppKit

/// A drag may outlive its source row. Capture only the displayed text, icon
/// and thumbnail, never the reusable view or a full clipboard payload.
struct HistoryDragPreview {
    let appearance: NSAppearance
    let background: NSColor?
    let heading: NSAttributedString?
    let body: NSAttributedString
    let icon: NSImage?
    let iconColor: NSColor
    let thumbnail: NSImage?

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
        let hasIcon = icon != nil && rect.width >= 210
        if hasIcon, let icon {
            let frame = NSRect(x: 20, y: floor(rect.midY) - 16, width: 32, height: 32)
            if icon.isTemplate, let context = NSGraphicsContext.current?.cgContext {
                context.beginTransparencyLayer(auxiliaryInfo: nil)
                draw(icon, in: frame)
                iconColor.setFill()
                frame.fill(using: .sourceIn)
                context.endTransparencyLayer()
            } else {
                draw(icon, in: frame)
            }
        }

        let margin: CGFloat = rect.width < 210 ? 15 : 20
        let left: CGFloat = hasIcon ? 67 : margin
        let area = NSRect(x: left, y: 10, width: max(0, rect.width - left - margin), height: max(0, rect.height - 20))
        let titleHeight: CGFloat = heading == nil ? 0 : 20
        let options: NSString.DrawingOptions = [.usesLineFragmentOrigin, .truncatesLastVisibleLine, .usesFontLeading]
        if let thumbnail {
            heading?.draw(with: NSRect(x: left, y: area.minY, width: area.width, height: 18), options: options)
            let inset = hasIcon ? left : margin
            draw(thumbnail, in: NSRect(x: inset, y: area.minY + titleHeight,
                                       width: max(0, rect.width - inset * 2), height: max(0, area.height - titleHeight)))
        } else if area.width > 0 {
            let available = max(0, area.height - titleHeight)
            let height = min(available, ceil(body.boundingRect(with: NSSize(width: area.width, height: available),
                                                               options: options).height))
            let top = floor(area.midY - (height + titleHeight) / 2)
            heading?.draw(with: NSRect(x: left, y: top, width: area.width, height: 18), options: options)
            body.draw(with: NSRect(x: left, y: top + titleHeight, width: area.width, height: height), options: options)
        }
        NSGraphicsContext.restoreGraphicsState()
        NSColor.controlAccentColor.setStroke()
        shape.lineWidth = 2
        shape.stroke()
    }

    private func draw(_ image: NSImage, in rect: NSRect) {
        guard !rect.isEmpty, image.size.width > 0, image.size.height > 0 else { return }
        let scale = min(rect.width / image.size.width, rect.height / image.size.height)
        let size = NSSize(width: image.size.width * scale, height: image.size.height * scale)
        let target = NSRect(x: floor(rect.midX - size.width / 2), y: floor(rect.midY - size.height / 2),
                            width: size.width, height: size.height)
        image.draw(in: target, from: .zero, operation: .sourceOver, fraction: 1, respectFlipped: true, hints: nil)
    }
}
