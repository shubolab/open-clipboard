import AppKit

@MainActor
final class CaptureStatusHUD {
    private let panel: NSPanel
    private let symbol = NSImageView()
    private let label = NSTextField(labelWithString: "")
    private var hideTask: DispatchWorkItem?

    init() {
        panel = NSPanel(contentRect: NSRect(x: 0, y: 0, width: 255, height: 44),
                        styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: true)
        panel.isReleasedWhenClosed = false
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = true
        panel.ignoresMouseEvents = true
        panel.level = .floating
        panel.collectionBehavior = [.moveToActiveSpace, .fullScreenAuxiliary, .ignoresCycle]

        let background = NSVisualEffectView()
        background.material = .hudWindow
        background.blendingMode = .behindWindow
        background.state = .active
        background.wantsLayer = true
        background.layer?.cornerRadius = 13
        background.layer?.masksToBounds = true

        label.font = .systemFont(ofSize: 13, weight: .medium)
        symbol.symbolConfiguration = NSImage.SymbolConfiguration(pointSize: 14, weight: .medium)
        let content = NSStackView(views: [symbol, label])
        content.alignment = .centerY
        content.spacing = 8
        content.translatesAutoresizingMaskIntoConstraints = false
        background.addSubview(content)
        NSLayoutConstraint.activate([
            content.centerXAnchor.constraint(equalTo: background.centerXAnchor),
            content.centerYAnchor.constraint(equalTo: background.centerYAnchor),
            symbol.widthAnchor.constraint(equalToConstant: 18),
        ])
        panel.contentView = background
    }

    func show(title: String, symbolName: String, onDismiss: @escaping () -> Void) {
        hideTask?.cancel()
        label.stringValue = title
        panel.setContentSize(NSSize(width: max(255, label.intrinsicContentSize.width + 58), height: 44))
        symbol.image = NSImage(systemSymbolName: symbolName, accessibilityDescription: nil)
        let pointer = NSEvent.mouseLocation
        if let screen = NSScreen.screens.first(where: { $0.frame.contains(pointer) }) ?? NSScreen.main {
            let bounds = screen.visibleFrame
            panel.setFrameOrigin(NSPoint(x: bounds.midX - panel.frame.width / 2,
                                        y: bounds.maxY - panel.frame.height - 24))
        }
        panel.orderFrontRegardless()
        NSAccessibility.post(element: label, notification: .announcementRequested,
                             userInfo: [.announcement: title])
        let task = DispatchWorkItem { [weak self] in
            self?.panel.orderOut(nil)
            onDismiss()
        }
        hideTask = task
        DispatchQueue.main.asyncAfter(deadline: .now() + 1.4, execute: task)
    }
}
