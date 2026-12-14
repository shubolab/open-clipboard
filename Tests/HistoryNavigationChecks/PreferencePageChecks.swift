import AppKit
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkPreferencePages() throws {
        let domain = "dev.openclipboard.pane-checks." + UUID().uuidString
        let defaults = UserDefaults(suiteName: domain)!
        defer { defaults.removePersistentDomain(forName: domain) }
        let prefs = AppPreferences(defaults: defaults)
        prefs.historyAgeLimit = .calendarMonths(6)
        prefs.blockedBundleIDs = ["dev.example.A"]
        let rule = ClipboardExclusionRule(field: .text, operation: .isExactly, pattern: "demo")
        try prefs.setContentExclusionRules([rule])
        let controller = PreferencesWindowController(preferences: prefs)
        guard let window = controller.window, let tabs = window.contentViewController as? NSTabViewController else {
            throw Failure(message: "Missing native settings toolbar")
        }
        defer { window.close() }
        let labels = ["General", "Shortcuts", "Exclusion Rules", "Advanced", "Labs", "About"].map { settingsText($0) }
        try expect(tabs.tabViewItems.map(\.label) == labels && tabs.tabViewItems.allSatisfy { $0.image != nil },
                   "The six local panes must keep their names, order and icons")
        try expect(tabs.tabViewItems.dropFirst().allSatisfy { $0.viewController?.isViewLoaded == false },
                   "Opening General should leave the other five panes unloaded")
        var changes = 0
        prefs.onChange = { changes += 1 }
        func children(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(children) }
        func page(_ item: PreferencesPage) throws -> NSView {
            tabs.tabView.selectTabViewItem(withIdentifier: item.rawValue)
            window.contentView?.layoutSubtreeIfNeeded()
            guard let view = tabs.tabView.selectedTabViewItem?.view, controller.selectedPage == item else {
                throw Failure(message: "The selected settings pane is wrong")
            }
            try expect(window.contentLayoutRect.width == 770 && abs(window.contentLayoutRect.height - item.height) < 2,
                       "Keep the 770-point settings width and fit the selected pane (\(item), \(window.contentLayoutRect))")
            return view
        }
        for item in PreferencesPage.allCases { _ = try page(item) }
        try expect(changes == 0 && prefs.historyAgeLimit == .calendarMonths(6), "Browsing settings preserves stored preferences")
        let general = children(try page(.general))
        guard let capture = general.compactMap({ $0 as? NSButton }).first(where: {
            $0.title == settingsText("Record clipboard changes")
        }), let interval = general.compactMap({ $0 as? NSPopUpButton }).first(where: {
            $0.itemTitles == ClipboardPollingInterval.allCases.map(\.title)
        }) else { throw Failure(message: "Missing monitoring settings") }
        prefs.monitorEnabled = false
        prefs.clipboardPollingInterval = .adaptive
        controller.refreshMonitoringControls()
        try expect(capture.state == .off && interval.title == ClipboardPollingInterval.adaptive.title,
                   "The status menu and settings must agree on monitoring")
        interval.selectItem(withTitle: ClipboardPollingInterval.normal.title)
        _ = interval.sendAction(interval.action, to: interval.target)
        try expect(prefs.clipboardPollingInterval == .normal, "The interval popup must update the saved service interval")
        guard let merged = children(try page(.labs)).compactMap({ $0 as? NSButton }).first(where: {
            $0.title == settingsText("Save multiple copied files as one clip")
        }) else { throw Failure(message: "Missing Labs file grouping") }
        try expect(prefs.splitCopiedFiles && merged.state == .off, "Separate files remain the default")
        merged.performClick(nil)
        try expect(!AppPreferences(defaults: defaults).splitCopiedFiles, "Grouping must preserve the original preference key")
        merged.performClick(nil)
        try expect(prefs.splitCopiedFiles, "Turning off grouping restores per-file capture")
        print("PASS native settings toolbar, page sizes, monitoring and existing file grouping preference")

        guard let rules = try page(.exclusions) as? ExclusionPreferencesView,
              let apps = children(rules).compactMap({ $0 as? ExcludedApplicationsView }).first else {
            throw Failure(message: "The default exclusions page must show applications")
        }
        let before = changes
        apps.addIdentifiers([" dev.example.B \n dev.example.C ", "dev.example.B", ""])
        try expect(changes == before + 1 && apps.table.numberOfRows == 3 && apps.table.numberOfSelectedRows == 2,
                   "Adding multiple IDs applies only one change and selects the additions")
        apps.addIdentifiers(["dev.example.B"])
        try expect(changes == before + 1, "Duplicates cannot trigger a write or erase undo")
        prefs.blockedBundleIDs = ["dev.example.A", "dev.example.B", "dev.example.D"]
        apps.refresh()
        apps.undoLastChange()
        try expect(prefs.blockedBundleIDs == ["dev.example.A", "dev.example.D"],
                   "Undo preserves quick exclusions made while settings is open")
        apps.table.selectAll(nil)
        apps.removeSelected()
        try expect(prefs.blockedBundleIDs.isEmpty && apps.table.numberOfRows == 0, "Remove every selected app")
        prefs.blockedBundleIDs = ["dev.example.E"]
        apps.undoLastChange()
        try expect(prefs.blockedBundleIDs == ["dev.example.A", "dev.example.D", "dev.example.E"],
                   "Undo removal merges with later external additions")
        var snapshots = 0
        controller.onTestClipboard = { snapshots += 1; return .init(.noClipboard) }
        rules.page = .content
        let content = children(rules)
        guard let test = content.compactMap({ $0 as? NSButton }).first(where: { $0.title == settingsText("Test Clipboard") }),
              let table = content.compactMap({ $0 as? NSTableView }).first(where: { $0 !== apps.table }) else {
            throw Failure(message: "Missing embedded rules editor")
        }
        try expect(table.numberOfRows == 1 && snapshots == 0, "Opening the content table cannot inspect the clipboard")
        test.performClick(nil)
        try expect(snapshots == 1 && prefs.contentExclusionRules == [rule], "Only explicit tests read the board")
        rules.page = .other
        rules.page = .apps
        try expect(apps.table.numberOfRows == 3 && snapshots == 1, "Switching pages preserves exclusions")
        print("PASS application exclusions, batched edits, undo after concurrent changes and explicit clipboard tests")
    }
}
