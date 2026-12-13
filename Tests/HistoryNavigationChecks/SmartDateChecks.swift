import AppKit
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkSmartDates() throws {
        let created = try SmartListEditor(rule: nil).makeRule()
        try expect(created.matchMode == .all && created.conditions == [.pasteNowCreationDate(.dynamicDate(.today))],
                   "A new smart list starts with all conditions and Today's creation date")
        let existing = SmartListRule(matchMode: .any, conditions: [
            .calendarPeriod(.thisWeek), .pastDays(7), .containsText("example")
        ])
        let edited = try SmartListEditor(rule: existing).makeRule()
        let empty = try SmartListEditor(rule: .init(matchMode: .all, conditions: [])).makeRule()
        try expect(edited == existing && empty.conditions.isEmpty,
                   "Existing local and empty rules keep their original semantics")
        func controls(_ view: NSView) -> [NSButton] {
            (view as? NSButton).map { [$0] } ?? view.subviews.flatMap(controls)
        }
        let first = controls(SmartListEditor(rule: nil))
        try expect(first.first(where: { $0.toolTip == settingsText("Remove Condition") })?.isEnabled == false,
                   "A newly created list keeps its first condition")
        let five = SmartListRule(matchMode: .all, conditions: (1...5).map { .containsText("word \($0)") })
        let form = SmartListEditor(rule: five)
        let buttons = controls(form)
        guard let add = buttons.first(where: { $0.title == settingsText("Add Condition") }),
              let mode = buttons.compactMap({ $0 as? NSPopUpButton }).first(where: {
                  $0.itemTitles.contains(settingsText("Any Condition"))
              }) else { throw Failure(message: "Smart list controls unavailable") }
        try expect(!add.isEnabled, "The all-conditions editor stops at five rows")
        mode.selectItem(at: 1)
        mode.sendAction(mode.action, to: mode.target)
        let changed = try form.makeRule()
        try expect(add.isEnabled && changed.conditions == five.conditions && changed.matchMode == .any,
                   "Any-condition lists accept further rows without losing existing rules")
        let legacy = SmartListRule(matchMode: .all, conditions: five.conditions + [.containsText("legacy")])
        let preserved = try SmartListEditor(rule: legacy).makeRule()
        try expect(preserved == legacy, "Previously saved longer lists do not lose rules")

        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = try HistoryStore(url: directory.appendingPathComponent("dates.sqlite"))
        let now = Date.now
        let calendar = Calendar.current
        let iso = Calendar(identifier: .iso8601)
        guard let week = iso.dateInterval(of: .weekOfYear, for: now),
              let localWeek = calendar.dateInterval(of: .weekOfYear, for: now),
              let day = calendar.dateInterval(of: .day, for: now),
              let month = calendar.dateInterval(of: .month, for: now),
              let year = calendar.dateInterval(of: .year, for: now) else {
            try expect(false, "Calendar boundaries must be available for the current date")
            return
        }
        let yesterday = day.start.addingTimeInterval(-86_400)
        let boundaries = [yesterday, day.start, day.end, week.start, week.end,
                          localWeek.start, localWeek.end, month.start, month.end, year.start, year.end]
        let dates = Set(boundaries.flatMap { [$0.addingTimeInterval(-1), $0, $0.addingTimeInterval(1)] })
        for (index, date) in dates.enumerated() {
            let text = "Date fixture \(index)"
            try store.record(.init(kind: .text, title: text, text: text, payload: .init(items: [
                .init(representations: [.init(type: "public.utf8-plain-text", data: Data(text.utf8))])
            ]), createdAt: date))
        }

        func check(_ name: String, _ condition: SmartListRule.Condition, matches: (Date) -> Bool) throws {
            let rule = SmartListRule(matchMode: .all, conditions: [condition])
            let id = try store.createList(name: name, rule: rule)
            let actual = try store.entries(listID: id).map(\.createdAt)
            try expect(Set(actual) == Set(dates.filter(matches)), "Unexpected smart list boundaries for \(name)")
        }

        try check("ISO week", .pasteNowCreationDate(.dynamicDate(.thisWeek))) { $0 >= week.start }
        try check("Month", .pasteNowCreationDate(.dynamicDate(.thisMonth))) { $0 >= month.start }
        try check("Year", .pasteNowCreationDate(.dynamicDate(.thisYear))) { $0 >= year.start }
        try check("Today", .pasteNowCreationDate(.dynamicDate(.today))) { $0 >= day.start }
        try check("Yesterday", .pasteNowCreationDate(.dynamicDate(.yesterday))) { yesterday <= $0 && $0 <= day.start }
        try check("Selected date", .pasteNowCreationDate(.staticDate(now))) { day.start <= $0 && $0 <= day.end }
        try check("Local week", .calendarPeriod(.thisWeek)) { localWeek.start <= $0 && $0 < localWeek.end }
        try check("Local date", .date(now)) { day.start <= $0 && $0 < day.end }
        print("PASS smart list defaults, ISO weeks, date boundaries and local rule compatibility")
    }
}
