import AppKit
import Carbon
import PDFKit

/// The same view moves from the quick popover to the pinned panel. Only the
/// current page owns a decoded bitmap or PDF document.
@MainActor
final class ImageGroupPreview: NSView {
    let imageGroup: ClipPreviewLoader.ImageGroup
    private let content = NSView()
    private let position = NSTextField(labelWithString: "")
    private let controls = NSStackView()
    private let back = NSButton()
    private let forward = NSButton()
    private var edit: NSButton?
    private let spinner = NSProgressIndicator()
    private var request: Task<Void, Never>?
    private(set) var selectedIndex = 0
    private var closed = false
    private(set) var canEditCurrentImage = false {
        didSet {
            guard oldValue != canEditCurrentImage else { return }
            edit?.isEnabled = canEditCurrentImage
            onEditAvailabilityChange?(canEditCurrentImage)
        }
    }
    var onEditAvailabilityChange: ((Bool) -> Void)?
    var onEditImage: (() -> Void)? {
        didSet {
            if onEditImage == nil {
                edit?.removeFromSuperview()
                edit = nil
            } else if edit == nil, !closed {
                let button = NSButton()
                configure(button, symbol: "pencil.tip.crop.circle", label: uiText("Edit Image"), action: #selector(editCurrent))
                button.isEnabled = canEditCurrentImage
                controls.addArrangedSubview(button)
                edit = button
            }
        }
    }

    init(frame: NSRect, group: ClipPreviewLoader.ImageGroup, initialIndex: Int = 0) {
        imageGroup = group
        super.init(frame: frame)
        configure(back, symbol: "chevron.left", label: uiText("Previous Image"), action: #selector(previous))
        configure(forward, symbol: "chevron.right", label: uiText("Next Image"), action: #selector(next))
        position.alignment = .center
        position.font = .monospacedDigitSystemFont(ofSize: 12, weight: .medium)
        for control in [back, position, forward] { controls.addArrangedSubview(control) }
        controls.spacing = 10
        controls.alignment = .centerY
        spinner.style = .spinning
        spinner.controlSize = .small
        spinner.isDisplayedWhenStopped = false
        spinner.sizeToFit()
        for view in [controls, content, spinner] {
            view.translatesAutoresizingMaskIntoConstraints = false
            addSubview(view)
        }
        NSLayoutConstraint.activate([
            controls.topAnchor.constraint(equalTo: topAnchor, constant: 8),
            controls.centerXAnchor.constraint(equalTo: centerXAnchor),
            position.widthAnchor.constraint(greaterThanOrEqualToConstant: 60),
            content.topAnchor.constraint(equalTo: controls.bottomAnchor, constant: 6),
            content.leadingAnchor.constraint(equalTo: leadingAnchor, constant: 10),
            content.trailingAnchor.constraint(equalTo: trailingAnchor, constant: -10),
            content.bottomAnchor.constraint(equalTo: bottomAnchor, constant: -10),
            spinner.centerXAnchor.constraint(equalTo: content.centerXAnchor),
            spinner.centerYAnchor.constraint(equalTo: content.centerYAnchor)
        ])
        if group.count > 0 {
            select(min(max(0, initialIndex), group.count - 1))
        } else {
            back.isEnabled = false
            forward.isEnabled = false
            position.stringValue = "0 / 0"
        }
    }

    required init?(coder: NSCoder) { nil }
    deinit { request?.cancel() }

    private func configure(_ button: NSButton, symbol: String, label: String, action: Selector) {
        button.image = NSImage(systemSymbolName: symbol, accessibilityDescription: label)
        button.bezelStyle = .accessoryBarAction
        button.toolTip = label
        button.setAccessibilityLabel(label)
        button.target = self
        button.action = action
    }

    @objc private func previous() { select(selectedIndex - 1) }
    @objc private func next() { select(selectedIndex + 1) }
    @objc private func editCurrent() {
        if canEditCurrentImage { onEditImage?() }
    }

    func handleVimKey(_ key: String) -> Bool {
        switch key {
        case "h": previous()
        case "l": next()
        default: return false
        }
        return true
    }

    func handleArrow(_ event: NSEvent) -> Bool {
        guard event.type == .keyDown, event.modifierFlags.intersection([.option, .shift, .control, .command]).isEmpty else {
            return false
        }
        switch Int(event.keyCode) {
        case kVK_LeftArrow: previous()
        case kVK_RightArrow: next()
        default: return false
        }
        return true
    }

    func close() {
        closed = true
        clearPage()
        onEditImage = nil
        onEditAvailabilityChange = nil
    }

    private func clearPage() {
        request?.cancel()
        request = nil
        canEditCurrentImage = false
        spinner.stopAnimation(nil)
        for child in content.subviews {
            (child as? PDFView)?.document = nil
            child.removeFromSuperview()
        }
    }

    private func select(_ index: Int) {
        let group = imageGroup
        guard !closed, (0..<group.count).contains(index) else { return }
        clearPage()
        selectedIndex = index
        back.isEnabled = index > 0
        forward.isEnabled = index < group.count - 1
        position.stringValue = "\(index + 1) / \(group.count)"
        position.setAccessibilityLabel(uiText("Image %lld of %lld", Int64(index + 1), Int64(group.count)))
        spinner.startAnimation(nil)
        request = Task { [weak self, group] in
            guard !Task.isCancelled else { return }
            let page = await ClipPreviewLoader.shared.page(in: group, at: index)
            guard !Task.isCancelled, let self else { return }
            self.request = nil
            self.spinner.stopAnimation(nil)
            let view = self.makeView(for: page)
            view.frame = self.content.bounds
            view.autoresizingMask = [.width, .height]
            self.content.addSubview(view)
            if case .image = page { self.canEditCurrentImage = true }
        }
    }

    private func makeView(for page: ClipPreviewLoader.ImagePage) -> NSView {
        switch page {
        case .image(let image):
            let view = NSImageView(image: image)
            view.imageScaling = .scaleProportionallyUpOrDown
            view.preferredImageDynamicRange = .high
            view.setAccessibilityLabel(position.accessibilityLabel())
            return view
        case .pdf(let data):
            if let document = PDFDocument(data: data) {
                let view = PDFView(frame: content.bounds)
                view.document = document
                view.autoScales = true
                return view
            }
        case .unavailable: break
        }
        let container = NSView()
        let message = NSTextField(wrappingLabelWithString: uiText("Preview unavailable for this format."))
        message.alignment = .center
        message.textColor = .secondaryLabelColor
        message.translatesAutoresizingMaskIntoConstraints = false
        container.addSubview(message)
        NSLayoutConstraint.activate([
            message.centerYAnchor.constraint(equalTo: container.centerYAnchor),
            message.leadingAnchor.constraint(equalTo: container.leadingAnchor),
            message.trailingAnchor.constraint(equalTo: container.trailingAnchor)
        ])
        return container
    }
}
