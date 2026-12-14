import AppKit
import ClipboardCore
@testable import OpenClipboard

// The source runs in another process so sleeping in its promise cannot occupy
// the test's main actor. The pipe reports real requests, independent of timers.
private final class SlowProvider: NSObject, NSPasteboardItemDataProvider {
    static let prefix = "dev.openclipboard.test.slow."
    static let text = "Complete promised content 🌱\nSecond line"
    static let richRows = (0..<18).map { "item-\($0) " + String(repeating: "x", count: 16 * 1024) }
    static func rtf(_ row: String) -> Data { Data("{\\rtf1\\ansi \\b \(row)\\b0}".utf8) }
    enum Command: UInt8 { case delayed, richBatch }
    enum Signal: UInt8 { case ready, published, reading, finished }

    static func send(_ event: Signal) {
        FileHandle.standardOutput.write(Data([event.rawValue]))
    }

    func pasteboard(_ pasteboard: NSPasteboard?, item: NSPasteboardItem,
                    provideDataForType type: NSPasteboard.PasteboardType) {
        Self.send(.reading)
        Thread.sleep(forTimeInterval: 0.6)
        item.setData(Data(Self.text.utf8), forType: type)
        Self.send(.finished)
    }
}

extension HistoryNavigationChecks {
    static func serveSlowProvider() throws {
        guard let name = CommandLine.arguments.last, name.hasPrefix(SlowProvider.prefix),
              UUID(uuidString: String(name.dropFirst(SlowProvider.prefix.count))) != nil else {
            throw Failure(message: "Expected an isolated promise board")
        }
        let board = NSPasteboard(name: .init(name))
        let provider = SlowProvider()
        let input = FileHandle.standardInput
        let publish: @MainActor @Sendable (SlowProvider.Command) -> Void = { command in
            if command == .richBatch {
                // AppKit advertises lazy plain-text alternates for RTF. Keep
                // those promises in the source process, like a text editor.
                let items = SlowProvider.richRows.map { row in
                    let item = NSPasteboardItem()
                    item.setData(SlowProvider.rtf(row), forType: .rtf)
                    return item
                }
                board.clearContents()
                if board.writeObjects(items) { SlowProvider.send(.published) }
                return
            }
            let item = NSPasteboardItem()
            guard item.setDataProvider(provider, forTypes: [.string]),
                  item.setString("", forType: .init("org.nspasteboard.source")) else { return }
            board.clearContents()
            if board.writeObjects([item]) { SlowProvider.send(.published) }
        }
        input.readabilityHandler = { handle in
            let commands = handle.availableData
            if commands.isEmpty { handle.readabilityHandler = nil; return }
            for byte in commands {
                guard let command = SlowProvider.Command(rawValue: byte) else { continue }
                DispatchQueue.main.async { publish(command) }
            }
        }
        defer { input.readabilityHandler = nil }
        SlowProvider.send(.ready)
        // Bound the lifetime even if the parent exits without tearing down the fixture.
        RunLoop.main.run(until: Date(timeIntervalSinceNow: 15))
    }

    static func checkAsyncCapture() async throws {
        try await checkMultiItemTextCapture()
        try await checkManualCapture()

        let name = SlowProvider.prefix + UUID().uuidString
        let board = NSPasteboard(name: .init(name))
        defer { board.releaseGlobally() }
        let source = Process()
        source.executableURL = URL(fileURLWithPath: CommandLine.arguments[0])
        source.arguments = ["--slow-provider", name]
        let commands = Pipe(), replies = Pipe()
        source.standardInput = commands
        source.standardOutput = replies
        let reader = replies.fileHandleForReading
        var signals = AsyncStream<UInt8> { stream in
            reader.readabilityHandler = { handle in
                let bytes = handle.availableData
                if bytes.isEmpty { handle.readabilityHandler = nil; stream.finish() }
                for byte in bytes { stream.yield(byte) }
            }
        }.makeAsyncIterator()
        try source.run()
        defer {
            reader.readabilityHandler = nil
            try? commands.fileHandleForWriting.close()
            if source.isRunning { source.terminate() }
        }
        func require(_ event: SlowProvider.Signal) async throws {
            let signal = await signals.next()
            try expect(signal == event.rawValue, "Expected slow clipboard provider event \(event)")
        }
        try await require(.ready)
        try await checkDepartureCapture(on: board) {
            try commands.fileHandleForWriting.write(contentsOf: Data([SlowProvider.Command.richBatch.rawValue]))
            try await require(.published)
        }

        try commands.fileHandleForWriting.write(contentsOf: Data([SlowProvider.Command.delayed.rawValue]))
        try await require(.published)
        let inspector = PasteboardInspector.controller(for: board, autosaveName: nil)
        let start = ContinuousClock.now
        inspector.inspectSelected()
        let read = inspector.inspection
        try await require(.reading)
        try expect(read != nil && inspector.preview == nil && ContinuousClock.now - start < .milliseconds(400),
                   "Inspect must not block AppKit for a promised representation")
        inspector.showClipboard()
        try await require(.finished)
        await read?.value
        try expect(inspector.preview == nil && inspector.details.string.isEmpty && inspector.inspection == nil,
                   "Refreshing the very same clipboard generation discards the promised value")
        inspector.close()
        print("PASS responsive viewer during promised reads and cancellation on refresh")

        var captures = [(draft: ClipDraft, version: Int)]()
        let monitor = MacClipboard(pasteboard: board) { draft, _, version in captures.append((draft, version)) }
        monitor.pollingInterval = .normal
        monitor.start()
        defer { monitor.stop() }

        func publish() async throws -> Int {
            try commands.fileHandleForWriting.write(contentsOf: Data([SlowProvider.Command.delayed.rawValue]))
            try await require(.published)
            let start = ContinuousClock.now
            let opening = monitor.refreshForHistoryOpening()
            try expect(ContinuousClock.now - start < .milliseconds(400) && opening.capturePending
                       && opening.version == board.changeCount, "Opening the picker cannot wait for promised data")
            try await require(.reading)
            return opening.version
        }

        let input = NSTextView(frame: .zero)
        let version = try await publish()
        let started = ContinuousClock.now
        let abandoned = Task { await monitor.waitForCapture(expectedChangeCount: version) }
        let pending = Task { await monitor.waitForCapture(expectedChangeCount: version) }
        let manual = Task { await monitor.captureManually(expectedChangeCount: version) }
        try await Task.sleep(for: .milliseconds(35))
        abandoned.cancel()
        monitor.refreshIfChanged()
        let repeated = monitor.refreshForHistoryOpening()
        input.insertText("query", replacementRange: NSRange(location: 0, length: 0))
        try expect(input.string == "query" && ContinuousClock.now - started < .milliseconds(400)
                   && captures.isEmpty && repeated.capturePending && repeated.version == version,
                   "The picker can process input while two waiters and a repeated refresh share a read")
        let completed = await pending.value
        let cancelled = await abandoned.value
        let joined = await manual.value
        try await require(.finished)
        let seen = monitor.refreshForHistoryOpening()
        guard let captured = captures.first else { throw Failure(message: "Missing promised clipboard contents") }
        try expect(completed && !cancelled && joined == .submitted && !seen.capturePending
                   && captures.count == 1 && captured.version == version
                   && captured.draft.text == SlowProvider.text
                   && captured.draft.payload.items.first?.representations.first?.data == Data(SlowProvider.text.utf8),
                   "One complete capture survives cancellation of a competing waiter")

        // Invalidate while the provider is working, then resume on the same
        // generation so a late callback cannot pass a mere change-count check.
        for operation in ["pause", "reset", "stop"] {
            let old = try await publish()
            switch operation {
            case "pause": monitor.isPaused = true; monitor.isPaused = false
            case "reset": monitor.discardPendingCapture()
            default: monitor.stop(); monitor.start()
            }
            try await require(.finished)
            try await Task.sleep(for: .milliseconds(80))
            let after = monitor.refreshForHistoryOpening()
            try expect(after.version == old && !after.capturePending && captures.count == 1,
                       "Discard the late provider result after \(operation)")
        }
        let latest = board.declareTypes([.string], owner: nil)
        try expect(board.setString("latest", forType: .string), "Publish the next independent copy")
        let settled = await monitor.waitForCapture(expectedChangeCount: latest)
        try expect(settled && captures.count == 2 && captures.last?.draft.text == "latest"
                   && captures.last?.version == latest, "The next generation is still captured exactly once")
        print("PASS responsive promised clipboard capture, shared waiters, cancellation, pause, reset and restart")
    }

    private static func checkManualCapture() async throws {
        let board = NSPasteboard.withUniqueName()
        defer { board.releaseGlobally() }
        var drafts = [ClipDraft]()
        let monitor = MacClipboard(pasteboard: board) { draft, _, _ in drafts.append(draft) }
        defer { monitor.stop() }
        func publish(_ text: String, source: String? = nil, concealed: Bool = false) throws -> Int {
            let item = NSPasteboardItem()
            item.setString(text, forType: .string)
            if let source { item.setString(source, forType: .init("org.nspasteboard.source")) }
            if concealed { item.setData(Data(), forType: MacClipboard.concealedType) }
            board.clearContents()
            try expect(board.writeObjects([item]), "Publish a private manual capture fixture")
            return board.changeCount
        }
        func request(_ version: Int, expecting result: MacClipboard.ManualCapture) async throws {
            let outcome = await monitor.captureManually(expectedChangeCount: version)
            try expect(outcome == result && !monitor.needsCapture(version),
                       "Expected manual capture \(result), received \(outcome)")
        }

        let initial = try publish("present at launch")
        monitor.start()
        try expect(!monitor.refreshForHistoryOpening().capturePending && drafts.isEmpty,
                   "Opening history must not automatically read the launch clipboard")
        try await request(initial, expecting: .submitted)
        try await request(initial, expecting: .unchanged)
        monitor.stop()
        monitor.start()
        try await request(initial, expecting: .unchanged)
        try expect(drafts.count == 1 && drafts[0].text == "present at launch"
                   && drafts[0].sourceBundleID == nil && drafts[0].sourceApp == nil,
                   "Never attribute an existing clipboard to the current frontmost application")

        monitor.excludedBundleIDs = ["dev.openclipboard.test.excluded"]
        try await request(publish("unattributed"), expecting: .unknownSource)
        try await request(publish("blocked", source: "dev.openclipboard.test.excluded"), expecting: .unchanged)
        try await request(publish("concealed", source: "dev.openclipboard.test.allowed", concealed: true),
                          expecting: .unchanged)
        try await request(publish("allowed", source: "dev.openclipboard.test.allowed"), expecting: .submitted)
        try expect(drafts.count == 2 && drafts.last?.sourceBundleID == "dev.openclipboard.test.allowed",
                   "Apply source and sensitive-content exclusions before submitting a manual capture")
        monitor.excludedBundleIDs = []
        monitor.contentExclusions = ClipboardExclusionMatcher([
            ClipboardExclusionRule(field: .sourceApp, operation: .isExactly, pattern: "dev.openclipboard.test.excluded")
        ])
        try await request(publish("unknown under source rules"), expecting: .unknownSource)
        monitor.contentExclusions = ClipboardExclusionMatcher([])
        try expect(monitor.writeText("self copy"), "Write an app-owned clipboard version")
        try await request(board.changeCount, expecting: .unchanged)
        monitor.isPaused = true
        let paused = try publish("paused")
        try await request(paused, expecting: .paused)
        monitor.isPaused = false
        try await request(paused, expecting: .unchanged)
        let reset = try publish("reset")
        monitor.discardPendingCapture()
        try await request(reset, expecting: .unchanged)
        let stale = await monitor.captureManually(expectedChangeCount: initial)
        try expect(stale == .cancelled && drafts.count == 2,
                   "Manual capture respects pause, reset, clipboard ownership and stale menu requests")
        print("PASS explicit launch clipboard capture, reliable sources, exclusions, ownership and deduplication")
    }

    private static func checkDepartureCapture(on board: NSPasteboard, publishBatch: () async throws -> Void) async throws {
        var captures = [ClipDraft]()
        let monitor = MacClipboard(pasteboard: board) { draft, _, _ in captures.append(draft) }
        monitor.pollingInterval = .normal
        monitor.start()
        defer { monitor.stop() }
        try expect(!MacClipboard.AccessStatus.ask.allowsDepartureRead
                   && !MacClipboard.AccessStatus.denied.allowsDepartureRead,
                   "Switching apps must not trigger an extra paste permission request")
        func depart() {
            monitor.observeWorkspaceChange(NSWorkspace.didDeactivateApplicationNotification, app: .current)
        }
        func publish(_ text: String, owner: String) throws -> Int {
            monitor.observeWorkspaceChange(NSWorkspace.didActivateApplicationNotification, app: .current)
            let source = NSPasteboard.PasteboardType("org.nspasteboard.source")
            let version = board.declareTypes([.string, source], owner: nil)
            try expect(board.setString(text, forType: .string) && board.setString(owner, forType: source),
                       "Publish a private copy with an explicit source")
            return version
        }

        // Check the scheduled task before yielding, so neither a poll nor
        // waitForCapture's own refresh can mask a missed notification.
        let first = try publish("outgoing", owner: "dev.openclipboard.test.first")
        depart()
        depart()
        try expect(monitor.isReading(first), "Start capturing the departing app's copy before the first poll")
        let capturedFirst = await monitor.waitForCapture(expectedChangeCount: first)
        depart()
        try expect(capturedFirst && !monitor.needsCapture(first) && captures.count == 1
                   && captures.first?.sourceBundleID == "dev.openclipboard.test.first",
                   "Repeated departure notifications share one read and preserve the explicit source")
        let second = try publish("incoming", owner: "dev.openclipboard.test.second")
        let capturedSecond = await monitor.waitForCapture(expectedChangeCount: second)
        try expect(capturedSecond && captures.compactMap(\.text) == ["outgoing", "incoming"]
                   && captures.last?.sourceBundleID == "dev.openclipboard.test.second",
                   "An immediate copy in the next app has its own generation and source")

        let pending = try publish("cancel", owner: "")
        depart()
        try expect(monitor.isReading(pending), "Schedule the copy before pausing")
        monitor.isPaused = true
        let paused = try publish("paused", owner: "")
        depart()
        try expect(!monitor.isReading(paused), "A paused monitor stays quiet across app switches")
        monitor.isPaused = false
        depart()
        try expect(!monitor.needsCapture(paused), "Resuming skips clipboard changes from the paused period")

        // The main-thread HTML/RTFD fallback budget must not truncate RTF
        // text used for indexing or for a rule added during capture.
        let rows = SlowProvider.richRows
        try await publishBatch()
        let richVersion = board.changeCount
        depart()
        let rule = ClipboardExclusionRule(field: .text, operation: .contains, pattern: "item-17 ")
        monitor.contentExclusions = ClipboardExclusionMatcher([rule])
        let settled = await monitor.waitForCapture(expectedChangeCount: richVersion)
        guard let draft = captures.last else { throw Failure(message: "Missing RTF-only copy") }
        let originals = draft.payload.items.compactMap { item in
            item.representations.first { $0.type == NSPasteboard.PasteboardType.rtf.rawValue }
        }
        try expect(settled && captures.count == 3 && draft.kind == .richText
                   && draft.text == rows.joined(separator: "\n") && draft.payload.items.count == rows.count
                   && originals.map(\.data) == rows.map(SlowProvider.rtf)
                   && monitor.contentExclusions.firstMatchingRule(draft)?.id == rule.id,
                   "Retain all RTF rows in order for search and the current exclusion rules")
        // Exercise the actual RTF fallback even on systems that automatically
        // provide an extra UTF-8 representation when reading the named board.
        let extracted = await Task.detached {
            ClipPresentation.plainText(ClipboardPayload(items: originals.map { ClipboardItem(representations: [$0]) }))
        }.value
        try expect(extracted == rows.joined(separator: "\n"), "Decode the same batch without synthesized plain text")
        print("PASS app-switch capture, source markers, repeated notifications, pause and cross-process RTF batches")
    }
}
