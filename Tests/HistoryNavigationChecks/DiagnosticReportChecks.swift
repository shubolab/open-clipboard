import AppKit
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkDiagnosticReport() throws {
        let token = UUID().uuidString
        let domain = "dev.openclipboard.diagnostics." + token
        let defaults = UserDefaults(suiteName: domain)!
        defer { defaults.removePersistentDomain(forName: domain) }
        let preferences = AppPreferences(defaults: defaults)
        preferences.blockedBundleIDs = ["org.private." + token]
        preferences.blockedPatterns = ["/Users/example/" + token]
        preferences.pasteImmediately = false
        let pasteboard = NSPasteboard.withUniqueName()
        defer { pasteboard.releaseGlobally() }
        let provider = InspectorDataProvider(), item = NSPasteboardItem()
        item.setDataProvider(provider, forTypes: [.string])
        try expect(pasteboard.writeObjects([item]), "Install a lazy pasteboard item")
        let owner = pasteboard.changeCount
        let board = MacClipboard(pasteboard: pasteboard) { _, _, _ in }
        board.isPaused = true

        let settings = PreferencesWindowController(preferences: preferences)
        var snapshots: [DiagnosticReport] = []
        settings.onDiagnosticReport = {
            snapshots.append(DiagnosticReport(board: board, preferences: preferences,
                                               activeShortcut: preferences.panelShortcut, recovery: .enabled))
            return nil // Do not present a sheet during the noninteractive test.
        }
        func button(in view: NSView) -> NSButton? {
            if let button = view as? NSButton, button.title == settingsText("Diagnostic Report…") { return button }
            return view.subviews.lazy.compactMap(button).first
        }
        guard let tabs = settings.window?.contentViewController as? NSTabViewController,
              let pane = tabs.tabViewItems.first(where: { $0.label == settingsText("Privacy") })?.viewController?.view,
              let reportButton = button(in: pane) else { throw Failure(message: "Missing diagnostic report button") }
        try expect(snapshots.isEmpty, "Building preferences does not collect diagnostics")
        reportButton.performClick(nil)
        guard let report = snapshots.first else { throw Failure(message: "No diagnostic report") }
        try expect(snapshots.count == 1 && report.rows.count == 9 && !report.text.contains(token)
                   && !provider.wasRead && pasteboard.changeCount == owner, "Report excludes identifiers and pasteboard data")
        let labels = ["Open Clipboard", "macOS"] + ["App memory", "Capture", "Clipboard access", "History shortcut",
            "Auto-paste", "Send key events", "Crash recovery"].map { settingsText($0) }
        try expect(report.rows.map(\.name) == labels && report.rows[2].value.hasSuffix(" MiB")
                   && report.rows[3].value == settingsText("Paused") && report.rows[5].value == settingsText("Registered")
                   && report.rows[6].value == settingsText("Manual"), "Allowlisted fields, memory, pause and manual paste")
        let alert = report.preview()
        guard let grid = alert.accessoryView as? NSGridView, grid.numberOfRows == report.rows.count,
              grid.numberOfColumns == 2 else { throw Failure(message: "Diagnostic preview is missing fields") }
        let visible = (0..<grid.numberOfRows).map { row in
            (0..<2).map { (grid.cell(atColumnIndex: $0, rowIndex: row).contentView as? NSTextField)?.stringValue ?? "" }
                .joined(separator: "\t") + "\n"
        }.joined()
        board.isPaused = false
        let file = FileManager.default.temporaryDirectory.appendingPathComponent(token + ".txt")
        defer { try? FileManager.default.removeItem(at: file) }
        try report.save(to: file)
        let saved = try String(contentsOf: file, encoding: .utf8)
        try expect(saved == visible && !provider.wasRead, "Export preserves the displayed snapshot after a state change")
        for (permission, mapping, status) in [(false, true, "Permission required"), (true, false, "No paste key mapping"),
                                              (true, true, "Enabled")] {
            let state = DiagnosticReport(monitoring: true, interval: .adaptive, access: .denied, shortcut: .fallback,
                                         automatic: true, canPost: permission, hasPasteKey: mapping, recovery: .disabled)
            try expect(state.rows[5].value == settingsText("Using fallback") && state.rows[6].value == settingsText(status),
                       "Distinguish the fallback shortcut, keyboard layout and paste permission")
        }
        print("PASS on-demand diagnostics, no pasteboard reads, private settings excluded and exact preview export")
    }
}
