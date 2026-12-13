import AppKit

@MainActor
enum ReleaseNotes {
    static func present(relativeTo parent: NSWindow?) {
        let alert = NSAlert()
        alert.messageText = uiText("Release Notes")
        alert.addButton(withTitle: uiText("Done"))

        let fallback = Bundle.main.url(forResource: "ReleaseNotes", withExtension: "txt",
                                       subdirectory: nil, localization: "en")
        if let resource = Bundle.main.url(forResource: "ReleaseNotes", withExtension: "txt") ?? fallback,
           let contents = try? String(contentsOf: resource, encoding: .utf8) {
            let scroll = NSTextView.scrollableTextView()
            scroll.frame = NSRect(x: 0, y: 0, width: 480, height: 315)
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
            alert.accessoryView = scroll
        }
        if let parent, parent.isVisible, parent.attachedSheet == nil {
            alert.beginSheetModal(for: parent)
        } else {
            NSApp.activate()
            alert.runModal()
        }
    }
}
