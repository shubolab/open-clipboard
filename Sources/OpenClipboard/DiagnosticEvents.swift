import Dispatch
import Foundation

/// A process-local record of status transitions. The API deliberately cannot
/// accept clipboard data, arbitrary messages, paths, or application identifiers.
@MainActor
final class DiagnosticEvents {
    enum Field: String {
        case capture = "Capture"
        case interval = "Clipboard Monitoring Interval"
        case access = "Clipboard access"
        case shortcut = "History shortcut"
        case automaticPaste = "Auto-paste"
        case sendKeyEvents = "Send key events"
        case recovery = "Crash recovery"
        case memory = "Memory pressure"
    }

    enum Status: Equatable {
        case capture(Bool)
        case interval(ClipboardPollingInterval)
        case access(MacClipboard.AccessStatus)
        case shortcut(DiagnosticReport.Shortcut)
        case automaticPaste(Bool)
        case sendKeyEvents(Bool)
        case recovery(BackgroundRecovery.State, paused: Bool = false)
        case memory(DispatchSource.MemoryPressureEvent)

        var field: Field {
            switch self {
            case .capture: .capture
            case .interval: .interval
            case .access: .access
            case .shortcut: .shortcut
            case .automaticPaste: .automaticPaste
            case .sendKeyEvents: .sendKeyEvents
            case .recovery: .recovery
            case .memory: .memory
            }
        }

        var title: String {
            switch self {
            case .capture(let enabled): settingsText(enabled ? "Enabled" : "Paused")
            case .interval(let interval): interval.title
            case .access(.systemDefault): settingsText("System Default")
            case .access(.ask): settingsText("Ask")
            case .access(.allowed): settingsText("Allowed")
            case .access(.denied): settingsText("Denied")
            case .shortcut(.registered): settingsText("Registered")
            case .shortcut(.fallback): settingsText("Using fallback")
            case .shortcut(.unavailable): settingsText("Unavailable")
            case .automaticPaste(let enabled): settingsText(enabled ? "Enabled" : "Manual")
            case .sendKeyEvents(let allowed): settingsText(allowed ? "Allowed" : "Denied")
            case .recovery(.enabled, let paused): settingsText(paused ? "Paused" : "Enabled")
            case .recovery(.disabled, _): settingsText("Disabled")
            case .recovery(.requiresApproval, _): settingsText("Requires Approval")
            case .recovery(.unavailable, _): settingsText("Unavailable")
            case .memory(.critical): settingsText("Critical")
            case .memory(.warning): settingsText("Warning")
            case .memory: settingsText("Normal")
            }
        }
    }

    private struct Change {
        let sequence: UInt64
        let time: Date
        let status: Status
    }

    struct Snapshot {
        fileprivate let through: UInt64
        let lines: [String]
    }

    private var last: [Field: Status] = [:]
    private var changes: [Change] = []
    private var sequence: UInt64 = 0

    func observe(_ status: Status) {
        // Initial samples establish a baseline. Only subsequent transitions are events.
        guard last[status.field] != status else { return }
        guard last.updateValue(status, forKey: status.field) != nil else { return }
        if changes.count == 100 { changes.removeFirst() }
        sequence += 1
        changes.append(Change(sequence: sequence, time: .now, status: status))
    }

    func snapshot() -> Snapshot {
        // Format dates and localized values only when someone opens the report.
        let clock = DateFormatter()
        clock.locale = Locale(identifier: "en_US_POSIX")
        clock.dateFormat = "yyyy-MM-dd HH:mm:ss"
        let lines = changes.reversed().map { change in
            let field = settingsText(change.status.field.rawValue)
            return "\(clock.string(from: change.time))   \(field)   \(change.status.title)"
        }
        return Snapshot(through: sequence, lines: lines)
    }

    func clear(_ snapshot: Snapshot) {
        // The confirmation can remain open while more transitions arrive.
        // Sequence numbers survive clock corrections and eviction of old rows.
        changes.removeAll { $0.sequence <= snapshot.through }
    }
}
