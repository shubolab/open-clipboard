import AppKit

/// An application URL is what the permission list accepts. Do not use the
/// general pasteboard here: it already holds the clip the user asked for.
@MainActor
final class PasteAccessIcon: NSImageView, NSDraggingSource {
    let applicationURL: URL

    init(applicationURL: URL) {
        self.applicationURL = applicationURL
        super.init(frame: NSRect(x: 0, y: 0, width: 58, height: 58))
        image = NSWorkspace.shared.icon(forFile: applicationURL.path)
        imageScaling = .scaleProportionallyUpOrDown
        setAccessibilityLabel(uiText("Drag Open Clipboard into the permission list"))
    }

    required init?(coder: NSCoder) { nil }

    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    override func resetCursorRects() { addCursorRect(bounds, cursor: .openHand) }

    override func mouseDown(with event: NSEvent) {
        guard applicationURL.pathExtension == "app", let image else { return }
        let item = NSDraggingItem(pasteboardWriter: applicationURL as NSURL)
        item.setDraggingFrame(bounds, contents: image)
        beginDraggingSession(with: [item], event: event, source: self)
    }

    func draggingSession(_ session: NSDraggingSession, sourceOperationMaskFor context: NSDraggingContext) -> NSDragOperation {
        context == .outsideApplication ? .copy : []
    }
}

@MainActor
final class PasteAccessGuide: NSWindowController, NSWindowDelegate {
    static var paneName: String {
        if #available(macOS 27, *) { return uiText("Device Control & Data Access") }
        return uiText("Accessibility")
    }

    static var settingsTitle: String { settingsText("%@ Settings…", paneName) }

    static func permissionAlert() -> NSAlert {
        let alert = NSAlert()
        alert.messageText = uiText("Pasting requires “%@” permission", paneName)
        alert.informativeText = uiText("Your selection is on the clipboard. To paste directly into other apps, open System Settings and enable Open Clipboard. You can also cancel and press ⌘V.")
        alert.addButton(withTitle: uiText("Open System Settings"))
        alert.addButton(withTitle: uiText("Cancel")).keyEquivalent = "\u{1b}"
        return alert
    }

    var onGrant: (() -> Void)?
    var onClose: (() -> Void)?
    private var timer: Timer?
    private var placementAttempts = 0
    private(set) var granted = false
    private let icon: PasteAccessIcon
    private let heading = NSTextField(labelWithString: "")
    private let instructions = NSTextField(wrappingLabelWithString: "")
    private let reveal = NSButton()
    private let checkmark = NSImageView()

    init(applicationURL: URL = Bundle.main.bundleURL) {
        icon = PasteAccessIcon(applicationURL: applicationURL)
        let panel = NSPanel(contentRect: NSRect(x: 0, y: 0, width: 430, height: 132),
                            styleMask: [.nonactivatingPanel, .borderless], backing: .buffered, defer: true)
        super.init(window: panel)
        panel.title = uiText("Enable Auto-Paste…")
        panel.isReleasedWhenClosed = false
        panel.delegate = self
        panel.isFloatingPanel = true
        panel.becomesKeyOnlyIfNeeded = true
        panel.hidesOnDeactivate = false
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = true
        panel.isMovableByWindowBackground = true
        configureContent(in: panel)
    }

    required init?(coder: NSCoder) { nil }
    deinit { timer?.invalidate() }

    private func configureContent(in panel: NSPanel) {
        let root = NSVisualEffectView()
        root.material = .popover
        root.state = .active
        root.wantsLayer = true
        root.layer?.cornerRadius = 16
        root.layer?.cornerCurve = .continuous
        root.layer?.masksToBounds = true
        panel.contentView = root

        heading.font = .systemFont(ofSize: 14, weight: .semibold)
        heading.stringValue = uiText("Drag Open Clipboard into the permission list")
        instructions.font = .systemFont(ofSize: 12)
        instructions.textColor = .secondaryLabelColor
        instructions.stringValue = uiText("In “%@”, turn on Open Clipboard if it is already listed.", Self.paneName)
        reveal.title = uiText("Show in Finder")
        reveal.bezelStyle = .rounded
        reveal.controlSize = .small
        reveal.target = self
        reveal.action = #selector(revealApp)
        checkmark.image = NSImage(systemSymbolName: "checkmark.circle.fill", accessibilityDescription: uiText("Permission granted"))
        checkmark.symbolConfiguration = .init(pointSize: 42, weight: .medium)
        checkmark.contentTintColor = .systemGreen
        checkmark.isHidden = true

        let close = NSButton(image: NSImage(systemSymbolName: "xmark.circle.fill", accessibilityDescription: uiText("Close Window"))!,
                             target: self, action: #selector(closeGuide))
        close.isBordered = false
        close.contentTintColor = .secondaryLabelColor
        let copy = NSStackView(views: [heading, instructions, reveal])
        copy.orientation = .vertical
        copy.alignment = .leading
        copy.spacing = 6
        for view in [icon, checkmark, copy, close] {
            view.translatesAutoresizingMaskIntoConstraints = false
            root.addSubview(view)
        }
        NSLayoutConstraint.activate([
            icon.leadingAnchor.constraint(equalTo: root.leadingAnchor, constant: 17),
            icon.centerYAnchor.constraint(equalTo: root.centerYAnchor),
            icon.widthAnchor.constraint(equalToConstant: 58),
            icon.heightAnchor.constraint(equalToConstant: 58),
            checkmark.centerXAnchor.constraint(equalTo: icon.centerXAnchor),
            checkmark.centerYAnchor.constraint(equalTo: icon.centerYAnchor),
            copy.leadingAnchor.constraint(equalTo: icon.trailingAnchor, constant: 14),
            copy.trailingAnchor.constraint(equalTo: root.trailingAnchor, constant: -32),
            copy.centerYAnchor.constraint(equalTo: root.centerYAnchor),
            instructions.widthAnchor.constraint(equalTo: copy.widthAnchor),
            close.trailingAnchor.constraint(equalTo: root.trailingAnchor, constant: -9),
            close.topAnchor.constraint(equalTo: root.topAnchor, constant: 9)
        ])
    }

    func present(followSystemSettings: Bool) {
        guard let window else { return }
        timer?.invalidate()
        placementAttempts = followSystemSettings ? 8 : 0
        if let screen = NSScreen.main {
            window.setFrameOrigin(Self.origin(size: window.frame.size, visible: screen.visibleFrame, settings: nil))
        }
        window.orderFrontRegardless()
        let poll = Timer(timeInterval: 0.5, repeats: true) { [weak self] timer in
            MainActor.assumeIsolated {
                guard let self, self.window?.isVisible == true else { timer.invalidate(); return }
                if self.placementAttempts > 0 {
                    self.placementAttempts -= 1
                    self.positionNearSettings()
                }
                self.update(granted: MacClipboard.canPostEvents)
                if !timer.isValid { return }
                if Date.now.timeIntervalSince(self.startedAt) >= 120 { self.close() }
            }
        }
        startedAt = .now
        poll.tolerance = 0.1
        timer = poll
        RunLoop.main.add(poll, forMode: .common)
    }

    private var startedAt = Date.now

    func update(granted permission: Bool) {
        guard permission, !granted else { return }
        granted = true
        timer?.invalidate()
        icon.isHidden = true
        reveal.isHidden = true
        checkmark.isHidden = false
        heading.stringValue = uiText("Permission granted")
        instructions.stringValue = uiText("Open Clipboard can now paste into other apps.")
        onGrant?()
        guard window?.isVisible == true else { return }
        let finish = Timer(timeInterval: 1.6, repeats: false) { [weak self] _ in
            MainActor.assumeIsolated { self?.close() }
        }
        timer = finish
        RunLoop.main.add(finish, forMode: .common)
    }

    func windowWillClose(_ notification: Notification) {
        timer?.invalidate()
        timer = nil
        onClose?()
    }

    @objc private func closeGuide() { close() }

    @objc private func revealApp() { NSWorkspace.shared.activateFileViewerSelecting([icon.applicationURL]) }

    // Use just the Settings window's bounds. Stop looking as soon as it opens.
    private func positionNearSettings() {
        guard let app = NSWorkspace.shared.frontmostApplication, app.bundleIdentifier == "com.apple.systempreferences",
              let desktopTop = NSScreen.screens.first?.frame.maxY, let window,
              let list = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID)
                  as? [[String: Any]] else { return }
        for info in list {
            guard info[kCGWindowOwnerPID as String] as? Int32 == app.processIdentifier,
                  info[kCGWindowLayer as String] as? Int == 0,
                  let dictionary = info[kCGWindowBounds as String] as? NSDictionary,
                  let bounds = CGRect(dictionaryRepresentation: dictionary), bounds.width > 350, bounds.height > 250 else { continue }
            let frame = NSRect(x: bounds.minX, y: desktopTop - bounds.maxY, width: bounds.width, height: bounds.height)
            guard let screen = NSScreen.screens.first(where: { $0.frame.contains(NSPoint(x: frame.midX, y: frame.midY)) }) else { continue }
            window.setFrameOrigin(Self.origin(size: window.frame.size, visible: screen.visibleFrame, settings: frame))
            placementAttempts = 0
            break
        }
    }

    static func origin(size: NSSize, visible: NSRect, settings: NSRect?) -> NSPoint {
        let area = visible.insetBy(dx: 12, dy: 12)
        var origin = NSPoint(x: area.midX - size.width / 2, y: area.minY)
        if let settings {
            origin.x = settings.midX - size.width / 2
            origin.y = settings.minY - size.height - 12
            if origin.y < area.minY {
                if settings.maxX + 12 + size.width <= area.maxX {
                    origin = NSPoint(x: settings.maxX + 12, y: settings.midY - size.height / 2)
                } else if settings.minX - 12 - size.width >= area.minX {
                    origin = NSPoint(x: settings.minX - 12 - size.width, y: settings.midY - size.height / 2)
                }
            }
        }
        return HistoryPanelPlacement.clampedFrame(origin: origin, size: size, in: area).origin
    }
}
