import AppKit
import Carbon
import UniformTypeIdentifiers

@MainActor
final class ExcludedApplicationsView: NSView, NSTableViewDataSource, NSTableViewDelegate {
    private let preferences: AppPreferences
    private let list = ExclusionTable()
    var table: NSTableView { list }
    private let empty = NSTextField(labelWithString: settingsText("No apps excluded"))
    private let notice = NSTextField(labelWithString: "")
    private let actions = NSSegmentedControl()
    private let undoButton = NSButton(title: settingsText("Undo"), target: nil, action: nil)
    private var identifiers: [String] = []
    private var lastEdit: (ids: Set<String>, added: Bool)?

    init(preferences: AppPreferences) {
        self.preferences = preferences
        super.init(frame: .zero)
        let description = NSTextField(wrappingLabelWithString: settingsText("Copies from these apps are excluded from clipboard history."))
        let column = NSTableColumn(identifier: NSUserInterfaceItemIdentifier("app"))
        column.resizingMask = .autoresizingMask
        list.addTableColumn(column)
        list.headerView = nil
        list.style = .plain
        list.columnAutoresizingStyle = .lastColumnOnlyAutoresizingStyle
        list.rowHeight = 48
        list.allowsMultipleSelection = true
        list.allowsEmptySelection = true
        list.dataSource = self
        list.delegate = self
        list.onDelete = { [weak self] in self?.removeSelected() }
        list.setAccessibilityLabel(settingsText("Excluded app bundle IDs"))
        let scroll = NSScrollView()
        scroll.documentView = list
        scroll.hasVerticalScroller = true
        scroll.autohidesScrollers = true
        scroll.borderType = .bezelBorder
        empty.textColor = .secondaryLabelColor
        empty.translatesAutoresizingMaskIntoConstraints = false
        scroll.addSubview(empty)

        actions.segmentCount = 2
        actions.trackingMode = .momentary
        actions.target = self
        actions.action = #selector(changeApps)
        for (index, symbol) in ["plus", "minus"].enumerated() {
            let label = index == 0 ? settingsText("Choose Apps…") : settingsText("Remove Selected Apps")
            actions.setImage(NSImage(systemSymbolName: symbol, accessibilityDescription: label), forSegment: index)
            actions.setToolTip(label, forSegment: index)
            actions.setWidth(32, forSegment: index)
        }
        let manual = NSButton(title: settingsText("Add Identifiers…"), target: self, action: #selector(enterIdentifiers))
        undoButton.target = self
        undoButton.action = #selector(undoLastChange)
        notice.font = .systemFont(ofSize: NSFont.smallSystemFontSize)
        notice.textColor = .secondaryLabelColor
        notice.lineBreakMode = .byTruncatingTail
        notice.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
        let footer = NSStackView(views: [actions, manual, notice, NSView(), undoButton])
        footer.alignment = .centerY
        footer.spacing = 10
        for view in [description, scroll, footer] as [NSView] {
            view.translatesAutoresizingMaskIntoConstraints = false
            addSubview(view)
            view.leadingAnchor.constraint(equalTo: leadingAnchor, constant: 18).isActive = true
            view.trailingAnchor.constraint(equalTo: trailingAnchor, constant: -18).isActive = true
        }
        NSLayoutConstraint.activate([
            description.topAnchor.constraint(equalTo: topAnchor, constant: 12),
            scroll.topAnchor.constraint(equalTo: description.bottomAnchor, constant: 8),
            empty.centerXAnchor.constraint(equalTo: scroll.centerXAnchor),
            empty.centerYAnchor.constraint(equalTo: scroll.centerYAnchor),
            footer.topAnchor.constraint(equalTo: scroll.bottomAnchor, constant: 8),
            footer.bottomAnchor.constraint(equalTo: bottomAnchor, constant: -12)
        ])
        refresh()
    }

    required init?(coder: NSCoder) { nil }

    private var selectedIDs: Set<String> {
        Set(list.selectedRowIndexes.compactMap { identifiers.indices.contains($0) ? identifiers[$0] : nil })
    }

    func refresh() {
        let current = preferences.blockedBundleIDs
        // A quick exclusion or import can edit this set while Settings is open.
        // Only undo the portion of our last action that still applies.
        if var edit = lastEdit {
            if edit.added { edit.ids.formIntersection(current) }
            else { edit.ids.subtract(current) }
            lastEdit = edit.ids.isEmpty ? nil : edit
        }
        undoButton.isEnabled = lastEdit != nil
        empty.isHidden = !current.isEmpty
        if current != Set(identifiers) {
            let selected = selectedIDs
            identifiers = current.sorted()
            list.reloadData()
            select(selected, reveal: false)
        }
        updateRemoval()
    }

    private func select(_ ids: Set<String>, reveal: Bool) {
        let rows = IndexSet(identifiers.indices.filter { ids.contains(identifiers[$0]) })
        guard !rows.isEmpty else { list.deselectAll(nil); return }
        list.selectRowIndexes(rows, byExtendingSelection: false)
        if reveal, let first = rows.first { list.scrollRowToVisible(first) }
    }

    private static func parsedIDs(_ values: [String]) -> Set<String> {
        Set(values.flatMap { $0.components(separatedBy: .newlines) }
            .map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }.filter { !$0.isEmpty })
    }

    func addIdentifiers(_ values: [String]) {
        edit(Self.parsedIDs(values), adding: true)
    }

    func removeSelected() {
        edit(selectedIDs, adding: false)
    }

    @objc func undoLastChange() {
        refresh()
        guard let change = lastEdit else { return }
        lastEdit = nil
        edit(change.ids, adding: !change.added, undoing: true)
    }

    private func edit(_ ids: Set<String>, adding: Bool, undoing: Bool = false) {
        notice.stringValue = ""
        let current = preferences.blockedBundleIDs
        let changed = adding ? ids.subtracting(current) : ids.intersection(current)
        if !changed.isEmpty {
            if !undoing { lastEdit = (changed, adding) }
            preferences.blockedBundleIDs = adding ? current.union(changed) : current.subtracting(changed)
        }
        refresh()
        if adding, !ids.isEmpty { select(changed.isEmpty ? ids : changed, reveal: true) }
    }

    private func updateRemoval() {
        actions.setEnabled(list.numberOfSelectedRows > 0, forSegment: 1)
    }

    func tableViewSelectionDidChange(_ notification: Notification) { updateRemoval() }

    func numberOfRows(in tableView: NSTableView) -> Int { identifiers.count }

    func tableView(_ tableView: NSTableView, viewFor tableColumn: NSTableColumn?, row: Int) -> NSView? {
        guard identifiers.indices.contains(row) else { return nil }
        let cell = tableView.makeView(withIdentifier: ExcludedAppCell.reuseID, owner: self) as? ExcludedAppCell
            ?? ExcludedAppCell()
        cell.update(identifiers[row])
        return cell
    }

    @objc private func changeApps() {
        if actions.selectedSegment == 1 { removeSelected(); return }
        guard actions.selectedSegment == 0, let window else { return }
        let panel = NSOpenPanel()
        panel.prompt = settingsText("Exclude")
        panel.allowedContentTypes = [.applicationBundle]
        panel.allowsMultipleSelection = true
        panel.treatsFilePackagesAsDirectories = false
        panel.directoryURL = FileManager.default.urls(for: .applicationDirectory, in: .localDomainMask).first
        panel.beginSheetModal(for: window) { [weak self, weak panel] response in
            guard response == .OK, let urls = panel?.urls else { return }
            Task { [weak self] in
                let ids = await Task.detached(priority: .userInitiated) {
                    urls.compactMap { url in autoreleasepool { Bundle(url: url)?.bundleIdentifier } }
                }.value
                guard let self else { return }
                self.addIdentifiers(ids)
                if ids.count != urls.count {
                    self.notice.stringValue = settingsText("Could not read the bundle ID of one or more apps.")
                }
            }
        }
    }

    @objc private func enterIdentifiers() {
        guard let window else { return }
        let (editor, scroll) = HistoryDialogs.textEditor(string: "", height: 132, editable: true)
        editor.setAccessibilityLabel(settingsText("App bundle IDs"))
        let prompt = settingsText("Enter one app bundle ID per line.")
        let dialog = ClipboardDialog(title: settingsText("Add App Identifiers"), primary: settingsText("Exclude")) {
            [weak self] dialog in
            let ids = Self.parsedIDs([editor.string])
            let invalid = CharacterSet.whitespacesAndNewlines.union(.controlCharacters)
            guard !ids.isEmpty, ids.allSatisfy({ $0.rangeOfCharacter(from: invalid) == nil }) else {
                dialog.report(prompt)
                return false
            }
            self?.edit(ids, adding: true)
            return true
        }
        dialog.setContent([HistoryDialogs.note(prompt), scroll], firstResponder: editor)
        dialog.present(parent: window)
    }
}

private final class ExclusionTable: NSTableView {
    var onDelete: (() -> Void)?

    override func keyDown(with event: NSEvent) {
        if event.modifierFlags.intersection([.command, .option, .control, .shift]).isEmpty,
           event.keyCode == kVK_Delete || event.keyCode == kVK_ForwardDelete {
            if !event.isARepeat { onDelete?() }
            return
        }
        super.keyDown(with: event)
    }
}

private final class ExcludedAppCell: NSTableCellView {
    static let reuseID = NSUserInterfaceItemIdentifier("ExcludedApp")
    private let icon = NSImageView()
    private let title = NSTextField(labelWithString: "")
    private let subtitle = NSTextField(labelWithString: "")
    private var loading: Task<Void, Never>?

    init() {
        super.init(frame: .zero)
        identifier = Self.reuseID
        icon.imageScaling = .scaleProportionallyUpOrDown
        subtitle.font = .systemFont(ofSize: NSFont.smallSystemFontSize)
        subtitle.textColor = .secondaryLabelColor
        for label in [title, subtitle] {
            label.lineBreakMode = .byTruncatingTail
            label.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
        }
        let labels = NSStackView(views: [title, subtitle])
        labels.orientation = .vertical
        labels.alignment = .leading
        labels.spacing = 2
        let row = NSStackView(views: [icon, labels])
        row.alignment = .centerY
        row.spacing = 8
        row.translatesAutoresizingMaskIntoConstraints = false
        addSubview(row)
        NSLayoutConstraint.activate([
            icon.widthAnchor.constraint(equalToConstant: 32),
            icon.heightAnchor.constraint(equalTo: icon.widthAnchor),
            row.leadingAnchor.constraint(equalTo: leadingAnchor, constant: 8),
            row.trailingAnchor.constraint(lessThanOrEqualTo: trailingAnchor, constant: -8),
            row.centerYAnchor.constraint(equalTo: centerYAnchor)
        ])
    }

    required init?(coder: NSCoder) { nil }

    override func prepareForReuse() {
        super.prepareForReuse()
        loading?.cancel()
        loading = nil
        icon.image = nil
        subtitle.stringValue = ""
    }

    override func viewDidMoveToWindow() {
        super.viewDidMoveToWindow()
        updateVisibility()
    }

    override func viewDidHide() {
        super.viewDidHide()
        updateVisibility()
    }

    override func viewDidUnhide() {
        super.viewDidUnhide()
        updateVisibility()
    }

    func update(_ id: String) {
        loading?.cancel()
        loading = nil
        title.stringValue = id
        subtitle.stringValue = id
        subtitle.isHidden = true
        toolTip = id
        icon.image = NSImage(systemSymbolName: "app.dashed", accessibilityDescription: nil)
        updateVisibility()
    }

    private func updateVisibility() {
        guard window != nil, !isHiddenOrHasHiddenAncestor else {
            loading?.cancel()
            loading = nil
            return
        }
        let id = subtitle.stringValue
        guard loading == nil, !id.isEmpty else { return }
        loading = Task { [weak self] in
            let name = await HistorySourceIcons.shared.applicationName(for: id)
            let image = await HistorySourceIcons.shared.icon(for: id)
            guard !Task.isCancelled, let self else { return }
            if let name, !name.isEmpty, name != id {
                self.title.stringValue = name
                self.subtitle.isHidden = false
                self.toolTip = name + "\n" + id
            }
            if let image { self.icon.image = NSImage(cgImage: image, size: NSSize(width: 32, height: 32)) }
        }
    }
}

private extension HistorySourceIcons {
    func applicationName(for id: String) -> String? {
        guard !Task.isCancelled, let url = NSWorkspace.shared.urlForApplication(withBundleIdentifier: id),
              url.isFileURL, (try? url.resourceValues(forKeys: [.volumeIsLocalKey]).volumeIsLocal) == true else { return nil }
        let name = FileManager.default.displayName(atPath: url.path)
        return name.hasSuffix(".app") ? String(name.dropLast(4)) : name
    }
}
