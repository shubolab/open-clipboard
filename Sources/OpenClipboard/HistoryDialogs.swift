import AppKit
import ClipboardCore
import UniformTypeIdentifiers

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
                         maximumBytes: Int, parent: NSWindow?,
                         completion: @escaping (String, ClipboardRepresentation?) throws -> Void) {
        let dialog = makeTextDialog(title: title, initial: initial, source: source, isExistingClip: isExistingClip,
                                   maximumBytes: maximumBytes, completion: completion)
        dialog.present(parent: isExistingClip ? parent : nil)
    }

    static func makeTextDialog(title: String, initial: String, source: EditableClipText, isExistingClip: Bool,
                               maximumBytes: Int,
                               completion: @escaping (String, ClipboardRepresentation?) throws -> Void) -> ClipboardDialog {
        let (editor, scroll) = textEditor(string: initial, height: isExistingClip ? 255 : nil, editable: true)
        editor.setAccessibilityLabel(settingsText("Clip text"))
        if let formatted = source.formattedText {
            editor.isRichText = true
            editor.importsGraphics = !source.usesHTMLFormatting
            editor.textStorage?.setAttributedString(formatted)
        } else if source.requiresConversion {
            editor.isEditable = false
        }
        let original = NSAttributedString(attributedString: editor.attributedString())
        let wasRichText = editor.isRichText
        // Plain text has no saved font. Resizing it alone must not replace the original clipboard formats.
        let changed = {
            if editor.isRichText != wasRichText { return true }
            return wasRichText ? !editor.attributedString().isEqual(to: original) : editor.string != original.string
        }
        let dialog = ClipboardDialog(title: title, primary: settingsText("Save"), standalone: !isExistingClip) { dialog in
            if isExistingClip && !changed() && !(source.requiresConversion && editor.isEditable) { return true }
            let contents = editor.attributedString()
            let text = editor.isRichText ? EditableClipText.plainText(contents) : editor.string
            guard !contents.string.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
                dialog.report(settingsText("Enter text to save the clip."))
                return false
            }
            let formatted = editor.isRichText ? EditableClipText.encode(contents) : nil
            if editor.isRichText && formatted == nil {
                dialog.report(settingsText("Could not encode the formatted text."))
                return false
            }
            guard text.utf8.count <= maximumBytes - (formatted?.data.count ?? 0) else {
                dialog.report(settingsText("The edited clip exceeds the configured size limit."))
                return false
            }
            do {
                try completion(text, formatted)
                return true
            } catch {
                dialog.report(error.localizedDescription)
                return false
            }
        }
        dialog.confirmDiscard = { changed() || (source.requiresConversion && editor.isEditable) }
        var content = [NSView]()
        if wasRichText || source.requiresConversion {
            let formatNotice = note(settingsText(source.usesHTMLFormatting
                ? "Changes are saved as rich text (RTF). Web images and page layout may be lost."
                : "Convert this clip to plain text to edit it."))
            let fonts = DialogActionButton(settingsText("Fonts…")) { [weak editor] in
                guard let editor else { return }
                editor.window?.makeFirstResponder(editor)
                NSFontManager.shared.orderFrontFontPanel(nil)
            }
            let controls = options(wasRichText ? [fonts] : [])
            let convert = DialogActionButton(settingsText("Convert to Plain Text")) { [weak editor, weak controls] in
                guard let editor else { return }
                let value = EditableClipText.plainText(editor.attributedString())
                editor.importsGraphics = false
                editor.isRichText = false
                editor.isEditable = true
                editor.string = value
                editor.font = .systemFont(ofSize: NSFont.systemFontSize)
                editor.undoManager?.removeAllActions(withTarget: editor)
                formatNotice.isHidden = true
                controls?.isHidden = true
                editor.window?.makeFirstResponder(editor)
            }
            controls.insertArrangedSubview(convert, at: wasRichText ? 1 : 0)
            if source.usesHTMLFormatting || source.requiresConversion { content.append(formatNotice) }
            content.append(controls)
        }
        content.append(scroll)
        dialog.setContent(content, firstResponder: editor, resizable: !isExistingClip)
        return dialog
    }

    static func editList(
        existingName: String?, smart: Bool, rule: SmartListRule?, parent: NSWindow?,
        completion: @escaping (String, SmartListRule?) throws -> Void
    ) {
        let name = NSTextField(string: existingName ?? "")
        name.setAccessibilityLabel(settingsText("List name"))
        let editor = smart ? SmartListEditor(rule: rule) : nil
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
            scroll.minMagnification = 0.6
            scroll.maxMagnification = 2.5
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

    private static func options(_ views: [NSView]) -> NSStackView {
        let row = NSStackView(views: views + [NSView()])
        row.alignment = .centerY
        row.spacing = 13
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
final class ClipboardDialog: NSWindowController, NSWindowDelegate {
    private static var active: [ObjectIdentifier: ClipboardDialog] = [:]

    var confirmDiscard: (() -> Bool)?
    private let submit: (ClipboardDialog) -> Bool
    private let primary: String
    private let heading: String
    private let status = NSTextField(wrappingLabelWithString: "")
    private(set) lazy var primaryButton = NSButton(title: primary, target: self, action: #selector(performSubmit))

    init(title: String, primary: String, standalone: Bool = false, submit: @escaping (ClipboardDialog) -> Bool) {
        heading = title
        self.primary = primary
        self.submit = submit
        let frame = NSRect(x: 0, y: 0, width: 580, height: 260)
        let window: NSWindow = standalone
            ? NSWindow(contentRect: frame, styleMask: [.titled, .closable, .miniaturizable, .resizable], backing: .buffered, defer: true)
            : NSPanel(contentRect: frame, styleMask: [.titled, .closable], backing: .buffered, defer: false)
        window.title = title
        window.isReleasedWhenClosed = false
        super.init(window: window)
        window.delegate = self
    }

    required init?(coder: NSCoder) { nil }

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
        window?.makeFirstResponder(nil)
        if submit(self) { finish() }
    }

    @objc private func performCancel() {
        guard let window else { return }
        if confirmDiscard?() == true {
            let alert = NSAlert()
            alert.messageText = settingsText("Discard unsaved changes?")
            alert.addButton(withTitle: settingsText("Keep Editing"))
            alert.addButton(withTitle: settingsText("Discard Changes"))
            alert.beginSheetModal(for: window) { [weak self] response in
                if response == .alertSecondButtonReturn { self?.finish() }
            }
        } else {
            finish()
        }
    }

    func finish() {
        guard let window else { return }
        if let parent = window.sheetParent { parent.endSheet(window) }
        window.close()
    }
}

@MainActor
private final class ClipTextEditor: NSTextView {
    private static let minimumSize: CGFloat = 8

    private var canResizeText: Bool {
        guard let window, window.firstResponder === self, window.attachedSheet == nil,
              NSApp.keyWindow == nil || window.isKeyWindow, isEditable, !hasMarkedText() else { return false }
        return !isRichText || selectedRange().length > 0
    }

    override func validateMenuItem(_ menuItem: NSMenuItem) -> Bool {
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

@MainActor
private final class InspectorDropScrollView: NSScrollView {
    var onDrop: ((NSPasteboard) -> Bool)?

    func registerInspectorTypes() {
        let standard: [NSPasteboard.PasteboardType] = [
            .fileURL, .URL, .string, .rtf, .rtfd, .html, .tabularText, .png, .tiff, .pdf,
            NSPasteboard.PasteboardType("NSFilenamesPboardType")
        ]
        let imageTypes = NSImage.imageTypes.map { NSPasteboard.PasteboardType($0) }
        let filePromises = NSFilePromiseReceiver.readableDraggedTypes.map { NSPasteboard.PasteboardType($0) }
        registerForDraggedTypes(Array(Set(standard + imageTypes + filePromises)))
    }

    override func draggingEntered(_ sender: any NSDraggingInfo) -> NSDragOperation {
        sender.draggingSourceOperationMask.contains(.copy) ? .copy : []
    }

    override func performDragOperation(_ sender: any NSDraggingInfo) -> Bool {
        guard sender.draggingSourceOperationMask.contains(.copy) else { return false }
        return onDrop?(sender.draggingPasteboard) ?? false
    }
}

@MainActor
final class PasteboardInspector: NSWindowController, NSWindowDelegate, NSTableViewDataSource, NSTableViewDelegate {
    private static var active: PasteboardInspector?

    // Reopening the viewer preserves the selected format and any dropped source.
    static func controller(for pasteboard: NSPasteboard, autosaveName: String?) -> PasteboardInspector {
        if let active, active.clipboard.name == pasteboard.name { return active }
        active?.close()
        let viewer = PasteboardInspector(pasteboard: pasteboard, autosaveName: autosaveName)
        active = viewer
        return viewer
    }

    private struct Entry {
        let item: Int
        let type: NSPasteboard.PasteboardType
        var size: Int?
    }

    let table = NSTableView()
    private let clipboard: NSPasteboard
    private var droppedPasteboard: NSPasteboard?
    private let itemScroll = InspectorDropScrollView()
    private let status = HistoryDialogs.note("")
    let details: NSTextView
    private let detailScroll: NSScrollView
    private var entries: [Entry] = []
    private var generation: Int = -1
    private let itemColumn = NSUserInterfaceItemIdentifier("item")
    private let typeColumn = NSUserInterfaceItemIdentifier("type")
    private let sizeColumn = NSUserInterfaceItemIdentifier("size")
    private lazy var refreshButton = DialogActionButton(settingsText("Refresh")) { [weak self] in self?.showClipboard() }
    private lazy var clipboardButton = DialogActionButton(settingsText("Back to Clipboard")) { [weak self] in self?.showClipboard() }
    private lazy var inspectButton = DialogActionButton(settingsText("Inspect Selected")) { [weak self] in self?.inspectSelected() }

    private init(pasteboard: NSPasteboard, autosaveName: String?) {
        clipboard = pasteboard
        let (editor, scroll) = HistoryDialogs.textEditor(string: "", height: nil, editable: false)
        details = editor
        detailScroll = scroll
        let window = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 1200, height: 720),
            styleMask: [.titled, .closable, .miniaturizable, .resizable],
            backing: .buffered, defer: true
        )
        super.init(window: window)
        window.isReleasedWhenClosed = false
        window.title = uiText("Pasteboard Viewer")
        window.delegate = self
        window.contentMinSize = NSSize(width: 580, height: 360)

        for (identifier, title, width) in [(itemColumn, settingsText("Item"), 56.0), (typeColumn, settingsText("Representation"), 337.0),
                                           (sizeColumn, settingsText("Size"), 110.0)] {
            let column = NSTableColumn(identifier: identifier)
            column.title = title
            column.width = width
            if identifier != typeColumn { column.resizingMask = .userResizingMask }
            table.addTableColumn(column)
        }
        table.usesAlternatingRowBackgroundColors = true
        table.dataSource = self
        table.delegate = self
        table.target = self
        table.doubleAction = #selector(inspectSelected)
        table.columnAutoresizingStyle = .uniformColumnAutoresizingStyle
        table.autoresizingMask = .width
        table.setAccessibilityLabel(settingsText("Clipboard Formats"))
        itemScroll.documentView = table
        itemScroll.hasVerticalScroller = true
        itemScroll.borderType = .bezelBorder
        itemScroll.registerInspectorTypes()
        itemScroll.onDrop = { [weak self] in self?.showDrop($0) ?? false }
        details.setAccessibilityLabel(settingsText("Selected clipboard representation"))
        buildContent(in: window)
        window.initialFirstResponder = table
        if let autosaveName {
            if !window.setFrameUsingName(autosaveName) { window.center() }
            window.setFrameAutosaveName(autosaveName)
        }
        showClipboard()
    }

    required init?(coder: NSCoder) { nil }

    func windowWillClose(_ notification: Notification) {
        if Self.active === self { Self.active = nil }
    }

    private func buildContent(in window: NSWindow) {
        guard let root = window.contentView else { return }
        let buttons = NSStackView(views: [status, NSView(), refreshButton, clipboardButton, inspectButton])
        buttons.alignment = .centerY
        buttons.spacing = 8
        let dropHint = HistoryDialogs.note(settingsText("Drop files, images, or text on the table to inspect their formats."))
        let stack = NSStackView(views: [dropHint, itemScroll, buttons, detailScroll])
        stack.orientation = .vertical
        stack.alignment = .leading
        stack.spacing = 12
        stack.translatesAutoresizingMaskIntoConstraints = false
        root.addSubview(stack)
        NSLayoutConstraint.activate([
            stack.topAnchor.constraint(equalTo: root.topAnchor, constant: 18),
            stack.leadingAnchor.constraint(equalTo: root.leadingAnchor, constant: 20),
            stack.trailingAnchor.constraint(equalTo: root.trailingAnchor, constant: -20),
            stack.bottomAnchor.constraint(equalTo: root.bottomAnchor, constant: -18),
            itemScroll.heightAnchor.constraint(equalTo: detailScroll.heightAnchor),
        ])
        for view in stack.arrangedSubviews {
            view.widthAnchor.constraint(equalTo: stack.widthAnchor).isActive = true
        }
    }

    func numberOfRows(in tableView: NSTableView) -> Int { entries.count }

    func tableViewSelectionDidChange(_ notification: Notification) {
        details.string = ""
        inspectButton.isEnabled = entries.indices.contains(table.selectedRow)
    }

    func tableView(_ tableView: NSTableView, viewFor tableColumn: NSTableColumn?, row: Int) -> NSView? {
        guard let column = tableColumn, entries.indices.contains(row) else { return nil }
        let entry = entries[row]
        let string: String
        switch column.identifier {
        case itemColumn: string = String(entry.item + 1)
        case typeColumn: string = entry.type.rawValue
        default: string = entry.size.map { ByteCountFormatter.string(fromByteCount: Int64($0), countStyle: .file) } ?? "—"
        }
        let cell = NSTextField(labelWithString: string)
        cell.lineBreakMode = .byTruncatingMiddle
        cell.toolTip = string
        return cell
    }

    func showClipboard() {
        droppedPasteboard = nil
        display(entriesFrom: clipboard, dropped: false)
    }

    @discardableResult
    func showDrop(_ pasteboard: NSPasteboard) -> Bool {
        display(entriesFrom: pasteboard, dropped: true)
    }

    @discardableResult
    private func display(entriesFrom pasteboard: NSPasteboard, dropped: Bool) -> Bool {
        let changeCount = pasteboard.changeCount
        let items = pasteboard.pasteboardItems ?? []
        let formats = items.enumerated().flatMap { index, item in
            item.types.map { Entry(item: index, type: $0) }
        }
        if dropped {
            guard !formats.isEmpty, pasteboard.changeCount == changeCount else { return false }
            droppedPasteboard = pasteboard
        }
        generation = changeCount
        entries = formats
        refreshButton.isHidden = dropped
        clipboardButton.isHidden = !dropped
        if dropped {
            status.stringValue = settingsText("Dropped items: %lld  ·  Formats: %lld", Int64(items.count), Int64(entries.count))
        } else {
            status.stringValue = entries.isEmpty ? settingsText("No clipboard representations are available.")
                : settingsText("Clipboard items: %lld  ·  Formats: %lld", Int64(items.count), Int64(entries.count))
        }
        details.string = ""
        table.reloadData()
        if !entries.isEmpty { table.selectRowIndexes(IndexSet(integer: 0), byExtendingSelection: false) }
        inspectButton.isEnabled = entries.indices.contains(table.selectedRow)
        return true
    }

    @objc func inspectSelected() {
        let row = table.selectedRow
        guard entries.indices.contains(row) else { return }
        let pasteboard = droppedPasteboard ?? clipboard
        guard pasteboard.changeCount == generation else {
            reportSourceChange()
            return
        }
        let entry = entries[row]
        let items = pasteboard.pasteboardItems ?? []
        let value = items.indices.contains(entry.item) ? items[entry.item].data(forType: entry.type) : nil
        guard pasteboard.changeCount == generation else {
            reportSourceChange()
            return
        }
        guard let data = value else {
            details.string = settingsText("This representation is unavailable.")
            return
        }
        entries[row].size = data.count
        table.reloadData(forRowIndexes: IndexSet(integer: row), columnIndexes: IndexSet(integer: 2))
        let metadata = settingsText("%@\n%lld bytes", entry.type.rawValue, Int64(data.count))
        let isText = entry.type == .URL || entry.type == .fileURL || UTType(entry.type.rawValue)?.conforms(to: .text) == true
        guard isText else {
            details.string = metadata
            return
        }
        let excerpt = data.prefix(48_000)
        let hasBOM = excerpt.starts(with: [0xff, 0xfe]) || excerpt.starts(with: [0xfe, 0xff])
        let encoding: String.Encoding = hasBOM ? .utf16
            : entry.type.rawValue.contains("utf16") ? .utf16LittleEndian : .utf8
        let content = String(data: excerpt, encoding: encoding) ?? String(decoding: excerpt, as: UTF8.self)
        details.string = metadata + "\n\n" + content
        if excerpt.count < data.count { details.string += "\n\n" + settingsText("[Preview truncated]") }
    }

    private func reportSourceChange() {
        if droppedPasteboard != nil {
            details.string = settingsText("The dropped data is no longer available. Drop it again to inspect its formats.")
        } else {
            showClipboard()
            details.string = settingsText("The clipboard changed. Select a format to inspect.")
        }
    }
}
