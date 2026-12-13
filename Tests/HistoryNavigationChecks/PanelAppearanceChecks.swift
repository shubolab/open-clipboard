import Foundation
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkPanelAppearance() throws {
        let name = "dev.openclipboard.appearance-checks.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: name)!
        defer { defaults.removePersistentDomain(forName: name) }
        let preferences = AppPreferences(defaults: defaults)
        let normal: [HistoryPanelPosition] = [.menuBar, .pointer, .lastLocation]
        try expect(preferences.showMenuBarIcon && preferences.historyPanelPosition == .menuBar
                   && preferences.historyPanelPositionChoices == normal,
                   "New installations open next to the status icon and offer the three shortcut positions in order")
        try expect(preferences.historyReopenMode == .unlessCopied &&
                   HistoryReopenMode.allCases == [.unlessCopied, .reset, .restore],
                   "The default panel view resets only after a copy, followed by always reset and keep")
        var notifications: [HistoryPanelPosition] = []
        preferences.onChange = { [weak preferences] in
            if let preferences { notifications.append(preferences.historyPanelPosition) }
        }
        preferences.showMenuBarIcon = false
        try expect(notifications == [.pointer] && preferences.historyPanelPositionChoices == [.pointer, .lastLocation],
                   "Hiding the icon resolves the anchor before the single preference notification")
        preferences.historyPanelPosition = .menuBar
        try expect(preferences.historyPanelPosition == .pointer && notifications == [.pointer],
                   "A stale menu selection cannot restore an invisible anchor")
        preferences.showMenuBarIcon = true
        let reopened = AppPreferences(defaults: defaults)
        try expect(reopened.historyPanelPosition == .pointer && reopened.historyPanelPositionChoices == normal,
                   "Showing the icon again restores its menu option and retains the saved pointer preference")
        reopened.historyPanelPosition = .lastLocation
        reopened.showMenuBarIcon = false
        try expect(reopened.historyPanelPosition == .lastLocation,
                   "The saved window position remains usable without a status icon")

        defaults.set(HistoryPanelPosition.menuBar.rawValue, forKey: "historyPanelPosition")
        let hidden = AppPreferences(defaults: defaults)
        try expect(hidden.historyPanelPosition == .pointer
                   && defaults.string(forKey: "historyPanelPosition") == HistoryPanelPosition.pointer.rawValue,
                   "An older installation with a hidden icon migrates its stale menu bar position at startup")
        defaults.set(HistoryPanelPosition.centered.rawValue, forKey: "historyPanelPosition")
        let legacy = AppPreferences(defaults: defaults)
        try expect(legacy.historyPanelPosition == .centered
                   && legacy.historyPanelPositionChoices == [.pointer, .lastLocation, .centered],
                   "The former center option remains visible only while it is selected")
        legacy.historyPanelPosition = .pointer
        try expect(legacy.historyPanelPositionChoices == [.pointer, .lastLocation],
                   "Changing away from the center option restores the regular menu")
        defaults.removeObject(forKey: "historyPanelPosition")
        defaults.set(true, forKey: "showMenuBarIcon")
        defaults.set(true, forKey: "showAtPointer")
        defaults.set(true, forKey: "resetHistoryViewOnOpen")
        let oldFlags = AppPreferences(defaults: defaults)
        try expect(oldFlags.historyPanelPosition == .pointer && oldFlags.historyReopenMode == .reset,
                   "Legacy pointer and reset flags still work when no explicit choices were saved")
        oldFlags.historyReopenMode = .restore
        try expect(AppPreferences(defaults: defaults).historyReopenMode == .restore,
                   "A saved reopen mode overrides the old reset flag after relaunch")
    }
}
