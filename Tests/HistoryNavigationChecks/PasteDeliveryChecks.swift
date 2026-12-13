import AppKit
import Carbon
import ClipboardCore
@testable import OpenClipboard

/// Never sends keyboard input to an application or asks macOS for event-posting permission.
@MainActor
private final class RecordedPasteEvents: PasteEvents {
    var foregroundPID: pid_t?
    var allowed = true
    var onCheck: (() -> Void)?
    var onWait: (() -> Void)?
    var activations = [pid_t]()
    var waits = 0
    var pairs = [(pid: pid_t, down: CGEvent, up: CGEvent)]()

    var canPost: Bool {
        onCheck?()
        return allowed
    }

    func activate(_ target: NSRunningApplication) { activations.append(target.processIdentifier) }

    func waitForActivation() async throws {
        waits += 1
        onWait?()
        await Task.yield()
    }

    func send(_ down: CGEvent, _ up: CGEvent, to pid: pid_t) { pairs.append((pid, down, up)) }
}

extension HistoryNavigationChecks {
    static func checkBatchDelivery() async throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = try HistoryStore(url: directory.appendingPathComponent("items.sqlite"))
        try store.recordBatch(["first", "second", "third"].map { text in
            let plain = ClipboardRepresentation(type: "public.utf8-plain-text", data: Data(text.utf8))
            return ClipDraft(kind: .text, title: text, text: text, payload: .init(items: [.init(representations: [plain])]))
        })
        let steps = try store.entries().map {
            DocumentPasteSequence.Step(entry: $0, contents: .text($0.title, concealed: false))
        }
        let board = NSPasteboard.withUniqueName()
        defer { board.releaseGlobally() }
        let writer = MacClipboard(pasteboard: board) { _, _, _ in }
        for deliveries in 0...steps.count {
            guard let owner = DocumentPasteSequence.write(steps[0], to: writer, expecting: board.changeCount)
            else { throw Failure(message: "Failed to write first step") }
            var calls = 0, receipts = 0, separators = 0
            var correctOrder = true
            let outcome = await DocumentPasteSequence.run(steps, firstOwner: owner, mayContinue: {
                $0 == board.changeCount
            }, writeNext: { step, version in
                DocumentPasteSequence.write(step, to: writer, expecting: version)
            }, send: { version, requiresFrontmost in
                correctOrder = correctOrder && board.changeCount == version && requiresFrontmost == (calls > 0)
                    && board.string(forType: .string) == steps[calls].entry.title
                calls += 1
                return calls <= deliveries ? .eventSent : .needsPermission
            }, onFirstDelivery: {
                correctOrder = correctOrder && calls == 1 && separators == 0
                receipts += 1
            }, separate: { _ in
                separators += 1
                return true
            }, wait: {})
            try expect(correctOrder && receipts == (deliveries == 0 ? 0 : 1) && separators == deliveries,
                       "Record the first posted event once per batch and never separate an unsent clip")
            try expect(outcome.sentCount == deliveries && outcome.completed == (deliveries == steps.count),
                       "A stopped batch reports only the events it posted")
        }
        print("PASS document paste accounting with no delivery, partial delivery and all steps sent")
    }

    private static func privateBoard(_ id: UUID) -> NSPasteboard {
        NSPasteboard(name: .init("dev.openclipboard.test.paste." + id.uuidString))
    }

    // The child receives the actual CGEvent data over a pipe. It checks the target PID,
    // key pair and modifiers, then uses AppKit to paste from the named fixture board.
    static func receivePrivatePaste() throws {
        guard let id = UUID(uuidString: CommandLine.arguments.last ?? "") else {
            throw Failure(message: "Missing paste fixture ID")
        }
        let bytes = FileHandle.standardInput.readDataToEndOfFile()
        guard let fields = try PropertyListSerialization.propertyList(from: bytes, format: nil) as? [String: Data],
              let pid = fields["pid"], String(decoding: pid, as: UTF8.self) == String(getpid()),
              let down = fields["down"].flatMap({ CGEvent(withDataAllocator: nil, data: $0 as CFData) }),
              let up = fields["up"].flatMap({ CGEvent(withDataAllocator: nil, data: $0 as CFData) }),
              let key = KeyboardLayout.current?.commandVKeyCode else { throw Failure(message: "Expected a paste key pair") }
        try expect(down.type == .keyDown && up.type == .keyUp, "Expected an ordered down/up pair")
        for event in [down, up] {
            try expect(event.flags == .maskCommand && event.getIntegerValueField(.keyboardEventKeycode) == Int64(key),
                       "The receiver must get Command-V for the current keyboard layout")
        }
        let editor = NSTextView(frame: NSRect(x: 0, y: 0, width: 200, height: 100))
        editor.isRichText = false
        editor.string = "before[replace]after"
        editor.setSelectedRange(NSRange(location: 7, length: 7))
        try expect(editor.readSelection(from: privateBoard(id)), "AppKit must accept the text representation")
        FileHandle.standardOutput.write(Data(editor.string.utf8))
    }

    static func checkPasteDelivery() async throws {
        let id = UUID()
        let board = privateBoard(id)
        defer { board.releaseGlobally() }
        let writer = MacClipboard(pasteboard: board) { _, _, _ in }
        let child = Process()
        child.executableURL = URL(fileURLWithPath: CommandLine.arguments[0])
        child.arguments = ["--paste-receiver", id.uuidString]
        let input = Pipe(), output = Pipe()
        child.standardInput = input
        child.standardOutput = output
        try child.run()
        defer {
            try? input.fileHandleForWriting.close()
            if child.isRunning { child.terminate() }
        }
        let pid = child.processIdentifier
        for _ in 0..<200 {
            if NSRunningApplication(processIdentifier: pid) != nil || !child.isRunning { break }
            try await Task.sleep(for: .milliseconds(20))
        }
        guard let target = NSRunningApplication(processIdentifier: pid) else {
            throw Failure(message: "Could not identify the private receiving application")
        }
        let text = "候选记录 🌱\nSecond line"
        let beforeWrite = board.changeCount
        try expect(writer.writeText(text, expectingChangeCount: beforeWrite), "Write the selected clip")
        let owner = board.changeCount
        try expect(writer.writtenChangeCount == owner && owner != beforeWrite, "Remember the generation we actually wrote")
        let events = RecordedPasteEvents()
        events.onWait = { [weak events] in events?.foregroundPID = events?.waits == 1 ? getpid() : pid }
        let result = await writer.completePaste(into: target, expectingChangeCount: owner, automatically: true, using: events)
        try expect(result == .eventSent && events.activations == [pid] && events.waits == 2 && events.pairs.count == 1,
                   "A temporary gap in foreground ownership hands off to the original target exactly once")
        let pair = events.pairs[0]
        guard let down = pair.down.data, let up = pair.up.data else { throw Failure(message: "Failed to serialize paste") }
        let message = ["pid": Data(String(pair.pid).utf8), "down": down as Data, "up": up as Data]
        let packet = try PropertyListSerialization.data(fromPropertyList: message, format: .binary, options: 0)
        try input.fileHandleForWriting.write(contentsOf: packet)
        try input.fileHandleForWriting.close()
        for _ in 0..<250 {
            if !child.isRunning { break }
            try await Task.sleep(for: .milliseconds(20))
        }
        try expect(!child.isRunning && child.terminationStatus == 0, "The isolated receiving process must exit successfully")
        let received = String(decoding: output.fileHandleForReading.readDataToEndOfFile(), as: UTF8.self)
        try expect(received == "before[" + text + "]after", "Replace the receiver's selection without modifying surrounding text")
        print("PASS cross-process named pasteboard, recorded Command-V pair and AppKit text insertion via test pipe")

        guard let app = NSWorkspace.shared.runningApplications.first(where: {
            !$0.isTerminated && $0.processIdentifier > 0 && $0.processIdentifier != getpid() && $0.processIdentifier != pid
        }) else { throw Failure(message: "Missing application identity for focus checks") }
        let original = app.processIdentifier
        let other: pid_t = original == 1 ? 2 : 1
        try await checkManualFocus(target: app, other: other)
        let stale = RecordedPasteEvents()
        stale.foregroundPID = original
        stale.allowed = false
        let denied = await writer.completePaste(into: app, expectingChangeCount: owner, automatically: true, using: stale)
        try expect(denied == .needsPermission && stale.pairs.isEmpty, "Refuse to send when event posting is unavailable")
        stale.allowed = true
        stale.onCheck = { [weak stale] in stale?.foregroundPID = other }
        let moved = await writer.completePaste(into: app, expectingChangeCount: owner, automatically: true, using: stale)
        try expect(moved == .readyForManualPaste && stale.pairs.isEmpty, "Recheck the destination immediately before sending")
        stale.onCheck = nil
        stale.foregroundPID = getpid()
        let batch = await writer.completePaste(into: app, expectingChangeCount: owner, automatically: true,
                                               requiresFrontmost: true, using: stale)
        try expect(batch == .readyForManualPaste && stale.activations.isEmpty && stale.pairs.isEmpty,
                   "A batch cannot take focus back after switching apps")
        stale.onWait = { [weak stale] in stale?.foregroundPID = other }
        let switched = await writer.completePaste(into: app, expectingChangeCount: owner, automatically: true, using: stale)
        try expect(switched == .readyForManualPaste && stale.activations == [original] && stale.pairs.isEmpty,
                   "Abort the handoff if the user activates another process")
        stale.foregroundPID = nil
        stale.onWait = { board.clearContents(); board.setString("new copy", forType: .string) }
        let replaced = await writer.completePaste(into: app, expectingChangeCount: owner, automatically: true, using: stale)
        try expect(replaced == .superseded && stale.pairs.isEmpty && !writer.writeText("old", expectingChangeCount: owner)
                   && board.string(forType: .string) == "new copy", "A new copy invalidates the old paste and pending writes")
        try expect(!writer.postPasteSeparator(into: app, expectingChangeCount: owner, using: stale) && stale.pairs.isEmpty,
                   "A superseded batch cannot insert an extra newline")
        print("PASS paste focus changes, denied permission, manual mode, batch cancellation and clipboard ownership")
    }

    private static func checkManualFocus(target: NSRunningApplication, other: pid_t) async throws {
        let board = NSPasteboard.withUniqueName()
        defer { board.releaseGlobally() }
        let writer = MacClipboard(pasteboard: board) { _, _, _ in }
        try expect(writer.writeText("manual"), "Write a private manual selection")
        let owner = board.changeCount
        let events = RecordedPasteEvents()
        var checkedPermission = false
        events.onCheck = { checkedPermission = true }
        @MainActor func handoff(to app: NSRunningApplication?) async -> MacClipboard.PasteResult {
            await writer.completePaste(into: app, expectingChangeCount: owner, automatically: false, using: events)
        }

        events.foregroundPID = getpid()
        let noTarget = await handoff(to: nil)
        let local = await handoff(to: .current)
        events.foregroundPID = target.processIdentifier
        let ready = await handoff(to: target)
        try expect(noTarget == .readyForManualPaste && local == .readyForManualPaste && ready == .readyForManualPaste
                   && events.activations.isEmpty && events.waits == 0, "Only a displaced external target needs a handoff")

        events.foregroundPID = nil
        events.onWait = { [weak events] in events?.foregroundPID = other }
        let switched = await handoff(to: target)
        try expect(switched == .readyForManualPaste && events.activations.isEmpty && events.waits == 1,
                   "Manual paste never takes focus from a third application")

        events.foregroundPID = nil
        events.onWait = { [weak events] in
            events?.foregroundPID = getpid()
            withUnsafeCurrentTask { $0?.cancel() }
        }
        let cancelled = await Task { @MainActor in await handoff(to: target) }.value
        try expect(cancelled == .superseded && events.activations.isEmpty, "Cancellation stops a delayed handoff")

        events.foregroundPID = nil
        events.onWait = { [weak events] in
            events?.foregroundPID = events?.activations.isEmpty == true ? getpid() : target.processIdentifier
        }
        let handedOff = await handoff(to: target)
        try expect(handedOff == .readyForManualPaste && events.activations == [target.processIdentifier]
                   && events.foregroundPID == target.processIdentifier && board.changeCount == owner,
                   "Closing the menu returns focus once for a physical Command-V")

        events.foregroundPID = nil
        events.onWait = { [weak events] in
            board.clearContents()
            board.setString("replacement", forType: .string)
            events?.foregroundPID = getpid()
        }
        let replaced = await handoff(to: target)
        try expect(replaced == .superseded && events.activations == [target.processIdentifier]
                   && board.string(forType: .string) == "replacement", "Another copy invalidates the manual handoff")
        try expect(!checkedPermission && events.pairs.isEmpty, "Manual mode never checks posting access or sends keys")
    }
}
