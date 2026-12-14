import AppKit
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkReleaseNotes() throws {
        try checkNotesNavigation()
        var requests = [URL]()
        let alert = ReleaseNotes.makeAlert(load: { nil }) { url in
            requests.append(url)
            return requests.count == 2
        }
        alert.layout()
        guard let body = alert.accessoryView as? NSStackView, let row = body.arrangedSubviews.last as? NSStackView,
              let browse = row.arrangedSubviews.first as? NSButton, let status = row.arrangedSubviews.last as? NSTextField
        else { throw Failure(message: "Missing release page action") }
        try expect(requests.isEmpty && alert.buttons.count == 1 && alert.buttons.first?.title == uiText("Done")
                   && browse.keyEquivalent.isEmpty && !browse.bounds.isEmpty, "Release notes should open offline")
        try expect((body.arrangedSubviews.first as? NSTextField)?.stringValue == uiText("Release notes are unavailable."),
                   "Missing local resources explain why the release page is the only other option")
        let address = "https://github.com/shubolab/open-clipboard/releases"
        browse.performClick(nil)
        try expect(requests.map(\.absoluteString) == [address] && browse.toolTip == address && !status.stringValue.isEmpty,
                   "Only the explicit button opens the fixed public address and reports browser failure")
        browse.performClick(nil)
        try expect(requests.map(\.absoluteString) == [address, address] && status.stringValue.isEmpty,
                   "An explicit retry clears a previous error")
        print("PASS offline release notes, browser action, failure feedback and explicit retry")
    }

    private static func checkNotesNavigation() throws {
        let current = "1.3.0\r\n• 一\r\n  2 lines\r\n• Two\r\n• Three\r\n• Four\r\n• Five"
        let notes = current + "\r\n\r\n1.2.3\r\n• Older entry"
        let summary = ReleaseNotes.Summary(notes)
        try expect(summary?.version == "1.3.0" && summary?.changes.count == 5
                   && summary?.changes.first == "• 一\n2 lines" && summary?.hasEarlierVersions == true,
                   "Read just the latest changes, including continuation lines and CRLF")
        try expect(ReleaseNotes.Summary(current)?.hasEarlierVersions == false
                   && ReleaseNotes.Summary("1.2.3\n") == nil && ReleaseNotes.Summary("1..2\n• Test") == nil,
                   "A single version needs no archive button and invalid headings have no summary")

        var reads = 0, requests = 0
        let alert = ReleaseNotes.makeAlert(load: {
            reads += 1
            return reads == 3 ? nil : notes
        }) { _ in
            requests += 1
            return true
        }
        alert.layout()
        guard let body = alert.accessoryView as? NSStackView, let pane = body.arrangedSubviews.first,
              let controls = pane.subviews.compactMap({ $0 as? NSStackView }).first,
              let versions = controls.arrangedSubviews.compactMap({ $0 as? NSButton })
                .first(where: { $0.title == uiText("All Versions") }),
              let more = controls.arrangedSubviews.compactMap({ $0 as? NSButton })
                .first(where: { $0.title == uiText("More Changes (%d)", 2) })
        else { throw Failure(message: "Missing offline release navigation") }
        func text() throws -> String {
            pane.layoutSubtreeIfNeeded()
            guard let scroll = pane.subviews.compactMap({ $0 as? NSScrollView }).first,
                  let editor = scroll.documentView as? NSTextView,
                  editor.isSelectable && !editor.isEditable, scroll.frame.height > 0,
                  !scroll.frame.intersects(controls.frame)
            else { throw Failure(message: "Release notes must stay selectable and clear of navigation controls") }
            return editor.string
        }
        let short = try text()
        try expect(short.contains("Three") && !short.contains("Four") && !short.contains("Older entry")
                   && versions.keyEquivalent == "]" && reads == 1, "Show only three changes on first open")
        more.performClick(nil)
        let expanded = try text()
        try expect(expanded.contains("Five") && !expanded.contains("Older entry") && reads == 1
                   && more.title == uiText("Show Fewer Changes"), "Expand the latest version without reading again")
        versions.performClick(nil)
        let history = try text()
        try expect(reads == 2 && history.contains("Older entry") && more.isHidden
                   && versions.keyEquivalent == "[" && versions.title == uiText("Back to Latest Version"),
                   "Only a local request reads the full release history")
        versions.performClick(nil)
        let returned = try text()
        try expect(returned == expanded && !more.isHidden && reads == 2, "Back keeps the expanded summary")
        more.performClick(nil)
        let collapsed = try text()
        try expect(collapsed == short, "Collapse restores the original summary")
        versions.performClick(nil)
        let failure = try text()
        try expect(failure.contains(uiText("Release notes are unavailable.")), "Handle a missing archive after launch")
        versions.performClick(nil)
        let restored = try text()
        try expect(restored == short && requests == 0 && reads == 3, "Return from a failed load without opening a URL")
        print("PASS latest release summary, expansion, offline history, keyboard navigation and failure recovery")
    }
}
