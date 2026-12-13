import AppKit
import Carbon

/// Keep navigation local to this panel, including when a button or PDF view
/// has keyboard focus. Other previews can remain open independently.
private final class ImageEditPanel: NSPanel {
    var handleKey: ((NSEvent) -> Bool)?

    override func sendEvent(_ event: NSEvent) {
        if event.type == .keyDown, handleKey?(event) == true { return }
        super.sendEvent(event)
    }

    override func performKeyEquivalent(with event: NSEvent) -> Bool {
        handleKey?(event) == true || super.performKeyEquivalent(with: event)
    }
}

@MainActor
final class ImageEditPicker: NSWindowController, NSWindowDelegate {
    private weak var preview: ImageGroupPreview?
    private var onChoose: ((Int?) -> Void)?
    private var hasPresented = false

    init(group: ClipPreviewLoader.ImageGroup, onChoose: @escaping (Int?) -> Void) {
        self.onChoose = onChoose
        let frame = NSRect(x: 0, y: 0, width: 520, height: 420)
        let panel = ImageEditPanel(contentRect: frame, styleMask: [.titled, .closable, .resizable],
                                   backing: .buffered, defer: true)
        panel.title = uiText("Edit Image")
        panel.contentMinSize = NSSize(width: 320, height: 240)
        panel.hidesOnDeactivate = false
        panel.isReleasedWhenClosed = false
        super.init(window: panel)
        panel.delegate = self
        panel.handleKey = { [weak self] event in self?.handleKey(event) == true }

        let root = NSView(frame: frame)
        panel.contentView = root
        let page = ImageGroupPreview(frame: frame, group: group)
        preview = page
        let cancel = NSButton(title: uiText("Cancel"), target: self, action: #selector(cancelChoice))
        let edit = NSButton(title: uiText("Edit Image"), target: self, action: #selector(choose))
        cancel.keyEquivalent = "\u{1b}"
        edit.keyEquivalent = "\r"
        edit.isEnabled = page.canEditCurrentImage
        page.onEditAvailabilityChange = { [weak edit] enabled in edit?.isEnabled = enabled }
        let buttons = NSStackView(views: [cancel, edit])
        buttons.spacing = 10
        for view in [page, buttons] {
            view.translatesAutoresizingMaskIntoConstraints = false
            root.addSubview(view)
        }
        NSLayoutConstraint.activate([
            page.topAnchor.constraint(equalTo: root.topAnchor),
            page.leadingAnchor.constraint(equalTo: root.leadingAnchor),
            page.trailingAnchor.constraint(equalTo: root.trailingAnchor),
            page.bottomAnchor.constraint(equalTo: buttons.topAnchor, constant: -6),
            buttons.trailingAnchor.constraint(equalTo: root.trailingAnchor, constant: -18),
            buttons.bottomAnchor.constraint(equalTo: root.bottomAnchor, constant: -16),
            cancel.widthAnchor.constraint(greaterThanOrEqualToConstant: 80),
            edit.widthAnchor.constraint(greaterThanOrEqualToConstant: 80)
        ])
    }

    required init?(coder: NSCoder) { nil }

    func present() {
        guard onChoose != nil, let window else { return }
        if !hasPresented { window.center(); hasPresented = true }
        if NSApp.activationPolicy() != .prohibited { NSApp.activate() }
        window.makeKeyAndOrderFront(nil)
    }

    private func handleKey(_ event: NSEvent) -> Bool {
        guard onChoose != nil, event.type == .keyDown,
              event.modifierFlags.intersection([.option, .shift, .control, .command]).isEmpty else { return false }
        switch Int(event.keyCode) {
        case kVK_Escape: close()
        case kVK_Return, kVK_ANSI_KeypadEnter:
            if !event.isARepeat { choose() }
        default: return preview?.handleArrow(event) == true
        }
        return true
    }

    @objc private func choose() {
        guard let preview, preview.canEditCurrentImage else { return }
        finish(preview.selectedIndex)
    }

    @objc private func cancelChoice() { close() }
    override func close() { finish(nil) }

    func windowWillClose(_ notification: Notification) {
        finish(nil, closing: false)
    }

    private func finish(_ index: Int?, closing: Bool = true) {
        guard let onChoose else { return }
        self.onChoose = nil
        preview?.close()
        window?.delegate = nil
        if closing { window?.close() }
        window?.contentView = nil
        onChoose(index)
    }
}
