import AppKit
import Carbon
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkDvorakPreferences() throws {
        let domain = "dev.openclipboard.dvorak.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: domain)!
        defer { defaults.removePersistentDomain(forName: domain) }
        let prefs = AppPreferences(defaults: defaults)
        let button = NSButton(checkboxWithTitle: "", target: nil, action: nil)
        var changes = 0
        prefs.onChange = { changes += 1 }
        try expect(!prefs.useDvorakKeyboardLayout, "Automatic paste follows the input source by default")

        var prompts = 0
        var promptWasReady = false
        func select(_ state: NSControl.StateValue, commandV: UInt16?, accept: Bool = false) {
            button.state = state
            PreferencesWindowController.applyDvorakSelection(button, preferences: prefs, commandV: commandV) { alert in
                prompts += 1
                promptWasReady = button.state == .off && !prefs.useDvorakKeyboardLayout
                    && alert.informativeText.contains("⌘.") && alert.buttons.count == 2
                    && alert.buttons.last?.keyEquivalent == "\u{1b}"
                return accept ? .alertFirstButtonReturn : .alertSecondButtonReturn
            }
        }
        select(.on, commandV: UInt16(kVK_ANSI_V))
        try expect(prompts == 1 && promptWasReady && button.state == .off && changes == 0,
                   "A non-Dvorak layout warns before changing the preference and cancellation leaves it off")
        select(.on, commandV: nil, accept: true)
        try expect(prompts == 2 && promptWasReady && button.state == .on && changes == 1
                   && AppPreferences(defaults: defaults).useDvorakKeyboardLayout,
                   "An unidentified layout requires confirmation before saving the override")
        select(.off, commandV: nil)
        try expect(!prefs.useDvorakKeyboardLayout && changes == 2 && prompts == 2, "Disabling always works")
        select(.on, commandV: UInt16(kVK_ANSI_Period))
        try expect(prefs.useDvorakKeyboardLayout && changes == 3 && prompts == 2,
                   "A Dvorak Command-V mapping needs no warning")
        let board = NSPasteboard.withUniqueName()
        defer { board.releaseGlobally() }
        let clipboard = MacClipboard(pasteboard: board) { _, _, _ in }
        try expect(clipboard.pasteKeyCode == KeyboardLayout.current?.commandVKeyCode, "Follow the current layout")
        clipboard.useDvorakKeyboardLayout = prefs.useDvorakKeyboardLayout
        try expect(clipboard.pasteKeyCode == UInt16(kVK_ANSI_Period), "The override is used by paste delivery")
        clipboard.useDvorakKeyboardLayout = false
        try expect(clipboard.pasteKeyCode == KeyboardLayout.current?.commandVKeyCode, "Return to the current layout")
        print("PASS Dvorak paste override, confirmation, cancellation and automatic keyboard layout defaults")
    }
}
