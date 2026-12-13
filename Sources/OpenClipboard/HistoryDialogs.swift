import AppKit
import ClipboardCore

@MainActor
enum HistoryDialogs {
    static func installEditorFontMenu(in edit: NSMenu) {
        let font = NSMenu(title: uiText("Font"))
        font.addItem(withTitle: uiText("Bigger"), action: #selector(ClipTextEditor.increaseClipFont(_:)), keyEquivalent: "+")
        font.addItem(withTitle: uiText("Smaller"), action: #selector(ClipTextEditor.decreaseClipFont(_:)), keyEquivalent: "-")
        edit.addItem(.separator())
        edit.addItem(withTitle: font.title, action: nil, keyEquivalent: "").submenu = font
    }

    static func editText(title: String, initial: String, source: EditableClipText, isExistingClip: Bool,
                         maximumBytes: Int,
                         completion: @escaping @MainActor (String, ClipboardRepresentation?) async throws -> Void) {
        let dialog = makeTextDialog(title: title, initial: initial, source: source, isExistingClip: isExistingClip,
                                   maximumBytes: maximumBytes, completion: completion)
        dialog.present(parent: nil)
    }

    static func makeTextDialog(title: String, initial: String, source: EditableClipText, isExistingClip: Bool,
                               maximumBytes: Int,
                               completion: @escaping (String, ClipboardRepresentation?) throws -> Void) -> ClipboardDialog {
        textDialog(title: title, initial: initial, source: source, isExistingClip: isExistingClip,
                   maximumBytes: maximumBytes) { _, text, formatted in
            try completion(text, formatted)
        }
    }

    static func makeTextDialog(title: String, initial: String, source: EditableClipText, isExistingClip: Bool,
                               maximumBytes: Int,
                               completion: @escaping @MainActor (String, ClipboardRepresentation?) async throws -> Void) -> ClipboardDialog {
        textDialog(title: title, initial: initial, source: source, isExistingClip: isExistingClip,
                   maximumBytes: maximumBytes) { dialog, text, formatted in
            dialog.beginEditorSave { try await completion(text, formatted) }
        }
    }

    private static func textDialog(title: String, initial: String, source: EditableClipText, isExistingClip: Bool,
                                   maximumBytes: Int,
                                   submit: @escaping (ClipboardDialog, String, ClipboardRepresentation?) throws -> Void) -> ClipboardDialog {
        let (editor, scroll) = textEditor(string: initial, height: nil, editable: true)
        editor.setAccessibilityLabel(settingsText("Clip text"))
        if let formatted = source.formattedText {
            editor.isRichText = true
            editor.importsGraphics = !source.usesHTMLFormatting
            editor.textStorage?.setAttributedString(formatted)
        } else if source.requiresConversion {
            editor.isEditable = false
        }
        let requiresConversion = source.requiresConversion
        let wasRichText = editor.isRichText
        let original = wasRichText ? NSAttributedString(attributedString: editor.attributedString()) : nil
        // Plain text has no saved font. Resizing it alone must not replace the original clipboard formats.
        let changed = {
            if !isExistingClip, editor.string.isEmpty { return false }
            if editor.isRichText != wasRichText { return true }
            if let original { return !editor.attributedString().isEqual(to: original) }
            // Canonically equivalent strings can have different clipboard bytes.
            return !editor.string.utf8.elementsEqual(initial.utf8)
        }
        let dialog = ClipboardDialog(title: title, primary: settingsText("Save"), standalone: true) { dialog in
            if isExistingClip && !changed() && !(requiresConversion && editor.isEditable) { return true }
            guard editor.string.contains(where: { !$0.isWhitespace }) else {
                dialog.report(settingsText("Enter text to save the clip."))
                return false
            }
            let text: String
            let formatted: ClipboardRepresentation?
            if editor.isRichText {
                let contents = editor.attributedString()
                guard let encoded = EditableClipText.encode(contents) else {
                    dialog.report(settingsText("Could not encode the formatted text."))
                    return false
                }
                text = EditableClipText.plainText(contents)
                formatted = encoded
            } else {
                text = editor.string
                formatted = nil
            }
            guard text.utf8.count <= maximumBytes - (formatted?.data.count ?? 0) else {
                dialog.report(settingsText("The edited clip exceeds the configured size limit."))
                return false
            }
            do {
                try submit(dialog, text, formatted)
                return true
            } catch {
                dialog.report(error.localizedDescription)
                return false
            }
        }
        dialog.confirmDiscard = { changed() || (requiresConversion && editor.isEditable) }
        dialog.setEditorContent(editor: editor, scroll: scroll, webSource: source.usesHTMLFormatting)
        return dialog
    }

    static func editList(
        existingName: String?, smart: Bool, rule: SmartListRule?, parent: NSWindow?, store: HistoryStore? = nil,
        completion: @escaping (String, SmartListRule?) throws -> Void
    ) {
        let name = NSTextField(string: existingName ?? "")
        name.setAccessibilityLabel(settingsText("List name"))
        let editor = smart ? SmartListEditor(rule: rule, store: store) : nil
        let title = existingName == nil ? (smart ? settingsText("New Smart List") : settingsText("New List"))
            : (smart ? settingsText("Edit Smart List") : settingsText("Edit List"))
        let dialog = ClipboardDialog(title: title, primary: existingName == nil ? settingsText("Create") : settingsText("Save")) { dialog in
            let listName = name.stringValue.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !listName.isEmpty else {
                dialog.report(settingsText("Enter a name for the list."))
                return false
            }
            do {
                try completion(listName, editor?.makeRule())
                return true
            } catch {
                dialog.report(error.localizedDescription)
                return false
            }
        }

        var content: [NSView] = [labeled(settingsText("Name"), field: name)]
        if let editor { content.append(editor) }
        dialog.setContent(content, firstResponder: name)
        dialog.present(parent: parent)
    }

    static func inspect(_ pasteboard: NSPasteboard) {
        let viewer = PasteboardInspector.controller(for: pasteboard, autosaveName: "OpenClipboard Pasteboard Viewer")
        NSApp.activate()
        if viewer.window?.isMiniaturized == true { viewer.window?.deminiaturize(nil) }
        viewer.window?.makeKeyAndOrderFront(nil)
    }

    static func note(_ message: String) -> NSTextField {
        let label = NSTextField(wrappingLabelWithString: message)
        label.textColor = .secondaryLabelColor
        label.font = .systemFont(ofSize: NSFont.smallSystemFontSize)
        return label
    }

    static func textEditor(string: String, height: CGFloat?, editable: Bool) -> (NSTextView, NSScrollView) {
        let frame = NSRect(x: 0, y: 0, width: 520, height: height ?? 150)
        let editor = editable ? ClipTextEditor(frame: frame) : NSTextView(frame: frame)
        editor.string = string
        editor.isRichText = false
        editor.isEditable = editable
        editor.isSelectable = true
        editor.allowsUndo = editable
        editor.usesFindBar = true
        editor.isIncrementalSearchingEnabled = true
        editor.isVerticallyResizable = true
        editor.autoresizingMask = .width
        editor.textContainer?.widthTracksTextView = true
        editor.textContainerInset = NSSize(width: 6, height: 6)
        editor.isAutomaticQuoteSubstitutionEnabled = false
        editor.isAutomaticDashSubstitutionEnabled = false
        editor.isAutomaticTextReplacementEnabled = false
        editor.font = editable ? .systemFont(ofSize: NSFont.systemFontSize) : .monospacedSystemFont(ofSize: 13, weight: .regular)
        let scroll = NSScrollView()
        scroll.borderType = .bezelBorder
        scroll.hasVerticalScroller = true
        if editable {
            scroll.allowsMagnification = true
            scroll.minMagnification = 0.25
            scroll.maxMagnification = 4
        }
        scroll.documentView = editor
        if let height { scroll.heightAnchor.constraint(equalToConstant: height).isActive = true }
        return (editor, scroll)
    }

    private static func labeled(_ title: String, field: NSTextField) -> NSStackView {
        let label = NSTextField(labelWithString: title)
        label.widthAnchor.constraint(equalToConstant: 140).isActive = true
        field.setAccessibilityLabel(title)
        field.setContentHuggingPriority(.defaultLow, for: .horizontal)
        let row = NSStackView(views: [label, field])
        row.alignment = .centerY
        row.spacing = 9
        return row
    }

}

@MainActor
final class DialogActionButton: NSButton {
    private let callback: () -> Void

    init(_ title: String, callback: @escaping () -> Void) {
        self.callback = callback
        super.init(frame: .zero)
        self.title = title
        bezelStyle = .rounded
        target = self
        action = #selector(invoke)
    }

    required init?(coder: NSCoder) { nil }
    @objc private func invoke() { callback() }
}

@MainActor
private final class ClipEditorWindow: NSWindow {
    // Hide the undo stack from the responder chain without clearing it on a failed write.
    override var undoManager: UndoManager? {
        (delegate as? ClipboardDialog)?.isSaving == true ? nil : super.undoManager
    }
}

@MainActor
final class ClipboardDialog: NSWindowController, NSWindowDelegate {
    private static var active: [ObjectIdentifier: ClipboardDialog] = [:]

    var confirmDiscard: (() -> Bool)?
    private let submit: (ClipboardDialog) -> Bool
    private let primary: String
    private let heading: String
    private let status = NSTextField(wrappingLabelWithString: "")
    private(set) lazy var primaryButton = NSButton(title: primary, target: self, action: #selector(performSubmit))
    private(set) var isSaving = false
    private var afterSave: ((Bool) -> Void)?

    init(title: String, primary: String, standalone: Bool = false, submit: @escaping (ClipboardDialog) -> Bool) {
        heading = title
        self.primary = primary
        self.submit = submit
        let frame = NSRect(x: 0, y: 0, width: 580, height: 260)
        let window: NSWindow = standalone
            ? ClipEditorWindow(contentRect: frame, styleMask: [.titled, .closable, .miniaturizable, .resizable], backing: .buffered, defer: true)
            : NSPanel(contentRect: frame, styleMask: [.titled, .closable], backing: .buffered, defer: false)
        window.title = title
        window.isReleasedWhenClosed = false
        super.init(window: window)
        window.delegate = self
    }

    required init?(coder: NSCoder) { nil }

    private var editorToolbar: ClipEditorToolbar?

    func setEditorContent(editor: NSTextView, scroll: NSScrollView, webSource: Bool) {
        guard let window else { return }
        let notice = HistoryDialogs.note("")
        status.textColor = .systemRed
        status.font = .systemFont(ofSize: NSFont.smallSystemFontSize)
        status.isHidden = true
        scroll.borderType = .noBorder
        scroll.autohidesScrollers = true
        editor.textContainerInset = NSSize(width: 12, height: 12)
        let stack = NSStackView(views: [scroll, notice, status])
        stack.orientation = .vertical
        stack.alignment = .centerX
        stack.spacing = 6
        stack.edgeInsets = NSEdgeInsets(top: 0, left: 0, bottom: 8, right: 0)
        for label in [status, notice] {
            label.widthAnchor.constraint(equalTo: stack.widthAnchor, constant: -24).isActive = true
            label.setContentCompressionResistancePriority(.required, for: .vertical)
        }
        scroll.widthAnchor.constraint(equalTo: stack.widthAnchor).isActive = true
        window.contentView = stack
        window.contentMinSize = NSSize(width: 480, height: 270)
        window.initialFirstResponder = editor
        let toolbar = ClipEditorToolbar(editor: editor, save: primaryButton, notice: notice, webSource: webSource)
        editorToolbar = toolbar
        toolbar.install(in: window)
        window.setContentSize(NSSize(width: 563, height: 301))
        (editor as? ClipTextEditor)?.onSave = { [weak self] in self?.performSubmit() }
        (editor as? ClipTextEditor)?.onCancel = { [weak self] in self?.performCancel() }
    }

    func setContent(_ views: [NSView], firstResponder: NSView?, accessoryButton: NSButton? = nil,
                    resizable: Bool = false) {
        guard let window else { return }
        let title = NSTextField(labelWithString: heading)
        title.font = .systemFont(ofSize: 18, weight: .semibold)
        status.textColor = .systemRed
        status.font = .systemFont(ofSize: NSFont.smallSystemFontSize)
        status.isHidden = true

        let save = primaryButton
        save.keyEquivalent = "\r"
        let cancel = NSButton(title: settingsText("Cancel"), target: self, action: #selector(performCancel))
        cancel.keyEquivalent = "\u{1b}"
        let controls = NSStackView(views: [NSView(), cancel, save])
        controls.spacing = 10
        controls.alignment = .centerY
        if let accessoryButton { controls.insertArrangedSubview(accessoryButton, at: 0) }
        let stack = NSStackView(views: [title] + views + [status, controls])
        stack.orientation = .vertical
        stack.alignment = .leading
        stack.spacing = 13
        stack.translatesAutoresizingMaskIntoConstraints = false
        let content = NSView()
        content.addSubview(stack)
        for view in views + [controls] {
            view.widthAnchor.constraint(equalTo: stack.widthAnchor).isActive = true
        }
        NSLayoutConstraint.activate([
            stack.topAnchor.constraint(equalTo: content.topAnchor, constant: 22),
            resizable ? stack.bottomAnchor.constraint(equalTo: content.bottomAnchor, constant: -22)
                : stack.bottomAnchor.constraint(lessThanOrEqualTo: content.bottomAnchor, constant: -22),
            stack.leadingAnchor.constraint(equalTo: content.leadingAnchor, constant: 22),
            stack.trailingAnchor.constraint(equalTo: content.trailingAnchor, constant: -22),
        ])
        window.contentView = content
        if resizable {
            window.styleMask.insert(.resizable)
            window.contentMinSize = NSSize(width: 480, height: 340)
            window.setContentSize(NSSize(width: 560, height: 420))
        } else {
            stack.widthAnchor.constraint(equalToConstant: 536).isActive = true
            window.setContentSize(NSSize(width: 580, height: stack.fittingSize.height + 68))
        }
        window.initialFirstResponder = firstResponder
        window.defaultButtonCell = save.cell as? NSButtonCell
    }

    func present(parent: NSWindow?) {
        guard let window else { return }
        Self.active[ObjectIdentifier(self)] = self
        if let parent, parent.isVisible, parent.attachedSheet == nil {
            parent.beginSheet(window)
        } else {
            NSApp.activate(ignoringOtherApps: true)
            window.center()
            window.makeKeyAndOrderFront(nil)
        }
    }

    func report(_ text: String) {
        status.stringValue = text
        status.isHidden = false
    }

    func windowShouldClose(_ sender: NSWindow) -> Bool {
        performCancel()
        return false
    }

    func windowWillClose(_ notification: Notification) {
        Self.active.removeValue(forKey: ObjectIdentifier(self))
    }

    @objc private func performSubmit() {
        saveAndClose()
    }

    private func saveAndClose(completion: ((Bool) -> Void)? = nil) {
        guard !isSaving, let window, window.attachedSheet == nil else { completion?(false); return }
        let responder = window.firstResponder
        guard window.makeFirstResponder(nil) else { completion?(false); return }
        guard submit(self) else {
            window.makeFirstResponder(editorToolbar == nil ? responder : window.initialFirstResponder)
            completion?(false)
            return
        }
        if isSaving {
            afterSave = completion
        } else {
            finish()
            completion?(true)
        }
    }

    fileprivate func beginEditorSave(_ save: @escaping @MainActor () async throws -> Void) {
        let editor = window?.initialFirstResponder as? NSTextView
        let selection = editor?.selectedRanges
        let editable = editor?.isEditable == true
        editor?.breakUndoCoalescing()
        isSaving = true
        status.isHidden = true
        editorToolbar?.setSaving(true)
        window?.standardWindowButton(.closeButton)?.isEnabled = false
        editor?.isEditable = false
        editor?.isSelectable = false
        Task {
            let saved: Bool
            do {
                try await save()
                saved = true
            } catch {
                saved = false
                report(error.localizedDescription)
            }
            isSaving = false
            if saved {
                finish()
            } else {
                editor?.isSelectable = true
                editor?.isEditable = editable
                if let selection { editor?.selectedRanges = selection }
                editorToolbar?.setSaving(false)
                window?.standardWindowButton(.closeButton)?.isEnabled = true
                window?.makeFirstResponder(editor)
            }
            let reply = afterSave
            afterSave = nil
            reply?(saved)
        }
    }

    @objc private func performCancel() {
        requestClose()
    }

    private func requestClose(completion: ((Bool) -> Void)? = nil) {
        if isSaving {
            // A Quit received during a write must wait for that same write.
            if let completion { afterSave = completion }
            return
        }
        guard let window, window.attachedSheet == nil else { completion?(false); return }
        guard confirmDiscard?() == true else {
            finish()
            completion?(true)
            return
        }
        let alert = NSAlert()
        alert.messageText = settingsText("Save changes before closing?")
        alert.informativeText = settingsText("If you don’t save, your changes will be lost.")
        alert.addButton(withTitle: settingsText("Save"))
        alert.addButton(withTitle: settingsText("Cancel")).keyEquivalent = "\u{1b}"
        alert.addButton(withTitle: settingsText("Don’t Save")).hasDestructiveAction = true
        alert.beginSheetModal(for: window) { [weak self] response in
            // AppKit still reports the sheet as attached during the callback.
            // Allow it to return keyboard focus before validating the editor.
            DispatchQueue.main.async {
                guard let self else { completion?(true); return }
                switch response {
                case .alertFirstButtonReturn:
                    self.saveAndClose(completion: completion)
                case .alertThirdButtonReturn:
                    self.finish()
                    completion?(true)
                default:
                    window.makeFirstResponder(window.initialFirstResponder)
                    completion?(false)
                }
            }
        }
    }

    private var needsEditorDecision: Bool { isSaving || confirmDiscard?() == true }

    // A switch between the managed and manual processes must not enter
    // interactive quit handling while the replacement is waiting for our lock.
    static var blocksRecoveryHandoff: Bool {
        active.values.contains { dialog in
            dialog.needsEditorDecision || (dialog.editorToolbar != nil && dialog.window?.attachedSheet != nil)
        }
    }

    static func confirmEditorTermination(_ app: NSApplication) -> NSApplication.TerminateReply {
        confirmEditorTermination { app.reply(toApplicationShouldTerminate: $0) }
    }

    static func confirmEditorTermination(reply: @escaping (Bool) -> Void) -> NSApplication.TerminateReply {
        guard let dialog = active.values.first(where: { $0.needsEditorDecision }) else {
            return .terminateNow
        }
        guard dialog.window?.attachedSheet == nil else { return .terminateCancel }
        dialog.window?.makeKeyAndOrderFront(nil)
        dialog.requestClose { proceed in
            if !proceed { reply(false); return }
            let next = confirmEditorTermination(reply: reply)
            if next != .terminateLater { reply(next == .terminateNow) }
        }
        return .terminateLater
    }

    func finish() {
        guard !isSaving, let window else { return }
        if let parent = window.sheetParent { parent.endSheet(window) }
        window.close()
    }
}

@MainActor
struct ClipEditorPaste {
    private weak var editor: NSTextView?
    private let selection: NSRange

    static var current: Self? {
        guard NSApp.isActive, let window = MacClipboard.localWindow, window.attachedSheet == nil,
              let editor = window.firstResponder as? ClipTextEditor, editor.isEditable,
              !editor.hasMarkedText(), editor.selectedRanges.count == 1 else { return nil }
        return Self(editor: editor, selection: editor.selectedRange())
    }

    var isCurrent: Bool {
        guard let editor, let current = Self.current else { return false }
        return current.editor === editor && current.selection == selection
    }

    func insert(from board: NSPasteboard) -> Bool {
        guard isCurrent, let editor, let window = editor.window else { return false }
        window.makeKeyAndOrderFront(nil)
        guard isCurrent, window.isKeyWindow else { return false }
        editor.breakUndoCoalescing()
        return editor.readSelection(from: board)
    }
}

@MainActor
private final class ClipTextEditor: NSTextView {
    private static let minimumSize: CGFloat = 8
    var onSave: (() -> Void)?
    var onCancel: (() -> Void)?

    override func cancelOperation(_ sender: Any?) {
        if hasMarkedText() || enclosingScrollView?.isFindBarVisible == true || onCancel == nil {
            super.cancelOperation(sender)
        } else {
            onCancel?()
        }
    }

    private var hasEditingFocus: Bool {
        guard let window, window.firstResponder === self, window.attachedSheet == nil,
              NSApp.keyWindow == nil || window.isKeyWindow, isEditable, !hasMarkedText() else { return false }
        return true
    }

    private var canResizeText: Bool { hasEditingFocus && (!isRichText || selectedRange().length > 0) }

    @objc(save:) func saveEdits(_ sender: Any?) {
        if hasEditingFocus { onSave?() }
    }

    override func validateMenuItem(_ menuItem: NSMenuItem) -> Bool {
        if menuItem.action == #selector(saveEdits(_:)) { return hasEditingFocus && onSave != nil }
        if menuItem.action == #selector(increaseClipFont(_:)) || menuItem.action == #selector(decreaseClipFont(_:)) {
            return canResizeText
        }
        return super.validateMenuItem(menuItem)
    }

    @objc func increaseClipFont(_ sender: Any?) { resizeText(by: 1) }
    @objc func decreaseClipFont(_ sender: Any?) { resizeText(by: -1) }

    private func resizeText(by delta: CGFloat) {
        guard canResizeText else { return }
        if !isRichText {
            let size = max(Self.minimumSize, (font?.pointSize ?? NSFont.systemFontSize) + delta)
            font = .systemFont(ofSize: size)
            return
        }
        guard let storage = textStorage else { return }
        let selection = selectedRange()
        let fallback = NSFont.systemFont(ofSize: NSFont.systemFontSize)
        var canChange = delta > 0
        if !canChange {
            storage.enumerateAttribute(.font, in: selection) { value, _, stop in
                if (value as? NSFont ?? fallback).pointSize > Self.minimumSize {
                    canChange = true
                    stop.pointee = true
                }
            }
        }
        guard canChange else { return }
        breakUndoCoalescing()
        // AppKit records the attributed range for undo when the replacement is nil.
        guard shouldChangeText(in: selection, replacementString: nil) else { return }
        storage.beginEditing()
        storage.enumerateAttribute(.font, in: selection) { value, range, _ in
            let old = value as? NSFont ?? fallback
            let size = max(Self.minimumSize, old.pointSize + delta)
            guard size != old.pointSize else { return }
            storage.addAttribute(.font, value: NSFontManager.shared.convert(old, toSize: size), range: range)
        }
        storage.endEditing()
        didChangeText()
        undoManager?.setActionName(delta > 0 ? uiText("Bigger") : uiText("Smaller"))
    }

    override func performKeyEquivalent(with event: NSEvent) -> Bool {
        let modifiers = event.modifierFlags.intersection([.command, .option, .control])
        guard event.type == .keyDown, window?.firstResponder === self, modifiers == .command else {
            return super.performKeyEquivalent(with: event)
        }
        switch event.charactersIgnoringModifiers {
        case "s" where onSave != nil && !event.modifierFlags.contains(.shift):
            if !event.isARepeat { saveEdits(nil) }
        case "=", "+": increaseClipFont(nil)
        case "-": decreaseClipFont(nil)
        case "0":
            enclosingScrollView?.magnification = 1
            if canResizeText && !isRichText { font = .systemFont(ofSize: NSFont.systemFontSize) }
        default: return super.performKeyEquivalent(with: event)
        }
        return true
    }
}
