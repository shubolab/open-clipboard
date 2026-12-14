import AppKit
import ClipboardCore
import UniformTypeIdentifiers

@MainActor
private final class ContentRulesTable: NSTableView {
    var menuForRow: ((Int) -> NSMenu?)?

    override func menu(for event: NSEvent) -> NSMenu? {
        if event.type == .keyDown || event.type == .keyUp { return menuForRow?(selectedRow) }
        return menuForRow?(row(at: convert(event.locationInWindow, from: nil)))
    }
}

// AppKit turns the system context-menu key into a click at the center of this rect.
@available(macOS 15.0, *)
extension ContentRulesTable: NSViewContentSelectionInfo {
    nonisolated var selectionAnchorRect: NSRect {
        guard Thread.isMainThread else { return .null }
        return MainActor.assumeIsolated {
            selectedRow >= 0 ? rect(ofRow: selectedRow) : .null
        }
    }
}

@MainActor
final class ContentExclusionRulesWindowController: NSWindowController, NSWindowDelegate {
    private let content: ContentRulesViewController
    var onClose: (() -> Void)?
    var onTestClipboard: (() -> ClipboardExclusionTestReport)? {
        get { content.onTestClipboard }
        set { content.onTestClipboard = newValue }
    }

    init(preferences: AppPreferences) {
        let controller = ContentRulesViewController(preferences: preferences)
        content = controller
        let window = NSWindow(
            contentRect: controller.view.frame,
            styleMask: [.titled, .closable], backing: .buffered, defer: false
        )
        super.init(window: window)
        window.title = settingsText("Content Rules")
        window.isReleasedWhenClosed = false
        window.delegate = self
        window.contentViewController = content
        window.center()
    }

    required init?(coder: NSCoder) { nil }

    func present(suggesting rule: ClipboardExclusionRule? = nil) {
        refreshRules()
        NSApp.activate()
        showWindow(nil)
        window?.makeKeyAndOrderFront(nil)
        if let rule { content.presentEditor(rule, isNew: true) }
    }

    func refreshRules() { content.refreshRules() }

    func refreshStatistics(for ids: Set<UUID>) { content.refreshStatistics(for: ids) }

    func windowWillClose(_ notification: Notification) { onClose?() }
}

/// The settings tab and the editor opened from a clip each own a table.
/// Sheets always attach to the window that currently hosts this view.
@MainActor
final class ContentRulesViewController: NSViewController {
    private static let didSave = Notification.Name("dev.openclipboard.contentRulesDidSave")
    private static let statisticsColumn = NSUserInterfaceItemIdentifier("statistics")
    private enum RuleAction: Int { case toggle, edit, remove }

    private var window: NSWindow? { viewIfLoaded?.window }
    private let preferences: AppPreferences
    private let table = ContentRulesTable()
    private weak var activeRuleMenu: NSMenu?
    private let editButton = NSButton()
    private let removeButton = NSButton()
    private let testButton = NSButton()
    private let exportButton = NSButton()
    private let legacyButton = NSButton()
    private let status = NSTextField(labelWithString: "")
    private let formatCaption = NSTextField(labelWithString: "")
    private var rules: [ClipboardExclusionRule] = []
    private lazy var relativeHitDate: RelativeDateTimeFormatter = {
        let formatter = RelativeDateTimeFormatter()
        formatter.dateTimeStyle = .named
        formatter.unitsStyle = .abbreviated
        return formatter
    }()

    var onTestClipboard: (() -> ClipboardExclusionTestReport)? {
        didSet {
            testButton.isEnabled = onTestClipboard != nil
            if onTestClipboard == nil { setFormatCaption(nil) }
        }
    }

    init(preferences: AppPreferences) {
        self.preferences = preferences
        super.init(nibName: nil, bundle: nil)
        NotificationCenter.default.addObserver(self, selector: #selector(otherEditorSaved(_:)),
                                               name: Self.didSave, object: nil)
    }

    required init?(coder: NSCoder) { return nil }

    override func loadView() {
        view = makeContent()
        reload()
    }

    override func viewWillAppear() {
        super.viewWillAppear()
        refreshRules()
        if let window {
            NotificationCenter.default.addObserver(self, selector: #selector(windowDidBecomeKey(_:)),
                                                   name: NSWindow.didBecomeKeyNotification, object: window)
        }
    }

    override func viewWillDisappear() {
        activeRuleMenu = nil
        NotificationCenter.default.removeObserver(self, name: NSWindow.didBecomeKeyNotification, object: nil)
        super.viewWillDisappear()
    }

    @objc private func otherEditorSaved(_ notification: Notification) {
        guard let source = notification.object as? ContentRulesViewController,
              source !== self, source.preferences === preferences, window?.isVisible == true,
              !view.isHiddenOrHasHiddenAncestor else { return }
        refreshRules()
    }

    func refreshRules() {
        guard isViewLoaded else { loadViewIfNeeded(); return }
        reload(selecting: selectedRule?.id)
    }

    func refreshStatistics(for ids: Set<UUID>) {
        guard !ids.isEmpty else { return }
        reloadStatistics(at: IndexSet(rules.indices.filter { ids.contains(rules[$0].id) }))
    }

    @objc private func windowDidBecomeKey(_ notification: Notification) {
        reloadStatistics(at: IndexSet(integersIn: rules.indices))
    }

    private func makeContent() -> NSView {
        let root = NSView(frame: NSRect(x: 0, y: 0, width: 674, height: 386))
        let description = NSTextField(wrappingLabelWithString: settingsText("Skip new copies that match any enabled rule."))
        description.textColor = .secondaryLabelColor

        let columnWidths: [(NSUserInterfaceItemIdentifier, String, CGFloat)] = [
            (.init("enabled"), "Enabled", 65), (.init("field"), "Field", 105), (.init("match"), "Match", 148),
            (Self.statisticsColumn, "Matches", 132), (.init("pattern"), "Pattern", 162)
        ]
        for (id, label, width) in columnWidths {
            let column = NSTableColumn(identifier: id)
            column.title = settingsText(label)
            column.width = width
            table.addTableColumn(column)
        }
        table.columnAutoresizingStyle = .lastColumnOnlyAutoresizingStyle
        table.rowHeight = 24
        table.usesAlternatingRowBackgroundColors = true
        table.dataSource = self
        table.delegate = self
        table.target = self
        table.doubleAction = #selector(editRule(_:))
        table.menuForRow = { [weak self] row in self?.ruleMenu(at: row) }
        table.setAccessibilityLabel(settingsText("Content Rules"))

        let scroll = NSScrollView()
        scroll.borderType = .bezelBorder
        scroll.hasVerticalScroller = true
        scroll.setContentCompressionResistancePriority(.defaultLow, for: .vertical)
        scroll.documentView = table

        let add = NSButton(title: settingsText("Add Rule…"), target: self, action: #selector(addRule))
        configure(editButton, title: "Edit Rule…", action: #selector(editRule(_:)))
        configure(removeButton, title: "Remove Rule", action: #selector(removeRule))
        configure(testButton, title: "Test Clipboard", action: #selector(testClipboard))
        testButton.isEnabled = onTestClipboard != nil
        configure(exportButton, title: "Export Rules…", action: #selector(exportRules))
        configure(legacyButton, title: "Legacy Text Patterns…", action: #selector(editLegacyPatterns))
        let presets = NSPopUpButton(frame: .zero, pullsDown: true)
        presets.addItem(withTitle: settingsText("Presets"))
        for (index, preset) in ClipboardExclusionRule.suggestedPresets.enumerated() {
            let item = NSMenuItem(title: settingsText(preset.nameKey), action: #selector(addPreset(_:)), keyEquivalent: "")
            item.target = self
            item.tag = index
            presets.menu?.addItem(item)
        }
        let pasteNowPresetMenu = NSMenu(title: settingsText("PasteNow Compatible"))
        for (index, preset) in ClipboardExclusionRule.pasteNowPresets.enumerated() {
            let item = NSMenuItem(title: settingsText(preset.nameKey), action: #selector(addPasteNowPreset(_:)), keyEquivalent: "")
            item.target = self
            item.tag = index
            pasteNowPresetMenu.addItem(item)
        }
        let pasteNowPresets = NSMenuItem(title: pasteNowPresetMenu.title, action: nil, keyEquivalent: "")
        pasteNowPresets.submenu = pasteNowPresetMenu
        presets.menu?.addItem(pasteNowPresets)
        let editControls = NSStackView(views: [add, editButton, removeButton, presets, NSView(), legacyButton])
        editControls.alignment = .centerY
        editControls.spacing = 8

        let importButton = NSButton(title: settingsText("Import Rules…"), target: self, action: #selector(importRules))
        status.textColor = .secondaryLabelColor
        status.font = .systemFont(ofSize: NSFont.smallSystemFontSize)
        status.lineBreakMode = .byTruncatingTail
        status.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
        formatCaption.textColor = .secondaryLabelColor
        formatCaption.font = .systemFont(ofSize: NSFont.smallSystemFontSize)
        formatCaption.lineBreakMode = .byTruncatingTail
        formatCaption.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
        formatCaption.isHidden = true
        let fileControls = NSStackView(views: [status, NSView(), testButton, importButton, exportButton])
        fileControls.alignment = .centerY
        fileControls.spacing = 8

        let stack = NSStackView(views: [description, scroll, editControls, fileControls, formatCaption])
        stack.translatesAutoresizingMaskIntoConstraints = false
        stack.orientation = .vertical
        stack.alignment = .leading
        stack.spacing = 9
        stack.setCustomSpacing(3, after: fileControls)
        root.addSubview(stack)
        NSLayoutConstraint.activate([
            stack.leadingAnchor.constraint(equalTo: root.leadingAnchor, constant: 18),
            stack.trailingAnchor.constraint(equalTo: root.trailingAnchor, constant: -18),
            stack.topAnchor.constraint(equalTo: root.topAnchor, constant: 12),
            stack.bottomAnchor.constraint(equalTo: root.bottomAnchor, constant: -12),
            description.widthAnchor.constraint(equalTo: stack.widthAnchor),
            scroll.widthAnchor.constraint(equalTo: stack.widthAnchor),
            scroll.heightAnchor.constraint(greaterThanOrEqualToConstant: 88),
            editControls.widthAnchor.constraint(equalTo: stack.widthAnchor),
            fileControls.widthAnchor.constraint(equalTo: stack.widthAnchor),
            formatCaption.widthAnchor.constraint(equalTo: stack.widthAnchor)
        ])
        return root
    }

    private func configure(_ button: NSButton, title: String, action: Selector) {
        button.title = settingsText(title)
        button.bezelStyle = .rounded
        button.target = self
        button.action = action
    }

    private var selectedRule: ClipboardExclusionRule? {
        rules.indices.contains(table.selectedRow) ? rules[table.selectedRow] : nil
    }

    private func reload(selecting id: UUID? = nil) {
        activeRuleMenu = nil
        rules = preferences.contentExclusionRules
        table.reloadData()
        if let id, let index = rules.firstIndex(where: { $0.id == id }) {
            table.selectRowIndexes(IndexSet(integer: index), byExtendingSelection: false)
        } else {
            table.deselectAll(nil)
        }
        updateControls()
        status.stringValue = rules.isEmpty ? settingsText("No content rules.") : ""
        status.toolTip = nil
        setFormatCaption(nil)
    }

    private func reloadStatistics(at rows: IndexSet) {
        let column = table.column(withIdentifier: Self.statisticsColumn)
        guard column >= 0, !rows.isEmpty else { return }
        table.reloadData(forRowIndexes: rows, columnIndexes: IndexSet(integer: column))
    }

    private func updateControls() {
        editButton.isEnabled = selectedRule != nil
        removeButton.isEnabled = selectedRule != nil
        exportButton.isEnabled = !rules.isEmpty
        legacyButton.isHidden = preferences.blockedPatterns.isEmpty
    }

    private func save(_ rules: [ClipboardExclusionRule], selecting id: UUID? = nil) throws {
        try preferences.setContentExclusionRules(rules)
        reload(selecting: id)
        if table.selectedRow >= 0 { table.scrollRowToVisible(table.selectedRow) }
        NotificationCenter.default.post(name: Self.didSave, object: self)
    }

    private func showRuleConflict() {
        refreshRules()
        status.stringValue = settingsText("This rule changed or was removed. Reopen the rule to edit it.")
        status.toolTip = status.stringValue
    }

    @objc private func testClipboard() {
        guard let report = onTestClipboard?() else { return }
        let message: String
        switch report.result {
        case .noClipboard:
            message = settingsText("No clipboard content to test.")
        case .unavailable:
            message = settingsText("Clipboard content could not be tested.")
        case .clipboardChanged:
            message = settingsText("The clipboard changed during the test. Try again.")
        case .noMatch:
            message = settingsText("No content rule matched the clipboard.")
        case .matched(let rule):
            reload(selecting: rule.id)
            let name = rule.name?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
            let label = name.isEmpty ? [rule.field.title, rule.operation.title].joined(separator: " · ") : name
            message = settingsText("Matched content rule %@", label)
        }
        status.stringValue = message
        status.toolTip = message
        let caption = formatSummary(for: report)
        setFormatCaption(caption)
        if case .matched = report.result, table.selectedRow >= 0 {
            window?.contentView?.layoutSubtreeIfNeeded()
            table.scrollRowToVisible(table.selectedRow)
        }
        let announcement = caption.map { message + "\n" + $0 } ?? message
        NSAccessibility.post(element: status, notification: .announcementRequested,
                             userInfo: [.announcement: announcement, .priority: NSAccessibilityPriorityLevel.medium.rawValue])
    }

    private func formatSummary(for report: ClipboardExclusionTestReport) -> String? {
        switch report.result {
        case .noMatch, .matched: break
        default: return nil
        }
        guard report.advertisedTypeCount > 0 else { return nil }
        let count = Int64(report.advertisedTypeCount)
        let samples = report.sampleTypes.prefix(3).joined(separator: ", ")
        return samples.isEmpty ? settingsText("Detected %lld clipboard formats", count)
            : settingsText("Detected %lld clipboard formats · %@", count, samples)
    }

    private func setFormatCaption(_ value: String?) {
        formatCaption.stringValue = value ?? ""
        formatCaption.toolTip = value
        formatCaption.isHidden = value == nil
    }

    private func ruleMenu(at row: Int) -> NSMenu? {
        activeRuleMenu = nil
        guard rules.indices.contains(row), let window, window.attachedSheet == nil else { return nil }
        table.selectRowIndexes(IndexSet(integer: row), byExtendingSelection: false)
        let rule = rules[row]
        let menu = NSMenu()
        func add(_ title: String, _ action: RuleAction) {
            let item = menu.addItem(withTitle: title, action: #selector(performRuleAction(_:)), keyEquivalent: "")
            item.target = self
            item.tag = action.rawValue
            item.representedObject = rule
        }
        add(rule.isEnabled ? settingsText("Disable Rule") : settingsText("Enable Rule"), .toggle)
        add(settingsText("Edit Rule…"), .edit)
        menu.addItem(.separator())
        add(settingsText("Remove Rule"), .remove)
        activeRuleMenu = menu
        return menu
    }

    @objc private func performRuleAction(_ sender: NSMenuItem) {
        guard let menu = sender.menu, menu === activeRuleMenu else { return }
        activeRuleMenu = nil
        guard let window, window.attachedSheet == nil, let rule = sender.representedObject as? ClipboardExclusionRule,
              selectedRule == rule, let action = RuleAction(rawValue: sender.tag) else { return }
        // An import can replace the rules while AppKit is tracking this menu.
        guard rules == preferences.contentExclusionRules else { return refreshRules() }
        switch action {
        case .toggle: setEnabled(!rule.isEnabled, at: table.selectedRow)
        case .edit: editRule(sender)
        case .remove: removeRule()
        }
    }

    @objc private func toggleRule(_ sender: NSButton) {
        setEnabled(sender.state == .on, at: table.row(for: sender))
    }

    private func setEnabled(_ enabled: Bool, at row: Int) {
        guard rules.indices.contains(row) else { return }
        guard rules == preferences.contentExclusionRules else { return refreshRules() }
        var updated = rules
        updated[row].isEnabled = enabled
        do {
            try save(updated, selecting: selectedRule?.id)
        } catch {
            reload(selecting: selectedRule?.id)
            showError("Could Not Save Content Rules", error)
        }
    }

    @objc private func addRule() {
        presentEditor(ClipboardExclusionRule(field: .text, operation: .contains, pattern: ""), isNew: true)
    }

    @objc private func addPreset(_ sender: NSMenuItem) {
        let presets = ClipboardExclusionRule.suggestedPresets
        guard presets.indices.contains(sender.tag) else { return }
        presentEditor(presets[sender.tag].rule, isNew: true)
    }

    @objc private func addPasteNowPreset(_ sender: NSMenuItem) {
        let presets = ClipboardExclusionRule.pasteNowPresets
        guard presets.indices.contains(sender.tag) else { return }
        let preset = presets[sender.tag]
        presentEditor(preset.rule(named: settingsText(preset.nameKey)), isNew: true)
    }

    @objc private func editRule(_ sender: Any?) {
        if sender as? NSTableView === table, table.clickedRow < 0 { return }
        guard let rule = selectedRule else { return }
        presentEditor(rule, isNew: false)
    }

    @objc private func removeRule() {
        guard let rule = selectedRule else { return }
        guard rules == preferences.contentExclusionRules else { return refreshRules() }
        let row = table.selectedRow
        let remaining = rules.filter { $0.id != rule.id }
        let adjacentRule = remaining.isEmpty ? nil : remaining[min(row, remaining.count - 1)].id
        do {
            try save(remaining, selecting: adjacentRule)
        } catch {
            showError("Could Not Save Content Rules", error)
        }
    }

    fileprivate func presentEditor(_ rule: ClipboardExclusionRule, isNew: Bool,
                                   draft: ClipboardExclusionRule? = nil, message: String? = nil) {
        guard let window, window.attachedSheet == nil else { return }
        let form = ContentRuleForm(rule: draft ?? rule, message: message)
        let alert = NSAlert()
        alert.messageText = settingsText(isNew ? "New Content Rule" : "Edit Content Rule")
        alert.addButton(withTitle: settingsText("Save"))
        alert.addButton(withTitle: settingsText("Cancel"))
        alert.accessoryView = form.view
        alert.window.initialFirstResponder = form.pattern
        alert.beginSheetModal(for: window) { [weak self] answer in
            guard let self, answer == .alertFirstButtonReturn else { return }
            let updated = form.submitted(draft ?? rule)
            do {
                try updated.validateEditorInput()
                // A sheet in the other window can edit this rule or add unrelated
                // ones. Keep both the latest list and the original edit baseline.
                var saved = self.preferences.contentExclusionRules
                let existingIndex = saved.firstIndex(where: { $0.id == updated.id })
                guard isNew || existingIndex.map({ saved[$0] }) == rule else {
                    return self.showRuleConflict()
                }
                let sameCondition = existingIndex.map { saved[$0].hasSameEditorCondition(as: updated) } == true
                if isNew || !sameCondition,
                   saved.contains(where: { (isNew || $0.id != updated.id) && $0.hasSameEditorCondition(as: updated) }) {
                    self.reopenEditor(rule, isNew: isNew, draft: updated,
                                      message: settingsText("A rule with these conditions already exists."))
                    return
                }
                if !isNew, let existingIndex {
                    saved[existingIndex] = updated
                    try self.save(saved, selecting: updated.id)
                } else {
                    let addition = existingIndex == nil ? updated : updated.replacingID(UUID())
                    saved.append(addition)
                    try self.save(saved, selecting: addition.id)
                }
            } catch {
                self.reopenEditor(rule, isNew: isNew, draft: updated, message: error.localizedDescription)
            }
        }
    }

    private func reopenEditor(_ rule: ClipboardExclusionRule, isNew: Bool, draft: ClipboardExclusionRule, message: String) {
        DispatchQueue.main.async { [weak self] in
            self?.presentEditor(rule, isNew: isNew, draft: draft, message: message)
        }
    }

    @objc private func importRules() {
        guard let window else { return }
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.json]
        panel.canChooseDirectories = false
        panel.allowsMultipleSelection = false
        panel.beginSheetModal(for: window) { [weak self] response in
            guard let self, response == .OK, let url = panel.url else { return }
            do {
                let handle = try FileHandle(forReadingFrom: url)
                defer { try? handle.close() }
                let data = try handle.read(upToCount: ClipboardExclusionArchive.maximumBytes + 1) ?? Data()
                let imported = try ClipboardExclusionArchive.decode(data)
                var combined = self.preferences.contentExclusionRules
                let previousCount = combined.count
                var firstAdded: UUID?
                for rule in imported where !combined.contains(where: { $0.hasSameCondition(as: rule) }) {
                    let needsFreshID = combined.contains { $0.id == rule.id }
                    let newRule = needsFreshID ? rule.replacingID(UUID()) : rule
                    if firstAdded == nil { firstAdded = newRule.id }
                    combined.append(newRule)
                }
                guard let firstAdded else {
                    self.status.stringValue = settingsText("No new rules to import.")
                    return
                }
                let added = combined.count - previousCount
                try self.save(combined, selecting: firstAdded)
                self.status.stringValue = settingsText("Added %lld rules.", Int64(added))
            } catch {
                self.showError("Could Not Import Content Rules", error)
            }
        }
    }

    @objc private func exportRules() {
        guard let window else { return }
        let panel = NSSavePanel()
        panel.allowedContentTypes = [.json]
        panel.nameFieldStringValue = settingsText("Clipboard Rules") + ".json"
        panel.beginSheetModal(for: window) { [weak self] response in
            guard let self, response == .OK, let url = panel.url else { return }
            do {
                try ClipboardExclusionArchive.encode(self.rules).write(to: url, options: .atomic)
            } catch {
                self.showError("Could Not Export Content Rules", error)
            }
        }
    }

    @objc private func editLegacyPatterns() {
        let original = preferences.blockedPatterns
        presentLegacyEditor(original.joined(separator: "\n"), original: original)
    }

    private func presentLegacyEditor(_ text: String, original: [String], message: String = "") {
        guard let window, window.attachedSheet == nil else { return }
        let alert = NSAlert()
        alert.messageText = settingsText("Excluded text patterns")
        alert.informativeText = message
        alert.addButton(withTitle: settingsText("Save"))
        alert.addButton(withTitle: settingsText("Cancel"))
        let (editor, scroll) = ContentRuleForm.makeTextEditor(text: text, width: 400, height: 160)
        alert.accessoryView = scroll
        alert.window.initialFirstResponder = editor
        alert.beginSheetModal(for: window) { [weak self] answer in
            guard let self, answer == .alertFirstButtonReturn else { return }
            guard self.preferences.blockedPatterns == original else { return self.showRuleConflict() }
            let text = editor.string
            let patterns = text.components(separatedBy: .newlines)
                .filter { !$0.trimmingCharacters(in: .whitespaces).isEmpty }
            if let invalid = patterns.first(where: { (try? NSRegularExpression(pattern: $0)) == nil }) {
                DispatchQueue.main.async { [weak self] in
                    self?.presentLegacyEditor(text, original: original, message: settingsText("Invalid regular expression: %@", invalid))
                }
                return
            }
            self.preferences.blockedPatterns = patterns
            self.updateControls()
            self.status.stringValue = settingsText("Exclusions saved.")
            NotificationCenter.default.post(name: Self.didSave, object: self)
        }
    }

    private func showError(_ title: String, _ error: Error) {
        guard let window else { return }
        let alert = NSAlert()
        alert.alertStyle = .warning
        alert.messageText = settingsText(title)
        alert.informativeText = error.localizedDescription
        alert.addButton(withTitle: settingsText("Done"))
        alert.beginSheetModal(for: window)
    }
}

extension ContentRulesViewController: NSTableViewDataSource, NSTableViewDelegate {
    func numberOfRows(in tableView: NSTableView) -> Int { rules.count }

    func tableView(_ tableView: NSTableView, viewFor column: NSTableColumn?, row: Int) -> NSView? {
        guard let id = column?.identifier.rawValue, rules.indices.contains(row) else { return nil }
        let rule = rules[row]
        if id == "enabled" {
            let toggle = NSButton(checkboxWithTitle: "", target: self, action: #selector(toggleRule(_:)))
            toggle.state = rule.isEnabled ? .on : .off
            toggle.setAccessibilityLabel(settingsText("Enabled"))
            let cell = NSView()
            toggle.translatesAutoresizingMaskIntoConstraints = false
            cell.addSubview(toggle)
            NSLayoutConstraint.activate([
                toggle.centerXAnchor.constraint(equalTo: cell.centerXAnchor),
                toggle.centerYAnchor.constraint(equalTo: cell.centerYAnchor)
            ])
            return cell
        }
        let label = NSTextField(labelWithString: "")
        if column?.identifier == Self.statisticsColumn {
            let hit = preferences.contentExclusionHits.statistics(for: rule.id)
            let count = hit?.count ?? 0
            var detail = settingsText("Match count %lld", Int64(count))
            label.stringValue = count.formatted()
            if let hit {
                label.stringValue += " · " + relativeHitDate.localizedString(for: hit.lastHit, relativeTo: .now)
                let absoluteDate = hit.lastHit.formatted(date: .abbreviated, time: .shortened)
                detail += " · " + settingsText("Last match %@", absoluteDate)
            }
            label.setAccessibilityLabel(detail)
            label.toolTip = detail
            label.lineBreakMode = .byTruncatingTail
            return label
        }
        switch id {
        case "field": label.stringValue = rule.field.title
        case "match":
            if let kind = rule.pasteNowKind {
                label.stringValue = settingsText("PasteNow · %@", kind.title)
                label.toolTip = label.stringValue + "\n" + settingsText("Uses PasteNow matching and can be exported for PasteNow.")
                label.setAccessibilityLabel(label.stringValue)
            } else {
                label.stringValue = rule.operation.title
            }
        default:
            label.font = .monospacedSystemFont(ofSize: NSFont.smallSystemFontSize, weight: .regular)
            label.stringValue = rule.pattern.components(separatedBy: .newlines).joined(separator: " ")
        }
        label.lineBreakMode = .byTruncatingTail
        return label
    }

    func tableViewSelectionDidChange(_ notification: Notification) {
        activeRuleMenu = nil
        updateControls()
    }
}

@MainActor
private final class ContentRuleForm: NSObject {
    private typealias PasteNowKind = PasteNowExclusions.Content.Kind
    private static let labelWidth: CGFloat = 115
    private static let inputWidth: CGFloat = 296

    let view = NSView()
    let pattern: NSTextView
    private let mode = NSSegmentedControl(labels: [settingsText("Open Clipboard"), settingsText("PasteNow Compatible")],
                                          trackingMode: .selectOne, target: nil, action: nil)
    private let field = NSPopUpButton(frame: .zero, pullsDown: false)
    private let operation = NSPopUpButton(frame: .zero, pullsDown: false)
    private let pasteNowKind = NSPopUpButton(frame: .zero, pullsDown: false)
    private let name = NSTextField()
    private let folderButton = NSButton(title: settingsText("Choose…"), target: nil, action: nil)
    private let enabled = NSButton(checkboxWithTitle: settingsText("Enabled"), target: nil, action: nil)
    private let matchCase = NSButton(checkboxWithTitle: settingsText("Match Case"), target: nil, action: nil)
    private lazy var localRows = [Self.row("Field", field), Self.row("Match", operation)]
    private lazy var pasteNowRows = [Self.row("PasteNow Rule", pasteNowKind), Self.row("Label (Optional)", name)]

    private var usesPasteNow: Bool { mode.selectedSegment == 1 }
    private var selectedPasteNowKind: PasteNowKind {
        let index = pasteNowKind.indexOfSelectedItem
        return PasteNowKind.allCases.indices.contains(index) ? PasteNowKind.allCases[index] : .textContains
    }

    init(rule: ClipboardExclusionRule, message: String?) {
        let (pattern, scroll) = Self.makeTextEditor(text: rule.pattern, width: Self.inputWidth, height: 96)
        self.pattern = pattern
        super.init()

        let compatibilityHint = settingsText("Uses PasteNow matching and can be exported for PasteNow.")
        mode.selectedSegment = rule.pasteNowKind == nil ? 0 : 1
        mode.setAccessibilityLabel(settingsText("Matching Mode"))
        mode.setToolTip(compatibilityHint, forSegment: 1)
        mode.target = self
        mode.action = #selector(updateModeControls)

        field.addItems(withTitles: ClipboardExclusionRule.Field.allCases.map(\.title))
        if let formatIndex = ClipboardExclusionRule.Field.allCases.firstIndex(of: .pasteboardType) {
            field.item(at: formatIndex)?.toolTip = settingsText("Exact matches for registered clipboard types include their subtypes.")
        }
        operation.addItems(withTitles: ClipboardExclusionRule.Operation.allCases.map(\.title))
        field.selectItem(at: ClipboardExclusionRule.Field.allCases.firstIndex(of: rule.field) ?? 0)
        operation.selectItem(at: ClipboardExclusionRule.Operation.allCases.firstIndex(of: rule.operation) ?? 0)
        field.setAccessibilityLabel(settingsText("Field"))
        operation.setAccessibilityLabel(settingsText("Match"))

        let suggestedKind = rule.pasteNowKind ?? (rule.pattern.isEmpty ? .filePathPrefix
            : ClipboardExclusionRule.pasteNowKind(matching: rule.field, operation: rule.operation) ?? .textContains)
        pasteNowKind.addItems(withTitles: PasteNowKind.allCases.map(\.title))
        pasteNowKind.selectItem(at: PasteNowKind.allCases.firstIndex(of: suggestedKind) ?? 0)
        pasteNowKind.setAccessibilityLabel(settingsText("PasteNow Rule"))
        pasteNowKind.toolTip = compatibilityHint
        pasteNowKind.target = self
        pasteNowKind.action = #selector(updateModeControls)
        name.stringValue = rule.name ?? ""
        name.setAccessibilityLabel(settingsText("Label (Optional)"))

        pattern.setAccessibilityLabel(settingsText("Pattern"))
        folderButton.bezelStyle = .rounded
        folderButton.setAccessibilityLabel(settingsText("Choose Folder…"))
        folderButton.target = self
        folderButton.action = #selector(chooseFolder)
        enabled.state = rule.isEnabled ? .on : .off
        matchCase.state = rule.caseSensitive ? .on : .off

        let patternLabel = NSStackView(views: [NSTextField(labelWithString: settingsText("Pattern")), folderButton])
        patternLabel.orientation = .vertical
        patternLabel.alignment = .leading
        patternLabel.spacing = 6
        let flags = NSStackView(views: [Self.indent(), enabled, matchCase])
        flags.spacing = 8
        let rows = [Self.row("Matching Mode", mode)] + localRows + pasteNowRows
            + [Self.row(patternLabel, scroll, alignment: .top), flags]
        let stack = NSStackView(views: rows)
        stack.orientation = .vertical
        stack.alignment = .leading
        stack.spacing = 9
        stack.translatesAutoresizingMaskIntoConstraints = false

        if let message {
            let error = NSTextField(wrappingLabelWithString: message)
            error.preferredMaxLayoutWidth = Self.labelWidth + Self.inputWidth + 8
            error.textColor = .systemRed
            stack.addArrangedSubview(error)
        }

        view.addSubview(stack)
        NSLayoutConstraint.activate([
            stack.leadingAnchor.constraint(equalTo: view.leadingAnchor),
            stack.trailingAnchor.constraint(lessThanOrEqualTo: view.trailingAnchor),
            stack.topAnchor.constraint(equalTo: view.topAnchor)
        ])
        updateModeControls()
        view.setFrameSize(NSSize(width: Self.labelWidth + Self.inputWidth + 20,
                                 height: max(message == nil ? 235 : 277, ceil(stack.fittingSize.height))))
    }

    func submitted(_ original: ClipboardExclusionRule) -> ClipboardExclusionRule {
        var rule = original
        if usesPasteNow {
            rule.setPasteNowKind(selectedPasteNowKind)
            if name.stringValue != (original.name ?? "") {
                let label = name.stringValue.trimmingCharacters(in: .whitespacesAndNewlines)
                rule.name = label.isEmpty ? nil : label
            }
        } else {
            rule.setPasteNowKind(nil)
            rule.field = ClipboardExclusionRule.Field.allCases[field.indexOfSelectedItem]
            rule.operation = ClipboardExclusionRule.Operation.allCases[operation.indexOfSelectedItem]
        }
        rule.setEditedPattern(pattern.string, caseSensitive: matchCase.state == .on)
        rule.isEnabled = enabled.state == .on
        return rule
    }

    @objc private func updateModeControls() {
        for row in localRows { row.isHidden = usesPasteNow }
        for row in pasteNowRows { row.isHidden = !usesPasteNow }
        folderButton.isHidden = !usesPasteNow || selectedPasteNowKind != .filePathPrefix
    }

    @objc private func chooseFolder() {
        guard usesPasteNow, selectedPasteNowKind == .filePathPrefix else { return }
        let panel = NSOpenPanel()
        panel.title = settingsText("Choose Folder…")
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.allowsMultipleSelection = false
        guard panel.runModal() == .OK, let url = panel.url else { return }
        pattern.string = url.path
    }

    private static func row(_ title: String, _ control: NSView) -> NSStackView {
        let label = NSTextField(labelWithString: settingsText(title))
        return row(label, control, alignment: .firstBaseline)
    }

    private static func row(_ label: NSView, _ control: NSView, alignment: NSLayoutConstraint.Attribute) -> NSStackView {
        label.widthAnchor.constraint(equalToConstant: labelWidth).isActive = true
        control.widthAnchor.constraint(equalToConstant: inputWidth).isActive = true
        let row = NSStackView(views: [label, control])
        row.alignment = alignment
        row.spacing = 8
        return row
    }

    private static func indent() -> NSView {
        let view = NSView()
        view.widthAnchor.constraint(equalToConstant: labelWidth).isActive = true
        return view
    }

    static func makeTextEditor(text: String, width: CGFloat, height: CGFloat) -> (NSTextView, NSScrollView) {
        let frame = NSRect(x: 0, y: 0, width: width, height: height)
        let scroll = NSScrollView(frame: frame)
        scroll.borderType = .bezelBorder
        scroll.hasVerticalScroller = true
        scroll.heightAnchor.constraint(equalToConstant: height).isActive = true
        let editor = NSTextView(frame: frame)
        editor.string = text
        editor.isRichText = false
        editor.importsGraphics = false
        editor.isVerticallyResizable = true
        editor.autoresizingMask = .width
        editor.textContainer?.widthTracksTextView = true
        editor.isAutomaticQuoteSubstitutionEnabled = false
        editor.isAutomaticDashSubstitutionEnabled = false
        editor.isAutomaticTextReplacementEnabled = false
        editor.font = .monospacedSystemFont(ofSize: NSFont.systemFontSize, weight: .regular)
        editor.textContainerInset = NSSize(width: 4, height: 6)
        scroll.documentView = editor
        return (editor, scroll)
    }
}

private extension PasteNowExclusions.Content.Kind {
    var title: String {
        switch self {
        case .filePathPrefix: return settingsText("Folder Path")
        case .filePathContains: return settingsText("Path Contains")
        case .fileNamePattern: return settingsText("File Name / Extension")
        case .pasteboardType: return settingsText("Pasteboard Type (UTI)")
        case .textContains: return settingsText("Text Contains")
        case .textPrefix: return settingsText("Text Prefix")
        case .textRegex: return settingsText("Regular Expression")
        }
    }
}

private extension ClipboardExclusionRule.Field {
    var title: String {
        switch self {
        case .text: return settingsText("Text")
        case .filename: return settingsText("File Name")
        case .path: return settingsText("File Path")
        case .pasteboardType: return settingsText("Clipboard Format")
        case .sourceApp: return settingsText("Source App")
        }
    }
}

private extension ClipboardExclusionRule.Operation {
    var title: String {
        switch self {
        case .contains: return settingsText("Contains")
        case .isExactly: return settingsText("Is Exactly")
        case .startsWith: return settingsText("Starts With")
        case .endsWith: return settingsText("Ends With")
        case .regularExpression: return settingsText("Matches Regular Expression")
        case .filenameGlob: return settingsText("Matches File Name Pattern")
        }
    }
}
