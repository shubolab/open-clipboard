import AppKit

/// The counts belong to one selection, including any items on other pages.
struct CollectionMemberships {
    let counts: [Int64: Int]
    let total: Int

    func state(for id: Int64) -> NSControl.StateValue {
        let included = counts[id] ?? 0
        return included == 0 ? .off : included == total ? .on : .mixed
    }

    func action(for id: Int64) -> ClipAction {
        state(for: id) == .on ? .removeFromList(id) : .addToList(id)
    }

    func summary(for id: Int64) -> String {
        uiText("%lld of %lld in collection", Int64(counts[id] ?? 0), Int64(total))
    }
}

/// A snapshot for one tracking session. Titles can be identical and the
/// visible order can change while AppKit is running its menu event loop.
@MainActor
final class HistoryCollectionMenu: NSMenu {
    private let sections: [HistorySection]
    private(set) var selectedFilter: HistoryFilter?

    // Large libraries use the searchable table, which reuses its visible rows.
    static func prefersSearch(sectionCount: Int) -> Bool { sectionCount > 20 }

    init(sections: [HistorySection]) {
        self.sections = sections
        super.init(title: uiText("Quick Select Collection…"))
        allowsContextMenuPlugIns = false
        for (index, section) in sections.enumerated() {
            let item = addItem(withTitle: section.tabTitle, action: #selector(choose(_:)), keyEquivalent: "")
            if section.tabTitle != section.title { item.setAccessibilityLabel(section.title) }
            item.target = self
            item.tag = index
        }
    }

    required init(coder: NSCoder) { fatalError("init(coder:) has not been implemented") }

    @objc private func choose(_ sender: NSMenuItem) {
        guard sender.menu === self, sections.indices.contains(sender.tag) else { return }
        selectedFilter = sections[sender.tag].filter
    }
}

@MainActor
final class HistoryCollectionPicker: NSViewController, NSSearchFieldDelegate, NSTableViewDataSource, NSTableViewDelegate {
    var onChoose: ((HistoryFilter) -> Void)?
    var onCancel: (() -> Void)?

    private let sections: [HistorySection]
    private let current: HistoryFilter
    private let memberships: CollectionMemberships?
    var editsMemberships: Bool { memberships != nil }
    private var membershipStatus: NSTextField?
    private var matches: [HistorySection] = []
    private var committedQuery: String?
    private var markedSearchCheck: DispatchWorkItem?
    private let search = NSSearchField()
    private let results = NSTableView()
    private let empty = NSTextField(labelWithString: uiText("No matching collections"))
    private let openButton = NSButton()
    private let cellID = NSUserInterfaceItemIdentifier("Collection")

    init(sections: [HistorySection], current: HistoryFilter, memberships: CollectionMemberships? = nil) {
        self.sections = sections
        self.current = current
        self.memberships = memberships
        super.init(nibName: nil, bundle: nil)
        preferredContentSize = NSSize(width: 278, height: 276)
    }

    required init?(coder: NSCoder) { nil }

    override func loadView() {
        view = NSView(frame: NSRect(origin: .zero, size: preferredContentSize))
        search.placeholderString = uiText("Find a collection")
        search.setAccessibilityLabel(search.placeholderString)
        search.delegate = self
        search.nextKeyView = results

        results.addTableColumn(NSTableColumn(identifier: cellID))
        results.headerView = nil
        results.rowHeight = 25
        results.style = .plain
        results.backgroundColor = .clear
        results.delegate = self
        results.dataSource = self
        results.target = self
        results.action = #selector(clickCollection)
        results.nextKeyView = openButton
        results.setAccessibilityLabel(memberships == nil ? uiText("Clipboard filters") : uiText("Add to Collection"))

        let scroll = NSScrollView()
        scroll.drawsBackground = false
        scroll.hasVerticalScroller = true
        scroll.documentView = results

        empty.textColor = .secondaryLabelColor
        openButton.title = uiText("Open Collection")
        openButton.bezelStyle = .rounded
        openButton.keyEquivalent = "\r"
        openButton.target = self
        openButton.action = #selector(openCollection)
        openButton.nextKeyView = search

        for child in [search, scroll, empty, openButton] {
            view.addSubview(child)
            child.translatesAutoresizingMaskIntoConstraints = false
        }
        if memberships != nil {
            let status = NSTextField(labelWithString: "")
            status.font = .systemFont(ofSize: 11)
            status.textColor = .secondaryLabelColor
            status.lineBreakMode = .byTruncatingTail
            status.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
            status.translatesAutoresizingMaskIntoConstraints = false
            view.addSubview(status)
            membershipStatus = status
            NSLayoutConstraint.activate([
                status.leadingAnchor.constraint(equalTo: search.leadingAnchor),
                status.trailingAnchor.constraint(lessThanOrEqualTo: openButton.leadingAnchor, constant: -6),
                status.centerYAnchor.constraint(equalTo: openButton.centerYAnchor),
            ])
        }
        NSLayoutConstraint.activate([
            search.topAnchor.constraint(equalTo: view.topAnchor, constant: 12),
            search.leadingAnchor.constraint(equalTo: view.leadingAnchor, constant: 12),
            search.trailingAnchor.constraint(equalTo: view.trailingAnchor, constant: -12),
            scroll.topAnchor.constraint(equalTo: search.bottomAnchor, constant: 6),
            scroll.leadingAnchor.constraint(equalTo: search.leadingAnchor),
            scroll.trailingAnchor.constraint(equalTo: search.trailingAnchor),
            scroll.bottomAnchor.constraint(equalTo: openButton.topAnchor, constant: -6),
            empty.centerXAnchor.constraint(equalTo: scroll.centerXAnchor),
            empty.centerYAnchor.constraint(equalTo: scroll.centerYAnchor),
            openButton.trailingAnchor.constraint(equalTo: search.trailingAnchor),
            openButton.bottomAnchor.constraint(equalTo: view.bottomAnchor, constant: -10),
        ])
        updateMatches()
    }

    override func viewDidAppear() {
        super.viewDidAppear()
        if results.selectedRow >= 0 { results.scrollRowToVisible(results.selectedRow) }
        view.window?.makeFirstResponder(search)
    }

    func numberOfRows(in tableView: NSTableView) -> Int { matches.count }

    func tableView(_ tableView: NSTableView, viewFor tableColumn: NSTableColumn?, row: Int) -> NSView? {
        let cell = tableView.makeView(withIdentifier: cellID, owner: self) as? SectionCell ?? SectionCell()
        cell.identifier = cellID
        let section = matches[row]
        if let memberships, case .list(let id) = section.filter {
            let symbol: String
            switch memberships.state(for: id) {
            case .on: symbol = "checkmark.circle.fill"
            case .mixed: symbol = "minus.circle.fill"
            default: symbol = "circle"
            }
            cell.update(title: section.title, symbol: symbol)
            let description = section.title + " · " + memberships.summary(for: id)
            cell.setAccessibilityLabel(description)
            cell.toolTip = description
        } else {
            cell.update(title: section.title, symbol: section.symbol)
        }
        return cell
    }

    func tableViewSelectionDidChange(_ notification: Notification) {
        updateOpenButton()
    }

    func controlTextDidBeginEditing(_ notification: Notification) {
        guard notification.object as? NSSearchField === search,
              let editor = search.currentEditor() as? NSTextView else { return }
        NotificationCenter.default.addObserver(self, selector: #selector(searchSelectionDidChange(_:)),
                                               name: NSTextView.didChangeSelectionNotification, object: editor)
    }

    @objc private func searchSelectionDidChange(_ notification: Notification) {
        // Marked input can change the selection without a control text change.
        guard let editor = notification.object as? NSTextView, editor === search.currentEditor(),
              editor.hasMarkedText() || !results.isEnabled else { return }
        if editor.hasMarkedText() { updateMatches() }
        checkCompositionAfterEditingEvent(editor)
    }

    private func checkCompositionAfterEditingEvent(_ editor: NSTextView) {
        // Cancelling or unmarking can clear the mark after the last notification.
        guard markedSearchCheck == nil else { return }
        let check = DispatchWorkItem { [weak self, weak editor] in
            guard let self else { return }
            markedSearchCheck = nil
            guard let editor, editor === search.currentEditor(), !editor.hasMarkedText(), !results.isEnabled else { return }
            updateMatches()
        }
        markedSearchCheck = check
        DispatchQueue.main.async(execute: check)
    }

    func controlTextDidChange(_ notification: Notification) {
        updateMatches()
        if let editor = search.currentEditor() as? NSTextView, editor.hasMarkedText() {
            checkCompositionAfterEditingEvent(editor)
        }
    }

    func controlTextDidEndEditing(_ notification: Notification) {
        NotificationCenter.default.removeObserver(self, name: NSTextView.didChangeSelectionNotification, object: nil)
        markedSearchCheck?.cancel()
        markedSearchCheck = nil
        if !results.isEnabled { updateMatches() }
    }

    func control(_ control: NSControl, textView: NSTextView, doCommandBy commandSelector: Selector) -> Bool {
        guard !textView.hasMarkedText() else { return false }
        // Unmarking unchanged text need not generate another change notification.
        if !results.isEnabled { updateMatches() }
        switch commandSelector {
        case #selector(NSResponder.moveDown(_:)): selectRow(results.selectedRow + 1)
        case #selector(NSResponder.moveUp(_:)): selectRow(results.selectedRow - 1)
        case #selector(NSResponder.insertNewline(_:)): openCollection()
        case #selector(NSResponder.cancelOperation(_:)): onCancel?()
        default: return false
        }
        return true
    }

    private var hasMarkedText: Bool {
        (search.currentEditor() as? NSTextView)?.hasMarkedText() == true
    }

    private func updateOpenButton() {
        openButton.isEnabled = results.isEnabled && !hasMarkedText && matches.indices.contains(results.selectedRow)
        guard let memberships else { return }
        guard matches.indices.contains(results.selectedRow), case .list(let id) = matches[results.selectedRow].filter else {
            openButton.title = uiText("Add to Collection")
            membershipStatus?.stringValue = ""
            return
        }
        openButton.title = memberships.state(for: id) == .on ? uiText("Remove from Collection") : uiText("Add to Collection")
        membershipStatus?.stringValue = memberships.summary(for: id)
        membershipStatus?.toolTip = membershipStatus?.stringValue
    }

    private func updateMatches() {
        // Leave the last committed rows, scroll position and selection intact
        // while the input method owns Return, Escape and the arrow keys.
        results.isEnabled = !hasMarkedText
        defer { updateOpenButton() }
        guard results.isEnabled else { return }
        let text = search.currentEditor()?.string ?? search.stringValue
        let query = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard query != committedQuery else { return }
        committedQuery = query
        let selected = matches.indices.contains(results.selectedRow) ? matches[results.selectedRow].filter : current
        matches = query.isEmpty ? sections : sections.filter {
            $0.title.localizedStandardContains(query)
                || $0.compactTitle?.localizedStandardContains(query) == true
                || ($0.filter == .all && uiText("History").localizedStandardContains(query))
        }
        results.reloadData()
        empty.isHidden = !matches.isEmpty
        if !matches.isEmpty {
            let preferred = query.isEmpty ? current : selected
            selectRow(matches.firstIndex { $0.filter == preferred } ?? 0)
        }
    }

    private func selectRow(_ row: Int) {
        guard !matches.isEmpty else { return }
        let index = max(0, min(row, matches.count - 1))
        results.selectRowIndexes(IndexSet(integer: index), byExtendingSelection: false)
        results.scrollRowToVisible(index)
    }

    @objc private func clickCollection() {
        choose(row: results.clickedRow)
    }

    @objc private func openCollection() {
        choose(row: results.selectedRow)
    }

    private func choose(row: Int) {
        guard results.isEnabled, !hasMarkedText, matches.indices.contains(row) else { return }
        onChoose?(matches[row].filter)
    }
}
