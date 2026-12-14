import AppKit
import ClipboardCore
import UniformTypeIdentifiers

/// A short-lived chooser for one smart-list condition. Searching and checking
/// rows work on metadata from one snapshot, including apps no longer installed.
@MainActor
final class SourceAppPicker: NSObject, NSTableViewDataSource, NSTableViewDelegate, NSSearchFieldDelegate {
    private let search = NSSearchField()
    private let table = AppTable()
    private let message = NSTextField(wrappingLabelWithString: "")
    private let count = NSTextField(labelWithString: "")
    private let selectAll = NSButton()
    private let deselectAll = NSButton()
    private weak var choose: NSButton?
    private let cancellation = HistorySearchCancellation()
    private var apps: [HistorySourceApp] = []
    private var results: [HistorySourceApp] = []
    private var selected: Set<String>
    private var checkedResults = 0
    private var committedQuery: String?
    private var markedSearchCheck: DispatchWorkItem?
    private var loading = true
    private var loadStatus: String? = settingsText("Loading source apps…")

    init(selectedIDs: [String]) {
        selected = Set(selectedIDs)
        super.init()
    }

    deinit { cancellation.cancel() }

    func present(in window: NSWindow, store: HistoryStore?, completion: @escaping ([String]) -> Void) {
        let dialog = ClipboardDialog(title: settingsText("Choose Source Apps"), primary: settingsText("Choose")) { [self] _ in
            guard !selected.isEmpty else { return false }
            completion(selected.sorted())
            return true
        }
        choose = dialog.primaryButton
        search.placeholderString = settingsText("Search apps by name or bundle ID")
        search.setAccessibilityLabel(search.placeholderString)
        search.delegate = self
        let column = NSTableColumn(identifier: NSUserInterfaceItemIdentifier("app"))
        column.resizingMask = .autoresizingMask
        table.addTableColumn(column)
        table.headerView = nil
        table.rowHeight = 42
        table.style = .inset
        table.delegate = self
        table.dataSource = self
        table.target = self
        table.action = #selector(clicked)
        table.setAccessibilityLabel(settingsText("Source App"))
        table.onToggle = { [weak self] row in self?.toggle(row) }
        table.onSelectAll = { [weak self] in self?.setAllResults(true) }
        let scroll = NSScrollView()
        scroll.documentView = table
        scroll.hasVerticalScroller = true
        scroll.autohidesScrollers = true
        scroll.borderType = .bezelBorder
        scroll.heightAnchor.constraint(equalToConstant: 268).isActive = true
        message.alignment = .center
        message.textColor = .secondaryLabelColor
        message.translatesAutoresizingMaskIntoConstraints = false
        scroll.addSubview(message)
        NSLayoutConstraint.activate([
            message.centerYAnchor.constraint(equalTo: scroll.centerYAnchor),
            message.centerXAnchor.constraint(equalTo: scroll.centerXAnchor),
            message.widthAnchor.constraint(equalTo: scroll.widthAnchor, constant: -40)
        ])

        let browse = NSButton(title: settingsText("Browse Applications…"), target: self, action: #selector(browseApps))
        for button in [selectAll, deselectAll] {
            button.bezelStyle = .rounded
            button.target = self
            button.action = #selector(changeAllResults(_:))
        }
        count.textColor = .secondaryLabelColor
        count.font = .systemFont(ofSize: NSFont.smallSystemFontSize)
        count.lineBreakMode = .byTruncatingTail
        count.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
        let footer = NSStackView(views: [selectAll, deselectAll, NSView(), count])
        footer.alignment = .centerY
        updateApps([])
        dialog.setContent([search, scroll, footer], firstResponder: search, accessoryButton: browse)
        dialog.present(parent: window)
        load(from: store)
    }

    private func load(from store: HistoryStore?) {
        let cancellation = self.cancellation
        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            let sources = try? store?.sourceApplications(cancellation: cancellation)
            guard !cancellation.isCancelled else { return }
            DispatchQueue.main.async { [weak self] in
                guard let self else { return }
                self.loading = false
                self.loadStatus = sources == nil && store != nil
                    ? settingsText("Could not load source apps. You can still browse for an app.")
                    : nil
                self.updateApps(sources ?? [])
            }
        }
    }

    // Preserve checked IDs not found in the current snapshot (including
    // manual IDs), and any selections made while the database was busy.
    private func updateApps(_ additions: [HistorySourceApp]) {
        var known = Dictionary(uniqueKeysWithValues: apps.map { ($0.bundleID, $0) })
        for app in additions where app.bundleID.rangeOfCharacter(from: .init(charactersIn: ",;，；")) == nil {
            if app.name != nil || known[app.bundleID] == nil { known[app.bundleID] = app }
        }
        for id in selected where known[id] == nil { known[id] = HistorySourceApp(bundleID: id, name: nil) }
        apps = known.values.sorted {
            let order = ($0.name ?? $0.bundleID).localizedStandardCompare($1.name ?? $1.bundleID)
            return order == .orderedSame ? $0.bundleID < $1.bundleID : order == .orderedAscending
        }
        committedQuery = nil
        filter()
    }

    func controlTextDidBeginEditing(_ notification: Notification) {
        guard let editor = search.currentEditor() as? NSTextView else { return }
        NotificationCenter.default.addObserver(self, selector: #selector(searchSelectionDidChange(_:)),
                                               name: NSTextView.didChangeSelectionNotification, object: editor)
    }

    @objc private func searchSelectionDidChange(_ notification: Notification) {
        guard let editor = notification.object as? NSTextView, editor === search.currentEditor(),
              editor.hasMarkedText() || !table.isEnabled else { return }
        filter()
    }

    func controlTextDidChange(_ obj: Notification) { filter() }

    func controlTextDidEndEditing(_ notification: Notification) {
        NotificationCenter.default.removeObserver(self, name: NSTextView.didChangeSelectionNotification, object: nil)
        markedSearchCheck?.cancel()
        markedSearchCheck = nil
        filter()
    }

    private func filter() {
        let editor = search.currentEditor() as? NSTextView
        if let editor, editor.hasMarkedText() {
            // Keep the committed rows, but don't apply a bulk change to them
            // while the user's search is still being composed.
            table.isEnabled = false
            updateCount()
            guard markedSearchCheck == nil else { return }
            let check = DispatchWorkItem { [weak self, weak editor] in
                guard let self else { return }
                markedSearchCheck = nil
                // AppKit can remove the last mark after the final notification.
                guard let editor, editor === search.currentEditor(), !editor.hasMarkedText(), !table.isEnabled else { return }
                filter()
            }
            markedSearchCheck = check
            DispatchQueue.main.async(execute: check)
            return
        }
        table.isEnabled = true
        defer { updateCount() }
        let query = (editor?.string ?? search.stringValue).trimmingCharacters(in: .whitespacesAndNewlines)
        guard query != committedQuery else { return }
        committedQuery = query
        selectAll.title = settingsText(query.isEmpty ? "Select All" : "Select All Results")
        deselectAll.title = settingsText(query.isEmpty ? "Deselect All" : "Deselect All Results")
        let focused = results.indices.contains(table.selectedRow) ? results[table.selectedRow].bundleID : nil
        results = query.isEmpty ? apps : apps.filter {
            $0.name?.localizedStandardContains(query) == true || $0.bundleID.localizedStandardContains(query)
        }
        checkedResults = query.isEmpty ? selected.count : results.reduce(0) {
            $0 + (selected.contains($1.bundleID) ? 1 : 0)
        }
        table.reloadData()
        if let focused, let row = results.firstIndex(where: { $0.bundleID == focused }) {
            table.selectRowIndexes(IndexSet(integer: row), byExtendingSelection: false)
            table.scrollRowToVisible(row)
        } else {
            table.deselectAll(nil)
            if !results.isEmpty { table.scrollRowToVisible(0) }
        }
        message.stringValue = loadStatus ?? (apps.isEmpty
            ? settingsText("No source apps yet. Copy something in an app or choose it below.")
            : settingsText("No matching apps"))
        message.isHidden = !results.isEmpty
    }

    func control(_ control: NSControl, textView: NSTextView, doCommandBy selector: Selector) -> Bool {
        guard !textView.hasMarkedText(), selector == #selector(NSResponder.moveDown(_:)) else { return false }
        if !table.isEnabled { filter() }
        guard !results.isEmpty else { return false }
        let row = max(0, table.selectedRow)
        table.window?.makeFirstResponder(table)
        table.selectRowIndexes(IndexSet(integer: row), byExtendingSelection: false)
        table.scrollRowToVisible(row)
        return true
    }

    func numberOfRows(in tableView: NSTableView) -> Int { results.count }

    func tableView(_ tableView: NSTableView, viewFor tableColumn: NSTableColumn?, row: Int) -> NSView? {
        guard results.indices.contains(row) else { return nil }
        let cell = tableView.makeView(withIdentifier: AppCell.reuseID, owner: self) as? AppCell ?? AppCell()
        let app = results[row]
        cell.update(app, checked: selected.contains(app.bundleID))
        cell.check.target = self
        cell.check.action = #selector(clicked)
        return cell
    }

    @objc private func clicked(_ sender: NSControl) {
        toggle(sender === table ? table.clickedRow : table.row(for: sender))
    }

    private func toggle(_ row: Int) {
        guard results.indices.contains(row) else { return }
        let id = results[row].bundleID
        if table.isEnabled {
            if selected.insert(id).inserted {
                checkedResults += 1
            } else {
                selected.remove(id)
                checkedResults -= 1
            }
        }
        let cell = table.view(atColumn: 0, row: row, makeIfNecessary: false) as? AppCell
        cell?.check.state = selected.contains(id) ? .on : .off
        updateCount()
    }

    @objc private func changeAllResults(_ sender: NSButton) {
        setAllResults(sender === selectAll)
    }

    private func setAllResults(_ checked: Bool) {
        guard (checked ? selectAll : deselectAll).isEnabled else { return }
        let ids = results.lazy.map(\.bundleID)
        if checked { selected.formUnion(ids) }
        else { selected.subtract(ids) }
        checkedResults = checked ? results.count : 0
        // Refresh only the existing checkboxes. Reloading the table would
        // restart icon work and disturb the focused row in long results.
        table.enumerateAvailableRowViews { row, _ in
            guard row.numberOfColumns > 0, let cell = row.view(atColumn: 0) as? AppCell else { return }
            cell.check.state = checked ? .on : .off
        }
        updateCount()
    }

    private func updateCount() {
        choose?.isEnabled = table.isEnabled && !selected.isEmpty
        selectAll.isEnabled = !loading && table.isEnabled && checkedResults < results.count
        deselectAll.isEnabled = !loading && table.isEnabled && checkedResults > 0
        if let committedQuery, !committedQuery.isEmpty {
            count.stringValue = settingsText("%lld of %lld selected · %lld total", Int64(checkedResults),
                                             Int64(results.count), Int64(selected.count))
        } else {
            count.stringValue = selected.count == 1 ? settingsText("1 app selected")
                : settingsText("%lld apps selected", Int64(selected.count))
        }
        count.toolTip = count.stringValue
    }

    @objc private func browseApps() {
        guard let window = search.window else { return }
        let panel = NSOpenPanel()
        panel.prompt = settingsText("Choose")
        panel.allowedContentTypes = [.applicationBundle]
        panel.allowsMultipleSelection = true
        panel.directoryURL = FileManager.default.urls(for: .applicationDirectory, in: .localDomainMask).first
        panel.beginSheetModal(for: window) { [weak self] response in
            guard response == .OK, let self else { return }
            let additions = panel.urls.compactMap { url -> HistorySourceApp? in
                guard let id = Bundle(url: url)?.bundleIdentifier else { return nil }
                return HistorySourceApp(bundleID: id, name: url.deletingPathExtension().lastPathComponent)
            }
            self.selected.formUnion(additions.map(\.bundleID))
            self.search.stringValue = ""
            self.updateApps(additions)
        }
    }
}

private final class AppTable: NSTableView {
    var onToggle: ((Int) -> Void)?
    var onSelectAll: (() -> Void)?

    override func selectAll(_ sender: Any?) { onSelectAll?() }

    override func performKeyEquivalent(with event: NSEvent) -> Bool {
        guard window?.firstResponder === self,
              event.modifierFlags.intersection([.command, .control, .option, .shift]) == .command,
              event.charactersIgnoringModifiers?.lowercased() == "a" else { return super.performKeyEquivalent(with: event) }
        if !event.isARepeat { selectAll(nil) }
        return true
    }

    override func keyDown(with event: NSEvent) {
        if event.charactersIgnoringModifiers == " ", event.modifierFlags.intersection([.command, .control, .option]).isEmpty {
            if !event.isARepeat { onToggle?(selectedRow) }
        } else {
            super.keyDown(with: event)
        }
    }
}

private final class AppCell: NSTableCellView {
    static let reuseID = NSUserInterfaceItemIdentifier("SourceApp")
    let check = NSButton(checkboxWithTitle: "", target: nil, action: nil)
    private let icon = NSImageView()
    private let name = NSTextField(labelWithString: "")
    private let bundle = NSTextField(labelWithString: "")
    private var iconTask: Task<Void, Never>?

    init() {
        super.init(frame: .zero)
        identifier = Self.reuseID
        icon.imageScaling = .scaleProportionallyUpOrDown
        bundle.font = .systemFont(ofSize: NSFont.smallSystemFontSize)
        bundle.textColor = .secondaryLabelColor
        for label in [name, bundle] {
            label.lineBreakMode = .byTruncatingTail
            label.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
        }
        let labels = NSStackView(views: [name, bundle])
        labels.orientation = .vertical
        labels.alignment = .leading
        labels.spacing = 1
        let row = NSStackView(views: [check, icon, labels])
        row.alignment = .centerY
        row.spacing = 8
        row.translatesAutoresizingMaskIntoConstraints = false
        addSubview(row)
        NSLayoutConstraint.activate([
            icon.widthAnchor.constraint(equalToConstant: 28),
            icon.heightAnchor.constraint(equalTo: icon.widthAnchor),
            row.leadingAnchor.constraint(equalTo: leadingAnchor, constant: 4),
            row.trailingAnchor.constraint(lessThanOrEqualTo: trailingAnchor, constant: -4),
            row.centerYAnchor.constraint(equalTo: centerYAnchor)
        ])
    }

    required init?(coder: NSCoder) { nil }

    override func prepareForReuse() {
        super.prepareForReuse()
        iconTask?.cancel()
        icon.image = nil
    }

    func update(_ app: HistorySourceApp, checked: Bool) {
        check.state = checked ? .on : .off
        name.stringValue = app.name ?? app.bundleID
        bundle.stringValue = app.bundleID
        bundle.isHidden = name.stringValue == app.bundleID
        toolTip = bundle.isHidden ? app.bundleID : name.stringValue + "\n" + app.bundleID
        check.setAccessibilityLabel(toolTip)
        iconTask?.cancel()
        icon.image = NSImage(systemSymbolName: "app.dashed", accessibilityDescription: nil)
        iconTask = Task { [weak self] in
            guard let image = await HistorySourceIcons.shared.icon(for: app.bundleID), !Task.isCancelled else { return }
            self?.icon.image = NSImage(cgImage: image, size: NSSize(width: 28, height: 28))
        }
    }
}
