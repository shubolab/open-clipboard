import AppKit
import UniformTypeIdentifiers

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
        guard sender.draggingSourceOperationMask.contains(.copy) else { return [] }
        wantsLayer = true
        layer?.borderColor = NSColor.controlAccentColor.cgColor
        layer?.borderWidth = 2
        return .copy
    }

    override func draggingExited(_ sender: (any NSDraggingInfo)?) {
        layer?.borderWidth = 0
    }

    override func performDragOperation(_ sender: any NSDraggingInfo) -> Bool {
        layer?.borderWidth = 0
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
    }

    let table = NSTableView()
    private let clipboard: NSPasteboard
    private var drop: (board: NSPasteboard, generation: Int)?
    private let itemScroll = InspectorDropScrollView()
    private let status = NSTextField(labelWithString: "")
    private let heading = NSTextField(labelWithString: "")
    private let prompt = HistoryDialogs.note("")
    let details: NSTextView
    private let detailScroll: NSScrollView
    private let info = NSStackView()
    private let identifier = NSTextField(labelWithString: "")
    private let item = NSTextField(labelWithString: "")
    private let size = NSTextField(labelWithString: "")
    private let descriptionLabel = NSTextField(labelWithString: "")
    private var entries: [Entry] = []
    private var generation: Int = -1
    private var prefersInfo = true
    private(set) var preview: InspectorPreview?
    private lazy var source = NSSegmentedControl(labels: [settingsText("Clipboard"), settingsText("Drag and Drop")],
                                                  trackingMode: .selectOne, target: self, action: #selector(switchSource))
    private lazy var refreshButton = icon("arrow.clockwise", "Refresh") { [weak self] in self?.showClipboard() }
    private lazy var copyButton = icon("doc.on.doc", "Copy Preview") { [weak self] in self?.copyPreview() }
    private lazy var infoButton = icon("sidebar.right", "Show Details") { [weak self] in self?.toggleInfo() }
    private lazy var rawButton = icon("number", "Raw Bytes") { [weak self] in self?.updatePreview() }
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

        let column = NSTableColumn(identifier: NSUserInterfaceItemIdentifier("type"))
        column.title = settingsText("Representation")
        table.addTableColumn(column)
        table.headerView = nil
        table.style = .inset
        table.rowHeight = 41
        table.allowsEmptySelection = false
        table.dataSource = self
        table.delegate = self
        table.target = self
        table.doubleAction = #selector(inspectSelected)
        table.columnAutoresizingStyle = .uniformColumnAutoresizingStyle
        table.autoresizingMask = .width
        table.setAccessibilityLabel(settingsText("Clipboard Formats"))
        itemScroll.documentView = table
        itemScroll.hasVerticalScroller = true
        itemScroll.registerInspectorTypes()
        itemScroll.onDrop = { [weak self] in self?.showDrop($0) ?? false }
        details.setAccessibilityLabel(settingsText("Selected clipboard representation"))
        buildContent(in: window)
        window.initialFirstResponder = table
        if let autosaveName {
            if !window.setFrameUsingName(autosaveName) { window.center() }
            window.setFrameAutosaveName(autosaveName)
        }
        updateInfoVisibility()
        showClipboard()
    }

    required init?(coder: NSCoder) { nil }

    func windowWillClose(_ notification: Notification) {
        if Self.active === self { Self.active = nil }
    }

    private func icon(_ symbol: String, _ label: String, action: @escaping () -> Void) -> NSButton {
        let title = settingsText(label)
        let button = DialogActionButton(title, callback: action)
        button.image = NSImage(systemSymbolName: symbol, accessibilityDescription: title)
        button.imagePosition = .imageOnly
        button.toolTip = title
        button.setAccessibilityLabel(title)
        return button
    }

    private func buildContent(in window: NSWindow) {
        guard let root = window.contentView else { return }
        let leadingSpace = NSView()
        let trailingSpace = NSView()
        let header = NSStackView(views: [source, refreshButton, leadingSpace, heading, trailingSpace,
                                         inspectButton, rawButton, copyButton, infoButton])
        leadingSpace.widthAnchor.constraint(equalTo: trailingSpace.widthAnchor).isActive = true
        header.distribution = .fill
        header.alignment = .centerY
        header.spacing = 7
        heading.font = .systemFont(ofSize: NSFont.systemFontSize, weight: .semibold)
        heading.lineBreakMode = .byTruncatingTail
        heading.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
        inspectButton.keyEquivalent = "\r"
        infoButton.setButtonType(.toggle)
        rawButton.setButtonType(.toggle)

        let dropHint = HistoryDialogs.note(settingsText("Drop files, images, or text on the list to inspect their formats."))
        status.font = .systemFont(ofSize: NSFont.smallSystemFontSize, weight: .medium)
        status.textColor = .secondaryLabelColor
        status.lineBreakMode = .byTruncatingTail
        status.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
        let sidebar = NSStackView(views: [status, itemScroll, dropHint])
        sidebar.orientation = .vertical
        sidebar.alignment = .leading
        sidebar.spacing = 8
        let width = sidebar.widthAnchor.constraint(equalTo: root.widthAnchor, multiplier: 0.18, constant: 101)
        width.priority = .defaultHigh
        NSLayoutConstraint.activate([
            sidebar.widthAnchor.constraint(greaterThanOrEqualToConstant: 205),
            sidebar.widthAnchor.constraint(lessThanOrEqualToConstant: 375),
            status.widthAnchor.constraint(equalTo: sidebar.widthAnchor),
            itemScroll.widthAnchor.constraint(equalTo: sidebar.widthAnchor),
            dropHint.widthAnchor.constraint(equalTo: sidebar.widthAnchor)
        ])

        let center = NSView()
        detailScroll.borderType = .noBorder
        details.textContainerInset = NSSize(width: 10, height: 14)
        prompt.setContentHuggingPriority(.init(1), for: .horizontal)
        prompt.setContentCompressionResistancePriority(.init(1), for: .horizontal)
        prompt.alignment = .center
        prompt.font = .systemFont(ofSize: 14, weight: .medium)
        for view in [detailScroll, prompt] {
            view.translatesAutoresizingMaskIntoConstraints = false
            center.addSubview(view)
        }
        NSLayoutConstraint.activate([
            detailScroll.topAnchor.constraint(equalTo: center.topAnchor),
            detailScroll.bottomAnchor.constraint(equalTo: center.bottomAnchor),
            detailScroll.leadingAnchor.constraint(equalTo: center.leadingAnchor),
            detailScroll.trailingAnchor.constraint(equalTo: center.trailingAnchor),
            prompt.centerYAnchor.constraint(equalTo: center.centerYAnchor),
            prompt.leadingAnchor.constraint(equalTo: center.leadingAnchor, constant: 18),
            prompt.trailingAnchor.constraint(equalTo: center.trailingAnchor, constant: -18)
        ])

        info.orientation = .vertical
        info.alignment = .leading
        info.spacing = 6
        let title = NSTextField(labelWithString: settingsText("Metadata"))
        title.font = .boldSystemFont(ofSize: 14)
        info.addArrangedSubview(title)
        info.setCustomSpacing(16, after: title)
        for (label, field) in [("Type Identifier", identifier), ("Item", item), ("Size", size), ("Description", descriptionLabel)] {
            let caption = HistoryDialogs.note(settingsText(label))
            field.isSelectable = true
            field.lineBreakMode = .byTruncatingMiddle
            field.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
            field.setAccessibilityLabel(caption.stringValue)
            info.addArrangedSubview(caption)
            info.addArrangedSubview(field)
            info.setCustomSpacing(14, after: field)
            field.widthAnchor.constraint(equalTo: info.widthAnchor).isActive = true
        }
        info.addArrangedSubview(NSView())
        let infoWidth = info.widthAnchor.constraint(equalToConstant: 212)
        infoWidth.priority = .init(999)
        infoWidth.isActive = true

        let body = NSStackView(views: [sidebar, center, info])
        body.distribution = .fill
        body.alignment = .top
        body.spacing = 14
        for pane in body.arrangedSubviews {
            pane.heightAnchor.constraint(equalTo: body.heightAnchor).isActive = true
        }
        for view in [header, body] {
            root.addSubview(view)
            view.translatesAutoresizingMaskIntoConstraints = false
            view.leadingAnchor.constraint(equalTo: root.leadingAnchor, constant: 14).isActive = true
            view.trailingAnchor.constraint(equalTo: root.trailingAnchor, constant: -14).isActive = true
        }
        NSLayoutConstraint.activate([
            width,
            header.topAnchor.constraint(equalTo: root.topAnchor, constant: 10),
            body.topAnchor.constraint(equalTo: header.bottomAnchor, constant: 12),
            body.bottomAnchor.constraint(equalTo: root.bottomAnchor, constant: -14)
        ])
    }

    func windowDidResize(_ notification: Notification) { updateInfoVisibility() }

    var showsInfo: Bool { !info.isHidden }

    func toggleInfo() {
        prefersInfo.toggle()
        updateInfoVisibility()
    }

    private func updateInfoVisibility() {
        let compact = (window?.contentView?.bounds.width ?? 0) < 840
        infoButton.isHidden = compact
        heading.isHidden = compact
        info.isHidden = compact || !prefersInfo
        infoButton.state = showsInfo ? .on : .off
    }

    func numberOfRows(in tableView: NSTableView) -> Int { entries.count }

    func tableViewSelectionDidChange(_ notification: Notification) { clearPreview() }

    func tableView(_ tableView: NSTableView, viewFor tableColumn: NSTableColumn?, row: Int) -> NSView? {
        guard entries.indices.contains(row) else { return nil }
        let entry = entries[row]
        let id = NSUserInterfaceItemIdentifier("format")
        let cell: NSTableCellView
        if let reused = tableView.makeView(withIdentifier: id, owner: nil) as? NSTableCellView {
            cell = reused
        } else {
            cell = NSTableCellView()
            cell.identifier = id
            let title = NSTextField(labelWithString: "")
            title.lineBreakMode = .byTruncatingMiddle
            let subtitle = NSTextField(labelWithString: "")
            subtitle.font = .systemFont(ofSize: NSFont.smallSystemFontSize)
            subtitle.textColor = .secondaryLabelColor
            subtitle.lineBreakMode = .byTruncatingTail
            for label in [title, subtitle] {
                cell.addSubview(label)
                label.translatesAutoresizingMaskIntoConstraints = false
                label.leadingAnchor.constraint(equalTo: cell.leadingAnchor, constant: 3).isActive = true
                label.trailingAnchor.constraint(equalTo: cell.trailingAnchor, constant: -3).isActive = true
            }
            title.topAnchor.constraint(equalTo: cell.topAnchor, constant: 3).isActive = true
            subtitle.topAnchor.constraint(equalTo: title.bottomAnchor, constant: 2).isActive = true
            cell.textField = title
        }
        cell.textField?.stringValue = entry.type.rawValue
        cell.toolTip = entry.type.rawValue
        (cell.subviews.last as? NSTextField)?.stringValue = settingsText("Item %lld", Int64(entry.item + 1))
        return cell
    }

    @objc private func switchSource() {
        if source.selectedSegment == 0 { showClipboard() } else { showDroppedItems() }
    }

    func showClipboard() {
        source.selectedSegment = 0
        refreshButton.isEnabled = true
        display(clipboard)
    }

    func showDroppedItems() {
        source.selectedSegment = 1
        refreshButton.isEnabled = false
        guard let drop, drop.board.changeCount == drop.generation else {
            let expired = drop != nil
            self.drop = nil
            display(nil)
            if expired { reportSourceChange() }
            return
        }
        display(drop.board)
    }

    @discardableResult
    func showDrop(_ pasteboard: NSPasteboard) -> Bool {
        let change = pasteboard.changeCount
        guard pasteboard.pasteboardItems?.contains(where: { !$0.types.isEmpty }) == true,
              pasteboard.changeCount == change else { return false }
        drop = (pasteboard, change)
        showDroppedItems()
        return !entries.isEmpty
    }

    private func display(_ pasteboard: NSPasteboard?) {
        generation = pasteboard?.changeCount ?? -1
        let items = pasteboard?.pasteboardItems ?? []
        entries = items.enumerated().flatMap { index, item in
            item.types.map { Entry(item: index, type: $0) }
        }
        status.stringValue = pasteboard == nil ? settingsText("Drag and Drop")
            : settingsText("%lld items · Change #%lld", Int64(items.count), Int64(generation))
        table.reloadData()
        if !entries.isEmpty {
            table.selectRowIndexes(IndexSet(integer: 0), byExtendingSelection: false)
            table.scrollRowToVisible(0)
        }
        clearPreview()
    }

    private func clearPreview() {
        preview = nil
        details.string = ""
        heading.stringValue = ""
        copyButton.isEnabled = false
        rawButton.isEnabled = false
        rawButton.state = .off
        size.stringValue = "—"
        prompt.isHidden = false
        let row = table.selectedRow
        inspectButton.isEnabled = entries.indices.contains(row)
        guard entries.indices.contains(row) else {
            for field in [identifier, item, descriptionLabel] { field.stringValue = "—"; field.toolTip = nil }
            prompt.stringValue = source.selectedSegment == 1
                ? settingsText("Drop files, images, or text on the list to inspect their formats.")
                : settingsText("No clipboard representations are available.")
            return
        }
        let entry = entries[row]
        identifier.stringValue = entry.type.rawValue
        item.stringValue = String(entry.item + 1)
        descriptionLabel.stringValue = UTType(entry.type.rawValue)?.localizedDescription ?? "—"
        identifier.toolTip = identifier.stringValue
        descriptionLabel.toolTip = descriptionLabel.stringValue
        prompt.stringValue = settingsText("Double-click a format or press Return to inspect it.")
    }

    @objc func inspectSelected() {
        let row = table.selectedRow
        guard entries.indices.contains(row) else { return }
        let dropped = source.selectedSegment == 1
        guard let pasteboard = dropped ? drop?.board : clipboard, pasteboard.changeCount == generation,
              !dropped || drop?.generation == generation else {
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
        clearPreview()
        prompt.isHidden = true
        guard let data = value else {
            details.string = settingsText("This representation is unavailable.")
            return
        }
        let result = InspectorPreview(data: data, type: entry.type)
        preview = result
        size.stringValue = settingsText("%lld bytes", Int64(result.byteCount))
        rawButton.isEnabled = result.decoded != nil
        rawButton.state = result.decoded == nil ? .on : .off
        updatePreview()
    }

    private var excerpt: String? {
        guard let preview else { return nil }
        return rawButton.state == .on ? preview.raw : preview.decoded
    }

    private func updatePreview() {
        guard let preview, let excerpt else { return }
        heading.stringValue = rawButton.state == .on ? settingsText("Raw Bytes") : preview.title
        copyButton.isEnabled = !excerpt.isEmpty
        details.font = .monospacedSystemFont(ofSize: rawButton.state == .on ? 11 : 13, weight: .regular)
        details.string = settingsText("%@\n%lld bytes", identifier.stringValue, Int64(preview.byteCount)) + "\n\n" + excerpt
        details.scrollToBeginningOfDocument(nil)
    }

    func copyPreview() {
        guard let excerpt, !excerpt.isEmpty else { return }
        clipboard.clearContents()
        clipboard.setString(excerpt, forType: .string)
    }

    private func reportSourceChange() {
        if source.selectedSegment == 1 {
            drop = nil
            display(nil)
            prompt.isHidden = true
            details.string = settingsText("The dropped data is no longer available. Drop it again to inspect its formats.")
        } else {
            showClipboard()
            prompt.isHidden = true
            details.string = settingsText("The clipboard changed. Select a format to inspect.")
        }
    }
}
