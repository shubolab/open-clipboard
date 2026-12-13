import AppKit

enum ClipboardCaptureAutomation {
    @MainActor
    static func setEnabled(_ enabled: Bool) -> Bool {
        guard let delegate = NSApplication.shared.delegate as? AppDelegate else { return false }
        delegate.setCaptureEnabled(enabled)
        return true
    }

    static func registerAppShortcuts() {
        #if OPEN_CLIPBOARD_NATIVE_SHORTCUTS
        OpenClipboardAppShortcuts.updateAppShortcutParameters()
        #endif
    }
}

@objc(OCSetClipboardCaptureCommand)
final class ClipboardCaptureScriptCommand: NSScriptCommand {
    override func performDefaultImplementation() -> Any? {
        let enabled: Bool
        switch commandDescription.appleEventCode {
        case 0x70617573: enabled = false // paus
        case 0x72736d65: enabled = true // rsme
        default:
            scriptErrorNumber = -1708 // errAEEventNotHandled
            return nil
        }

        let applied = MainActor.assumeIsolated { ClipboardCaptureAutomation.setEnabled(enabled) }
        if !applied {
            scriptErrorNumber = -2700
            scriptErrorString = "Open Clipboard could not set its capture state."
        }
        return nil
    }
}
