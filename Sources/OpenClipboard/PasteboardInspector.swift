import AppKit
import Carbon
import ClipboardCore
import UniformTypeIdentifiers

@MainActor
private final class InspectorFormatTable: NSTableView {
    var turnPage: ((Int) -> Bool)?

    override func keyDown(with event: NSEvent) {
        if event.modifierFlags.intersection([.command, .option, .control, .shift]).isEmpty,
           event.keyCode == kVK_LeftArrow || event.keyCode == kVK_RightArrow,
           turnPage?(event.keyCode == kVK_LeftArrow ? -1 : 1) == true { return }
        super.keyDown(with: event)
    }
}

@MainActor
private final class InspectorDropScrollView: NSScrollView {
    var onDrop: ((NSPasteboard, Bool) -> Bool)?
    var onDragChange: ((Bool) -> Void)?
    private var highlighted = false

    func registerInspectorTypes() {
        let standard: [NSPasteboard.PasteboardType] = [
            .fileURL, .URL, .string, .rtf, .rtfd, .html, .tabularText, .png, .tiff, .pdf,
            NSPasteboard.PasteboardType("NSFilenamesPboardType")
        ]
        let imageTypes = NSImage.imageTypes.map { NSPasteboard.PasteboardType($0) }
        let filePromises = NSFilePromiseReceiver.readableDraggedTypes.map { NSPasteboard.PasteboardType($0) }
        registerForDraggedTypes(Array(Set(standard + imageTypes + filePromises)))
    }

    private func highlight(_ active: Bool) {
        guard active != highlighted else { return }
        highlighted = active
        if active {
            wantsLayer = true
            layer?.borderColor = NSColor.controlAccentColor.cgColor
        }
        layer?.borderWidth = active ? 2 : 0
        onDragChange?(active)
    }

    override func draggingEntered(_ sender: any NSDraggingInfo) -> NSDragOperation {
        draggingUpdated(sender)
    }

    override func draggingUpdated(_ sender: any NSDraggingInfo) -> NSDragOperation {
        highlight(sender.draggingSourceOperationMask.contains(.copy))
        return highlighted ? .copy : []
    }

    override func draggingExited(_ sender: (any NSDraggingInfo)?) {
        highlight(false)
    }

    override func draggingEnded(_ sender: any NSDraggingInfo) {
        highlight(false)
    }

    override func performDragOperation(_ sender: any NSDraggingInfo) -> Bool {
        highlight(false)
        guard sender.draggingSourceOperationMask.contains(.copy) else { return false }
        return onDrop?(sender.draggingPasteboard, sender.draggingSource != nil) ?? false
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
        let typeCount: Int
    }

    private let formats = InspectorFormatTable()
    var table: NSTableView { formats }
    private let clipboard: NSPasteboard
    private var drop: (board: NSPasteboard, generation: Int, local: Bool)?
    private let itemScroll = InspectorDropScrollView()
    private let status = NSTextField(labelWithString: "")
    private var summary = ""
    private let heading = NSTextField(labelWithString: "")
    private let prompt = HistoryDialogs.note("")
    let details: NSTextView
    private let detailScroll: NSScrollView
    private let canvas = NSView()
    private let picture = NSImageView()
    private let caption = NSTextField(labelWithString: "")
    private lazy var previous = icon("chevron.left", "Previous Page") { [weak self] in self?.movePage(-1) }
    private lazy var next = icon("chevron.right", "Next Page") { [weak self] in self?.movePage(1) }
    private lazy var destinationButton = DialogActionButton("") { [weak self] in self?.openDestination() }
    private lazy var controls = NSStackView(views: [previous, caption, next, destinationButton])
    private var quickLook: FileClipPreview?
    private(set) var inspection: Task<Void, Never>?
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
        table.usesAutomaticRowHeights = true
        table.allowsEmptySelection = false
        table.dataSource = self
        table.delegate = self
        table.target = self
        table.doubleAction = #selector(inspectSelected)
        formats.turnPage = { [weak self] in self?.movePage($0) == true }
        table.columnAutoresizingStyle = .uniformColumnAutoresizingStyle
        table.autoresizingMask = .width
        table.setAccessibilityLabel(settingsText("Clipboard Formats"))
        itemScroll.documentView = table
        itemScroll.hasVerticalScroller = true
        itemScroll.registerInspectorTypes()
        itemScroll.onDrop = { [weak self] in self?.showDrop($0, local: $1) ?? false }
        itemScroll.onDragChange = { [weak self] in self?.showDropHint($0) }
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
        clearPreview()
        drop = nil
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

        let center = NSStackView(views: [canvas, controls])
        center.orientation = .vertical
        center.alignment = .centerX
        center.spacing = 8
        controls.alignment = .centerY
        controls.spacing = 8
        caption.textColor = .secondaryLabelColor
        caption.font = .monospacedDigitSystemFont(ofSize: NSFont.smallSystemFontSize, weight: .medium)
        picture.imageScaling = .scaleProportionallyDown
        for axis in [NSLayoutConstraint.Orientation.horizontal, .vertical] {
            picture.setContentCompressionResistancePriority(.init(1), for: axis)
            picture.setContentHuggingPriority(.init(1), for: axis)
        }
        detailScroll.borderType = .noBorder
        details.textContainerInset = NSSize(width: 10, height: 14)
        prompt.setContentHuggingPriority(.init(1), for: .horizontal)
        prompt.setContentCompressionResistancePriority(.init(1), for: .horizontal)
        prompt.alignment = .center
        for view in [detailScroll, picture, prompt] {
            view.translatesAutoresizingMaskIntoConstraints = false
            canvas.addSubview(view)
        }
        NSLayoutConstraint.activate([
            canvas.widthAnchor.constraint(equalTo: center.widthAnchor),
            detailScroll.topAnchor.constraint(equalTo: canvas.topAnchor),
            detailScroll.bottomAnchor.constraint(equalTo: canvas.bottomAnchor),
            detailScroll.leadingAnchor.constraint(equalTo: canvas.leadingAnchor),
            detailScroll.trailingAnchor.constraint(equalTo: canvas.trailingAnchor),
            picture.topAnchor.constraint(equalTo: canvas.topAnchor),
            picture.bottomAnchor.constraint(equalTo: canvas.bottomAnchor),
            picture.leadingAnchor.constraint(equalTo: canvas.leadingAnchor),
            picture.trailingAnchor.constraint(equalTo: canvas.trailingAnchor),
            prompt.centerYAnchor.constraint(equalTo: canvas.centerYAnchor),
            prompt.leadingAnchor.constraint(equalTo: canvas.leadingAnchor, constant: 18),
            prompt.trailingAnchor.constraint(equalTo: canvas.trailingAnchor, constant: -18)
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

    private func showDropHint(_ active: Bool) {
        status.stringValue = active ? uiText("Release to inspect formats") : summary
        status.textColor = active ? .controlAccentColor : .secondaryLabelColor
        table.setAccessibilityHelp(status.stringValue)
        if active {
            NSAccessibility.post(element: status, notification: .announcementRequested,
                                 userInfo: [.announcement: status.stringValue, .priority: NSAccessibilityPriorityLevel.medium.rawValue])
        }
    }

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
            let title = NSTextField(wrappingLabelWithString: "")
            title.lineBreakMode = .byCharWrapping
            let subtitle = NSTextField(labelWithString: "")
            subtitle.font = .systemFont(ofSize: NSFont.smallSystemFontSize)
            subtitle.textColor = .secondaryLabelColor
            subtitle.lineBreakMode = .byTruncatingTail
            for label in [title, subtitle] {
                cell.addSubview(label)
                label.translatesAutoresizingMaskIntoConstraints = false
                label.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
                label.leadingAnchor.constraint(equalTo: cell.leadingAnchor, constant: 3).isActive = true
                label.trailingAnchor.constraint(equalTo: cell.trailingAnchor, constant: -3).isActive = true
            }
            title.topAnchor.constraint(equalTo: cell.topAnchor, constant: 3).isActive = true
            subtitle.topAnchor.constraint(equalTo: title.bottomAnchor, constant: 2).isActive = true
            subtitle.bottomAnchor.constraint(equalTo: cell.bottomAnchor, constant: -5).isActive = true
            cell.textField = title
        }
        cell.textField?.stringValue = entry.type.rawValue
        cell.toolTip = entry.type.rawValue
        let count = entry.typeCount == 1 ? uiText("1 type") : uiText("%lld types", Int64(entry.typeCount))
        let subtitle = settingsText("Item %lld", Int64(entry.item + 1)) + " · " + count
        (cell.subviews.last as? NSTextField)?.stringValue = subtitle
        cell.setAccessibilityLabel(entry.type.rawValue + ", " + subtitle)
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
    func showDrop(_ pasteboard: NSPasteboard, local: Bool = false) -> Bool {
        let change = pasteboard.changeCount
        guard pasteboard.pasteboardItems?.contains(where: { !$0.types.isEmpty }) == true,
              pasteboard.changeCount == change else { return false }
        drop = (pasteboard, change, local)
        showDroppedItems()
        return !entries.isEmpty
    }

    private func display(_ pasteboard: NSPasteboard?) {
        generation = pasteboard?.changeCount ?? -1
        let items = pasteboard?.pasteboardItems ?? []
        entries = items.enumerated().flatMap { index, item in
            let types = item.types
            return types.map { Entry(item: index, type: $0, typeCount: types.count) }
        }
        if pasteboard == nil {
            summary = settingsText("Drag and Drop")
        } else if items.count == 1 {
            summary = settingsText("1 item · Change #%lld", Int64(generation))
        } else {
            summary = settingsText("%lld items · Change #%lld", Int64(items.count), Int64(generation))
        }
        showDropHint(false)
        table.reloadData()
        if !entries.isEmpty {
            table.selectRowIndexes(IndexSet(integer: 0), byExtendingSelection: false)
            table.scrollRowToVisible(0)
        }
        clearPreview()
    }

    private func showPrompt(_ title: String, _ detail: String? = nil) {
        let style = NSMutableParagraphStyle()
        style.alignment = .center
        style.paragraphSpacing = 6
        let text = NSMutableAttributedString(string: title, attributes: [
            .font: NSFont.systemFont(ofSize: 16, weight: .semibold), .foregroundColor: NSColor.labelColor,
            .paragraphStyle: style
        ])
        if let detail {
            text.append(NSAttributedString(string: "\n" + detail, attributes: [
                .font: NSFont.systemFont(ofSize: 13), .foregroundColor: NSColor.secondaryLabelColor,
                .paragraphStyle: style
            ]))
        }
        prompt.attributedStringValue = text
        prompt.isHidden = false
    }

    private func clearPreview() {
        inspection?.cancel()
        inspection = nil
        closeQuickLook()
        picture.image = nil
        picture.isHidden = true
        controls.isHidden = true
        detailScroll.isHidden = false
        preview = nil
        details.string = ""
        heading.stringValue = ""
        copyButton.isEnabled = false
        rawButton.isEnabled = false
        rawButton.state = .off
        size.stringValue = "—"
        let row = table.selectedRow
        inspectButton.isEnabled = entries.indices.contains(row)
        guard entries.indices.contains(row) else {
            for field in [identifier, item, descriptionLabel] { field.stringValue = "—"; field.toolTip = nil }
            if source.selectedSegment == 1 {
                showPrompt(uiText("No dropped items"), uiText("Drag files, images, or text onto the format list."))
            } else {
                showPrompt(uiText("The clipboard is empty"), uiText("Copy something, then click Refresh."))
            }
            return
        }
        let entry = entries[row]
        identifier.stringValue = entry.type.rawValue
        item.stringValue = String(entry.item + 1)
        descriptionLabel.stringValue = UTType(entry.type.rawValue)?.localizedDescription ?? "—"
        identifier.toolTip = identifier.stringValue
        descriptionLabel.toolTip = descriptionLabel.stringValue
        showPrompt(uiText("Inspect a format"), settingsText("Double-click a format or press Return to inspect it."))
    }

    @objc func inspectSelected() { inspect(page: 1) }

    private func inspect(page: Int) {
        let row = table.selectedRow
        guard entries.indices.contains(row), inspection == nil else { return }
        let dropped = source.selectedSegment == 1
        guard let pasteboard = dropped ? drop?.board : clipboard, pasteboard.changeCount == generation,
              !dropped || drop?.generation == generation else {
            reportSourceChange()
            return
        }
        let entry = entries[row]
        let version = generation
        let request = InspectorReader.Request(name: pasteboard.name.rawValue, generation: version, item: entry.item,
                                              format: entry.type.rawValue, localDrag: dropped && drop?.local == true)
        clearPreview()
        inspectButton.isEnabled = false
        showPrompt(settingsText("Preparing preview…"))
        inspection = Task(priority: .userInitiated) { [weak self] in
            let result = await InspectorReader.shared.read(request, page: page)
            guard !Task.isCancelled, let self else { return }
            self.inspection = nil
            guard pasteboard.changeCount == version else {
                self.reportSourceChange()
                return
            }
            self.prompt.isHidden = true
            self.inspectButton.isEnabled = true
            guard let result else {
                self.details.string = settingsText("This representation is unavailable.")
                return
            }
            self.preview = result
            self.size.stringValue = settingsText("%lld bytes", Int64(result.byteCount))
            self.rawButton.isEnabled = result.decoded != nil || result.artwork != nil
            self.rawButton.state = self.rawButton.isEnabled ? .off : .on
            self.updatePreview()
        }
    }

    private var excerpt: String? {
        guard let preview else { return nil }
        return rawButton.state == .on ? preview.raw : preview.decoded
    }

    private func updatePreview() {
        guard let preview else { return }
        closeQuickLook()
        let raw = rawButton.state == .on
        let artwork = raw ? nil : preview.artwork
        let destination = raw ? nil : preview.destination
        heading.stringValue = raw ? settingsText("Raw Bytes") : preview.title
        controls.isHidden = artwork == nil && destination == nil
        previous.isHidden = artwork?.isPDF != true
        next.isHidden = previous.isHidden
        caption.isHidden = artwork == nil
        destinationButton.isHidden = destination == nil
        detailScroll.isHidden = artwork != nil
        picture.isHidden = artwork == nil
        let label = settingsText(artwork == nil ? "Copy Preview" : "Copy Preview as Image")
        copyButton.toolTip = label
        copyButton.setAccessibilityLabel(label)
        if let artwork {
            let image = artwork.image
            picture.image = NSImage(cgImage: image, size: NSSize(width: image.width, height: image.height))
            previous.isEnabled = artwork.page > 1
            next.isEnabled = artwork.page < artwork.pageCount
            caption.stringValue = artwork.isPDF
                ? settingsText("Page %lld of %lld", Int64(artwork.page), Int64(artwork.pageCount))
                : settingsText("%lld × %lld pixels", Int64(image.width), Int64(image.height))
            picture.setAccessibilityLabel(preview.title + ", " + caption.stringValue)
            details.string = ""
            copyButton.isEnabled = true
            return
        }
        picture.image = nil
        if let destination {
            destinationButton.title = settingsText(destination.isFileURL ? "Quick Look" : "Open in Browser")
        }
        guard let excerpt else { return }
        copyButton.isEnabled = !excerpt.isEmpty
        details.font = .monospacedSystemFont(ofSize: raw ? 11 : 13, weight: .regular)
        details.string = settingsText("%@\n%lld bytes", identifier.stringValue, Int64(preview.byteCount)) + "\n\n" + excerpt
        details.scrollToBeginningOfDocument(nil)
    }

    @discardableResult
    private func movePage(_ delta: Int) -> Bool {
        guard rawButton.state == .off, let artwork = preview?.artwork, artwork.isPDF else { return false }
        if (1...artwork.pageCount).contains(artwork.page + delta) { inspect(page: artwork.page + delta) }
        return true
    }

    private func openDestination() {
        guard rawButton.state == .off, let url = preview?.destination else { return }
        guard url.isFileURL else {
            NSWorkspace.shared.open(url)
            return
        }
        if quickLook != nil {
            closeQuickLook()
            return
        }
        let path = ClipboardRepresentation(type: NSPasteboard.PasteboardType.fileURL.rawValue, data: Data(url.absoluteString.utf8))
        guard let files = FilePreviewGroup(payload: .init(items: [.init(representations: [path])])) else { return }
        let view = FileClipPreview(frame: canvas.bounds, files: files)
        view.autoresizingMask = [.width, .height]
        canvas.addSubview(view)
        quickLook = view
        detailScroll.isHidden = true
        destinationButton.title = settingsText("Show File URL")
    }

    private func closeQuickLook() {
        guard let quickLook else { return }
        quickLook.close()
        quickLook.removeFromSuperview()
        self.quickLook = nil
        destinationButton.title = settingsText("Quick Look")
        detailScroll.isHidden = false
    }

    func copyPreview() {
        guard let preview else { return }
        let item = NSPasteboardItem()
        if rawButton.state == .off, let artwork = preview.artwork {
            guard let bytes = NSBitmapImageRep(cgImage: artwork.image).tiffRepresentation(using: .none, factor: 0),
                  item.setData(bytes, forType: .tiff) else { return }
        } else {
            guard let excerpt, !excerpt.isEmpty, item.setString(excerpt, forType: .string) else { return }
        }
        if preview.concealed { item.setData(Data(), forType: MacClipboard.concealedType) }
        clipboard.clearContents()
        clipboard.writeObjects([item])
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
