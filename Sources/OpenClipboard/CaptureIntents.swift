#if OPEN_CLIPBOARD_NATIVE_SHORTCUTS
import AppIntents
import Foundation

struct PauseClipboardCaptureIntent: AppIntent {
    static let title: LocalizedStringResource = "Pause Clipboard Capture"
    static let description: IntentDescription? = IntentDescription("Pause saving newly copied items in Open Clipboard.")
    static let openAppWhenRun = false

    @MainActor
    func perform() async throws -> some IntentResult {
        guard ClipboardCaptureAutomation.setEnabled(false) else { throw ClipboardCaptureIntentError.notReady }
        return .result()
    }
}

struct ResumeClipboardCaptureIntent: AppIntent {
    static let title: LocalizedStringResource = "Resume Clipboard Capture"
    static let description: IntentDescription? = IntentDescription("Resume saving newly copied items in Open Clipboard.")
    static let openAppWhenRun = false

    @MainActor
    func perform() async throws -> some IntentResult {
        guard ClipboardCaptureAutomation.setEnabled(true) else { throw ClipboardCaptureIntentError.notReady }
        return .result()
    }
}

struct OpenClipboardAppShortcuts: AppShortcutsProvider {
    static var appShortcuts: [AppShortcut] {
        AppShortcut(
            intent: PauseClipboardCaptureIntent(),
            phrases: ["Pause clipboard capture in \(.applicationName)"],
            shortTitle: "Pause Capture",
            systemImageName: "pause.circle"
        )
        AppShortcut(
            intent: ResumeClipboardCaptureIntent(),
            phrases: ["Resume clipboard capture in \(.applicationName)"],
            shortTitle: "Resume Capture",
            systemImageName: "play.circle"
        )
    }
}

private enum ClipboardCaptureIntentError: LocalizedError {
    case notReady

    var errorDescription: String? { uiText("Open Clipboard could not set its capture state.") }
}
#endif
