import AppKit
import ClipboardCore

extension QuickExclusionCandidate {
    typealias RuleKind = PasteNowExclusions.Content.Kind

    var ruleKind: RuleKind? {
        switch kind {
        case .parentFolder: return .filePathPrefix
        case .filename: return .fileNamePattern
        case .pathContains: return .filePathContains
        case .pasteboardType, .images: return .pasteboardType
        case .text: return .textContains
        case .sourceApp: return nil
        }
    }

    func rule(matching editedValue: String) throws -> ClipboardExclusionRule {
        guard let ruleKind else { throw ClipboardExclusionRuleError.invalidArchive }
        guard !editedValue.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
            throw ClipboardExclusionRuleError.emptyPattern
        }
        var rule = ClipboardExclusionRule(field: .text, operation: .contains, pattern: "")
        rule.setPasteNowKind(ruleKind)
        rule.setEditedPattern(editedValue, caseSensitive: false)
        try rule.validateEditorInput()
        return rule
    }

    func title(appName: String?) -> String {
        switch kind {
        case .parentFolder: return uiText("Exclude Containing Folder")
        case .filename: return uiText("Exclude File Names or Extensions")
        case .pathContains: return uiText("Exclude Paths Containing")
        case .pasteboardType: return uiText("Exclude Custom Clipboard Type")
        case .images: return uiText("Exclude All Images")
        case .text: return uiText("Exclude Text Containing")
        case .sourceApp: return uiText("Exclude Source App (%@)", appName ?? value)
        }
    }

    var hint: String {
        switch kind {
        case .parentFolder: return uiText("Includes files in subfolders.")
        case .filename: return uiText("Use * or ? to match similar names, such as *.tmp.")
        case .pathContains: return uiText("Matches file paths and paths copied as text.")
        case .pasteboardType: return uiText("Checks the advertised format before reading the clipboard.")
        case .images: return uiText("Matches image formats that conform to public.image.")
        case .text: return uiText("Edit the keyword to match other text you want to ignore.")
        case .sourceApp: return value
        }
    }
}

@MainActor
extension AppPreferences {
    struct AddedExclusions {
        var added = 0
        var duplicates = 0
        var blockedApp: String?
    }

    func availableExclusions(_ candidates: [QuickExclusionCandidate]) -> [QuickExclusionCandidate] {
        let blocked = blockedBundleIDs
        let matcher = ClipboardExclusionMatcher(contentExclusionRules)
        return candidates.filter {
            $0.kind != .sourceApp || (!blocked.contains($0.value) && !matcher.excludesSourceApp($0.value))
        }
    }

    func addExclusions(_ choices: [QuickExclusionCandidate]) throws -> AddedExclusions {
        var rules = contentExclusionRules
        var apps = blockedBundleIDs
        var result = AddedExclusions()
        for choice in choices where choice.isSelected {
            if choice.kind == .sourceApp {
                let id = choice.value
                guard !id.isEmpty, !apps.contains(id), !ClipboardExclusionMatcher(rules).excludesSourceApp(id) else {
                    result.duplicates += 1
                    continue
                }
                if let index = rules.firstIndex(where: {
                    $0.field == .sourceApp && $0.operation == .isExactly && $0.pattern == id
                }) {
                    rules[index].isEnabled = true
                } else {
                    apps.insert(id)
                    result.blockedApp = id
                }
            } else {
                let rule = try choice.rule(matching: choice.value)
                guard !rules.contains(where: { $0.hasSameEditorCondition(as: rule) }) else {
                    result.duplicates += 1
                    continue
                }
                guard rules.count < ClipboardExclusionRule.maximumRules else {
                    throw ClipboardExclusionRuleError.tooManyRules
                }
                rules.append(rule)
            }
            result.added += 1
        }
        if result.added > 0 { try setExclusions(rules: rules, apps: apps) }
        return result
    }
}

@MainActor
final class QuickExclusionForm: NSObject, NSTextFieldDelegate {
    private struct Row {
        let candidate: QuickExclusionCandidate
        let view: NSStackView
        let button: NSButton
        let editor: NSTextField?
    }

    private var rows: [Row] = []
    private weak var add: NSButton?

    func makeDialog(candidates: [QuickExclusionCandidate], appName: String?,
                    manage: @escaping () -> Void,
                    submit: @escaping ([QuickExclusionCandidate]) throws -> Void) -> ClipboardDialog {
        let dialog = ClipboardDialog(title: uiText("Add Exclusion Rule"), primary: uiText("Add Rule")) { [self] dialog in
            let selected = rows.compactMap { row -> QuickExclusionCandidate? in
                guard row.button.state == .on else { return nil }
                return QuickExclusionCandidate(kind: row.candidate.kind,
                                               value: row.editor?.stringValue ?? row.candidate.value, isSelected: true)
            }
            guard !selected.isEmpty else { return false }
            do {
                try submit(selected)
                return true
            } catch {
                dialog.report(error.localizedDescription)
                return false
            }
        }
        let prompt = NSTextField(wrappingLabelWithString: candidates.isEmpty
            ? uiText("No suggestions for this clip. You can add a rule in Settings.")
            : uiText("Select one or more features to ignore future copies matching any of them."))
        var content: [NSView] = [prompt]
        if !candidates.isEmpty {
            let stack = NSStackView()
            stack.orientation = .vertical
            stack.alignment = .leading
            stack.spacing = 12
            for candidate in candidates {
                let row = makeRow(candidate, appName: appName)
                stack.addArrangedSubview(row)
                row.widthAnchor.constraint(equalTo: stack.widthAnchor).isActive = true
            }
            let scroll = NSScrollView()
            scroll.drawsBackground = false
            scroll.hasVerticalScroller = true
            let document = FlippedView()
            document.translatesAutoresizingMaskIntoConstraints = false
            scroll.documentView = document
            stack.translatesAutoresizingMaskIntoConstraints = false
            document.addSubview(stack)
            NSLayoutConstraint.activate([
                document.topAnchor.constraint(equalTo: scroll.contentView.topAnchor),
                document.leadingAnchor.constraint(equalTo: scroll.contentView.leadingAnchor),
                document.widthAnchor.constraint(equalTo: scroll.contentView.widthAnchor),
                stack.leadingAnchor.constraint(equalTo: document.leadingAnchor, constant: 2),
                stack.trailingAnchor.constraint(equalTo: document.trailingAnchor, constant: -16),
                stack.topAnchor.constraint(equalTo: document.topAnchor, constant: 3),
                stack.bottomAnchor.constraint(equalTo: document.bottomAnchor, constant: -3)
            ])
            content.append(scroll)
        } else {
            content.append(NSView())
        }
        let manageButton = DialogActionButton(uiText("Manage Exclusions…")) { [weak dialog] in
            dialog?.finish()
            DispatchQueue.main.async { manage() }
        }
        add = dialog.primaryButton
        refresh()
        let selected = rows.first(where: { $0.candidate.isSelected })
        let focus: NSView
        if let editor = selected?.editor {
            focus = editor
        } else {
            focus = selected?.button ?? rows.first?.button ?? manageButton
        }
        dialog.setContent(content, firstResponder: focus, accessoryButton: manageButton, resizable: true)
        return dialog
    }

    private func makeRow(_ candidate: QuickExclusionCandidate, appName: String?) -> NSView {
        let title = candidate.title(appName: appName)
        let button = NSButton(checkboxWithTitle: title, target: self, action: #selector(toggle(_:)))
        button.state = candidate.isSelected ? .on : .off
        button.font = .systemFont(ofSize: 13, weight: .medium)
        button.setAccessibilityHelp(candidate.hint)
        if candidate.kind == .sourceApp { button.toolTip = title }
        button.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
        button.cell?.lineBreakMode = .byTruncatingTail
        let stack = NSStackView(views: [button])
        stack.orientation = .vertical
        stack.alignment = .trailing
        stack.spacing = 3
        var field: NSTextField?
        if candidate.kind != .sourceApp {
            let editor = NSTextField(string: candidate.value)
            editor.maximumNumberOfLines = 1
            editor.usesSingleLineMode = true
            editor.lineBreakMode = candidate.kind == .text ? .byTruncatingTail : .byTruncatingMiddle
            editor.allowsExpansionToolTips = candidate.kind != .text
            editor.delegate = self
            editor.setAccessibilityLabel(title)
            editor.setAccessibilityHelp(candidate.hint)
            editor.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
            stack.addArrangedSubview(editor)
            editor.widthAnchor.constraint(equalTo: stack.widthAnchor, constant: -22).isActive = true
            field = editor
        }
        let hint = HistoryDialogs.note(candidate.hint)
        if candidate.kind == .sourceApp {
            hint.maximumNumberOfLines = 1
            hint.lineBreakMode = .byTruncatingMiddle
            hint.allowsExpansionToolTips = true
            hint.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
        }
        stack.addArrangedSubview(hint)
        hint.widthAnchor.constraint(equalTo: stack.widthAnchor, constant: -22).isActive = true
        button.widthAnchor.constraint(equalTo: stack.widthAnchor).isActive = true
        rows.append(Row(candidate: candidate, view: stack, button: button, editor: field))
        return stack
    }

    func controlTextDidBeginEditing(_ notification: Notification) {
        if let field = notification.object as? NSTextField { revealRow(for: field) }
    }

    @objc private func toggle(_ sender: NSButton) {
        refresh()
        if sender.state == .on { revealRow(for: sender) }
    }

    private func revealRow(for control: NSControl) {
        guard let row = rows.first(where: { $0.button === control || $0.editor === control }) else { return }
        row.view.scrollToVisible(row.view.bounds)
    }

    private func refresh() {
        var count = 0
        for row in rows {
            let active = row.button.state == .on
            row.editor?.isEnabled = active
            if active { count += 1 }
        }
        add?.title = count > 1 ? uiText("Add %lld Rules", Int64(count)) : uiText("Add Rule")
        add?.isEnabled = count > 0
    }

    private final class FlippedView: NSView {
        override var isFlipped: Bool { true }
    }
}
