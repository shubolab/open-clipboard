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
    private weak var choose: NSButton?
    private let cancellation = HistorySearchCancellation()
    private var apps: [HistorySourceApp] = []
    private var results: [HistorySourceApp] = []
    private var selected: Set<String>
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
        count.textColor = .secondaryLabelColor
        let footer = NSStackView(views: [browse, NSView(), count])
        footer.alignment = .centerY
        dialog.setContent([search, scroll, footer], firstResponder: search)
        updateApps([])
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
        filter()
    }

    func controlTextDidChange(_ obj: Notification) { filter() }

    private func filter() {
        let focused = results.indices.contains(table.selectedRow) ? results[table.selectedRow].bundleID : nil
        let query = search.stringValue.trimmingCharacters(in: .whitespacesAndNewlines)
        results = query.isEmpty ? apps : apps.filter {
            $0.name?.localizedStandardContains(query) == true || $0.bundleID.localizedStandardContains(query)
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
        updateCount()
    }

    func control(_ control: NSControl, textView: NSTextView, doCommandBy selector: Selector) -> Bool {
        guard !textView.hasMarkedText(), selector == #selector(NSResponder.moveDown(_:)), !results.isEmpty else {
            return false
        }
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
        if !selected.insert(id).inserted { selected.remove(id) }
        let cell = table.view(atColumn: 0, row: row, makeIfNecessary: false) as? AppCell
        cell?.check.state = selected.contains(id) ? .on : .off
        updateCount()
    }

    private func updateCount() {
        choose?.isEnabled = !selected.isEmpty
        count.stringValue = selected.count == 1 ? settingsText("1 app selected")
            : settingsText("%lld apps selected", Int64(selected.count))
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
