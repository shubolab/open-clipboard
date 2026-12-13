import AppKit

/// Only text editors install a toolbar. The other clipboard dialogs keep their
/// standard footer buttons, including the default Return key.
@MainActor
final class ClipEditorToolbar: NSObject, NSToolbarDelegate {
    private static let formatItem = NSToolbarItem.Identifier("ClipEditor.Format")
    private static let saveItem = NSToolbarItem.Identifier("ClipEditor.Save")

    private let editor: NSTextView
    private let save: NSButton
    private let notice: NSTextField
    private let webSource: Bool
    private let format = NSButton()
    private let fonts = NSButton()
    private lazy var formatControls: NSStackView = {
        let stack = NSStackView(views: [fonts, format])
        stack.alignment = .centerY
        stack.spacing = 8
        return stack
    }()
    private var hasRemovedFormatting = false
    private var isSaving = false

    init(editor: NSTextView, save: NSButton, notice: NSTextField, webSource: Bool) {
        self.editor = editor
        self.save = save
        self.notice = notice
        self.webSource = webSource
        super.init()
        format.target = self
        format.action = #selector(toggleFormat)
        fonts.target = self
        fonts.action = #selector(showFonts)
        fonts.title = settingsText("Fonts…")
        updateButton(fonts, symbol: "textformat")
        updateButton(save, symbol: "square.and.arrow.down")
        for button in [format, fonts, save] {
            button.bezelStyle = .rounded
            button.setContentCompressionResistancePriority(.required, for: .horizontal)
        }
        updateControls()
    }

    func install(in window: NSWindow) {
        // AppKit synchronizes toolbars with the same identifier even without autosaving.
        let toolbar = NSToolbar(identifier: .init("ClipEditor.Toolbar.\(UUID().uuidString)"))
        toolbar.displayMode = .iconAndLabel
        toolbar.allowsUserCustomization = true
        toolbar.autosavesConfiguration = false
        toolbar.delegate = self
        window.toolbarStyle = .unified
        window.toolbar = toolbar
    }

    func setSaving(_ saving: Bool) {
        isSaving = saving
        for button in [format, fonts, save] { button.isEnabled = !saving }
        save.title = saving ? settingsText("Saving…") : settingsText("Save")
        updateButton(save, symbol: saving ? "hourglass" : "square.and.arrow.down")
        for item in editor.window?.toolbar?.items ?? [] {
            switch item.itemIdentifier {
            case Self.saveItem: configure(item, for: save)
            case Self.formatItem: configure(item, for: format)
            default: break
            }
        }
    }

    func toolbarDefaultItemIdentifiers(_ toolbar: NSToolbar) -> [NSToolbarItem.Identifier] {
        [.flexibleSpace, Self.formatItem, Self.saveItem]
    }

    func toolbarAllowedItemIdentifiers(_ toolbar: NSToolbar) -> [NSToolbarItem.Identifier] {
        [.space, .flexibleSpace, Self.formatItem, Self.saveItem]
    }

    func toolbar(_ toolbar: NSToolbar, itemForItemIdentifier identifier: NSToolbarItem.Identifier,
                 willBeInsertedIntoToolbar flag: Bool) -> NSToolbarItem? {
        guard identifier == Self.formatItem || identifier == Self.saveItem else { return nil }
        let button = identifier == Self.formatItem ? format : save
        let item = NSToolbarItem(itemIdentifier: identifier)
        item.autovalidates = false
        item.visibilityPriority = identifier == Self.saveItem ? .user : .high
        if flag {
            item.view = identifier == Self.formatItem ? formatControls : save
            configure(item, for: button)
        } else {
            // Palette entries must never take a live button out of the editor.
            item.image = button.image
            item.label = button.title
            item.paletteLabel = button.title
        }
        return item
    }

    private func updateButton(_ button: NSButton, symbol: String) {
        button.image = NSImage(systemSymbolName: symbol, accessibilityDescription: button.title)
        button.imagePosition = button.image == nil ? .noImage : .imageOnly
        button.toolTip = button.title
        button.setAccessibilityLabel(button.title)
    }

    private func configure(_ item: NSToolbarItem, for button: NSButton) {
        item.label = button.title
        item.paletteLabel = button.title
        item.isEnabled = !isSaving
        // AppKit uses the menu representation in text-only mode and for overflow.
        let command = NSMenuItem(title: button.title, action: button.action, keyEquivalent: "")
        command.target = button.target
        command.isEnabled = !isSaving
        item.menuFormRepresentation = command
    }

    @objc private func showFonts() {
        guard !isSaving, editor.isRichText, editor.isEditable else { return }
        editor.window?.makeFirstResponder(editor)
        NSFontManager.shared.orderFrontFontPanel(nil)
    }

    private struct State {
        let value: NSAttributedString
        let selection: NSRange
        let editable: Bool
        let rich: Bool
        let converted: Bool
        let typingAttributes: [NSAttributedString.Key: Any]
    }

    @objc private func toggleFormat() {
        guard !isSaving, !editor.hasMarkedText(), editor.window?.attachedSheet == nil else { return }
        let toRich = editor.isEditable && !editor.isRichText
        let selection = editor.selectedRange()
        let value: NSAttributedString
        let range: NSRange
        let attributes: [NSAttributedString.Key: Any] = [
            .font: NSFont.systemFont(ofSize: NSFont.systemFontSize), .foregroundColor: NSColor.textColor
        ]
        if toRich {
            value = NSAttributedString(string: editor.string, attributes: attributes)
            range = selection
        } else {
            let original = editor.attributedString()
            let plain = EditableClipText.plainText(original)
            value = NSAttributedString(string: plain, attributes: attributes)
            // NSTextView selections use UTF-16 offsets. Removing attachment
            // placeholders must not shift a selection onto the next character.
            let text = original.string as NSString
            func offset(_ position: Int) -> Int {
                if value.length == text.length { return position }
                let prefix = text.substring(to: min(position, text.length))
                return prefix.replacingOccurrences(of: "\u{FFFC}", with: "").utf16.count
            }
            let start = offset(selection.location)
            range = NSRange(location: start, length: offset(NSMaxRange(selection)) - start)
        }
        apply(State(value: value, selection: range, editable: true, rich: toRich,
                    converted: hasRemovedFormatting || !toRich, typingAttributes: attributes))
    }

    private func apply(_ state: State) {
        guard !isSaving else { return }
        editor.breakUndoCoalescing()
        if let undo = editor.undoManager {
            let prior = State(value: NSAttributedString(attributedString: editor.attributedString()),
                              selection: editor.selectedRange(), editable: editor.isEditable,
                              rich: editor.isRichText, converted: hasRemovedFormatting,
                              typingAttributes: editor.typingAttributes)
            undo.registerUndo(withTarget: self) { $0.apply(prior) }
            undo.setActionName(format.title)
        }
        editor.isEditable = state.editable
        editor.isRichText = state.rich
        editor.importsGraphics = state.rich && (!webSource || state.converted)
        editor.textStorage?.setAttributedString(state.value)
        editor.setSelectedRange(state.selection)
        editor.typingAttributes = state.typingAttributes
        hasRemovedFormatting = state.converted
        updateControls()
        editor.window?.makeFirstResponder(editor)
        editor.scrollRangeToVisible(state.selection)
    }

    private func updateControls() {
        fonts.isHidden = !editor.isRichText
        if !editor.isEditable {
            format.title = settingsText("Convert to Plain Text")
            notice.stringValue = settingsText("Convert this clip to plain text to edit it.")
        } else {
            format.title = editor.isRichText ? settingsText("Use Plain Text") : settingsText("Use Rich Text")
            if hasRemovedFormatting {
                notice.stringValue = settingsText("Formatting and attachments were removed. Undo the conversion to restore them.")
            } else if webSource {
                notice.stringValue = settingsText("Changes are saved as rich text (RTF). Web images and page layout may be lost.")
            } else {
                notice.stringValue = ""
            }
        }
        notice.isHidden = notice.stringValue.isEmpty
        updateButton(format, symbol: editor.isRichText || !editor.isEditable ? "doc.plaintext" : "doc.richtext")
        if let item = editor.window?.toolbar?.items.first(where: { $0.itemIdentifier == Self.formatItem }) {
            configure(item, for: format)
        }
    }
}
