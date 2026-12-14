import AppKit

@MainActor
enum ReleaseNotes {
    static func present(relativeTo parent: NSWindow?) {
        let alert = makeAlert { NSWorkspace.shared.open($0) }
        if let parent, parent.isVisible, parent.attachedSheet == nil {
            alert.beginSheetModal(for: parent)
        } else {
            NSApp.activate()
            alert.runModal()
        }
    }

    static func makeAlert(open: @escaping (URL) -> Bool) -> NSAlert {
        makeAlert(load: {
            let fallback = Bundle.main.url(forResource: "ReleaseNotes", withExtension: "txt",
                                           subdirectory: nil, localization: "en")
            guard let url = Bundle.main.url(forResource: "ReleaseNotes", withExtension: "txt") ?? fallback
            else { return nil }
            return try? String(contentsOf: url, encoding: .utf8)
        }, open: open)
    }

    static func makeAlert(load: @escaping () -> String?, open: @escaping (URL) -> Bool) -> NSAlert {
        let alert = NSAlert()
        alert.messageText = uiText("Release Notes")
        alert.addButton(withTitle: uiText("Done"))

        // Keep the external action out of the alert's default and cancel paths.
        let releases = URL(string: "https://github.com/shubolab/open-clipboard/releases")!
        let status = NSTextField(labelWithString: "")
        status.textColor = .secondaryLabelColor
        let browse = DialogActionButton(uiText("View Releases on GitHub")) {
            status.stringValue = open(releases) ? "" : uiText("Could not open the browser.")
        }
        browse.image = NSImage(systemSymbolName: "arrow.up.right.square", accessibilityDescription: nil)
        browse.imagePosition = .imageTrailing
        browse.toolTip = releases.absoluteString
        let links = NSStackView(views: [browse, status])
        links.alignment = .centerY
        let screen = NSScreen.main?.visibleFrame.size ?? NSSize(width: 800, height: 600)
        let width = min(480, max(380, screen.width - 150))
        links.widthAnchor.constraint(equalToConstant: width).isActive = true
        let body = NSStackView()
        body.orientation = .vertical
        body.alignment = .leading
        body.spacing = 10
        if let summary = load().flatMap(Summary.init) {
            let pane = ReleaseNotesPane(summary: summary, load: load)
            pane.translatesAutoresizingMaskIntoConstraints = false
            pane.widthAnchor.constraint(equalToConstant: width).isActive = true
            pane.heightAnchor.constraint(equalToConstant: min(350, max(175, screen.height - 330))).isActive = true
            body.addArrangedSubview(pane)
        } else {
            body.addArrangedSubview(NSTextField(labelWithString: uiText("Release notes are unavailable.")))
        }
        body.addArrangedSubview(links)
        body.setFrameSize(body.fittingSize)
        alert.accessoryView = body
        return alert
    }

    struct Summary {
        static let limit = 3
        let version: String
        let changes: [String]
        let hasEarlierVersions: Bool

        // Copy only the first section. Substrings would keep the entire file alive.
        init?(_ contents: String) {
            var heading: String?
            var items: [String] = []
            var hasMore = false
            contents.enumerateLines { line, stop in
                let text = line.trimmingCharacters(in: .whitespaces)
                guard !text.isEmpty else { return }
                if Self.isVersion(text) {
                    if heading != nil {
                        hasMore = true
                        stop = true
                    } else {
                        heading = text
                    }
                } else if heading != nil {
                    if !text.hasPrefix("•"), !items.isEmpty {
                        items[items.count - 1] += "\n" + text
                    } else {
                        items.append(text)
                    }
                }
            }
            guard let heading, !items.isEmpty else { return nil }
            version = heading
            changes = items
            hasEarlierVersions = hasMore
        }

        static func isVersion(_ text: String) -> Bool {
            guard text.first?.isNumber == true else { return false }
            let parts = text.split(separator: ".", omittingEmptySubsequences: false)
            return parts.count == 3 && parts.allSatisfy { !$0.isEmpty && $0.allSatisfy(\.isNumber) }
        }
    }
}

private final class ReleaseNotesPane: NSView {
    private let summary: ReleaseNotes.Summary
    private let load: () -> String?
    private let versions = NSButton()
    private let more = NSButton()
    private let controls = NSStackView()
    private var scroll: NSScrollView?
    private var expanded = false
    private var allVersions = false

    init(summary: ReleaseNotes.Summary, load: @escaping () -> String?) {
        self.summary = summary
        self.load = load
        super.init(frame: .zero)
        controls.orientation = .horizontal
        controls.alignment = .centerY
        controls.translatesAutoresizingMaskIntoConstraints = false
        addSubview(controls)
        NSLayoutConstraint.activate([
            controls.leadingAnchor.constraint(equalTo: leadingAnchor),
            controls.trailingAnchor.constraint(lessThanOrEqualTo: trailingAnchor),
            controls.bottomAnchor.constraint(equalTo: bottomAnchor),
        ])
        for button in [more, versions] {
            button.bezelStyle = .rounded
            button.target = self
            controls.addArrangedSubview(button)
        }
        versions.action = #selector(toggleVersions)
        versions.isHidden = !summary.hasEarlierVersions
        more.action = #selector(toggleChanges)
        update()
    }

    required init?(coder: NSCoder) { nil }

    @objc private func toggleVersions() {
        allVersions.toggle()
        update()
    }

    @objc private func toggleChanges() {
        expanded.toggle()
        update()
    }

    private func update() {
        let extra = summary.changes.count - ReleaseNotes.Summary.limit
        more.isHidden = allVersions || extra <= 0
        if !more.isHidden {
            more.title = expanded ? uiText("Show Fewer Changes") : uiText("More Changes (%d)", extra)
        }
        versions.title = allVersions ? uiText("Back to Latest Version") : uiText("All Versions")
        versions.keyEquivalent = allVersions ? "[" : "]"
        versions.keyEquivalentModifierMask = .command
        let label = allVersions ? uiText("All Versions") : uiText("Version %@", summary.version)
        let contents: String
        if allVersions {
            if let history = load(), !history.isEmpty {
                contents = history
            } else {
                contents = uiText("Release notes are unavailable.")
            }
        } else {
            let count = expanded ? summary.changes.count : ReleaseNotes.Summary.limit
            contents = summary.version + "\n" + summary.changes.prefix(count).joined(separator: "\n")
        }

        // Drop the full text storage and its layout cache when going back.
        scroll?.removeFromSuperview()
        let view = NSTextView.scrollableTextView()
        view.translatesAutoresizingMaskIntoConstraints = false
        view.hasVerticalScroller = true
        scroll = view
        addSubview(view)
        let hasControls = !versions.isHidden || !more.isHidden
        NSLayoutConstraint.activate([
            view.leadingAnchor.constraint(equalTo: leadingAnchor),
            view.trailingAnchor.constraint(equalTo: trailingAnchor),
            view.topAnchor.constraint(equalTo: topAnchor),
            view.bottomAnchor.constraint(equalTo: hasControls ? controls.topAnchor : bottomAnchor,
                                         constant: hasControls ? -8 : 0),
        ])
        guard let editor = view.documentView as? NSTextView, let document = editor.textStorage else { return }
        editor.isEditable = false
        editor.isSelectable = true
        editor.textContainerInset = NSSize(width: 7, height: 8)
        editor.setAccessibilityLabel(label)
        let normal: [NSAttributedString.Key: Any] = [.font: NSFont.systemFont(ofSize: 13),
                                                     .foregroundColor: NSColor.labelColor]
        var heading = normal
        heading[.font] = NSFont.systemFont(ofSize: 14, weight: .semibold)
        document.beginEditing()
        contents.enumerateLines { line, _ in
            let isVersion = ReleaseNotes.Summary.isVersion(line)
            let text = isVersion ? uiText("Version %@", line) : line
            document.append(NSAttributedString(string: text + "\n", attributes: isVersion ? heading : normal))
        }
        document.endEditing()
        editor.setSelectedRange(NSRange(location: 0, length: 0))
        editor.scrollToBeginningOfDocument(nil)
        if window != nil {
            NSAccessibility.post(element: self, notification: .layoutChanged, userInfo: [.uiElements: [editor]])
        }
    }
}
