import AppKit
import Carbon
import ClipboardCore

/// Scroll commands preserve selection. Steps and Select All change it.
enum HistoryResultNavigation {
    case step(offset: Int, byRow: Bool, extending: Bool)
    case boundary(fromEnd: Bool)
    case page(forward: Bool)
    case selectAll

    static func scrollKey(_ code: UInt16) -> Self? {
        switch Int(code) {
        case kVK_Home: return .boundary(fromEnd: false)
        case kVK_End: return .boundary(fromEnd: true)
        case kVK_PageUp: return .page(forward: false)
        case kVK_PageDown: return .page(forward: true)
        default: return nil
        }
    }
}

enum HistoryItemCommand: String, CaseIterable {
    case editTitle = "t", editText = "e", open = "o"

    var title: String {
        switch self {
        case .editTitle: return uiText("Edit Title")
        case .editText: return uiText("Edit Text")
        case .open: return uiText("Open")
        }
    }

    func action(for kind: ClipKind) -> ClipAction? {
        switch self {
        case .editTitle: return .rename
        case .editText: return kind == .image ? .editImage : kind.canEditText ? .edit : nil
        case .open: return kind == .file || kind == .link ? .open : nil
        }
    }
}

enum HistoryNavigation: Equatable {
    case top, bottom, first, last, statusBar, panel(PanelShortcutAction), item(HistoryItemCommand)

    var title: String {
        switch self {
        case .top: return uiText("Scroll to Top")
        case .bottom: return uiText("Scroll to Bottom")
        case .first: return uiText("Select First Collection")
        case .last: return uiText("Select Last Collection")
        case .statusBar: return uiText("Show Status Bar")
        case .item(let command): return command.title
        case .panel(.jumpToCollection): return uiText("Quick Select Collection…")
        case .panel(let action): return action.title
        }
    }

    static func arrow(_ key: UInt16) -> Self? {
        switch Int(key) {
        case kVK_UpArrow: return .top
        case kVK_DownArrow: return .bottom
        case kVK_LeftArrow: return .first
        case kVK_RightArrow: return .last
        default: return nil
        }
    }
}

/// A nil target lets AppKit send menu actions through the focused window's
/// responder chain. Settings, previews and other windows cannot switch lists.
@MainActor
final class HistoryNavigationItem: NSMenuItem {
    let command: HistoryNavigation

    init(_ command: HistoryNavigation) {
        self.command = command
        super.init(title: command.title, action: #selector(HistoryWindow.navigateFromMenu(_:)), keyEquivalent: "")
        allowsAutomaticKeyEquivalentLocalization = false
        allowsAutomaticKeyEquivalentMirroring = false
        switch command {
        case .top: keyEquivalent = "\u{f700}"
        case .bottom: keyEquivalent = "\u{f701}"
        case .first: keyEquivalent = "\u{f702}"
        case .last: keyEquivalent = "\u{f703}"
        case .statusBar: keyEquivalent = "/"
        case .item(let item): keyEquivalent = item.rawValue
        case .panel: break
        }
    }

    required init(coder: NSCoder) { fatalError("init(coder:) has not been implemented") }

    func update(shortcuts: [PanelShortcutAction: ClipboardShortcut]) {
        guard case .panel(let action) = command else { return }
        title = command.title
        keyEquivalent = ""
        guard let shortcut = shortcuts[action] else { return }
        let modifiers = NSEvent.ModifierFlags(rawValue: shortcut.modifiers)
        let label = KeyboardLayout.current?.displayLabel(for: shortcut.keyCode, includesCommand: modifiers.contains(.command))
        if let key = label?.lowercased(), key.utf16.count == 1, !shortcut.isFunctionKey {
            keyEquivalent = key
            keyEquivalentModifierMask = modifiers
        } else {
            title = "\(command.title)  (\(shortcut.displayLabel))"
        }
    }

    static func install(in main: NSMenu) -> [HistoryNavigationItem] {
        var items: [HistoryNavigationItem] = []
        func addMenu(_ title: String, commands: [HistoryNavigation?]) {
            let menu = NSMenu(title: title)
            let parent = main.addItem(withTitle: title, action: nil, keyEquivalent: "")
            parent.submenu = menu
            for command in commands {
                guard let command else { menu.addItem(.separator()); continue }
                let item = HistoryNavigationItem(command)
                menu.addItem(item)
                items.append(item)
            }
        }
        addMenu(uiText("View"), commands: [.panel(.resetHistory), nil, .statusBar])
        addMenu(uiText("Item"), commands: HistoryItemCommand.allCases.map { .item($0) })
        addMenu(uiText("List"), commands: [.top, .bottom, nil, .first, .last, nil,
                                           .panel(.previousCollection), .panel(.nextCollection), .panel(.jumpToCollection)])
        return items
    }
}
