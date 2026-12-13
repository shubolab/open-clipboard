import AppKit

/// The main menu and accessory editors share the same responder actions.
/// No command here retains a particular history window or text field.
@MainActor
enum EditingMenus {
    static func file() -> NSMenu {
        let menu = NSMenu(title: uiText("File"))
        menu.addItem(withTitle: settingsText("Save"), action: #selector(HistoryWindow.saveSelection(_:)), keyEquivalent: "s")
        menu.addItem(withTitle: uiText("Close"), action: #selector(NSWindow.performClose(_:)), keyEquivalent: "w")
        return menu
    }

    static func edit() -> NSMenu {
        let menu = NSMenu(title: uiText("Edit"))
        func command(_ title: String, _ action: String, _ key: String = "",
                     _ flags: NSEvent.ModifierFlags = .command) {
            let item = menu.addItem(withTitle: uiText(title), action: Selector(action), keyEquivalent: key)
            if !key.isEmpty { item.keyEquivalentModifierMask = flags }
        }
        command("Undo", "undo:", "z")
        command("Redo", "redo:", "z", [.command, .shift])
        menu.addItem(.separator())
        command("Cut", "cut:", "x")
        command("Copy", "copy:", "c")
        command("Paste", "paste:", "v")
        command("Paste and Match Style", "pasteAsPlainText:", "v", [.command, .option, .shift])
        command("Delete", "delete:")
        command("Select All", "selectAll:", "a")
        menu.addItem(.separator())

        func submenu(_ title: String, _ commands: [(String, String)?] = []) -> NSMenu {
            let child = NSMenu(title: uiText(title))
            for entry in commands {
                guard let (label, action) = entry else { child.addItem(.separator()); continue }
                child.addItem(withTitle: uiText(label), action: Selector(action), keyEquivalent: "")
            }
            menu.addItem(withTitle: child.title, action: nil, keyEquivalent: "").submenu = child
            return child
        }
        let find = submenu("Find")
        func search(_ title: String, _ action: NSTextFinder.Action, _ key: String,
                    _ flags: NSEvent.ModifierFlags = .command) {
            let item = find.addItem(withTitle: uiText(title), action: #selector(NSTextView.performFindPanelAction(_:)),
                                    keyEquivalent: key)
            item.tag = Int(action.rawValue)
            item.keyEquivalentModifierMask = flags
        }
        search("Find…", .showFindInterface, "f")
        search("Find and Replace…", .showReplaceInterface, "f", [.command, .option])
        search("Find Next", .nextMatch, "g")
        search("Find Previous", .previousMatch, "g", [.command, .shift])
        _ = submenu("Spelling and Grammar", [
            ("Show Spelling and Grammar", "showGuessPanel:"), ("Check Document Now", "checkSpelling:"), nil,
            ("Check Spelling While Typing", "toggleContinuousSpellChecking:"),
            ("Check Grammar With Spelling", "toggleGrammarChecking:"),
            ("Correct Spelling Automatically", "toggleAutomaticSpellingCorrection:")
        ])
        _ = submenu("Substitutions", [
            ("Show Substitutions", "orderFrontSubstitutionsPanel:"), nil,
            ("Smart Copy/Paste", "toggleSmartInsertDelete:"),
            ("Smart Quotes", "toggleAutomaticQuoteSubstitution:"),
            ("Smart Dashes", "toggleAutomaticDashSubstitution:"),
            ("Smart Links", "toggleAutomaticLinkDetection:"),
            ("Data Detectors", "toggleAutomaticDataDetection:"),
            ("Text Replacement", "toggleAutomaticTextReplacement:")
        ])
        _ = submenu("Transformations", [
            ("Make Upper Case", "uppercaseWord:"), ("Make Lower Case", "lowercaseWord:"), ("Capitalize", "capitalizeWord:")
        ])
        _ = submenu("Speech", [("Start Speaking", "startSpeaking:"), ("Stop Speaking", "stopSpeaking:")])
        HistoryDialogs.installEditorFontMenu(in: menu)
        return menu
    }
}
