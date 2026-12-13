import AppKit

/// The system boundary for returning the keyboard and posting a paste.
@MainActor
protocol PasteEvents {
    var foregroundPID: pid_t? { get }
    var canPost: Bool { get }
    func activate(_ target: NSRunningApplication)
    func waitForActivation() async throws
    func send(_ down: CGEvent, _ up: CGEvent, to pid: pid_t)
}

struct SystemPasteEvents: PasteEvents {
    nonisolated init() {}
    var foregroundPID: pid_t? { NSWorkspace.shared.frontmostApplication?.processIdentifier }
    var canPost: Bool { MacClipboard.canPostEvents }

    func activate(_ target: NSRunningApplication) {
        NSApp.yieldActivation(to: target)
        target.activate()
    }

    func waitForActivation() async throws {
        try await Task.sleep(for: .milliseconds(20))
    }

    func send(_ down: CGEvent, _ up: CGEvent, to pid: pid_t) {
        down.postToPid(pid)
        up.postToPid(pid)
    }
}
