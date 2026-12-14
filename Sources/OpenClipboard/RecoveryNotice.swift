import AppKit

struct RecoveryPause: Codable, Equatable {
    enum Reason: String, Codable { case rapid, hourly }
    let reason: Reason
    let memoryPressure: Bool
    let lowDiskBytes: Int64?

    var explanation: String {
        let timing = reason == .rapid
            ? uiText("Crash recovery paused after repeated launches within two minutes.")
            : uiText("Crash recovery paused after repeated launches within an hour.")
        let advice: String
        switch (memoryPressure, lowDiskBytes) {
        case (true, let bytes?):
            advice = uiText("macOS reported memory pressure and only %@ of disk space was available at the pause. Close unused apps and free up disk space before retrying.", Self.size(bytes))
        case (false, let bytes?):
            advice = uiText("Only %@ of disk space was available at the pause. Free up disk space before retrying.", Self.size(bytes))
        case (true, nil):
            advice = uiText("macOS reported memory pressure. Try closing unused apps before retrying.")
        case (false, nil):
            advice = uiText("You can review the diagnostic report in About before retrying.")
        }
        return [timing, advice, uiText("Open Clipboard is still running manually.")].joined(separator: " ")
    }

    private static func size(_ bytes: Int64) -> String {
        ByteCountFormatter.string(fromByteCount: bytes, countStyle: .file)
    }
}

enum RecoveryNotice: Equatable {
    case interrupted
    case paused(RecoveryPause)

    enum Action: Equatable { case enable, settings, dismiss, suppress }

    static func current(state: BackgroundRecovery.State, pause: RecoveryPause?,
                        interrupted: Bool, suppressed: Bool) -> Self? {
        if state == .enabled, let pause { return .paused(pause) }
        guard state == .disabled, interrupted, !suppressed else { return nil }
        return .interrupted
    }

    var menuTitle: String {
        switch self {
        case .interrupted: return uiText("Review Unexpected Quit…")
        case .paused: return uiText("Crash Recovery Paused…")
        }
    }

    @MainActor
    func alert() -> NSAlert {
        let alert = NSAlert()
        switch self {
        case .interrupted:
            alert.messageText = uiText("Open Clipboard may have quit unexpectedly")
            alert.informativeText = uiText("Enable crash recovery to restart automatically after an unexpected quit. This also starts Open Clipboard at login. You can change this in General settings.")
            alert.addButton(withTitle: uiText("Enable Crash Recovery"))
            alert.addButton(withTitle: uiText("Leave Disabled"))
            alert.showsSuppressionButton = true
            alert.suppressionButton?.title = uiText("Don’t suggest this again")
        case .paused(let pause):
            alert.messageText = uiText("Automatic restart is paused")
            alert.informativeText = pause.explanation
            alert.addButton(withTitle: uiText("Open General Settings"))
            alert.addButton(withTitle: uiText("Not Now"))
        }
        // A Return intended to open history must not register a login item.
        alert.buttons[0].keyEquivalent = ""
        alert.buttons[1].keyEquivalent = "\r"
        return alert
    }

    func action(for response: NSApplication.ModalResponse, suppress: Bool) -> Action {
        switch self {
        case .interrupted:
            if response == .alertFirstButtonReturn { return .enable }
            return suppress && response == .alertSecondButtonReturn ? .suppress : .dismiss
        case .paused:
            return response == .alertFirstButtonReturn ? .settings : .dismiss
        }
    }
}
