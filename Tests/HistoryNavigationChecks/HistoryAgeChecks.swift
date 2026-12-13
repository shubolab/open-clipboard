import AppKit
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkHistoryAgeLimit() throws {
        let domain = "dev.openclipboard.retention-check.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: domain)!
        defer { defaults.removePersistentDomain(forName: domain) }
        let prefs = AppPreferences(defaults: defaults)
        try expect(prefs.historyAgeLimit == .days(30), "The legacy default is a fixed 30 days")
        defaults.set(0, forKey: "historyAgeDays")
        try expect(prefs.historyAgeLimit == .unlimited, "Keep existing no-expiry settings")
        defaults.set(41, forKey: "historyAgeDays")
        var changes = [HistoryAgeLimit]()
        prefs.onChange = { [weak prefs] in
            if let prefs { changes.append(prefs.historyAgeLimit) }
        }
        let control = HistoryAgeControl(preferences: prefs)
        guard let popup = control.arrangedSubviews.compactMap({ $0 as? NSPopUpButton }).first,
              let field = control.arrangedSubviews.compactMap({ $0 as? NSTextField }).first else {
            throw Failure(message: "Missing history age controls")
        }
        func choose(_ label: String) throws {
            popup.selectItem(withTitle: settingsText(label))
            try expect(popup.title == settingsText(label) && popup.sendAction(popup.action, to: popup.target),
                       "Missing preset action for \(label)")
        }
        func commit(_ text: String) throws {
            field.stringValue = text
            try expect(field.sendAction(field.action, to: field.target), "Missing days action")
        }
        try expect(popup.title == settingsText("Custom days") && !field.isHidden && field.integerValue == 41,
                   "Existing fixed days remain editable")
        for (index, value) in [1, 2, 6, 12].enumerated() {
            try choose(["1 month", "2 months", "6 months", "1 year"][index])
            let reloaded = AppPreferences(defaults: defaults)
            try expect(changes.count == index + 1 && changes.last == .calendarMonths(value)
                       && field.isHidden && reloaded.historyAgeLimit == .calendarMonths(value)
                       && defaults.integer(forKey: "historyAgeDays") == 41, "Persist one calendar change atomically")
        }
        try choose("Custom days")
        try expect(!field.isHidden && changes.count == 4 && prefs.historyAgeLimit == .calendarMonths(12),
                   "Opening the editor must not trigger retention")
        try commit("")
        try expect(changes.count == 4 && field.isHidden && popup.title == settingsText("1 year"),
                   "An empty edit restores the previous period")
        try choose("Custom days")
        try commit("41")
        try expect(changes.count == 5 && prefs.historyAgeLimit == .days(41)
                   && defaults.object(forKey: "historyAgeMonths") == nil, "Switch back without intermediate values")
        try commit("0")
        try expect(changes.count == 6 && field.isHidden && popup.title == settingsText("No age limit")
                   && AppPreferences(defaults: defaults).historyAgeLimit == .unlimited, "Disable only age cleanup")
        try choose("2 weeks")
        try choose("2 weeks")
        try expect(changes.count == 7 && prefs.historyAgeLimit == .days(14), "No repeat work for the same preset")
        try choose("Custom days")
        try commit("30")
        try expect(changes.count == 8 && !field.isHidden && prefs.historyAgeLimit == .days(30)
                   && popup.title == settingsText("Custom days"), "Thirty days and a calendar month remain distinct")
        try commit("3650")
        try expect(field.stringValue == "3650" && prefs.historyAgeLimit == .days(3650),
                   "The longest custom limit remains editable without thousands separators")
        print("PASS history age preferences, calendar presets, preserved day limits and safe custom entry")
    }
}
