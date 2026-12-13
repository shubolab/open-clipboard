import AppKit
import UniformTypeIdentifiers

/// An on-demand snapshot. Only fixed categories and numeric system measurements
/// enter the report. The save operation uses the exact snapshot shown on screen.
@MainActor
struct DiagnosticReport {
    enum Shortcut { case registered, fallback, unavailable }

    let rows: [(name: String, value: String)]
    var text: String {
        rows.map { $0.name + "\t" + $0.value }.joined(separator: "\n") + "\n"
    }

    init(board: MacClipboard, preferences: AppPreferences, activeShortcut: ClipboardShortcut?,
         recovery: BackgroundRecovery.State) {
        let state: Shortcut = activeShortcut.map {
            $0 == preferences.panelShortcut ? .registered : .fallback
        } ?? .unavailable
        self.init(monitoring: !board.isPaused, interval: board.pollingInterval,
                  access: board.accessStatus, shortcut: state, automatic: preferences.pasteImmediately,
                  canPost: MacClipboard.canPostEvents, hasPasteKey: board.pasteKeyCode != nil, recovery: recovery)
    }

    init(monitoring: Bool, interval: ClipboardPollingInterval, access: MacClipboard.AccessStatus,
         shortcut: Shortcut, automatic: Bool, canPost: Bool, hasPasteKey: Bool, recovery: BackgroundRecovery.State) {
        let version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "—"
        let build = Bundle.main.object(forInfoDictionaryKey: "CFBundleVersion") as? String ?? "—"
        let system = ProcessInfo.processInfo.operatingSystemVersion
        #if arch(arm64)
        let architecture = "arm64"
        #else
        let architecture = "x86_64"
        #endif
        let capture: String = switch access {
        case .systemDefault: settingsText("System Default")
        case .ask: settingsText("Ask")
        case .allowed: settingsText("Allowed")
        case .denied: settingsText("Denied")
        }
        let historyKey: String = switch shortcut {
        case .registered: settingsText("Registered")
        case .fallback: settingsText("Using fallback")
        case .unavailable: settingsText("Unavailable")
        }
        let restart: String = switch recovery {
        case .enabled: settingsText("Enabled")
        case .disabled: settingsText("Disabled")
        case .requiresApproval: settingsText("Requires Approval")
        case .unavailable: settingsText("Unavailable")
        }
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
            (settingsText("Clipboard access"), capture),
            (settingsText("History shortcut"), historyKey),
            (settingsText("Auto-paste"), paste),
            (settingsText("Send key events"), canPost ? settingsText("Allowed") : settingsText("Denied")),
            (settingsText("Crash recovery"), restart)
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
        alert.accessoryView = grid
        alert.addButton(withTitle: settingsText("Done"))
        alert.addButton(withTitle: settingsText("Export Report…"))
        return alert
    }

    func present(in window: NSWindow) {
        let alert = preview()
        alert.beginSheetModal(for: window) { [weak window] response in
            guard response == .alertSecondButtonReturn, let window else { return }
            let panel = NSSavePanel()
            panel.allowedContentTypes = [.plainText]
            panel.nameFieldStringValue = "Open Clipboard Diagnostics.txt"
            panel.beginSheetModal(for: window) { [weak window] response in
                guard response == .OK, let url = panel.url, let window else { return }
                do { try save(to: url) }
                catch { NSAlert(error: error).beginSheetModal(for: window) }
            }
        }
    }

    func save(to url: URL) throws {
        try text.write(to: url, atomically: true, encoding: .utf8)
    }
}
