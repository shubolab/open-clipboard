import AppKit

private final class WelcomeWindow: NSWindow {
    override func sendEvent(_ event: NSEvent) {
        if event.type == .keyDown, event.charactersIgnoringModifiers == "\u{1b}",
           event.modifierFlags.isDisjoint(with: [.control, .option, .command, .shift]) {
            performClose(nil)
            return
        }
        super.sendEvent(event)
    }
}

/// Created only for a first manual launch or an explicit menu request.
@MainActor
final class WelcomeWindowController: NSWindowController, NSWindowDelegate {
    var onStart: (() -> Void)?
    var onClose: (() -> Void)?

    private let shortcut = NSTextField(wrappingLabelWithString: "")
    private let confirmation = NSTextField(wrappingLabelWithString: "")

    init() {
        let window = WelcomeWindow(contentRect: NSRect(x: 0, y: 0, width: 488, height: 546),
                                   styleMask: [.titled, .closable, .fullSizeContentView], backing: .buffered, defer: true)
        super.init(window: window)
        window.title = uiText("Welcome to Open Clipboard")
        window.titlebarAppearsTransparent = true
        window.titleVisibility = .hidden
        window.isReleasedWhenClosed = false
        window.delegate = self
        buildContent(in: window)
        window.center()
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) { fatalError("init(coder:) has not been implemented") }

    func update(historyKey: String?, menuBarVisible: Bool, candidateKey: String, automaticPaste: Bool) {
        switch (historyKey, menuBarVisible) {
        case let (key?, true):
            shortcut.stringValue = uiText("Press %@ or click the menu bar icon to see clips saved on this Mac.", key)
        case let (key?, false):
            shortcut.stringValue = uiText("Press %@ to see clips saved on this Mac.", key)
        case (nil, true):
            shortcut.stringValue = uiText("Click the menu bar icon to see clips saved on this Mac.")
        case (nil, false):
            shortcut.stringValue = uiText("Choose a history shortcut in Settings.")
        }
        confirmation.stringValue = automaticPaste
            ? uiText("Press Return to paste. Use %@1 through %@0 to pick a visible clip.", candidateKey, candidateKey)
            : uiText("Press Return or %@1 through %@0 to copy, then press ⌘V in your app.", candidateKey, candidateKey)
    }

    func present() {
        NSApp.activate(ignoringOtherApps: true)
        window?.makeKeyAndOrderFront(nil)
    }

    @objc private func getStarted() {
        guard let onStart else { return }
        // Close before resolving the paste destination. This window has no editor.
        window?.close()
        onStart()
    }

    func windowWillClose(_ notification: Notification) {
        onStart = nil
        let notify = onClose
        onClose = nil
        notify?()
    }

    private func buildContent(in window: NSWindow) {
        guard let root = window.contentView else { return }
        let icon = NSImageView(image: NSApp.applicationIconImage)
        icon.setAccessibilityElement(false)
        icon.imageScaling = .scaleProportionallyUpOrDown
        let title = NSTextField(labelWithString: window.title)
        title.font = .systemFont(ofSize: 25, weight: .bold)
        let rows = NSStackView(views: [
            feature("clock.arrow.circlepath", .systemBlue, uiText("Clipboard History"), shortcut),
            feature("line.3.horizontal.decrease.circle", .systemPurple, uiText("Smart Collections"),
                    NSTextField(wrappingLabelWithString: uiText("Group clips automatically by app, type or date. Pin the ones you use most."))),
            feature("rectangle.grid.2x2", .systemTeal, uiText("Search and Preview"),
                    NSTextField(wrappingLabelWithString: uiText("Type to search. Use ↑ and ↓ to select a clip and Space to preview it."))),
            feature("keyboard", .systemOrange, uiText("Keyboard Shortcuts"), confirmation)
        ])
        rows.orientation = .vertical
        rows.alignment = .leading
        rows.spacing = 20
        let start = NSButton(title: uiText("Get Started"), target: self, action: #selector(getStarted))
        start.bezelStyle = .rounded
        start.controlSize = .large
        start.keyEquivalent = "\r"
        for view in [icon, title, rows, start] {
            view.translatesAutoresizingMaskIntoConstraints = false
            root.addSubview(view)
        }
        NSLayoutConstraint.activate([
            icon.centerXAnchor.constraint(equalTo: root.centerXAnchor),
            icon.topAnchor.constraint(equalTo: root.topAnchor, constant: 26),
            icon.widthAnchor.constraint(equalToConstant: 84),
            icon.heightAnchor.constraint(equalTo: icon.widthAnchor),
            title.topAnchor.constraint(equalTo: icon.bottomAnchor, constant: 8),
            title.centerXAnchor.constraint(equalTo: root.centerXAnchor),
            rows.centerXAnchor.constraint(equalTo: root.centerXAnchor),
            rows.widthAnchor.constraint(equalToConstant: 400),
            rows.topAnchor.constraint(greaterThanOrEqualTo: title.bottomAnchor, constant: 20),
            rows.bottomAnchor.constraint(lessThanOrEqualTo: start.topAnchor, constant: -20),
            rows.centerYAnchor.constraint(equalTo: root.centerYAnchor, constant: 43),
            start.centerXAnchor.constraint(equalTo: root.centerXAnchor),
            start.widthAnchor.constraint(equalToConstant: 260),
            start.bottomAnchor.constraint(equalTo: root.bottomAnchor, constant: -28),
        ])
    }

    private func feature(_ symbol: String, _ tint: NSColor, _ name: String, _ detail: NSTextField) -> NSView {
        let icon = NSImageView()
        icon.image = NSImage(systemSymbolName: symbol, accessibilityDescription: nil)?
            .withSymbolConfiguration(.init(pointSize: 26, weight: .medium))
        icon.contentTintColor = tint
        icon.setAccessibilityElement(false)
        let heading = NSTextField(labelWithString: name)
        heading.font = .systemFont(ofSize: 15, weight: .semibold)
        detail.font = .systemFont(ofSize: 13)
        detail.textColor = .secondaryLabelColor
        detail.preferredMaxLayoutWidth = 346
        let text = NSStackView(views: [heading, detail])
        text.orientation = .vertical
        text.alignment = .leading
        text.spacing = 2
        let row = NSStackView(views: [icon, text])
        row.alignment = .centerY
        row.spacing = 14
        icon.widthAnchor.constraint(equalToConstant: 40).isActive = true
        detail.widthAnchor.constraint(equalToConstant: 346).isActive = true
        return row
    }
}
