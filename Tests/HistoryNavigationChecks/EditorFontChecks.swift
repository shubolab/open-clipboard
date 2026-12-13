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
        guard let scroll = editor.enclosingScrollView else { throw Failure(message: "Missing editor scroll view") }
        window.contentView?.layoutSubtreeIfNeeded()
        try expect(scroll.allowsMagnification && scroll.minMagnification == 0.25 && scroll.maxMagnification == 4,
                   "The standalone editor supports 25 to 400 percent zoom")
        for scale in [scroll.minMagnification, scroll.maxMagnification] {
            scroll.magnification = scale
            try expect(scroll.magnification == scale && editor.performKeyEquivalent(with: key("0", kVK_ANSI_0, in: window))
                       && scroll.magnification == 1 && editor.font?.pointSize == NSFont.systemFontSize
                       && plain.confirmDiscard?() == false, "Command-0 resets zoom without editing the clip")
        }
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
        try checkEditorToolbar(formatted)
        try expect(formatted.window!.makeFirstResponder(view)
                   && view.performKeyEquivalent(with: key("s", kVK_ANSI_S, in: formatted.window!)),
                   "Command-S works after the Save item is removed")
        let reopened = saved.flatMap { source($0).formattedText }
        try expect(reopened?.string == text && reopened.map(sizes) == changed, "Save and reopen resized rich text")
        print("PASS editor zoom, font shortcuts, undo, toolbar customization and Command-S without a Save button")
    }

    private static func checkEditorToolbar(_ dialog: ClipboardDialog) throws {
        let sibling = HistoryDialogs.makeTextDialog(title: "Second editor", initial: "Plain",
            source: EditableClipText(payload: nil, maximumBytes: 1024), isExistingClip: true, maximumBytes: 1024) { _, _ in }
        defer { sibling.window?.close() }
        guard let toolbar = dialog.window?.toolbar, let controls = toolbar.delegate as? ClipEditorToolbar,
              let other = sibling.window?.toolbar, let editor = sibling.window?.initialFirstResponder as? NSTextView,
              let formatItem = toolbar.items.first(where: { $0.label == settingsText("Use Plain Text") }),
              let saveItem = toolbar.items.first(where: { $0.view === dialog.primaryButton }),
              let group = formatItem.view,
              let format = group.subviews.compactMap({ $0 as? NSButton }).first(where: { $0.title == formatItem.label })
        else { throw Failure(message: "Missing customizable editor toolbar") }
        let formatID = formatItem.itemIdentifier, saveID = saveItem.itemIdentifier
        let allowed = controls.toolbarAllowedItemIdentifiers(toolbar)
        let defaults = controls.toolbarDefaultItemIdentifiers(toolbar)
        try expect(toolbar.identifier != other.identifier && toolbar.allowsUserCustomization
                   && !toolbar.autosavesConfiguration && toolbar.displayMode == .iconAndLabel
                   && defaults == [.flexibleSpace, formatID, saveID]
                   && allowed.contains(.space) && defaults.allSatisfy(allowed.contains),
                   "Each window has independent toolbar controls, fixed space and flexible space")
        let saveParent = dialog.primaryButton.superview
        for item in [formatItem, saveItem] {
            let preview = controls.toolbar(toolbar, itemForItemIdentifier: item.itemIdentifier, willBeInsertedIntoToolbar: false)
            try expect(preview != nil && preview !== item && preview?.view !== item.view
                       && preview?.paletteLabel == item.label && format.isDescendant(of: group)
                       && dialog.primaryButton.superview === saveParent,
                       "The customization palette leaves live controls in the toolbar")
        }
        func remove(_ id: NSToolbarItem.Identifier, from bar: NSToolbar) throws {
            guard let index = bar.items.firstIndex(where: { $0.itemIdentifier == id }) else {
                throw Failure(message: "Missing removable toolbar item")
            }
            bar.removeItem(at: index)
        }
        try remove(formatID, from: other)
        other.insertItem(withItemIdentifier: .space, at: 1)
        try expect(toolbar.items.map(\.itemIdentifier) == defaults
                   && other.items.map(\.itemIdentifier) == [.flexibleSpace, .space, saveID],
                   "Customizing one editor leaves the other unchanged")
        try remove(.space, from: other)
        other.insertItem(withItemIdentifier: formatID, at: 1)
        let restored = other.items.first { $0.itemIdentifier == formatID }
        let buttons = restored?.view?.subviews.compactMap { $0 as? NSButton } ?? []
        buttons.first { $0.title == settingsText("Use Rich Text") }?.performClick(nil)
        try expect(editor.isRichText && restored?.label == settingsText("Use Plain Text")
                   && restored?.menuFormRepresentation?.title == restored?.label,
                   "Restoring Format reconnects it to its own editor")
        try remove(saveID, from: toolbar)
        controls.setSaving(true)
        toolbar.insertItem(withItemIdentifier: saveID, at: toolbar.items.count)
        try expect(toolbar.items.last?.view === dialog.primaryButton && !dialog.primaryButton.isEnabled && !format.isEnabled,
                   "Restoring Save during a write keeps the controls disabled")
        controls.setSaving(false)
        try expect(dialog.primaryButton.isEnabled && format.isEnabled && toolbar.items.last?.label == settingsText("Save"),
                   "Save and Format become available again after a write")
        try remove(saveID, from: toolbar)
        try expect(other.items.map(\.itemIdentifier) == defaults && !toolbar.items.contains { $0.itemIdentifier == saveID },
                   "Removing Save only affects the chosen editor")
    }
}
