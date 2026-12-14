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
              let tab = tabs.tabViewItems.first(where: { $0.label == settingsText("About") }),
              let pane = tab.viewController?.view,
              let reportButton = button(in: pane) else { throw Failure(message: "Missing diagnostic report button") }
        tabs.tabView.selectTabViewItem(tab)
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
        let result = report.exportConfirmation(for: file)
        let expected = Data(saved.utf8)
        try expect(result.informativeText == file.lastPathComponent && result.buttons.count == 2
                   && result.buttons[0].title == settingsText("Done")
                   && result.buttons[1].title == settingsText("Share Report…") && result.buttons[1].keyEquivalent.isEmpty
                   && DiagnosticReport.matchesExport(file, expected: expected),
                   "Export finishes locally with an optional share button for that exact file")
        var replaced = expected
        replaced[0] ^= 1
        try replaced.write(to: file, options: .atomic)
        try expect(!DiagnosticReport.matchesExport(file, expected: expected), "Reject an equally sized replacement")
        try (expected + Data([10])).write(to: file, options: .atomic)
        try expect(!DiagnosticReport.matchesExport(file, expected: expected), "Reject extra bytes after the snapshot")
        try FileManager.default.removeItem(at: file)
        try expect(!DiagnosticReport.matchesExport(file, expected: expected) && !provider.wasRead,
                   "Do not present a sharing picker for a removed export")
        for (permission, mapping, status) in [(false, true, "Permission required"), (true, false, "No paste key mapping"),
                                              (true, true, "Enabled")] {
            let state = DiagnosticReport(monitoring: true, interval: .adaptive, access: .denied, shortcut: .fallback,
                                         automatic: true, canPost: permission, hasPasteKey: mapping, recovery: .disabled)
            try expect(state.rows[5].value == settingsText("Using fallback") && state.rows[6].value == settingsText(status),
                       "Distinguish the fallback shortcut, keyboard layout and paste permission")
        }
        print("PASS on-demand diagnostics, no pasteboard reads, private settings excluded and exact preview export")
        let about = AboutWindowController()
        about.onDiagnosticReport = {
            snapshots.append(DiagnosticReport(board: board, preferences: preferences, activeShortcut: nil,
                                               recovery: .enabled, recoveryPaused: true))
            return nil
        }
        guard let root = about.window?.contentView, let action = button(in: root) else {
            throw Failure(message: "Missing local diagnostics in About")
        }
        root.layoutSubtreeIfNeeded()
        try expect(snapshots.count == 1 && !action.bounds.isEmpty && root.bounds.contains(action.convert(action.bounds, to: root)),
                   "About must fit the action without taking a second snapshot")
        action.performClick(nil)
        try expect(snapshots.count == 2 && snapshots.last?.rows.last?.value == settingsText("Paused")
                   && !provider.wasRead && pasteboard.changeCount == owner,
                   "About requests a fresh snapshot and distinguishes paused recovery from enabled registration")
        print("PASS About diagnostics on demand and paused crash recovery")
        try checkDiagnosticEvents(board: board, preferences: preferences, token: token, file: file)
        try expect(!provider.wasRead && pasteboard.changeCount == owner, "Status changes must not read or modify the clipboard")
    }

    private static func checkDiagnosticEvents(board: MacClipboard, preferences: AppPreferences, token: String,
                                              file: URL) throws {
        let events = DiagnosticEvents()
        func report() -> DiagnosticReport {
            DiagnosticReport(board: board, preferences: preferences, activeShortcut: preferences.panelShortcut,
                             recovery: .enabled, events: events)
        }
        let initial: [DiagnosticEvents.Status] = [
            .capture(true), .interval(.normal), .access(.allowed), .shortcut(.registered),
            .automaticPaste(true), .sendKeyEvents(true), .recovery(.enabled), .memory(.normal)
        ]
        for status in initial + initial { events.observe(status) }
        let empty = report().preview()
        try expect(events.snapshot().lines.isEmpty && empty.buttons.count == 3 && !empty.buttons[2].isEnabled,
                   "Initial observations and repeated samples should not create changes")

        let changed: [DiagnosticEvents.Status] = [
            .capture(false), .interval(.adaptive), .access(.ask), .shortcut(.fallback),
            .automaticPaste(false), .sendKeyEvents(false), .recovery(.requiresApproval), .memory(.warning)
        ]
        for status in changed + changed { events.observe(status) }
        let entries = events.snapshot().lines
        try expect(entries.count == changed.count && zip(entries, changed.reversed()).allSatisfy { line, event in
            line.contains(settingsText(event.field.rawValue)) && line.hasSuffix(event.title)
        }, "Only transitions are recorded in reverse chronological order")
        let captured = report()
        let preview = captured.preview()
        preview.layout()
        guard let body = preview.accessoryView as? NSStackView,
              let grid = body.arrangedSubviews.first as? NSGridView,
              let title = body.arrangedSubviews[1] as? NSTextField,
              let scroll = body.arrangedSubviews.last as? NSScrollView,
              let editor = scroll.documentView as? NSTextView else {
            throw Failure(message: "Expected summary and a scrollable status log")
        }
        try expect(grid.numberOfRows == 9 && preview.buttons[2].isEnabled && scroll.hasVerticalScroller &&
                   !editor.isEditable && editor.isSelectable && !scroll.bounds.isEmpty &&
                   editor.string == entries.joined(separator: "\n") && !captured.text.contains(token),
                   "The change log must be visible, read-only and free of private settings")
        let fields = (0..<grid.numberOfRows).map { row in
            (0..<2).map { (grid.cell(atColumnIndex: $0, rowIndex: row).contentView as? NSTextField)?.stringValue ?? "" }
                .joined(separator: "\t") + "\n"
        }.joined()
        let visible = fields + "\n" + title.stringValue + "\n" + editor.string + "\n"
        events.observe(.memory(.critical))
        try captured.save(to: file)
        let saved = try String(contentsOf: file, encoding: .utf8)
        try expect(saved == visible && saved == captured.text, "An export excludes any updates after the displayed snapshot")
        let confirm = captured.clearConfirmation()
        try expect(confirm.buttons.first?.title == settingsText("Cancel") && confirm.buttons.last?.hasDestructiveAction == true,
                   "Clearing status changes must offer a separate confirmation with Cancel first")
        captured.clearIfConfirmed(.alertFirstButtonReturn)
        try expect(events.snapshot().lines.count == entries.count + 1, "Cancel must leave every change intact")
        captured.clearIfConfirmed(.alertSecondButtonReturn)
        events.observe(.memory(.critical))
        let remaining = events.snapshot().lines
        try expect(remaining.count == 1 && remaining[0].hasSuffix(settingsText("Critical")) &&
                   captured.text == saved, "Clear removes only displayed changes and preserves the current baseline")

        let older = report()
        for index in 0..<125 { events.observe(.capture(index.isMultiple(of: 2))) }
        older.clearIfConfirmed(.alertSecondButtonReturn)
        let latest = events.snapshot().lines
        try expect(latest.count == 100 && latest.first?.hasSuffix(settingsText("Enabled")) == true &&
                   latest.last?.hasSuffix(settingsText("Paused")) == true && DiagnosticEvents().snapshot().lines.isEmpty,
                   "Keep the newest 100 transitions in memory, even if an old confirmation arrives after eviction")
        print("PASS private status transitions, bounded session history, snapshot export and confirmed clearing")
    }
}
