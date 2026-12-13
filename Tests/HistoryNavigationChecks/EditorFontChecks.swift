import AppKit
import Carbon
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkEditorFont() throws {
        let edit = NSMenu()
        HistoryDialogs.installEditorFontMenu(in: edit)
        let menu = edit.item(withTitle: uiText("Font"))!.submenu!
        try expect(menu.items.map(\.keyEquivalent) == ["+", "-"] &&
                   menu.items.allSatisfy { $0.target == nil && $0.keyEquivalentModifierMask == .command },
                   "Font commands follow the focused editor")
        let bigger = menu.items[0]
        let smaller = menu.items[1]
        let limit = 1_048_576
        let text = "ABcd"
        func key(_ value: String, _ code: Int, in window: NSWindow) -> NSEvent {
            NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: .command, timestamp: 0,
                windowNumber: window.windowNumber, context: nil, characters: value,
                charactersIgnoringModifiers: value, isARepeat: false, keyCode: UInt16(code))!
        }
        var writes = 0
        let plain = HistoryDialogs.makeTextDialog(title: "Plain", initial: text,
            source: EditableClipText(payload: nil, maximumBytes: limit), isExistingClip: true,
            maximumBytes: limit) { _, _ in writes += 1 }
        let window = plain.window!
        let editor = window.initialFirstResponder as! NSTextView
        try expect(window.makeFirstResponder(editor) && editor.validateMenuItem(bigger), "Enable the focused editor")
        editor.setSelectedRange(NSRange(location: 1, length: 2))
        try expect(editor.performKeyEquivalent(with: key("+", kVK_ANSI_Equal, in: window))
                   && editor.font?.pointSize == NSFont.systemFontSize + 1, "Command-plus increments the display font")
        for _ in 0..<12 { _ = editor.performKeyEquivalent(with: key("-", kVK_ANSI_Minus, in: window)) }
        try expect(editor.font?.pointSize == 8 && editor.string == text && plain.confirmDiscard?() == false,
                   "Plain text sizing stops at eight points without making the clip dirty")
        window.makeFirstResponder(nil)
        try expect(!editor.validateMenuItem(smaller), "A background editor cannot take the menu command")
        plain.primaryButton.performClick(nil)
        try expect(writes == 0, "Saving a display-only change preserves the original clipboard payload")

        let rich = NSMutableAttributedString(string: text, attributes: [.font: NSFont.systemFont(ofSize: 12)])
        rich.addAttribute(.font, value: NSFont.boldSystemFont(ofSize: 16), range: NSRange(location: 2, length: 2))
        func source(_ representation: ClipboardRepresentation) -> EditableClipText {
            EditableClipText(payload: .init(items: [.init(representations: [representation])]), maximumBytes: limit)
        }
        func sizes(_ contents: NSAttributedString) -> [CGFloat] {
            (0..<contents.length).compactMap { (contents.attribute(.font, at: $0, effectiveRange: nil) as? NSFont)?.pointSize }
        }
        var saved: ClipboardRepresentation?
        let formatted = HistoryDialogs.makeTextDialog(title: "Rich", initial: text,
            source: source(EditableClipText.encode(rich)!), isExistingClip: true, maximumBytes: limit) { _, representation in
                saved = representation
            }
        let view = formatted.window!.initialFirstResponder as! NSTextView
        try expect(formatted.window!.makeFirstResponder(view) && view.isRichText, "Load an editable rich clip")
        view.setSelectedRange(NSRange(location: 1, length: 0))
        try expect(!view.validateMenuItem(bigger), "Rich sizing requires a selection")
        let range = NSRange(location: 1, length: 2)
        view.setSelectedRange(range)
        view.undoManager?.removeAllActions()
        try expect(view.validateMenuItem(bigger) && NSApp.sendAction(bigger.action!, to: view, from: bigger),
                   "The font menu action reaches the rich editor")
        let changed: [CGFloat] = [12, 13, 17, 16]
        try expect(sizes(view.attributedString()) == changed && view.selectedRange() == range,
                   "Resize mixed fonts by one point inside the selection")
        view.undoManager?.undo()
        try expect(sizes(view.attributedString()) == [12, 12, 16, 16] && formatted.confirmDiscard?() == false,
                   "Undo restores all font runs as a single operation")
        view.undoManager?.redo()
        try expect(sizes(view.attributedString()) == changed && formatted.confirmDiscard?() == true,
                   "Redo restores the rich edit")
        formatted.primaryButton.performClick(nil)
        let reopened = saved.flatMap { source($0).formattedText }
        try expect(reopened?.string == text && reopened.map(sizes) == changed, "Save and reopen resized rich text")
        print("PASS editor font shortcuts, focus, undo and rich text save")
    }
}
