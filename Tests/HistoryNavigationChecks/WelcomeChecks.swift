import AppKit
import Carbon
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkWelcome() throws {
        let domain = "dev.openclipboard.welcome.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: domain)!
        defer { defaults.removePersistentDomain(forName: domain) }
        let preferences = AppPreferences(defaults: defaults)
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: directory) }
        let path = try HistoryLocation.activeURL(in: directory)
        func launchEvent() -> NSAppleEventDescriptor {
            NSAppleEventDescriptor(eventClass: kCoreEventClass, eventID: kAEOpenApplication,
                                   targetDescriptor: nil, returnID: AEReturnID(kAutoGenerateReturnID),
                                   transactionID: AETransactionID(kAnyTransactionID))
        }
        let event = launchEvent()
        func initial(_ event: NSAppleEventDescriptor?, manual: Bool = true, args: [String] = []) -> AppDelegate.FirstWindow {
            AppDelegate.firstWindow(event: event, arguments: args, manual: manual, preferences: preferences, historyURL: path)
        }
        try expect(initial(event) == .welcome && initial(event, manual: false) == .none &&
                   initial(nil) == .none && initial(event, args: ["--background"]) == .none,
                   "Only an explicit first manual open offers the welcome window")
        for reason in [keyAELaunchedAsLogInItem, keyAELaunchedAsServiceItem] {
            let background = launchEvent()
            background.setParam(NSAppleEventDescriptor(enumCode: reason), forKeyword: keyAEPropData)
            try expect(initial(background) == .none, "Login and service opens never show a welcome window")
        }
        try expect(initial(event) == .welcome && !preferences.hasOpenedHistory,
                   "Checking launch intent leaves preferences and the database untouched")
        let store = try HistoryStore(url: path)
        try expect(initial(event) == .history, "An existing empty database skips first-use onboarding")
        preferences.hasOpenedHistory = true
        try expect(initial(event) == .none, "An upgrade cannot opt an existing user into first launch")
        preferences.hasOpenedHistory = false
        preferences.lastHistoryPanelLocation = HistoryPanelLocation(displayKey: "test", offset: .zero)
        try expect(initial(event) == .none, "A saved panel location also suppresses onboarding")
        let count = try store.countEntries()
        try expect(count == 0, "No automatic example clips")
        print("PASS first manual welcome, background, login, services, existing database and previous panel location")

        let welcome = WelcomeWindowController()
        let window = welcome.window!
        window.alphaValue = 0
        window.ignoresMouseEvents = true
        window.animationBehavior = .none
        window.orderBack(nil)
        defer { window.orderOut(nil) }
        let root = window.contentView!
        func all(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(all) }
        let views = all(root)
        let labels = views.compactMap { $0 as? NSTextField }
        func visibleText() -> String { labels.map(\.stringValue).joined(separator: "\n") }
        welcome.update(historyKey: "⌃⌥⌘V", menuBarVisible: true, candidateKey: "⇧", automaticPaste: false)
        root.layoutSubtreeIfNeeded()
        try expect(labels.count == 9 && visibleText().contains("⌃⌥⌘V") && visibleText().contains("⇧1")
                   && visibleText().contains("⇧0") && visibleText().contains("⌘V"),
                   "Explain the registered fallback and current digit modifier")
        try expect(labels.allSatisfy { !$0.isHiddenOrHasHiddenAncestor && !$0.bounds.isEmpty &&
            root.bounds.contains($0.convert($0.bounds, to: root)) }, "Welcome labels fit within the window")
        welcome.update(historyKey: nil, menuBarVisible: false, candidateKey: "⌥", automaticPaste: true)
        try expect(visibleText().contains(uiText("Choose a history shortcut in Settings.")) &&
                   visibleText().contains("⌥1") && !visibleText().contains("⌘V") && !visibleText().contains("⇧1"),
                   "Never advertise a hidden icon, suspended shortcut or stale manual paste instruction")
        guard let button = views.compactMap({ $0 as? NSButton }).first(where: {
            window.defaultButtonCell === $0.cell && $0.title == uiText("Get Started")
        })
        else { throw Failure(message: "Missing default welcome action") }
        var closed = 0, started = 0
        welcome.onClose = { closed += 1 }
        welcome.onStart = { if !window.isVisible && closed == 1 { started += 1 } }
        button.performClick(nil)
        try expect(closed == 1 && started == 1 && welcome.onStart == nil && welcome.onClose == nil,
                   "Close and release the welcome callbacks before revealing history")
        print("PASS welcome shortcuts, live paste mode, native layout and one-time keyboard action")
    }
}
