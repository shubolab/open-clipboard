import AppKit

enum QuickPreviewSize {
    static func fitted(to screen: NSSize, saved: NSSize? = nil, image: NSSize? = nil,
                       availableWidth: CGFloat? = nil) -> NSSize {
        let desired: NSSize
        if let saved, valid(saved) {
            desired = saved
        } else if let image, valid(image) {
            let scale = min(1, screen.width * 0.5 / image.width, screen.height * 0.8 / image.height)
            desired = NSSize(width: image.width * scale, height: image.height * scale)
        } else {
            desired = NSSize(width: screen.width * 0.4, height: screen.height * 0.6)
        }
        let widthLimit = min(screen.width * 0.9, availableWidth ?? screen.width)
        return NSSize(width: min(widthLimit, max(600, desired.width)).rounded(),
                      height: min(screen.height * 0.9, max(400, desired.height)).rounded())
    }

    static func valid(_ size: NSSize) -> Bool {
        size.width.isFinite && size.height.isFinite && size.width > 0 && size.height > 0
    }
}

/// A single host survives changes of selection. Only the previewed content is replaced.
@MainActor
final class QuickPreviewSurface: NSView {
    private let toolbar = NSVisualEffectView()
    private(set) var content: NSView
    var onResize: ((NSSize, Bool) -> Void)?
    var onReset: (() -> Void)?
    private var showingTools = false
    var isSharing = false {
        didSet {
            guard oldValue != isSharing else { return }
            if isSharing {
                // NSSharingServicePicker reads its anchor immediately, even
                // when invoked by keyboard with the pointer outside the preview.
                showingTools = true
                toolbar.setFrameOrigin(.zero)
            } else {
                refreshToolsForPointer()
            }
        }
    }

    init(content: NSView, size: NSSize, actions: [NSButton]) {
        self.content = content
        super.init(frame: NSRect(origin: .zero, size: size))
        wantsLayer = true
        layer?.masksToBounds = true
        toolbar.material = .popover
        toolbar.blendingMode = .withinWindow
        toolbar.state = .active
        toolbar.frame = NSRect(x: 0, y: -40, width: size.width, height: 40)
        toolbar.autoresizingMask = [.width]
        addSubview(toolbar)
        installContent(content)
        for (index, button) in actions.reversed().enumerated() {
            button.frame = NSRect(x: size.width - 52 - CGFloat(index * 47), y: 4, width: 32, height: 32)
            button.refusesFirstResponder = true
            button.autoresizingMask = [.minXMargin]
            toolbar.addSubview(button)
        }
        for edge in [CGRectEdge.minXEdge, .maxXEdge, .minYEdge, .maxYEdge] {
            let handle = ResizeEdge(edge: edge)
            addSubview(handle)
        }
        addTrackingArea(NSTrackingArea(rect: .zero, options: [.mouseEnteredAndExited, .activeAlways, .inVisibleRect],
                                       owner: self, userInfo: nil))
    }

    required init?(coder: NSCoder) { nil }

    func installContent(_ view: NSView) {
        content.removeFromSuperview()
        content = view
        // Keep the final line selectable even when hovering reveals the bar.
        // The space belongs to this host, so pinning the same view releases
        // it without changing the text container, selection or scroll insets.
        if view is PagedTextPreview || (view as? NSScrollView)?.documentView is NSTextView {
            view.frame = bounds.divided(atDistance: toolbar.frame.height, from: .minYEdge).remainder
        } else {
            view.frame = bounds
        }
        view.autoresizingMask = [.width, .height]
        addSubview(view, positioned: .below, relativeTo: toolbar)
    }

    override func layout() {
        super.layout()
        for handle in subviews.compactMap({ $0 as? ResizeEdge }) {
            handle.frame = bounds.divided(atDistance: 5, from: handle.edge).slice
        }
    }

    override func viewDidMoveToWindow() {
        super.viewDidMoveToWindow()
        refreshToolsForPointer()
    }

    private func refreshToolsForPointer() {
        if let window { setToolsVisible(bounds.contains(convert(window.mouseLocationOutsideOfEventStream, from: nil))) }
    }

    override func mouseEntered(with event: NSEvent) { setToolsVisible(true) }
    override func mouseExited(with event: NSEvent) { setToolsVisible(false) }

    private func setToolsVisible(_ visible: Bool) {
        guard !isSharing, visible != showingTools else { return }
        showingTools = visible
        let origin = NSPoint(x: 0, y: visible ? 0 : -toolbar.frame.height)
        if NSWorkspace.shared.accessibilityDisplayShouldReduceMotion {
            toolbar.setFrameOrigin(origin)
        } else {
            NSAnimationContext.runAnimationGroup { context in
                context.duration = 0.18
                toolbar.animator().setFrameOrigin(origin)
            }
        }
    }

    private final class ResizeEdge: NSView {
        let edge: CGRectEdge
        private var drag: (point: NSPoint, size: NSSize)?
        private var host: QuickPreviewSurface? { superview as? QuickPreviewSurface }
        override var mouseDownCanMoveWindow: Bool { false }
        override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

        init(edge: CGRectEdge) {
            self.edge = edge
            super.init(frame: .zero)
            toolTip = uiText("Drag to resize. Double-click to reset.")
        }
        required init?(coder: NSCoder) { nil }

        override func resetCursorRects() {
            addCursorRect(bounds, cursor: edge == .minXEdge || edge == .maxXEdge ? .resizeLeftRight : .resizeUpDown)
        }

        override func mouseDown(with event: NSEvent) {
            guard let host else { return }
            if event.clickCount == 2 {
                drag = nil
                host.onReset?()
            } else {
                drag = (NSEvent.mouseLocation, host.bounds.size)
            }
        }

        override func mouseDragged(with event: NSEvent) {
            guard let drag else { return }
            let point = NSEvent.mouseLocation
            var size = drag.size
            switch edge {
            case .minXEdge: size.width += drag.point.x - point.x
            case .maxXEdge: size.width += point.x - drag.point.x
            case .minYEdge: size.height += drag.point.y - point.y
            case .maxYEdge: size.height += point.y - drag.point.y
            @unknown default: return
            }
            host?.onResize?(NSSize(width: max(1, size.width), height: max(1, size.height)), false)
        }

        override func mouseUp(with event: NSEvent) {
            guard let drag, let host else { return }
            self.drag = nil
            if host.bounds.size != drag.size { host.onResize?(host.bounds.size, true) }
        }
    }
}
