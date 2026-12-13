import AppKit
import ClipboardCore

@MainActor
final class AboutWindowController: NSWindowController, NSWindowDelegate {
    var onClose: (() -> Void)?
    var onDiagnosticReport: (() -> DiagnosticReport?)?

    private let statisticsHeading = NSTextField(labelWithString: uiText("Loading statistics…"))
    private let copies = NSTextField(labelWithString: "—")
    private let pastes = NSTextField(labelWithString: "—")
    private let newClips = NSTextField(labelWithString: "—")

    init() {
        let window = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 396, height: 310),
            styleMask: [.titled, .closable], backing: .buffered, defer: true
        )
        super.init(window: window)
        window.title = uiText("About Open Clipboard")
        window.isReleasedWhenClosed = false
        window.delegate = self
        buildContent(in: window)
        window.center()
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) { fatalError("init(coder:) has not been implemented") }

    func present() {
        NSApp.activate()
        window?.makeKeyAndOrderFront(nil)
    }

    func updateStatistics(_ statistics: HistoryUsageStatistics?) {
        statisticsHeading.stringValue = statistics == nil ? uiText("Statistics unavailable") : uiText("Clipboard Usage")
        copies.stringValue = statistics?.copies.formatted() ?? "—"
        pastes.stringValue = statistics?.pastes.formatted() ?? "—"
        newClips.stringValue = statistics?.newClips.formatted() ?? "—"
    }

    func windowWillClose(_ notification: Notification) {
        onClose?()
    }

    private func buildContent(in window: NSWindow) {
        let icon = NSImageView(image: NSApp.applicationIconImage)
        icon.imageScaling = .scaleProportionallyUpOrDown
        icon.setAccessibilityElement(false)
        let name = Bundle.main.object(forInfoDictionaryKey: "CFBundleDisplayName") as? String ?? "Open Clipboard"
        let title = NSTextField(labelWithString: name)
        title.font = .systemFont(ofSize: 23, weight: .semibold)
        let identity = NSStackView(views: [title])
        identity.orientation = .vertical
        identity.alignment = .leading
        identity.spacing = 3
        if let version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String {
            let label = NSTextField(labelWithString: uiText("Version %@", version))
            label.textColor = .secondaryLabelColor
            identity.addArrangedSubview(label)
        }

        let header = NSStackView(views: [icon, identity])
        header.alignment = .centerY
        header.spacing = 16
        let separator = NSBox()
        separator.boxType = .separator
        statisticsHeading.font = .systemFont(ofSize: 13, weight: .semibold)
        let rows = [
            statisticRow(uiText("Copies"), value: copies),
            statisticRow(uiText("Pastes"), value: pastes),
            statisticRow(uiText("New Clips"), value: newClips),
        ]
        let statistics = NSStackView(views: [statisticsHeading] + rows)
        statistics.orientation = .vertical
        statistics.alignment = .leading
        statistics.spacing = 10
        let notes = DialogActionButton(uiText("Release Notes…")) { [weak window] in
            guard let window, window.attachedSheet == nil else { return }
            ReleaseNotes.present(relativeTo: window)
        }
        let diagnostics = DialogActionButton(settingsText("Diagnostic Report…")) { [weak self] in
            guard let self, let window = self.window, window.attachedSheet == nil else { return }
            onDiagnosticReport?()?.present(in: window)
        }
        let actions = NSStackView(views: [notes, diagnostics])
        actions.distribution = .equalSpacing
        let body = NSStackView(views: [header, separator, statistics, actions])
        body.orientation = .vertical
        body.alignment = .leading
        body.spacing = 18
        body.translatesAutoresizingMaskIntoConstraints = false

        guard let content = window.contentView else { return }
        content.addSubview(body)
        NSLayoutConstraint.activate([
            icon.widthAnchor.constraint(equalToConstant: 64),
            icon.heightAnchor.constraint(equalToConstant: 64),
            body.leadingAnchor.constraint(equalTo: content.leadingAnchor, constant: 26),
            body.trailingAnchor.constraint(equalTo: content.trailingAnchor, constant: -26),
            body.centerYAnchor.constraint(equalTo: content.centerYAnchor),
            separator.widthAnchor.constraint(equalTo: body.widthAnchor),
            statistics.widthAnchor.constraint(equalTo: body.widthAnchor),
            actions.widthAnchor.constraint(equalTo: body.widthAnchor),
        ] + rows.map { $0.widthAnchor.constraint(equalTo: statistics.widthAnchor) })
    }

    private func statisticRow(_ title: String, value: NSTextField) -> NSStackView {
        let label = NSTextField(labelWithString: title)
        label.setAccessibilityElement(false)
        value.font = .monospacedDigitSystemFont(ofSize: 13, weight: .medium)
        value.setContentHuggingPriority(.required, for: .horizontal)
        value.setAccessibilityElement(true)
        value.setAccessibilityRole(.staticText)
        value.setAccessibilityLabel(title)
        let row = NSStackView(views: [label, value])
        row.alignment = .firstBaseline
        row.distribution = .fill
        row.spacing = 12
        return row
    }
}
