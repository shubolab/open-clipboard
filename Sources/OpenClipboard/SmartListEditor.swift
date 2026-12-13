import AppKit
import ClipboardCore
import UniformTypeIdentifiers

@MainActor
final class SmartListEditor: NSView {
    private let matchMode = NSPopUpButton(frame: .zero, pullsDown: false)
    private let addButton = NSButton()
    private let rows = NSStackView()
    private let document = ConditionDocumentView()
    private let scroll = NSScrollView()
    private let empty = HistoryDialogs.note(settingsText("All clips are included when there are no conditions."))
    private var conditions: [SmartConditionRow] = []

    init(rule: SmartListRule?) {
        super.init(frame: .zero)
        let initial = rule ?? DefaultSmartList.today.rule
        matchMode.addItems(withTitles: [settingsText("All Conditions"), settingsText("Any Condition")])
        matchMode.selectItem(at: initial.matchMode == .any ? 1 : 0)
        matchMode.setAccessibilityLabel(settingsText("Match"))
        matchMode.target = self
        matchMode.action = #selector(updateRowControls)
        addButton.title = settingsText("Add Condition")
        addButton.bezelStyle = .rounded
        addButton.target = self
        addButton.action = #selector(addCondition)

        let matchLabel = NSTextField(labelWithString: settingsText("Match"))
        let controls = NSStackView(views: [matchLabel, matchMode, NSView(), addButton])
        controls.alignment = .centerY
        controls.spacing = 8

        rows.orientation = .vertical
        rows.alignment = .leading
        rows.spacing = 10
        rows.addArrangedSubview(empty)
        rows.translatesAutoresizingMaskIntoConstraints = false
        document.addSubview(rows)
        document.translatesAutoresizingMaskIntoConstraints = false
        scroll.borderType = .bezelBorder
        scroll.drawsBackground = false
        scroll.hasVerticalScroller = true
        scroll.autohidesScrollers = true
        scroll.documentView = document
        scroll.heightAnchor.constraint(equalToConstant: 208).isActive = true

        let layout = NSStackView(views: [controls, scroll])
        layout.orientation = .vertical
        layout.alignment = .leading
        layout.spacing = 9
        layout.translatesAutoresizingMaskIntoConstraints = false
        addSubview(layout)
        NSLayoutConstraint.activate([
            layout.leadingAnchor.constraint(equalTo: leadingAnchor),
            layout.trailingAnchor.constraint(equalTo: trailingAnchor),
            layout.topAnchor.constraint(equalTo: topAnchor),
            layout.bottomAnchor.constraint(equalTo: bottomAnchor),
            controls.widthAnchor.constraint(equalTo: layout.widthAnchor),
            scroll.widthAnchor.constraint(equalTo: layout.widthAnchor),
            document.topAnchor.constraint(equalTo: scroll.contentView.topAnchor),
            document.leadingAnchor.constraint(equalTo: scroll.contentView.leadingAnchor),
            document.widthAnchor.constraint(equalTo: scroll.contentView.widthAnchor),
            rows.topAnchor.constraint(equalTo: document.topAnchor, constant: 9),
            rows.bottomAnchor.constraint(equalTo: document.bottomAnchor, constant: -9),
            rows.leadingAnchor.constraint(equalTo: document.leadingAnchor, constant: 9),
            rows.trailingAnchor.constraint(equalTo: document.trailingAnchor, constant: -9),
        ])

        for condition in initial.conditions {
            append(condition)
        }
        updateRowControls()
    }

    required init?(coder: NSCoder) { nil }

    func makeRule() throws -> SmartListRule {
        let values = try conditions.enumerated().map { index, row in
            do {
                return try row.value()
            } catch {
                reveal(row)
                throw InvalidCondition(number: index + 1, message: error.localizedDescription)
            }
        }
        return SmartListRule(matchMode: matchMode.indexOfSelectedItem == 1 ? .any : .all, conditions: values)
    }

    @objc private func addCondition() {
        guard canAddCondition else { return }
        let row = append(.containsText(""))
        updateRowControls()
        reveal(row)
    }

    @discardableResult
    private func append(_ condition: SmartListRule.Condition) -> SmartConditionRow {
        let row = SmartConditionRow(condition: condition)
        row.onRemove = { [weak self, weak row] in
            guard let self, let row, self.conditions.count > 1 else { return }
            self.conditions.removeAll { $0 === row }
            self.rows.removeArrangedSubview(row)
            row.removeFromSuperview()
            self.updateRowControls()
        }
        conditions.append(row)
        rows.insertArrangedSubview(row, at: conditions.count - 1)
        row.widthAnchor.constraint(equalTo: rows.widthAnchor).isActive = true
        return row
    }

    private var canAddCondition: Bool {
        // Do not truncate older or imported lists when their match mode changes.
        let limit = matchMode.indexOfSelectedItem == 0 ? 5 : SmartListRule.maximumConditions
        return conditions.count < limit
    }

    @objc private func updateRowControls() {
        empty.isHidden = !conditions.isEmpty
        addButton.isEnabled = canAddCondition
        for (index, row) in conditions.enumerated() {
            row.setConditionNumber(index + 1, canRemove: conditions.count > 1)
        }
    }

    private func reveal(_ row: SmartConditionRow) {
        layoutSubtreeIfNeeded()
        document.scrollToVisible(row.convert(row.bounds, to: document))
        row.focusValue()
    }
}

private final class ConditionDocumentView: NSView {
    override var isFlipped: Bool { true }
}

private struct InvalidCondition: LocalizedError {
    let number: Int
    let message: String

    var errorDescription: String? { settingsText("Condition %1$lld · %2$@", Int64(number), message) }
}

@MainActor
private final class SmartConditionRow: NSView {
    private enum Kind: CaseIterable {
        case containsText, kinds, sourceApps, creationDate, fileExtensions, historySearch, uniformType

        var title: String {
            switch self {
            case .containsText: return settingsText("Contains Text")
            case .kinds: return settingsText("Content Type")
            case .sourceApps: return settingsText("Source App")
            case .creationDate: return settingsText("Creation Date")
            case .fileExtensions: return settingsText("File Extension")
            case .historySearch: return settingsText("History Keywords")
            case .uniformType: return settingsText("Type Identifier")
            }
        }
    }

    private enum DateChoice {
        case period(SmartListRule.CalendarPeriod), rolling, specific

        static let options: [DateChoice] = [.period(.today), .period(.yesterday), .period(.thisWeek),
                                             .period(.thisMonth), .period(.thisYear), .rolling, .specific]

        var title: String {
            switch self {
            case .period(.today): return settingsText("Today")
            case .period(.yesterday): return settingsText("Yesterday")
            case .period(.thisWeek): return settingsText("This Week")
            case .period(.thisMonth): return settingsText("This Month")
            case .period(.thisYear): return settingsText("This Year")
            case .rolling: return settingsText("In the Past (Days)")
            case .specific: return settingsText("On a Date")
            }
        }
    }

    private struct InvalidValue: LocalizedError {
        let errorDescription: String?

        init(_ text: String) { errorDescription = settingsText(text) }
    }

    var onRemove: (() -> Void)?
    private let kindPicker = NSPopUpButton(frame: .zero, pullsDown: false)
    private let removeButton = NSButton()
    private let input = NSStackView()
    private var text: NSTextField?
    private var kinds: [(ClipKind, NSButton)] = []
    private var dateChoice: NSPopUpButton?
    private var days: NSTextField?
    private var date: NSDatePicker?
    private var pasteNowKind: Kind?
    private weak var primaryInput: NSView?

    init(condition: SmartListRule.Condition) {
        super.init(frame: .zero)
        kindPicker.addItems(withTitles: Kind.allCases.map(\.title))
        kindPicker.target = self
        kindPicker.action = #selector(changeKind)
        kindPicker.widthAnchor.constraint(equalToConstant: 142).isActive = true
        removeButton.image = NSImage(systemSymbolName: "minus.circle", accessibilityDescription: nil)
        removeButton.bezelStyle = .accessoryBarAction
        removeButton.target = self
        removeButton.action = #selector(remove)
        removeButton.widthAnchor.constraint(equalToConstant: 24).isActive = true
        removeButton.toolTip = settingsText("Remove Condition")

        input.orientation = .vertical
        input.alignment = .leading
        input.spacing = 4
        input.setContentHuggingPriority(.defaultLow, for: .horizontal)
        let layout = NSStackView(views: [kindPicker, input, removeButton])
        layout.alignment = .top
        layout.spacing = 8
        layout.translatesAutoresizingMaskIntoConstraints = false
        addSubview(layout)
        NSLayoutConstraint.activate([
            layout.leadingAnchor.constraint(equalTo: leadingAnchor),
            layout.trailingAnchor.constraint(equalTo: trailingAnchor),
            layout.topAnchor.constraint(equalTo: topAnchor),
            layout.bottomAnchor.constraint(equalTo: bottomAnchor),
        ])

        switch condition {
        case .containsText, .pasteNowContainsText: configure(.containsText, condition: condition)
        case .historySearch: configure(.historySearch, condition: condition)
        case .kinds: configure(.kinds, condition: condition)
        case .sourceApps: configure(.sourceApps, condition: condition)
        case .pastDays, .calendarPeriod, .date, .pasteNowCreationDate: configure(.creationDate, condition: condition)
        case .fileExtensions, .pasteNowFileExtension: configure(.fileExtensions, condition: condition)
        case .pasteNowUniformType: configure(.uniformType, condition: condition)
        }
    }

    required init?(coder: NSCoder) { nil }

    func setConditionNumber(_ number: Int, canRemove: Bool) {
        removeButton.isEnabled = canRemove
        kindPicker.setAccessibilityLabel(settingsText("Condition %lld Type", Int64(number)))
        removeButton.setAccessibilityLabel(settingsText("Remove Condition %lld", Int64(number)))
    }

    func focusValue() {
        if let primaryInput { window?.makeFirstResponder(primaryInput) }
    }

    func value() throws -> SmartListRule.Condition {
        let inputText = text?.stringValue ?? ""
        let raw = inputText.trimmingCharacters(in: .whitespacesAndNewlines)
        switch Kind.allCases[kindPicker.indexOfSelectedItem] {
        case .containsText:
            let preservesLiteral = pasteNowKind == .containsText
            let value = preservesLiteral ? inputText : raw
            guard !value.isEmpty, value.utf8.count <= 4_096 else {
                throw InvalidValue("Enter text up to 4,096 UTF-8 bytes.")
            }
            return preservesLiteral ? .pasteNowContainsText(value) : .containsText(value)
        case .historySearch:
            guard !raw.isEmpty else { throw InvalidValue("Enter history keywords.") }
            return .historySearch(raw)
        case .kinds:
            let selected = kinds.filter { $0.1.state == .on }.map(\.0)
            guard !selected.isEmpty else { throw InvalidValue("Select at least one content type.") }
            return .kinds(selected)
        case .uniformType:
            guard SmartListRule.isValidPasteNowUniformType(inputText) else {
                throw InvalidValue("Enter a type identifier up to 512 UTF-8 bytes, without whitespace or control characters.")
            }
            return .pasteNowUniformType(inputText)
        case .sourceApps:
            let identifiers = appIdentifiers(raw)
            guard !identifiers.isEmpty else {
                throw InvalidValue("Choose an app or enter an app bundle identifier.")
            }
            return .sourceApps(identifiers)
        case .creationDate:
            guard let selection = dateChoice?.indexOfSelectedItem else { throw InvalidValue("Choose a creation date.") }
            switch DateChoice.options[selection] {
            case .period(let period):
                return pasteNowKind == .creationDate ? .pasteNowCreationDate(.dynamicDate(period)) : .calendarPeriod(period)
            case .specific:
                guard let date else { throw InvalidValue("Choose a creation date.") }
                return pasteNowKind == .creationDate ? .pasteNowCreationDate(.staticDate(date.dateValue)) : .date(date.dateValue)
            case .rolling:
                let text = days?.stringValue.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
                guard let count = Int(text), (0...365_000).contains(count) else {
                    throw InvalidValue("Enter a whole number of days from 0 to 365,000.")
                }
                return .pastDays(count)
            }
        case .fileExtensions:
            if pasteNowKind == .fileExtensions {
                guard let suffix = SmartListRule.normalizedPasteNowFileExtension(inputText) else {
                    throw InvalidValue("Enter a file extension, such as pdf or tar.gz.")
                }
                return .pasteNowFileExtension(suffix)
            }
            let separators = CharacterSet(charactersIn: ",;，；").union(.whitespacesAndNewlines)
            let tokens = raw.components(separatedBy: separators).filter { !$0.isEmpty }
            guard !tokens.isEmpty, tokens.count <= SmartListRule.maximumFileExtensions,
                  tokens.allSatisfy({ SmartListRule.normalizedFileExtension($0) != nil }) else {
                throw InvalidValue("Enter up to 64 file extensions, such as pdf or tar.gz.")
            }
            return .fileExtensions(tokens)
        }
    }

    @objc private func changeKind() {
        let kind = Kind.allCases[kindPicker.indexOfSelectedItem]
        if kind != pasteNowKind { configure(kind) }
        focusValue()
    }

    @objc private func remove() { onRemove?() }

    private func configure(_ kind: Kind, condition: SmartListRule.Condition? = nil) {
        if let index = Kind.allCases.firstIndex(of: kind) { kindPicker.selectItem(at: index) }
        for view in input.arrangedSubviews { view.removeFromSuperview() }
        text = nil
        kinds = []
        dateChoice = nil
        days = nil
        date = nil
        switch condition {
        case .pasteNowContainsText, .pasteNowFileExtension, .pasteNowCreationDate: pasteNowKind = kind
        case nil where kind == .creationDate: pasteNowKind = kind
        default: pasteNowKind = kind == .uniformType ? kind : nil
        }
        primaryInput = nil

        switch kind {
        case .containsText, .historySearch:
            var initial = ""
            switch condition {
            case .containsText(let value), .pasteNowContainsText(let value), .historySearch(let value): initial = value
            default: break
            }
            let field = textInput(initial, placeholder: kind == .containsText ? "Text to match" : "Search history keywords")
            addInput(field)
        case .kinds:
            var selected: [ClipKind] = []
            if case .kinds(let values) = condition { selected = values }
            kinds = ClipKind.allCases.map { kind in
                let checkbox = NSButton(checkboxWithTitle: kind.label, target: nil, action: nil)
                checkbox.state = selected.contains(kind) ? .on : .off
                return (kind, checkbox)
            }
            addInput(optionLine(kinds.prefix(4).map(\.1)))
            addInput(optionLine(kinds.dropFirst(4).map(\.1)))
            primaryInput = kinds.first?.1
        case .uniformType:
            var initial = ""
            if case .pasteNowUniformType(let value) = condition { initial = value }
            let field = textInput(initial, placeholder: "For example, public.html")
            field.setAccessibilityLabel(Kind.uniformType.title)
            addInput(field)
        case .sourceApps:
            var initial = ""
            if case .sourceApps(let identifiers) = condition { initial = identifiers.joined(separator: ", ") }
            let field = textInput(initial, placeholder: "App bundle IDs")
            let choose = NSButton(title: settingsText("Choose Apps…"), target: self, action: #selector(chooseApps))
            choose.setContentCompressionResistancePriority(.required, for: .horizontal)
            let controls = NSStackView(views: [field, choose])
            controls.alignment = .centerY
            controls.spacing = 5
            addInput(controls)
        case .creationDate:
            addInput(dateInput(condition))
        case .fileExtensions:
            switch condition {
            case .pasteNowFileExtension(let value):
                addInput(textInput(value, placeholder: "File Extension"))
            case .fileExtensions(let values):
                addInput(textInput(values.joined(separator: ", "), placeholder: "For example, pdf, tar.gz"))
            default:
                addInput(textInput("", placeholder: "For example, pdf, tar.gz"))
            }
        }
    }

    private func addInput(_ view: NSView) {
        input.addArrangedSubview(view)
        view.widthAnchor.constraint(equalTo: input.widthAnchor).isActive = true
    }

    private func textInput(_ value: String, placeholder: String) -> NSTextField {
        let field = NSTextField(string: value)
        field.placeholderString = settingsText(placeholder)
        field.setAccessibilityLabel(settingsText(placeholder))
        field.setContentHuggingPriority(.defaultLow, for: .horizontal)
        field.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
        text = field
        primaryInput = field
        return field
    }

    private func optionLine(_ buttons: [NSButton]) -> NSStackView {
        let line = NSStackView(views: buttons + [NSView()])
        line.alignment = .centerY
        line.spacing = 5
        return line
    }

    private func dateInput(_ condition: SmartListRule.Condition?) -> NSView {
        let popup = NSPopUpButton(frame: .zero, pullsDown: false)
        popup.addItems(withTitles: DateChoice.options.map(\.title))
        popup.setAccessibilityLabel(settingsText("Creation Date"))
        popup.target = self
        popup.action = #selector(changeDateOption)
        let dayField = NSTextField(string: "7")
        dayField.setAccessibilityLabel(settingsText("Days"))
        dayField.widthAnchor.constraint(equalToConstant: 56).isActive = true
        let picker = NSDatePicker()
        picker.datePickerStyle = .textFieldAndStepper
        picker.datePickerElements = .yearMonthDay
        picker.dateValue = .now
        picker.setAccessibilityLabel(settingsText("Selected Date"))
        switch condition {
        case .calendarPeriod(let period), .pasteNowCreationDate(.dynamicDate(let period)):
            if let index = DateChoice.options.firstIndex(where: {
                if case .period(let other) = $0 { return period == other }
                return false
            }) { popup.selectItem(at: index) }
        case .pastDays(let count):
            popup.selectItem(withTitle: DateChoice.rolling.title)
            dayField.stringValue = String(count)
        case .date(let value), .pasteNowCreationDate(.staticDate(let value)):
            popup.selectItem(withTitle: DateChoice.specific.title)
            picker.dateValue = value
        default: break
        }
        dateChoice = popup
        days = dayField
        date = picker
        let controls = NSStackView(views: [popup, dayField, picker, NSView()])
        controls.alignment = .centerY
        controls.spacing = 5
        changeDateOption()
        return controls
    }

    @objc private func changeDateOption() {
        guard let dateChoice else { return }
        days?.isHidden = dateChoice.selectedItem?.title != DateChoice.rolling.title
        date?.isHidden = dateChoice.selectedItem?.title != DateChoice.specific.title
        if let days, !days.isHidden { primaryInput = days }
        else if let date, !date.isHidden { primaryInput = date }
        else { primaryInput = dateChoice }
    }

    @objc private func chooseApps() {
        guard let window else { return }
        let picker = NSOpenPanel()
        picker.prompt = settingsText("Choose")
        picker.allowedContentTypes = [.applicationBundle]
        picker.allowsMultipleSelection = true
        picker.directoryURL = FileManager.default.urls(for: .applicationDirectory, in: .localDomainMask).first
        picker.beginSheetModal(for: window) { [weak self] response in
            guard response == .OK, let self, let text = self.text else { return }
            let additions = picker.urls.compactMap { Bundle(url: $0)?.bundleIdentifier }
            text.stringValue = Set(self.appIdentifiers(text.stringValue)).union(additions).sorted().joined(separator: ", ")
        }
    }

    private func appIdentifiers(_ value: String) -> [String] {
        let separators = CharacterSet(charactersIn: ",;，；").union(.whitespacesAndNewlines)
        let pieces = value.components(separatedBy: separators).filter { !$0.isEmpty }
        return Array(Set(pieces)).sorted()
    }
}
