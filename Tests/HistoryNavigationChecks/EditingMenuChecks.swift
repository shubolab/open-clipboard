import AppKit
import Carbon
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkEditingMenus() throws {
        let file = EditingMenus.file()
        let edit = EditingMenus.edit()
        let save = file.items[0]
        try expect(file.items.map(\.keyEquivalent) == ["s", "w"] && save.action == #selector(HistoryWindow.saveSelection(_:))
                   && file.items.allSatisfy { $0.target == nil && $0.keyEquivalentModifierMask == .command },
                   "File menu commands use the active responder")
        let fields = edit.items.filter { !$0.isSeparatorItem && $0.submenu == nil }
        try expect(fields.compactMap { $0.action.map(NSStringFromSelector) } ==
                   ["undo:", "redo:", "cut:", "copy:", "paste:", "pasteAsPlainText:", "delete:", "selectAll:"]
                   && fields.allSatisfy { $0.target == nil }
                   && fields[5].keyEquivalentModifierMask == [.command, .option, .shift], "Native Edit actions")
        let submenus = edit.items.compactMap(\.submenu)
        let find = submenus[0].items
        try expect(submenus.count == 6 && find.map(\.tag) == [1, 12, 2, 3]
                   && find.map(\.keyEquivalent) == ["f", "f", "g", "g"]
                   && find.map(\.keyEquivalentModifierMask) == [.command, [.command, .option], .command, [.command, .shift]]
                   && find.allSatisfy { $0.target == nil && $0.action == #selector(NSTextView.performFindPanelAction(_:)) },
                   "Find, replace and both match directions use NSTextFinder actions")
        var saved: [String] = []
        let dialog = HistoryDialogs.makeTextDialog(title: "Fixture", initial: "",
            source: EditableClipText(payload: nil, maximumBytes: 1024), isExistingClip: false,
            maximumBytes: 1024) { text, _ in saved.append(text) }
        let window = dialog.window!
        let view = window.initialFirstResponder as! NSTextView
        try expect(window.makeFirstResponder(view) && view.usesFindBar && view.isIncrementalSearchingEnabled
                   && view.validateMenuItem(save), "The active clip editor supports find and save")
        try expect(NSApp.sendAction(save.action!, to: view, from: save) && saved.isEmpty
                   && window.firstResponder === view, "An empty clip fails validation without losing editing focus")
        view.string = "Edited"
        window.makeFirstResponder(nil)
        try expect(!view.validateMenuItem(save) && NSApp.sendAction(save.action!, to: view, from: save)
                   && saved.isEmpty, "An unfocused editor ignores a late Save")
        func key(_ code: Int, _ value: String, _ flags: NSEvent.ModifierFlags, _ window: NSWindow) -> NSEvent {
            NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: flags, timestamp: 0,
                windowNumber: window.windowNumber, context: nil, characters: value,
                charactersIgnoringModifiers: value, isARepeat: false, keyCode: UInt16(code))!
        }
        try expect(window.makeFirstResponder(view) && view.performKeyEquivalent(with: key(kVK_ANSI_S, "s", .command, window))
                   && saved == ["Edited"], "Command-S saves a corrected clip exactly once")

        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let ids = try store.recordBatch(["First", "Second", "file:///tmp/fixture"].map { value in
            let file = value.hasPrefix("file:")
            let type = file ? "public.file-url" : "public.utf8-plain-text"
            return ClipDraft(kind: file ? .file : .text, title: value, text: value, payload: .init(items: [
                .init(representations: [.init(type: type, data: Data(value.utf8))])
            ]))
        })
        let rows = try ids.compactMap { try store.entry(for: $0) }
        let history = HistoryWindow()
        let panel = history.window!
        var exports: [[Int64]] = []
        history.onFilter = { filter, _, _, _ in filter == .all ? Array(rows.prefix(2)) : [rows[2]] }
        history.onAction = { action, entries in
            if case .saveFile = action { exports.append(entries.map(\.id)) }
        }
        history.navigate(.all)
        let export = key(kVK_ANSI_S, "s", .command, panel)
        try expect(([save] + find + [fields[3], fields[6], fields[7]]).allSatisfy { !history.validateMenuItem($0) },
                   "The background history panel cannot intercept editing commands")
        history.saveSelection(nil)
        try expect(exports.isEmpty && history.handleKey(export) == nil && exports == [[ids[0]]],
                   "Export only the current clip when the history panel handles Command-S")
        _ = history.handleKey(key(kVK_DownArrow, "\u{f701}", .shift, panel))
        try expect(history.selectedEntries().count == 2 && history.handleKey(export) == nil && exports.count == 1,
                   "Do not export an arbitrary member of a selection")
        history.navigate(.pinned)
        try expect(history.selectedEntries().first?.kind == .file && history.handleKey(export) == nil && exports.count == 1,
                   "Do not save an existing file again")
        print("PASS native editing menus, find bar, save validation and selection isolation")
    }
}
