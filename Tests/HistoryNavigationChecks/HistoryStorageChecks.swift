import AppKit
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkHistoryStorage() throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: false)
        defer { try? FileManager.default.removeItem(at: directory) }
        let name = "history-recovered-\(UUID().uuidString).sqlite"
        let database = directory.appendingPathComponent(name)
        let wal = directory.appendingPathComponent(name + "-wal")
        let shm = directory.appendingPathComponent(name + "-shm")
        try Data(count: 2048).write(to: directory.appendingPathComponent("history.sqlite"))
        try Data(count: 1000).write(to: database)
        try expect(PreferencesWindowController.historyStorageBytes(at: database) == 1000,
                   "Ignore the retained old database and tolerate absent SQLite sidecars")
        try Data(count: 2000).write(to: wal)
        try Data(count: 4000).write(to: shm)
        try expect(PreferencesWindowController.historyStorageBytes(at: database) == 7000,
                   "Sum only the active database, WAL and shared memory file")

        let domain = "dev.openclipboard.history.storage." + UUID().uuidString
        let defaults = UserDefaults(suiteName: domain)!
        defer { defaults.removePersistentDomain(forName: domain) }
        let preferences = AppPreferences(defaults: defaults)
        let settings = PreferencesWindowController(preferences: preferences)
        settings.historyDatabaseURL = database
        var revealed: [URL] = []
        settings.onRevealHistoryDatabase = { revealed.append($0) }
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        guard let tabs = settings.window?.contentViewController as? NSTabViewController,
              let history = tabs.tabViewItems.first(where: { $0.label == settingsText("Advanced") }),
              let pane = history.viewController?.view as? NSScrollView else {
            throw Failure(message: "Advanced settings must scroll to reach the storage controls")
        }
        let controls = descendants(pane)
        guard let section = tabs.tabViewItems.first(where: { $0.label == settingsText("Exclusion Rules") }),
              let rules = section.viewController?.view as? ExclusionPreferencesView else {
            throw Failure(message: "Missing exclusions in Settings")
        }
        tabs.transitionOptions = []
        tabs.tabView.selectTabViewItem(section)
        rules.page = .other
        try checkClipSizeLimits(preferences, defaults: defaults, controls: descendants(rules), directory: directory)
        let buttons = controls.compactMap { $0 as? NSButton }
        guard let reveal = buttons.first(where: { $0.title == uiText("Show in Finder") }),
              let refresh = buttons.first(where: { $0.title == settingsText("Refresh") }),
              let size = controls.compactMap({ $0 as? NSTextField }).first(where: {
                  $0.stringValue == settingsText("Unavailable")
              }) else { throw Failure(message: "Missing database size and Finder controls") }
        try expect(!reveal.isEnabled, "Configuring the database URL alone does not measure it")
        tabs.transitionOptions = []
        tabs.tabView.selectTabViewItem(history)
        let initial = ByteCountFormatter.string(fromByteCount: 7000, countStyle: .file)
        try expect(size.stringValue == initial && reveal.isEnabled, "Entering Advanced measures the active files")
        reveal.performClick(nil)
        try expect(revealed == [database], "Reveal the active database, including a recovered history")
        try Data(count: 5000).write(to: wal)
        try expect(size.stringValue == initial, "A file size change does not trigger background work")
        refresh.performClick(nil)
        try expect(size.stringValue == ByteCountFormatter.string(fromByteCount: 10000, countStyle: .file),
                   "Refresh reads current metadata without caching old sizes")
        tabs.tabView.selectTabViewItem(at: 0)
        try FileManager.default.removeItem(at: wal)
        tabs.tabView.selectTabViewItem(history)
        try expect(size.stringValue == ByteCountFormatter.string(fromByteCount: 5000, countStyle: .file),
                   "Revisiting the tab accounts for deleted sidecars")
        try FileManager.default.removeItem(at: database)
        reveal.performClick(nil)
        try expect(!reveal.isEnabled && size.stringValue == settingsText("Unavailable") && revealed == [database],
                   "A missing database must not reveal a sidecar or the wrong file")
        print("PASS on-demand database size, SQLite sidecars, recovered path and Finder handoff")
    }

    private static func checkClipSizeLimits(_ preferences: AppPreferences, defaults: UserDefaults,
                                            controls: [NSView], directory: URL) throws {
        let unit = 1_024 * 1_024
        let fields = controls.compactMap { $0 as? NSTextField }
        guard let field = fields.first(where: {
            $0.isEditable && $0.accessibilityLabel() == settingsText("Maximum new clip (MiB)")
        }), let commit = field.action else { throw Failure(message: "Missing per-clip size preference") }
        func enter(_ value: Int) throws {
            field.stringValue = String(value)
            try expect(NSApp.sendAction(commit, to: field.target, from: field) && preferences.maxClipMB == value
                       && field.integerValue == value, "Commit a \(value) MiB clip limit in Other Rules")
        }
        let initial = preferences.clipSizeLimits
        try expect(field.integerValue == 16 && initial.maximumBytes == 16 * unit && initial.pasteBytes(for: 1) == 32 * unit,
                   "Preserve the default capture and paste limits")
        try enter(0)
        let reopened = AppPreferences(defaults: defaults)
        let limits = reopened.clipSizeLimits
        try expect(reopened.maxClipMB == 0 && limits.maximumBytes == 512 * unit && limits.textImportBytes == 16 * unit,
                   "Zero survives relaunch with independent capture and text file safeguards")
        try expect(limits.pasteBytes(for: 1) == 512 * unit && limits.pasteBytes(for: 2) == 32 * unit,
                   "Only a single clip may exceed the normal paste budget")
        func allowed(_ bytes: Int, clips: Int = 1, pending: Int = 0, queued: Int = 0) -> Bool {
            limits.canQueue(bytes: bytes, clipCount: clips, pendingWrites: pending, queuedBytes: queued)
        }
        try expect(allowed(23 * unit, pending: 1, queued: unit) && !allowed(23 * unit + 1, pending: 1, queued: unit)
                   && !allowed(1, pending: 8), "Queued clips still share 24 MiB and eight write slots")
        try expect(allowed(512 * unit) && !allowed(512 * unit + 1) && !allowed(25 * unit, clips: 2)
                   && !allowed(25 * unit, pending: 1) && !allowed(1, pending: 1, queued: 25 * unit),
                   "A larger clip requires exclusive use of an idle writer")

        let file = directory.appendingPathComponent("lines.txt")
        var data = Data(repeating: 0x78, count: unit)
        data.append(contentsOf: "\nsecond".utf8)
        try data.write(to: file)
        let lines = try TextFileImport.lines(at: file, maximumBytes: limits.textImportBytes)
        try expect(lines.count == 2 && lines.last == "second", "Disabling the clip limit still permits line imports")
        try enter(1)
        let small = preferences.clipSizeLimits
        try expect(small.maximumBytes == unit && small.textImportBytes == unit && small.pasteBytes(for: 2) == 32 * unit,
                   "A small positive limit applies to imports and preserves the paste budget")
        do {
            _ = try TextFileImport.lines(at: file, maximumBytes: small.textImportBytes)
            throw Failure(message: "A file larger than the configured limit should be rejected")
        } catch let error as CocoaError where error.code == .fileReadTooLarge {}
        try enter(512)
        let high = preferences.clipSizeLimits
        try expect(high.textImportBytes == 16 * unit && high.pasteBytes(for: 2) == 512 * unit
                   && high.canQueue(bytes: 511 * unit, clipCount: 2, pendingWrites: 1, queuedBytes: unit),
                   "A positive custom limit retains the existing queue and multi-clip paste budgets")
        defaults.set(Int.max, forKey: "maxClipMB")
        try expect(preferences.clipSizeLimits.maximumBytes == 512 * unit, "Bound saved limits before byte conversion")
        preferences.maxClipMB = .min
        try expect(preferences.maxClipMB == 1, "An invalid negative value cannot disable the user's limit")
        try enter(16)
        print("PASS per-clip size settings, zero and positive limits, write and paste budgets, and text imports")
    }
}
