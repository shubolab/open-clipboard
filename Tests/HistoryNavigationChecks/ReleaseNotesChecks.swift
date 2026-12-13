import AppKit
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkReleaseNotes() throws {
        var requests = [URL]()
        let alert = ReleaseNotes.makeAlert { url in
            requests.append(url)
            return requests.count == 2
        }
        alert.layout()
        guard let body = alert.accessoryView as? NSStackView, let row = body.arrangedSubviews.last as? NSStackView,
              let browse = row.arrangedSubviews.first as? NSButton, let status = row.arrangedSubviews.last as? NSTextField
        else { throw Failure(message: "Missing release page action") }
        try expect(requests.isEmpty && alert.buttons.count == 1 && alert.buttons.first?.title == uiText("Done")
                   && browse.keyEquivalent.isEmpty && !browse.bounds.isEmpty, "Release notes should open offline")
        let address = "https://github.com/shubolab/open-clipboard/releases"
        browse.performClick(nil)
        try expect(requests.map(\.absoluteString) == [address] && browse.toolTip == address && !status.stringValue.isEmpty,
                   "Only the explicit button opens the fixed public address and reports browser failure")
        browse.performClick(nil)
        try expect(requests.map(\.absoluteString) == [address, address] && status.stringValue.isEmpty,
                   "An explicit retry clears a previous error")
        print("PASS offline release notes, browser action, failure feedback and explicit retry")
    }
}
