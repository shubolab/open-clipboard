import AppKit
import UniformTypeIdentifiers

/// An on-demand snapshot. Only fixed categories and numeric system measurements
/// enter the report. The save operation uses the exact snapshot shown on screen.
@MainActor
struct DiagnosticReport {
    enum Shortcut: Equatable { case registered, fallback, unavailable }

    let rows: [(name: String, value: String)]
    private let events: DiagnosticEvents?
    private let snapshot: DiagnosticEvents.Snapshot?
    private var heading: String { settingsText("Recent Status Changes") }
    private var changes: String {
        guard let snapshot, !snapshot.lines.isEmpty else { return settingsText("No status changes recorded.") }
        return snapshot.lines.joined(separator: "\n")
    }

    var text: String {
        let summary = rows.map { $0.name + "\t" + $0.value }.joined(separator: "\n") + "\n"
        return snapshot == nil ? summary : summary + "\n" + heading + "\n" + changes + "\n"
    }

    init(board: MacClipboard, preferences: AppPreferences, activeShortcut: ClipboardShortcut?,
         recovery: BackgroundRecovery.State, recoveryPaused: Bool = false, events: DiagnosticEvents? = nil) {
        let state: Shortcut = activeShortcut.map {
            $0 == preferences.panelShortcut ? .registered : .fallback
        } ?? .unavailable
        self.init(monitoring: !board.isPaused, interval: board.pollingInterval,
                  access: board.accessStatus, shortcut: state, automatic: preferences.pasteImmediately,
                  canPost: MacClipboard.canPostEvents, hasPasteKey: board.pasteKeyCode != nil,
                  recovery: recovery, recoveryPaused: recoveryPaused, events: events)
    }

    init(monitoring: Bool, interval: ClipboardPollingInterval, access: MacClipboard.AccessStatus,
         shortcut: Shortcut, automatic: Bool, canPost: Bool, hasPasteKey: Bool, recovery: BackgroundRecovery.State,
         recoveryPaused: Bool = false, events: DiagnosticEvents? = nil) {
        self.events = events
        snapshot = events?.snapshot()
        let version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "—"
        let build = Bundle.main.object(forInfoDictionaryKey: "CFBundleVersion") as? String ?? "—"
        let system = ProcessInfo.processInfo.operatingSystemVersion
        #if arch(arm64)
        let architecture = "arm64"
        #else
        let architecture = "x86_64"
        #endif
        let paste: String
        if !automatic { paste = settingsText("Manual") }
        else if !canPost { paste = settingsText("Permission required") }
        else if !hasPasteKey { paste = settingsText("No paste key mapping") }
        else { paste = settingsText("Enabled") }
        let memory = Self.physicalFootprint().map { String(format: "%.1f MiB", Double($0) / 1_048_576) }
        rows = [
            ("Open Clipboard", "\(version) (\(build)) · \(architecture)"),
            ("macOS", "\(system.majorVersion).\(system.minorVersion).\(system.patchVersion)"),
            (settingsText("App memory"), memory ?? settingsText("Unavailable")),
            (settingsText("Capture"), monitoring ? interval.title : settingsText("Paused")),
            (settingsText("Clipboard access"), DiagnosticEvents.Status.access(access).title),
            (settingsText("History shortcut"), DiagnosticEvents.Status.shortcut(shortcut).title),
            (settingsText("Auto-paste"), paste),
            (settingsText("Send key events"), DiagnosticEvents.Status.sendKeyEvents(canPost).title),
            (settingsText("Crash recovery"), DiagnosticEvents.Status.recovery(recovery, paused: recoveryPaused).title)
        ]
    }

    private static func physicalFootprint() -> UInt64? {
        var info = task_vm_info_data_t()
        var count = mach_msg_type_number_t(MemoryLayout.size(ofValue: info) / MemoryLayout<integer_t>.stride)
        let status = withUnsafeMutablePointer(to: &info) {
            $0.withMemoryRebound(to: integer_t.self, capacity: Int(count)) {
                task_info(mach_task_self_, task_flavor_t(TASK_VM_INFO), $0, &count)
            }
        }
        return status == KERN_SUCCESS ? info.phys_footprint : nil
    }

    func preview() -> NSAlert {
        let alert = NSAlert()
        alert.messageText = settingsText("Local Diagnostic Report")
        alert.informativeText = settingsText("Only the fields below will be saved. The report contains no clipboard contents, file paths, or app lists.")
        let grid = NSGridView(views: rows.map { row -> [NSView] in
            let label = NSTextField(labelWithString: row.name)
            label.textColor = .secondaryLabelColor
            let value = NSTextField(labelWithString: row.value)
            value.font = .systemFont(ofSize: NSFont.systemFontSize, weight: .medium)
            return [label, value]
        })
        grid.column(at: 0).xPlacement = .trailing
        grid.column(at: 1).xPlacement = .leading
        grid.rowAlignment = .firstBaseline
        grid.columnSpacing = 15
        grid.rowSpacing = 7
        grid.setFrameSize(grid.fittingSize)
        alert.addButton(withTitle: settingsText("Done"))
        alert.addButton(withTitle: settingsText("Export Report…"))
        if let snapshot {
            alert.informativeText = settingsText("The last 100 status changes stay in memory until you quit or clear them. Export saves only the information shown below.")
            let title = NSTextField(labelWithString: heading)
            title.font = .boldSystemFont(ofSize: NSFont.smallSystemFontSize)
            let scroll = NSTextView.scrollableTextView()
            scroll.widthAnchor.constraint(equalToConstant: max(440, grid.fittingSize.width)).isActive = true
            scroll.heightAnchor.constraint(equalToConstant: snapshot.lines.isEmpty ? 40 : 112).isActive = true
            scroll.hasVerticalScroller = true
            scroll.autohidesScrollers = true
            scroll.borderType = .bezelBorder
            if let field = scroll.documentView as? NSTextView {
                field.isEditable = false
                field.isSelectable = true
                field.textContainerInset = NSSize(width: 5, height: 7)
                field.font = .monospacedDigitSystemFont(ofSize: 12, weight: .regular)
                field.string = changes
                field.setAccessibilityLabel(heading)
            }
            let content = NSStackView(views: [grid, title, scroll])
            content.orientation = .vertical
            content.alignment = .leading
            content.spacing = 8
            content.setFrameSize(content.fittingSize)
            alert.accessoryView = content
            alert.addButton(withTitle: settingsText("Clear Changes…")).isEnabled = !snapshot.lines.isEmpty
        } else {
            alert.accessoryView = grid
        }
        return alert
    }

    func clearConfirmation() -> NSAlert {
        let alert = NSAlert()
        alert.alertStyle = .warning
        alert.messageText = settingsText("Clear the displayed status changes?")
        alert.informativeText = settingsText("Clipboard history, newer changes and previously exported files will be kept.")
        alert.addButton(withTitle: settingsText("Cancel"))
        alert.addButton(withTitle: settingsText("Clear")).hasDestructiveAction = true
        return alert
    }

    func clearIfConfirmed(_ response: NSApplication.ModalResponse) {
        guard response == .alertSecondButtonReturn, let snapshot else { return }
        events?.clear(snapshot)
    }

    func present(in window: NSWindow) {
        let alert = preview()
        alert.beginSheetModal(for: window) { [weak window] response in
            guard let window else { return }
            if response == .alertThirdButtonReturn, snapshot?.lines.isEmpty == false {
                let confirm = clearConfirmation()
                confirm.beginSheetModal(for: window) { [weak window] response in
                    clearIfConfirmed(response)
                    if response != .alertSecondButtonReturn, let window { present(in: window) }
                }
                // AppKit assigns default keys during presentation. Neither
                // Return nor Escape should activate the destructive action.
                let cancel = confirm.buttons[0]
                confirm.window.defaultButtonCell = cancel.cell as? NSButtonCell
                cancel.keyEquivalent = "\u{1b}"
                confirm.buttons[1].keyEquivalent = ""
                return
            }
            guard response == .alertSecondButtonReturn else { return }
            let panel = NSSavePanel()
            panel.allowedContentTypes = [.plainText]
            panel.nameFieldStringValue = "Open Clipboard Diagnostics.txt"
            panel.beginSheetModal(for: window) { [weak window] response in
                guard response == .OK, let url = panel.url, let window else { return }
                do {
                    try save(to: url)
                    presentExportResult(url, in: window)
                } catch { NSAlert(error: error).beginSheetModal(for: window) }
            }
        }
    }

    func save(to url: URL) throws {
        try text.write(to: url, atomically: true, encoding: .utf8)
    }

    func exportConfirmation(for url: URL) -> NSAlert {
        let alert = NSAlert()
        alert.messageText = settingsText("Diagnostic report saved")
        alert.informativeText = url.lastPathComponent
        alert.addButton(withTitle: settingsText("Done"))
        let share = alert.addButton(withTitle: settingsText("Share Report…"))
        share.image = NSImage(systemSymbolName: "square.and.arrow.up", accessibilityDescription: nil)
        share.imagePosition = .imageLeading
        share.keyEquivalent = ""
        return alert
    }

    private func presentExportResult(_ url: URL, in window: NSWindow) {
        exportConfirmation(for: url).beginSheetModal(for: window) { [weak window] response in
            guard response == .alertSecondButtonReturn else { return }
            let expected = Data(text.utf8)
            Task { @MainActor [weak window] in
                let unchanged = await Task.detached(priority: .utility) {
                    Self.matchesExport(url, expected: expected)
                }.value
                guard let window, window.isVisible, window.attachedSheet == nil,
                      let view = window.contentView else { return }
                guard unchanged else {
                    let alert = NSAlert()
                    alert.messageText = settingsText("The exported report changed or is unavailable.")
                    alert.informativeText = settingsText("Export a new report before sharing.")
                    _ = await alert.beginSheetModal(for: window)
                    return
                }
                let anchor = NSRect(x: view.bounds.midX, y: view.bounds.midY, width: 1, height: 1)
                NSSharingServicePicker(items: [url]).show(relativeTo: anchor, of: view, preferredEdge: .minY)
            }
        }
    }

    // The user can replace the file while the confirmation sheet is open.
    // Read at most one byte past this small, bounded diagnostic snapshot.
    nonisolated static func matchesExport(_ url: URL, expected: Data) -> Bool {
        guard url.isFileURL,
              let values = try? url.resourceValues(forKeys: [.isRegularFileKey, .isSymbolicLinkKey]),
              values.isRegularFile == true, values.isSymbolicLink == false,
              let handle = try? FileHandle(forReadingFrom: url) else { return false }
        defer { try? handle.close() }
        return (try? handle.read(upToCount: expected.count + 1)) == expected
    }
}
