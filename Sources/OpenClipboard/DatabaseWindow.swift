import AppKit
import ClipboardCore

@MainActor
private final class DatabaseTable: NSTableView {
    var menuForRow: ((Int) -> NSMenu?)?

    override func menu(for event: NSEvent) -> NSMenu? {
        menuForRow?(row(at: convert(event.locationInWindow, from: nil)))
    }
}

@MainActor
private final class DatabaseSearchField: NSSearchField {
    var onFocus: (() -> Void)?

    override func becomeFirstResponder() -> Bool {
        guard super.becomeFirstResponder() else { return false }
        onFocus?()
        return true
    }
}

@MainActor
final class DatabaseWindowController: NSWindowController, NSWindowDelegate, NSSearchFieldDelegate,
    NSTableViewDataSource, NSTableViewDelegate, NSToolbarDelegate {
    var onArchive: ((Bool) -> Void)?
    var onImportPasteNow: (() -> Void)?
    var onExportPasteNow: (() -> Void)?
    var onExportCollection: ((HistoryFilter) -> Void)?
    var onImportTextFile: ((HistoryFilter) -> Void)?
    var onPreview: ((ClipSummary) -> Void)?
    var onDelete: (([Int64]) -> Void)?
    var onUndoDelete: (() -> Void)?
    var onClose: (() -> Void)?
    var pinnedListName = "📌"

    enum Scope: Int, CaseIterable {
        case recordID, text, content

        var title: String {
            switch self {
            case .recordID: return uiText("Record ID")
            case .text: return uiText("Text")
            case .content: return uiText("Content or Source")
            }
        }

        func query(_ input: String) -> DatabaseSearch {
            if self == .text { return .text(input) }
            let value = input.trimmingCharacters(in: .whitespacesAndNewlines)
            if value.lowercased().hasPrefix("id:") {
                return .exactID(Int64(value.dropFirst(3).trimmingCharacters(in: .whitespaces)) ?? 0)
            }
            if value.hasPrefix("#"), let id = Int64(value.dropFirst()) { return .exactID(id) }
            return self == .recordID ? .recordID(value) : .content(value)
        }
    }

    private enum Column: String, CaseIterable {
        case id, text, timestamp, textLength, list

        var title: String {
            switch self {
            case .id: return uiText("Record ID")
            case .text: return uiText("Text")
            case .timestamp: return uiText("Timestamp")
            case .textLength: return uiText("Text Length")
            case .list: return uiText("List")
            }
        }

        var width: CGFloat {
            switch self {
            case .id: return 78
            case .text: return 320
            case .timestamp: return 186
            case .textLength: return 94
            case .list: return 136
            }
        }
    }

    private let store: HistoryStore
    private let table = DatabaseTable()
    private let scroll = NSScrollView()
    private let searchItem = NSSearchToolbarItem(itemIdentifier: .init("DatabaseSearch"))
    private let importItem = NSMenuToolbarItem(itemIdentifier: .init("DatabaseImport"))
    private let exportItem = NSMenuToolbarItem(itemIdentifier: .init("DatabaseExport"))
    private let previewItem = NSToolbarItem(itemIdentifier: .init("DatabasePreview"))
    private let scopes = NSSegmentedControl()
    private let scopeBar = NSStackView()
    private let placeholder = NSTextField(labelWithString: "")
    private let undoLabel = NSTextField(labelWithString: "")
    private let undoBar = NSStackView()
    private let dateFormatter: DateFormatter = {
        let formatter = DateFormatter()
        formatter.dateStyle = .medium
        formatter.timeStyle = .medium
        return formatter
    }()
    private var collection: HistorySection?
    private var committedSearch = ""
    private var orderedIDs: [Int64] = []
    private let pageSize = 100
    private var pages: [Int: [Int64: DatabaseRow]] = [:]
    private var pageRequests: [Int: Task<Void, Never>] = [:]
    private var request: Task<Void, Never>?
    private var loading: Bool { request != nil }

    init(store: HistoryStore, frameName: String? = nil) {
        self.store = store
        let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 1_024, height: 600),
                              styleMask: [.titled, .closable, .miniaturizable, .resizable],
                              backing: .buffered, defer: true)
        super.init(window: window)
        window.title = uiText("Clipboard Database")
        window.minSize = NSSize(width: 670, height: 330)
        window.delegate = self
        window.isReleasedWhenClosed = false
        buildWindow(window)
        window.setContentSize(NSSize(width: 1_024, height: 600))
        if let frameName {
            if !window.setFrameUsingName(frameName) { window.center() }
            window.setFrameAutosaveName(frameName)
        } else {
            window.center()
        }
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) { fatalError("init(coder:) has not been implemented") }

    func present(collection: HistorySection? = nil) {
        guard let window else { return }
        setCollection(collection)
        NSApp.activate()
        window.makeKeyAndOrderFront(nil)
        refresh()
    }

    func updateCollection(_ sections: [HistorySection]) {
        guard let collection else { return }
        setCollection(sections.first { $0.filter == collection.filter })
    }

    func setCollection(_ section: HistorySection?) {
        let target: HistorySection?
        switch section?.filter {
        case .pinned, .list: target = section
        default: target = nil
        }
        guard collection != target else { return }
        let changedFilter = target?.filter != collection?.filter
        collection = target
        window?.title = target.map { uiText("Database View") + " - " + $0.tabTitle } ?? uiText("Clipboard Database")
        updateMenus()
        guard changedFilter else { return }
        resetRows()
        searchItem.searchField.stringValue = ""
        committedSearch = ""
        scopes.selectedSegment = Scope.recordID.rawValue
        updateScopeBar()
    }

    func refresh() {
        guard window?.isVisible == true else { return }
        search(keepingSelection: true)
    }

    func windowWillClose(_ notification: Notification) {
        resetRows()
        onClose?()
    }

    private func resetRows() {
        request?.cancel()
        request = nil
        discardPages()
        orderedIDs.removeAll()
        table.deselectAll(nil)
        table.reloadData()
        window?.subtitle = ""
        placeholder.isHidden = true
        previewItem.isEnabled = false
    }

    func setUndoCount(_ count: Int, includesHiddenClips: Bool = false) {
        undoBar.isHidden = count == 0
        if includesHiddenClips {
            undoLabel.stringValue = count == 1 ? uiText("Clip removed from History")
                : uiText("%lld clips removed from History", Int64(count))
        } else {
            undoLabel.stringValue = count == 1 ? uiText("Clip deleted") : uiText("%lld clips deleted", Int64(count))
        }
    }

    private func buildWindow(_ window: NSWindow) {
        let content = NSStackView(views: [scopeBar, scroll, undoBar])
        content.orientation = .vertical
        content.alignment = .leading
        content.spacing = 0
        window.contentView = content
        for bar in [scopeBar, scroll, undoBar] {
            bar.widthAnchor.constraint(equalTo: content.widthAnchor).isActive = true
        }
        configureTable()
        buildToolbar(window)
        let inset = NSEdgeInsets(top: 6, left: 15, bottom: 6, right: 15)
        scopes.segmentCount = Scope.allCases.count
        for scope in Scope.allCases { scopes.setLabel(scope.title, forSegment: scope.rawValue) }
        scopes.selectedSegment = Scope.recordID.rawValue
        scopes.trackingMode = .selectOne
        scopes.target = self
        scopes.action = #selector(changeSearchMode)
        scopes.setAccessibilityLabel(uiText("Search in"))
        scopeBar.addArrangedSubview(NSTextField(labelWithString: uiText("Search in")))
        scopeBar.addArrangedSubview(scopes)
        scopeBar.addArrangedSubview(NSView())
        scopeBar.edgeInsets = inset
        scopeBar.isHidden = true
        undoBar.addArrangedSubview(undoLabel)
        undoBar.addArrangedSubview(NSButton(title: uiText("Undo"), target: self, action: #selector(undoDeletion)))
        undoBar.addArrangedSubview(NSView())
        undoBar.edgeInsets = inset
        undoBar.isHidden = true

        placeholder.translatesAutoresizingMaskIntoConstraints = false
        placeholder.textColor = .secondaryLabelColor
        placeholder.isHidden = true
        content.addSubview(placeholder)
        NSLayoutConstraint.activate([
            placeholder.centerXAnchor.constraint(equalTo: scroll.centerXAnchor),
            placeholder.centerYAnchor.constraint(equalTo: scroll.centerYAnchor)
        ])
        window.initialFirstResponder = table
    }

    private func configureTable() {
        for column in Column.allCases {
            let header = NSTableColumn(identifier: NSUserInterfaceItemIdentifier(column.rawValue))
            header.title = column.title
            header.width = column.width
            header.minWidth = column == .text ? 100 : min(column.width, 74)
            header.resizingMask = [.text, .list].contains(column)
                ? [.autoresizingMask, .userResizingMask] : [.userResizingMask]
            if column != .id {
                header.sortDescriptorPrototype = NSSortDescriptor(key: column.rawValue, ascending: column != .timestamp)
            }
            table.addTableColumn(header)
        }
        table.sortDescriptors = [NSSortDescriptor(key: Column.timestamp.rawValue, ascending: false)]
        table.autoresizingMask = .width
        table.columnAutoresizingStyle = .reverseSequentialColumnAutoresizingStyle
        table.allowsMultipleSelection = true
        table.usesAlternatingRowBackgroundColors = true
        table.style = .inset
        table.rowHeight = 24
        table.dataSource = self
        table.delegate = self
        table.menuForRow = { [weak self] row in self?.menu(forRow: row) }
        table.setAccessibilityLabel(uiText("Clipboard Database Entries"))
        scroll.documentView = table
        scroll.hasVerticalScroller = true
        scroll.hasHorizontalScroller = false
        scroll.autohidesScrollers = true
        scroll.contentView.postsBoundsChangedNotifications = true
        NotificationCenter.default.addObserver(self, selector: #selector(visibleRowsChanged),
                                               name: NSView.boundsDidChangeNotification, object: scroll.contentView)
    }

    private func buildToolbar(_ window: NSWindow) {
        let toolbar = NSToolbar(identifier: "OpenClipboardDatabase")
        toolbar.delegate = self
        toolbar.displayMode = .iconOnly
        window.toolbarStyle = .unified
        let field = DatabaseSearchField()
        field.onFocus = { [weak self] in self?.scopeBar.isHidden = false }
        field.delegate = self
        field.target = self
        field.action = #selector(commitSearch)
        field.placeholderString = uiText("Search items")
        field.setAccessibilityLabel(uiText("Search items"))
        searchItem.searchField = field
        searchItem.preferredWidthForSearchField = 245
        importItem.image = NSImage(systemSymbolName: "square.and.arrow.down.on.square", accessibilityDescription: nil)
        exportItem.image = NSImage(systemSymbolName: "square.and.arrow.up.on.square", accessibilityDescription: nil)
        importItem.label = uiText("Import…")
        exportItem.label = uiText("Export…")
        previewItem.label = uiText("Preview")
        previewItem.toolTip = previewItem.label
        previewItem.image = NSImage(systemSymbolName: "eye", accessibilityDescription: previewItem.label)
        previewItem.target = self
        previewItem.action = #selector(previewSelected)
        previewItem.autovalidates = false
        previewItem.isEnabled = false
        updateMenus()
        window.toolbar = toolbar
    }

    func toolbarDefaultItemIdentifiers(_ toolbar: NSToolbar) -> [NSToolbarItem.Identifier] {
        [.flexibleSpace, importItem.itemIdentifier, exportItem.itemIdentifier, previewItem.itemIdentifier,
         searchItem.itemIdentifier]
    }

    func toolbarAllowedItemIdentifiers(_ toolbar: NSToolbar) -> [NSToolbarItem.Identifier] {
        toolbarDefaultItemIdentifiers(toolbar)
    }

    func toolbar(_ toolbar: NSToolbar, itemForItemIdentifier identifier: NSToolbarItem.Identifier,
                 willBeInsertedIntoToolbar flag: Bool) -> NSToolbarItem? {
        [importItem, exportItem, previewItem, searchItem].first { $0.itemIdentifier == identifier }
    }

    private func item(_ title: String, _ action: Selector) -> NSMenuItem {
        let command = NSMenuItem(title: title, action: action, keyEquivalent: "")
        command.target = self
        return command
    }

    private func updateMenus() {
        let imports = NSMenu()
        let exports = NSMenu()
        let target = collection?.tabTitle
        let textTitle = target.map { uiText("Import Text Lines into “%@”…", $0) } ?? uiText("Import Text Lines…")
        imports.addItem(item(textTitle, #selector(importTextFile)))
        imports.addItem(.separator())
        imports.addItem(item(uiText("Import from PasteNow…"), #selector(importPasteNow)))
        imports.addItem(item(uiText("Import Archive…"), #selector(importArchive)))
        if let target {
            exports.addItem(item(uiText("Export “%@” as JSON…", target), #selector(exportCollection)))
            exports.addItem(.separator())
        }
        let jsonTitle = target == nil ? uiText("Export for PasteNow…") : uiText("Export Entire Database as JSON…")
        let archiveTitle = target == nil ? uiText("Export Archive…") : uiText("Export Entire Database…")
        exports.addItem(item(jsonTitle, #selector(exportPasteNow)))
        exports.addItem(item(archiveTitle, #selector(exportArchive)))
        importItem.menu = imports
        exportItem.menu = exports
        importItem.toolTip = importItem.label
        exportItem.toolTip = exportItem.label
    }

    @objc private func importTextFile() { onImportTextFile?(collection?.filter ?? .all) }
    @objc private func importArchive() { onArchive?(true) }
    @objc private func exportArchive() { onArchive?(false) }
    @objc private func importPasteNow() { onImportPasteNow?() }
    @objc private func exportPasteNow() { onExportPasteNow?() }
    @objc private func exportCollection() {
        if let collection { onExportCollection?(collection.filter) }
    }

    func controlTextDidBeginEditing(_ notification: Notification) { scopeBar.isHidden = false }
    func controlTextDidEndEditing(_ notification: Notification) { updateScopeBar() }

    func controlTextDidChange(_ notification: Notification) {
        guard !isComposing else { return }
        search(keepingSelection: false, delay: true)
    }

    private var isComposing: Bool {
        (searchItem.searchField.currentEditor() as? NSTextView)?.hasMarkedText() == true
    }

    private func updateScopeBar() {
        let field = searchItem.searchField
        scopeBar.isHidden = field.stringValue.isEmpty && field.currentEditor() == nil
    }

    @objc private func commitSearch() {
        guard !isComposing else { return }
        updateScopeBar()
        search(keepingSelection: false)
    }

    @objc private func changeSearchMode() {
        window?.makeFirstResponder(searchItem.searchField)
        commitSearch()
    }

    func tableView(_ tableView: NSTableView, sortDescriptorsDidChange oldDescriptors: [NSSortDescriptor]) {
        search(keepingSelection: true, scrollToStart: true)
    }

    private var selectedIDs: [Int64] {
        table.selectedRowIndexes.compactMap { orderedIDs.indices.contains($0) ? orderedIDs[$0] : nil }
    }

    func tableViewSelectionDidChange(_ notification: Notification) { updatePreview() }

    private func updatePreview() {
        previewItem.isEnabled = !loading && table.numberOfSelectedRows == 1 && row(at: table.selectedRow) != nil
    }

    @objc private func previewSelected() {
        guard !loading, table.numberOfSelectedRows == 1, let entry = row(at: table.selectedRow) else { return }
        onPreview?(entry.clip)
    }

    func menu(forRow row: Int) -> NSMenu? {
        guard !loading, orderedIDs.indices.contains(row) else { return nil }
        if !table.isRowSelected(row) {
            table.selectRowIndexes(IndexSet(integer: row), byExtendingSelection: false)
        }
        let selection = selectedIDs
        guard !selection.isEmpty else { return nil }
        let menu = NSMenu()
        let title = collection == nil ? uiText("Delete") : uiText("Delete from the database and all lists")
        let delete = item(title, #selector(deleteClips(_:)))
        delete.representedObject = selection
        delete.toolTip = uiText("Delete from the database and all lists")
        menu.addItem(delete)
        return menu
    }

    @objc private func deleteClips(_ sender: NSMenuItem) {
        guard !loading, let selection = sender.representedObject as? [Int64],
              !selection.isEmpty, selection == selectedIDs else { return }
        onDelete?(selection)
    }

    @objc private func undoDeletion() { onUndoDelete?() }

    func numberOfRows(in tableView: NSTableView) -> Int { orderedIDs.count }

    private func row(at index: Int) -> DatabaseRow? {
        guard orderedIDs.indices.contains(index) else { return nil }
        return pages[index / pageSize]?[orderedIDs[index]]
    }

    func tableView(_ tableView: NSTableView, viewFor tableColumn: NSTableColumn?, row index: Int) -> NSView? {
        guard let identifier = tableColumn?.identifier, let column = Column(rawValue: identifier.rawValue),
              orderedIDs.indices.contains(index) else { return nil }
        let field: NSTextField
        if let reusable = tableView.makeView(withIdentifier: identifier, owner: nil) as? NSTextField {
            field = reusable
        } else {
            field = NSTextField(labelWithString: "")
            field.identifier = identifier
            field.lineBreakMode = .byTruncatingTail
            field.maximumNumberOfLines = 1
            field.font = [.id, .textLength].contains(column) ? .monospacedDigitSystemFont(ofSize: 13, weight: .regular)
                : .systemFont(ofSize: 13)
        }
        field.toolTip = nil
        guard let row = row(at: index) else {
            field.stringValue = column == .id ? String(orderedIDs[index]) : ""
            loadDetails(page: index / pageSize)
            return field
        }
        let clip = row.clip
        switch column {
        case .id:
            field.stringValue = String(clip.id)
            field.toolTip = [clip.kind.label, clip.sourceApp ?? clip.sourceBundleID,
                             ByteCountFormatter.string(fromByteCount: Int64(clip.byteCount), countStyle: .file)]
                .compactMap { $0 }.joined(separator: " · ")
        case .text:
            field.stringValue = row.text ?? ""
            field.toolTip = row.text
        case .timestamp: field.stringValue = dateFormatter.string(from: clip.createdAt)
        case .textLength: field.stringValue = String(row.textLength)
        case .list:
            field.stringValue = row.listNames
            field.toolTip = row.listNames
        }
        return field
    }

    private func search(keepingSelection: Bool, scrollToStart: Bool = false, delay: Bool = false) {
        request?.cancel()
        let field = searchItem.searchField
        let scope = Scope(rawValue: scopes.selectedSegment) ?? .recordID
        let query = scope.query(isComposing ? committedSearch : field.stringValue)
        if !isComposing { committedSearch = field.stringValue }
        if case .exactID(let id) = query, id <= 0 {
            resetRows()
            showPlaceholder(uiText("Enter a positive clip ID."))
            return
        }
        let sort = table.sortDescriptors.compactMap { descriptor -> DatabaseSort? in
            guard let key = descriptor.key, let column = DatabaseSort.Column(rawValue: key) else { return nil }
            return DatabaseSort(column, ascending: descriptor.ascending)
        }
        let filter = collection?.filter ?? .all
        let listID: Int64?
        if case .list(let id) = filter { listID = id } else { listID = nil }
        let top = keepingSelection && !scrollToStart ? visibleRows.location : 0
        let size = pageSize
        let offset = orderedIDs.indices.contains(top) ? (top / size) * size : 0
        let store = store
        let pinned = pinnedListName
        previewItem.isEnabled = false
        if orderedIDs.isEmpty { showPlaceholder(uiText("Loading clips…")) }
        request = Task { [weak self] in
            do {
                if delay { try await Task.sleep(for: .milliseconds(140)) }
                let page = try await Self.read { cancellation in
                    try store.databasePage(search: query, listID: listID, pinnedOnly: filter == .pinned,
                                           pinnedListName: pinned, sort: sort, offset: offset, limit: size,
                                           cancellation: cancellation)
                }
                guard let self, !Task.isCancelled else { return }
                self.render(page, keepingSelection: keepingSelection, scrollToStart: scrollToStart || !keepingSelection)
            } catch {
                guard !Task.isCancelled else { return }
                self?.resetRows()
                self?.showPlaceholder(uiText("Could not read clipboard history."))
            }
        }
    }

    nonisolated private static func read<T: Sendable>(
        _ work: @escaping @Sendable (HistorySearchCancellation) throws -> T
    ) async throws -> T {
        let cancellation = HistorySearchCancellation()
        return try await withTaskCancellationHandler {
            try await Task.detached(priority: .userInitiated) { try work(cancellation) }.value
        } onCancel: {
            cancellation.cancel()
        }
    }

    private func showPlaceholder(_ text: String) {
        placeholder.isHidden = false
        placeholder.stringValue = text
    }

    private func render(_ page: DatabasePage, keepingSelection: Bool, scrollToStart: Bool) {
        let selection = keepingSelection ? Set(selectedIDs) : []
        request = nil
        discardPages()
        orderedIDs = page.orderedIDs
        pages[page.offset / pageSize] = Dictionary(uniqueKeysWithValues: page.rows.map { ($0.clip.id, $0) })
        window?.subtitle = uiText("%lld items", Int64(page.total))
        placeholder.isHidden = true
        if page.total == 0 { showPlaceholder(uiText("No clips match.")) }
        table.reloadData()
        let indexes = selection.isEmpty ? IndexSet() : IndexSet(orderedIDs.indices.filter { selection.contains(orderedIDs[$0]) })
        table.selectRowIndexes(indexes, byExtendingSelection: false)
        if scrollToStart && page.total > 0 { table.scrollRowToVisible(0) }
        visibleRowsChanged()
        updatePreview()
    }

    private var visibleRows: NSRange { table.rows(in: table.visibleRect) }

    private func discardPages() {
        pageRequests.values.forEach { $0.cancel() }
        pageRequests.removeAll()
        pages.removeAll()
    }

    /// Keep one neighboring page on either side, and cancel reads skipped during fast scrolling.
    @objc private func visibleRowsChanged() {
        let range = visibleRows
        guard orderedIDs.indices.contains(range.location), range.length > 0 else { return }
        let first = range.location / pageSize
        let last = (NSMaxRange(range) - 1) / pageSize
        let nearby = (first - 1)...(last + 1)
        for index in pages.keys where !nearby.contains(index) { pages[index] = nil }
        for index in pageRequests.keys where !nearby.contains(index) {
            pageRequests.removeValue(forKey: index)?.cancel()
        }
        for index in first...last { loadDetails(page: index) }
    }

    private func loadDetails(page: Int) {
        let start = page * pageSize
        guard orderedIDs.indices.contains(start), pages[page] == nil, pageRequests[page] == nil else { return }
        let ids = Array(orderedIDs[start...].prefix(pageSize))
        let store = store
        let pinned = pinnedListName
        pageRequests[page] = Task { [weak self] in
            do {
                let rows = try await Self.read { try store.databaseRows(ids: ids, pinnedListName: pinned, cancellation: $0) }
                guard let self, !Task.isCancelled else { return }
                self.pageRequests[page] = nil
                self.pages[page] = Dictionary(uniqueKeysWithValues: rows.map { ($0.clip.id, $0) })
                self.table.reloadData(forRowIndexes: IndexSet(integersIn: start..<(start + ids.count)),
                                      columnIndexes: IndexSet(integersIn: 0..<self.table.numberOfColumns))
                self.updatePreview()
            } catch {
                guard let self, !Task.isCancelled else { return }
                self.pageRequests[page] = nil
                self.window?.subtitle = uiText("Could not read clipboard history.")
            }
        }
    }
}
