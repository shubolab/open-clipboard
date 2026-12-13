import AppKit
import ClipboardCore

@MainActor
final class HistoryAgeControl: NSStackView, NSTextFieldDelegate {
    private let preferences: AppPreferences
    private let popup = NSPopUpButton()
    private let days = NSTextField()
    private static let presets: [(HistoryAgeLimit, String)] = [
        (.days(1), "1 day"), (.days(2), "2 days"), (.days(3), "3 days"),
        (.days(7), "1 week"), (.days(14), "2 weeks"),
        (.calendarMonths(1), "1 month"), (.calendarMonths(2), "2 months"),
        (.calendarMonths(6), "6 months"), (.calendarMonths(12), "1 year"),
        (.unlimited, "No age limit")
    ]

    init(preferences: AppPreferences) {
        self.preferences = preferences
        super.init(frame: .zero)
        orientation = .horizontal
        alignment = .centerY
        spacing = 8
        popup.addItems(withTitles: Self.presets.map { settingsText($0.1) })
        popup.addItem(withTitle: settingsText("Custom days"))
        popup.setAccessibilityLabel(settingsText("Keep history for"))
        popup.target = self
        popup.action = #selector(selectPeriod)
        days.setAccessibilityLabel(settingsText("Keep history for (days)"))
        days.widthAnchor.constraint(equalToConstant: 85).isActive = true
        days.alignment = .right
        days.font = .monospacedDigitSystemFont(ofSize: NSFont.systemFontSize, weight: .regular)
        days.bezelStyle = .roundedBezel
        days.placeholderString = "0–3650"
        days.delegate = self
        days.target = self
        days.action = #selector(commit)
        addArrangedSubview(popup)
        addArrangedSubview(days)
        refresh()
    }

    required init?(coder: NSCoder) { nil }

    func refresh() {
        let saved = preferences.historyAgeLimit
        if let index = Self.presets.firstIndex(where: { $0.0 == saved }) {
            popup.selectItem(at: index)
            days.isHidden = true
        } else if case .days(let count) = saved {
            popup.selectItem(at: Self.presets.count)
            days.stringValue = String(count)
            days.isHidden = false
        }
    }

    @objc private func selectPeriod() {
        let index = popup.indexOfSelectedItem
        if Self.presets.indices.contains(index) {
            preferences.historyAgeLimit = Self.presets[index].0
            refresh()
        } else {
            // Picking Custom must never shorten retention before a value is entered.
            if days.isHidden { days.stringValue = "" }
            days.isHidden = false
            days.selectText(nil)
        }
    }

    func controlTextDidEndEditing(_ notification: Notification) { commit() }

    @objc private func commit() {
        guard !days.isHidden, popup.indexOfSelectedItem == Self.presets.count else { return }
        let raw = days.stringValue.trimmingCharacters(in: .whitespacesAndNewlines)
        if let value = Int(raw), (0...3_650).contains(value) {
            preferences.historyAgeLimit = value == 0 ? .unlimited : .days(value)
        } else if !raw.isEmpty {
            NSSound.beep()
        }
        refresh()
    }
}
