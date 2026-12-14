import AppKit
import Carbon
@testable import OpenClipboard

extension HistoryNavigationChecks {
    @MainActor
    private final class TestKeys: HotKeyRegistering {
        var occupied: Set<ClipboardShortcut> = []
        var invalid: Set<ClipboardShortcut> = []
        var bindings: [ClipboardShortcut: () -> Void] = [:]
        var attempts: [ClipboardShortcut] = []
        var released: [ClipboardShortcut] = []
        var order: [ClipboardShortcut] = []

        func register(_ shortcut: ClipboardShortcut, handler: @escaping () -> Void) throws {
            attempts.append(shortcut)
            if invalid.contains(shortcut) { throw HotKey.RegistrationError.invalidShortcut }
            guard !occupied.contains(shortcut), bindings[shortcut] == nil else { throw HotKey.RegistrationError.conflict }
            bindings[shortcut] = handler
            order.append(shortcut)
        }
        func unregister(_ shortcut: ClipboardShortcut) {
            bindings[shortcut] = nil
            order.append(shortcut)
            released.append(shortcut)
        }
        func removeAll() {
            for shortcut in Array(bindings.keys) { unregister(shortcut) }
        }
    }

    static func checkGlobalShortcutRecovery() throws {
        try checkCandidateConflicts()
        try checkStandardMenuConflicts()
        try checkPasteFormatHint()
        let history = ClipboardShortcut.panelDefault
        let candidates = ClipboardShortcut.panelFallbacks
        let assigned = candidates[0], local = candidates[1], fallback = candidates[2]
        let pause = ClipboardShortcut(keyCode: UInt16(kVK_ANSI_P), modifiers: NSEvent.ModifierFlags.control.rawValue)
        let clear = ClipboardShortcut(keyCode: UInt16(kVK_ANSI_D), modifiers: NSEvent.ModifierFlags.command.rawValue)
        var calls = [String]()
        let keys = TestKeys()
        var state = GlobalShortcutBindings(history: (history, { calls.append("history") }), other: [
            (assigned, { calls.append("quick") }), (pause, { calls.append("pause") }), (clear, { calls.append("clear") })
        ], reserved: [local])
        keys.occupied = [pause, clear, history]
        try expect(state.registerMissing(using: keys) && state.activeHistory == fallback && state.needsRecovery
                   && state.unavailable == [pause, clear] && keys.attempts == [history, fallback, assigned, pause, clear],
                   "History must not take a shortcut assigned to a local or global command")
        keys.bindings[fallback]?()
        keys.bindings[assigned]?()
        keys.attempts.removeAll()
        try expect(!state.registerMissing(using: keys) && keys.attempts == [history, pause, clear] && keys.released.isEmpty,
                   "Do not reregister working commands or release the fallback while the preferred shortcut is occupied")
        keys.occupied.remove(pause)
        try expect(state.registerMissing(using: keys) && state.unavailable == [clear] && state.activeHistory == fallback,
                   "Restore a secondary shortcut even while history is still using its fallback")
        keys.bindings[pause]?()
        keys.occupied.remove(history)
        keys.attempts.removeAll()
        try expect(state.registerMissing(using: keys) && state.needsRecovery && state.activeHistory == history
                   && keys.order.suffix(2) == [history, fallback] && keys.released == [fallback]
                   && keys.attempts == [history, clear], "Acquire preferred key before dropping fallback and keep retrying other failures")
        keys.bindings[history]?()
        keys.occupied.removeAll()
        keys.attempts.removeAll()
        try expect(state.registerMissing(using: keys) && !state.needsRecovery && state.unavailable.isEmpty
                   && keys.attempts == [clear], "The last missing shortcut recovers independently of the history shortcut")
        keys.bindings[clear]?()
        keys.attempts.removeAll()
        try expect(!state.registerMissing(using: keys) && keys.attempts.isEmpty
                   && calls == ["history", "quick", "pause", "history", "clear"],
                   "Recovered shortcuts keep their own handlers without duplicate dispatch")

        let secondary = TestKeys()
        secondary.occupied = [pause]
        var solo = GlobalShortcutBindings(history: (history, {}), other: [(pause, {})], reserved: [])
        solo.registerMissing(using: secondary)
        try expect(solo.needsRecovery && solo.activeHistory == history && solo.unavailable == [pause],
                   "A secondary-only conflict must enable recovery")
        secondary.occupied.removeAll()
        try expect(solo.registerMissing(using: secondary) && !solo.needsRecovery && secondary.released.isEmpty,
                   "Resolve a secondary-only conflict without interrupting history")

        let occupied = TestKeys()
        occupied.occupied = Set([history] + candidates)
        var blocked = GlobalShortcutBindings(history: (history, {}), other: [], reserved: [])
        blocked.registerMissing(using: occupied)
        try expect(blocked.needsRecovery && blocked.unavailable == [history] && blocked.activeHistory == nil,
                   "Report history when every alternative is also taken")
        occupied.occupied.remove(local)
        try expect(blocked.registerMissing(using: occupied) && blocked.activeHistory == local && blocked.needsRecovery,
                   "Reclaim a newly freed fallback without changing the saved preference")
        let invalid = TestKeys()
        invalid.invalid = [history]
        var malformed = GlobalShortcutBindings(history: (history, {}), other: [(pause, {})], reserved: [])
        malformed.registerMissing(using: invalid)
        try expect(malformed.activeHistory == nil && invalid.attempts == [history, pause],
                   "An invalid shortcut must not take a fallback or block an unrelated command")
        print("PASS independent global shortcut recovery, fallback ownership and handler routing")
        try checkSuspendedGlobalShortcuts()
    }

    private static func checkStandardMenuConflicts() throws {
        func chord(_ code: Int, _ flags: NSEvent.ModifierFlags = .command) -> ClipboardShortcut {
            ClipboardShortcut(keyCode: UInt16(code), modifiers: flags.rawValue)
        }
        for key in ["C", "V", "X", "A", "Z", "F", "G", "S", "O", "N", "W", "Q", "M", "H", ","] {
            try expect(chord(kVK_ANSI_J).conflictsWithStandardMenu(commandKey: key),
                       "Protect the translated menu command \(key), regardless of its physical key")
        }
        let modified: [(Int, String, NSEvent.ModifierFlags)] = [
            (kVK_ANSI_V, "V", [.command, .option, .shift]),
            (kVK_ANSI_Z, "Z", [.command, .shift]), (kVK_ANSI_G, "G", [.command, .shift]),
            (kVK_ANSI_F, "F", [.command, .option]), (kVK_ANSI_H, "H", [.command, .option])
        ]
        for (code, label, flags) in modified {
            try expect(chord(kVK_ANSI_J, flags.union(.capsLock)).conflictsWithStandardMenu(commandKey: label)
                       && chord(code, flags).conflictsWithStandardMenu(commandKey: nil)
                       && !chord(code, flags).conflictsWithStandardMenu(commandKey: "J")
                       && !chord(code, flags.union(.control)).conflictsWithStandardMenu(commandKey: label),
                       "Protect only the exact translated modifiers for \(label), falling back to ANSI without a layout")
        }
        try expect(!chord(kVK_ANSI_V, [.command, .option]).conflictsWithStandardMenu(commandKey: "V")
                   && !chord(kVK_ANSI_F, [.command, .shift]).conflictsWithStandardMenu(commandKey: "F")
                   && !chord(kVK_ANSI_G, [.command, .option]).conflictsWithStandardMenu(commandKey: "G")
                   && !chord(kVK_ANSI_1, [.command, .shift]).conflictsWithStandardMenu(commandKey: "Z")
                   && !chord(kVK_ANSI_Keypad1, [.command, .option]).conflictsWithStandardMenu(commandKey: "F"),
                   "Keep quick paste, other modifier combinations and both sets of candidate keys available")
        let paste = chord(kVK_ANSI_Period), copy = chord(kVK_ANSI_C)
        try expect(chord(kVK_ANSI_C, [.command, .capsLock]).conflictsWithStandardMenu(commandKey: "C")
                   && chord(kVK_ANSI_Period, [.command, .function]).conflictsWithStandardMenu(commandKey: "V")
                   && chord(kVK_ANSI_W, [.command, .numericPad]).conflictsWithStandardMenu(commandKey: nil)
                   && !chord(kVK_ANSI_V, [.command, .shift, .capsLock]).conflictsWithStandardMenu(commandKey: "V"),
                   "Ignore incidental flags on old bindings while retaining actual registration modifiers")
        try expect(paste.conflictsWithStandardMenu(commandKey: "V")
                   && !chord(kVK_ANSI_V).conflictsWithStandardMenu(commandKey: "K")
                   && copy.conflictsWithStandardMenu(commandKey: nil),
                   "Dvorak Command-V belongs to the period key, with ANSI positions only as a fallback")
        if let key = KeyboardLayout.current?.commandVKeyCode {
            try expect(chord(Int(key)).isStandardMenuShortcut, "Protect the layout's actual Paste key")
        }
        let digit = chord(kVK_ANSI_1), allowed = chord(kVK_ANSI_C, [.command, .option])
        let oldDigit = chord(kVK_ANSI_1, [.command, .capsLock, .function])
        let oldFallback = ClipboardShortcut.panelFallbacks[0]
        let markedFallback = ClipboardShortcut(keyCode: oldFallback.keyCode,
                                               modifiers: oldFallback.modifiers | NSEvent.ModifierFlags.numericPad.rawValue)
        try expect(Set([oldDigit, digit, chord(kVK_ANSI_1, [.command, .shift]), chord(kVK_ANSI_Keypad1)]).count == 3,
                   "Ignore incidental flags for shortcut identity while retaining modifiers and physical key codes")
        let reservedKeys = TestKeys()
        reservedKeys.occupied = [ClipboardShortcut.panelDefault]
        var legacy = GlobalShortcutBindings(history: (.panelDefault, {}), other: [], reserved: [markedFallback])
        legacy.registerMissing(using: reservedKeys)
        try expect(legacy.activeHistory == ClipboardShortcut.panelFallbacks[1] &&
                   !reservedKeys.attempts.contains(oldFallback), "Skip a fallback reserved with incidental flags")
        print("PASS shortcut equality, physical keypad distinction and legacy fallback reservations")
        try expect(!digit.conflictsWithStandardMenu(commandKey: "1")
                   && !chord(kVK_ANSI_J).conflictsWithStandardMenu(commandKey: "J")
                   && !chord(kVK_ANSI_R).conflictsWithStandardMenu(commandKey: "R")
                   && !chord(kVK_ANSI_C, .control).conflictsWithStandardMenu(commandKey: "C")
                   && !allowed.conflictsWithStandardMenu(commandKey: "C")
                   && ([ClipboardShortcut.panelDefault] + ClipboardShortcut.panelFallbacks).allSatisfy {
                       !$0.conflictsWithStandardMenu(commandKey: "V")
                   }, "Keep candidate digits, panel commands and other modifiers available")

        let keys = TestKeys()
        keys.occupied = [allowed]
        var bindings = GlobalShortcutBindings(history: (paste, {}), other: [(copy, {}), (digit, {}), (allowed, {})],
                                              reserved: [], candidateConflicts: [digit], menuConflicts: [paste, copy])
        bindings.registerMissing(using: keys)
        try expect(bindings.suspended == [paste, copy, digit] && bindings.activeHistory == .panelDefault
                   && keys.attempts == [.panelDefault, allowed] && bindings.unavailable == [allowed],
                   "Keep old menu and digit conflicts out of registration and offer a working history fallback")
        keys.occupied.removeAll()
        keys.attempts.removeAll()
        try expect(bindings.registerMissing(using: keys) && keys.attempts == [allowed] && !bindings.needsRecovery,
                   "Retry only a temporary external conflict while standard commands remain protected")
        print("PASS standard menu protection by keyboard layout, modifiers, suspended bindings and fallback")
    }

    private static func checkCandidateConflicts() throws {
        let domain = "dev.openclipboard.candidates.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: domain)!
        defer { defaults.removePersistentDomain(forName: domain) }
        let prefs = AppPreferences(defaults: defaults)
        for (key, _) in ClipboardShortcut.candidateDigits {
            let command = ClipboardShortcut(keyCode: key, modifiers: NSEvent.ModifierFlags.command.rawValue)
            let optionCommand = ClipboardShortcut(keyCode: key, modifiers: NSEvent.ModifierFlags([.command, .option]).rawValue)
            let extra = ClipboardShortcut(keyCode: key, modifiers: NSEvent.ModifierFlags([.command, .option, .control]).rawValue)
            try expect(prefs.conflictsWithCandidatePaste(command) && prefs.conflictsWithCandidatePaste(optionCommand)
                       && !prefs.conflictsWithCandidatePaste(extra), "Protect both digit rows and the format override only")
        }
        let keypad = ClipboardShortcut(keyCode: UInt16(kVK_ANSI_Keypad0),
                                       modifiers: NSEvent.ModifierFlags([.control, .shift, .numericPad]).rawValue)
        prefs.candidatePasteModifier = .control
        prefs.temporaryPlainTextModifier = .shift
        try expect(prefs.conflictsWithCandidatePaste(keypad), "Ignore incidental numeric pad flags")
        prefs.temporaryPlainTextModifier = .off
        try expect(!prefs.conflictsWithCandidatePaste(keypad) && !prefs.conflictsWithCandidatePaste(.panelDefault),
                   "Switching off format selection frees the chord")
        prefs.temporaryPlainTextModifier = .control
        try expect(!prefs.conflictsWithCandidatePaste(keypad), "Identical modifiers do not reserve extra chords")
        prefs.candidatePasteModifier = .shift
        try expect(prefs.conflictsWithCandidatePaste(keypad), "Changing only the base modifier must recompute conflicts")
        print("PASS numeric selection conflicts, modifier switches, keypad flags and unrelated shortcuts")
    }

    private static func checkPasteFormatHint() throws {
        let domain = "dev.openclipboard.paste-format.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: domain)!
        defer { defaults.removePersistentDomain(forName: domain) }
        let settings = PreferencesWindowController(preferences: AppPreferences(defaults: defaults))
        guard let tabs = settings.window?.contentViewController as? NSTabViewController,
              let pane = tabs.tabViewItems.first(where: { $0.label == settingsText("Shortcuts") })?.viewController?.view
        else { throw Failure(message: "Missing shortcuts pane") }
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        guard let advanced = tabs.tabViewItems.first(where: { $0.label == settingsText("Advanced") })?.viewController?.view
        else { throw Failure(message: "Missing Advanced settings") }
        let controls = descendants(pane) + descendants(advanced)
        guard let general = tabs.tabViewItems.first(where: { $0.label == settingsText("General") })?.viewController?.view,
              let quit = descendants(general).compactMap({ $0 as? NSButton }).first(where: { $0.title == uiText("Quit Open Clipboard") })
        else { throw Failure(message: "Missing Quit button in General") }
        var quitRequests = 0
        settings.onQuit = { quitRequests += 1 }
        _ = quit.sendAction(quit.action, to: quit.target)
        try expect(quitRequests == 1, "The menu bar app can be quit directly from Settings")
        print("PASS the General pane forwards a single Quit request")
        let popups = controls.compactMap { $0 as? NSPopUpButton }
        let initial = settingsText("Hold %@ to paste as plain text.", TemporaryPlainTextModifier.option.title)
        guard let candidates = popups.first(where: { $0.itemTitles == CandidatePasteModifier.allCases.map(\.title) }),
              let format = popups.first(where: { $0.itemTitles == TextPasteFormat.allCases.map(\.title) }),
              let modifier = popups.first(where: { $0.itemTitles == TemporaryPlainTextModifier.allCases.map(\.title) }),
              let hint = controls.compactMap({ $0 as? NSTextField }).first(where: { $0.stringValue == initial }),
              !hint.isHidden else { throw Failure(message: "Missing paste format controls or default Option hint") }
        func choose(_ popup: NSPopUpButton, _ title: String) {
            popup.selectItem(withTitle: title)
            _ = popup.sendAction(popup.action, to: popup.target)
        }
        choose(format, TextPasteFormat.plainText.title)
        let original = settingsText("Hold %@ to paste with the original formatting.", TemporaryPlainTextModifier.option.title)
        try expect(hint.stringValue == original, "Changing the default reverses the temporary format")
        choose(candidates, CandidatePasteModifier.option.title)
        try expect(hint.stringValue == settingsText("%@ Number shortcuts share this key and always use this format.", original),
                   "Number shortcuts use the alternate format when the two modifiers coincide")
        choose(modifier, TemporaryPlainTextModifier.off.title)
        try expect(hint.isHidden && hint.stringValue.isEmpty, "Turning off format switching clears the hint")
        choose(modifier, TemporaryPlainTextModifier.shift.title)
        try expect(!hint.isHidden && hint.stringValue == settingsText("Hold %@ to paste with the original formatting.",
                                                                      TemporaryPlainTextModifier.shift.title),
                   "A different modifier restores the hint without the shared-key note")
        print("PASS live format hint for default, shared, disabled and reassigned modifiers")
    }

    private static func checkSuspendedGlobalShortcuts() throws {
        let command = NSEvent.ModifierFlags.command.rawValue
        let history = ClipboardShortcut(keyCode: UInt16(kVK_ANSI_1), modifiers: command)
        let clear = ClipboardShortcut(keyCode: UInt16(kVK_ANSI_Keypad0), modifiers: command)
        let quick = ClipboardShortcut(keyCode: UInt16(kVK_ANSI_2), modifiers: command)
        let pause = ClipboardShortcut(keyCode: UInt16(kVK_ANSI_P), modifiers: command)
        let conflicts: Set<ClipboardShortcut> = [quick, history, clear]
        var calls: [String] = []
        let show: GlobalShortcutBindings.Binding = (history, { calls.append("history") })
        let others: [GlobalShortcutBindings.Binding] = [
            (clear, { calls.append("clear") }), (pause, { calls.append("pause") }), (quick, { calls.append("quick") })
        ]
        let keys = TestKeys()
        keys.occupied = [pause]
        var state = GlobalShortcutBindings(history: show, other: others, reserved: [], candidateConflicts: conflicts)
        state.registerMissing(using: keys)
        try expect(state.suspended == [history, clear, quick] && state.unavailable == [pause] && state.needsRecovery
                   && state.activeHistory == .panelDefault && keys.attempts == [.panelDefault, pause],
                   "Suspend candidate digits in preference order and try the default history shortcut first")
        keys.bindings[.panelDefault]?()
        keys.occupied.removeAll()
        keys.attempts.removeAll()
        try expect(state.registerMissing(using: keys) && keys.attempts == [pause] && keys.released.isEmpty
                   && !state.needsRecovery && state.unavailable.isEmpty && state.suspended == [history, clear, quick],
                   "A recovering system shortcut leaves candidate digits and the active history fallback alone")
        keys.attempts.removeAll()
        try expect(!state.registerMissing(using: keys) && keys.attempts.isEmpty && calls == ["history"],
                   "Suspended commands cannot retry or steal the picker shortcuts")

        // Changing the picker modifier frees all three saved digit shortcuts.
        keys.removeAll()
        state = GlobalShortcutBindings(history: show, other: others, reserved: [])
        state.registerMissing(using: keys)
        for key in [history, clear, pause, quick] { keys.bindings[key]?() }
        try expect(state.suspended.isEmpty && state.activeHistory == history && !state.needsRecovery
                   && calls == ["history", "history", "clear", "pause", "quick"],
                   "Rebuilding after a preference change must restore every original handler")

        let busy = TestKeys()
        let alternatives = ClipboardShortcut.panelFallbacks
        busy.occupied = Set(alternatives)
        var blocked = GlobalShortcutBindings(history: show, other: [(.panelDefault, {})],
                                             reserved: [alternatives[0]], candidateConflicts: conflicts)
        blocked.registerMissing(using: busy)
        try expect(blocked.suspended == [history] && blocked.activeHistory == nil && blocked.needsRecovery
                   && blocked.unavailable.isEmpty && busy.attempts == Array(alternatives.dropFirst()) + [.panelDefault],
                   "Skip local and global assignments and retry system conflicts without reporting suspended keys twice")
        busy.occupied.removeAll()
        busy.attempts.removeAll()
        try expect(blocked.registerMissing(using: busy) && blocked.activeHistory == alternatives[1]
                   && busy.attempts == [alternatives[1]] && !blocked.needsRecovery,
                   "Recover only the first available alternative without reclaiming the preferred digit")

        let none = TestKeys()
        var reserved = GlobalShortcutBindings(history: show, other: [], reserved: Set(alternatives + [.panelDefault]),
                                              candidateConflicts: conflicts)
        try expect(!reserved.registerMissing(using: none) && none.attempts.isEmpty && !reserved.needsRecovery,
                   "When every alternative is locally reserved only a preference change can help")
        var secondary = GlobalShortcutBindings(history: (.panelDefault, {}), other: others,
                                               reserved: [], candidateConflicts: conflicts)
        secondary.registerMissing(using: none)
        try expect(secondary.activeHistory == .panelDefault && secondary.suspended == [clear, quick]
                   && !secondary.needsRecovery && none.attempts == [.panelDefault, pause],
                   "Suspending only secondary shortcuts must keep the preferred history key without recovery")
        print("PASS candidate digits suspend conflicting global shortcuts and retain independent fallback recovery")
    }
}
