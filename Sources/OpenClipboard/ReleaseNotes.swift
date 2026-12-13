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
        // Reserve space for a failed launch even in command-line builds
        // where the bundled release notes may be unavailable.
        let width: CGFloat = 480
        links.widthAnchor.constraint(equalToConstant: width).isActive = true
        let body = NSStackView()
        body.orientation = .vertical
        body.alignment = .leading
        body.spacing = 10
        let fallback = Bundle.main.url(forResource: "ReleaseNotes", withExtension: "txt",
                                       subdirectory: nil, localization: "en")
        if let resource = Bundle.main.url(forResource: "ReleaseNotes", withExtension: "txt") ?? fallback,
           let contents = try? String(contentsOf: resource, encoding: .utf8) {
            let scroll = NSTextView.scrollableTextView()
            scroll.widthAnchor.constraint(equalToConstant: width).isActive = true
            scroll.heightAnchor.constraint(equalToConstant: 315).isActive = true
            scroll.hasVerticalScroller = true
            if let editor = scroll.documentView as? NSTextView {
                editor.isEditable = false
                editor.isSelectable = true
                editor.textContainerInset = NSSize(width: 7, height: 8)
                let document = NSMutableAttributedString(string: "")
                let normal: [NSAttributedString.Key: Any] = [.font: NSFont.systemFont(ofSize: 13),
                                                             .foregroundColor: NSColor.labelColor]
                var heading = normal
                heading[.font] = NSFont.systemFont(ofSize: 14, weight: .semibold)
                for line in contents.split(separator: "\n", omittingEmptySubsequences: false) {
                    let isVersion = line.first?.isNumber == true
                    document.append(NSAttributedString(string: String(line) + "\n",
                                                       attributes: isVersion ? heading : normal))
                }
                editor.textStorage?.setAttributedString(document)
            }
            body.addArrangedSubview(scroll)
        }
        body.addArrangedSubview(links)
        body.setFrameSize(body.fittingSize)
        alert.accessoryView = body
        return alert
    }
}
