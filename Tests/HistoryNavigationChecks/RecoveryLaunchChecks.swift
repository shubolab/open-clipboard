import AppKit
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkRecoveryLimits() throws {
        let files = FileManager.default
        let dir = files.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        try files.createDirectory(at: dir, withIntermediateDirectories: false)
        defer { try? files.removeItem(at: dir) }
        let file = dir.appendingPathComponent(".recovery-launch-history")
        let start = Date(timeIntervalSinceReferenceDate: 10_000)
        var diskReads = 0
        var free: Int64? = 12_345
        let history = RecoveryLaunchHistory(directory: dir)
        func reserve(_ seconds: Int, accepted: Bool = true) throws -> RecoveryLaunchHistory {
            let process = RecoveryLaunchHistory(directory: dir)
            let result = try process.reserveLaunch(at: start.addingTimeInterval(Double(seconds))) { _ in
                diskReads += 1
                return free
            }
            try expect(result == accepted, "Wrong launch decision at second \(seconds)")
            return process
        }
        func checkPause(_ pause: RecoveryPause?) throws {
            let saved = try RecoveryLaunchHistory(directory: dir).pause()
            try expect(saved == pause, "Wrong persisted pause reason or stale resource observation")
        }
        let first = try reserve(0)
        try first.recordPressure(true)
        let second = try reserve(20)
        try first.recordPressure(false)
        try second.recordPressure(true)
        try second.recordPressure(false)
        _ = try reserve(40)
        try expect(diskReads == 0, "Do not query capacity on ordinary launches")
        _ = try reserve(119, accepted: false)
        let combined = RecoveryPause(reason: .rapid, memoryPressure: true, lowDiskBytes: free)
        try checkPause(combined)
        free = nil
        try first.recordPressure(false)
        _ = try reserve(9_000, accepted: false)
        try checkPause(combined)
        try expect(diskReads == 1, "A persisted pause must not be reclassified using a later disk reading")
        try history.reset()
        try checkPause(nil)
        try expect(!files.fileExists(atPath: file.path), "Clean exit and explicit retry clear all prior observations")
        print("PASS rapid restart guard, sparse disk samples, prior memory pressure and clean reset")

        let stale = try reserve(0)
        try stale.recordPressure(true)
        _ = try reserve(40)
        _ = try reserve(80)
        _ = try reserve(120)
        _ = try reserve(121, accepted: false)
        try checkPause(.init(reason: .rapid, memoryPressure: false, lowDiskBytes: nil))
        try history.reset()
        free = RecoveryLaunchHistory.lowDiskThreshold
        let normal = try reserve(0)
        try normal.recordPressure(true)
        try normal.recordPressure(false)
        for i in 1..<8 { _ = try reserve(i * 450) }
        _ = try reserve(3_600)
        _ = try reserve(3_601, accepted: false)
        try checkPause(.init(reason: .hourly, memoryPressure: false, lowDiskBytes: nil))
        try history.reset()
        free = 0
        for i in 0..<8 { _ = try reserve(i * 180) }
        _ = try reserve(1_500, accepted: false)
        try checkPause(.init(reason: .hourly, memoryPressure: false, lowDiskBytes: 0))
        try history.reset()
        free = -1
        let warning = try reserve(0)
        try warning.recordPressure(true)
        _ = try reserve(10)
        _ = try reserve(20)
        _ = try reserve(30, accepted: false)
        try checkPause(.init(reason: .rapid, memoryPressure: true, lowDiskBytes: nil))
        try history.reset()
        print("PASS independent two-minute and hourly windows, pressure recovery and disk thresholds")

        try Data(#"{"recent":[9995,9998],"suspended":false}"#.utf8).write(to: file)
        _ = try reserve(0)
        _ = try reserve(5, accepted: false)
        let generic = RecoveryPause(reason: .rapid, memoryPressure: false, lowDiskBytes: nil)
        try checkPause(generic)
        try Data(#"{"recent":[],"suspended":true}"#.utf8).write(to: file)
        try checkPause(generic)
        try Data(repeating: 0x20, count: 4_097).write(to: file)
        do {
            _ = try history.reserveLaunch()
            try expect(false, "An oversized ledger must not allow a restart")
        } catch let error as CocoaError {
            try expect(error.code == .fileReadCorruptFile, "Oversized ledger should report corruption")
        }
        try history.reset()
        print("PASS recovery ledger migration, preserved existing suspension and size limit")
    }

    static func checkRecoveryNotices() throws {
        let domain = "dev.openclipboard.suggestions." + UUID().uuidString
        let defaults = UserDefaults(suiteName: domain)!
        defer { defaults.removePersistentDomain(forName: domain) }
        let prefs = AppPreferences(defaults: defaults)
        let paused = RecoveryPause(reason: .hourly, memoryPressure: true, lowDiskBytes: 42_000_000)
        let interrupted = RecoveryNotice.interrupted
        try expect(!prefs.suppressRecoverySuggestion &&
                   RecoveryNotice.current(state: .disabled, pause: nil, interrupted: true, suppressed: false) == interrupted,
                   "Only an interrupted manual run can offer recovery")
        for state in [BackgroundRecovery.State.enabled, .requiresApproval, .unavailable] {
            try expect(RecoveryNotice.current(state: state, pause: nil, interrupted: true, suppressed: false) == nil,
                       "Never offer to register an existing or unavailable service")
        }
        let prompt = interrupted.alert()
        try expect(prompt.showsSuppressionButton && prompt.buttons[0].keyEquivalent.isEmpty &&
                   prompt.buttons[1].keyEquivalent == "\r", "Return must never enable a login item")
        try expect(interrupted.action(for: .alertFirstButtonReturn, suppress: false) == .enable &&
                   interrupted.action(for: .alertSecondButtonReturn, suppress: false) == .dismiss &&
                   interrupted.action(for: .alertSecondButtonReturn, suppress: true) == .suppress &&
                   interrupted.action(for: .abort, suppress: true) == .dismiss, "Respect explicit recovery choices")
        prefs.suppressRecoverySuggestion = true
        let suppressed = AppPreferences(defaults: defaults).suppressRecoverySuggestion
        try expect(suppressed && RecoveryNotice.current(state: .disabled, pause: nil,
                   interrupted: true, suppressed: suppressed) == nil, "Suppression survives launch")
        let notice = RecoveryNotice.paused(paused)
        try expect(RecoveryNotice.current(state: .enabled, pause: paused, interrupted: false,
                   suppressed: true) == notice, "Suppression must not hide an actual service suspension")
        let alert = notice.alert()
        let disk = ByteCountFormatter.string(fromByteCount: 42_000_000, countStyle: .file)
        try expect(!alert.showsSuppressionButton && alert.informativeText.contains(disk) &&
                   notice.action(for: .alertFirstButtonReturn, suppress: false) == .settings,
                   "Review historical disk capacity without automatically retrying")
        let explanations = [true, false].flatMap { high in
            [nil, Int64(1024)].map { size in
                RecoveryPause(reason: .rapid, memoryPressure: high, lowDiskBytes: size).explanation
            }
        }
        try expect(Set(explanations).count == 4 && explanations.allSatisfy { !$0.contains("%@") },
                   "Independent resource explanations")
        print("PASS manual recovery choice, persistent dismissal, distinct resource guidance and safe Return")
    }
}
