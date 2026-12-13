import AppKit
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkCaptureBeforeReplacement() async throws {
        let board = NSPasteboard.withUniqueName()
        defer { board.releaseGlobally() }
        var received = [String]()
        let monitor = MacClipboard(pasteboard: board) { draft, _, _ in received.append(draft.text ?? "") }
        monitor.pollingInterval = .normal
        monitor.start()
        defer { monitor.stop() }
        let loader = PasteSelectionLoader()
        defer { loader.cancel() }
        var replaced = [String]()
        func request(_ value: String, version: Int) {
            loader.afterCapture(on: monitor, version: version) {
                if monitor.writeText(value, expectingChangeCount: version) { replaced.append(value) }
            }
        }
        func finish() async throws {
            for _ in 0..<150 {
                if !loader.isPending { return }
                try await Task.sleep(for: .milliseconds(20))
            }
            throw Failure(message: "Clipboard data did not settle")
        }

        let ready = board.declareTypes([.string], owner: nil)
        try expect(board.setString("incoming", forType: .string), "Set an unobserved incoming generation")
        request("chosen", version: ready)
        try await finish()
        try expect(received == ["incoming"] && replaced == ["chosen"] && !loader.isPending,
                   "Capture a fresh copy before writing the chosen clip")
        try expect(AppDelegate.copyConfirmation(for: .copy, count: 1, on: monitor) == nil &&
                   AppDelegate.copyConfirmation(for: .copyUsingTextFormat(.plainText), count: 1, on: monitor) == nil &&
                   AppDelegate.copyConfirmation(for: .copyLink, count: 1, on: monitor) == uiText("Clip link copied"),
                   "Single ordinary copies stay quiet while copied clip links get a distinct confirmation")
        let batch = uiText("Copied %lld items", Int64(3))
        try expect(AppDelegate.copyConfirmation(for: .copy, count: 3, on: monitor) == batch &&
                   AppDelegate.copyConfirmation(for: .copyUsingTextFormat(.original), count: 3, on: monitor) == batch &&
                   AppDelegate.copyConfirmation(for: .copyPath, count: 3, on: monitor) == batch &&
                   AppDelegate.copyConfirmation(for: .paste, count: 3, on: monitor, reportSingle: true) == batch,
                   "Copies count selected entries even when the output is a single clipboard item")
        try expect(AppDelegate.copyConfirmation(for: .copyTextList(.numbered), count: 1, on: monitor) ==
                   uiText("Copied to Clipboard") &&
                   AppDelegate.copyConfirmation(for: .copy, count: 1, on: monitor, reportSingle: true) ==
                   uiText("Copied to Clipboard"), "Preserve explicit preview and list conversion feedback")
        request("another", version: board.changeCount)
        try expect(received == ["incoming"] && replaced.last == "another" && !loader.isPending,
                   "A known self write requires no wait and is never captured")

        let slow = board.declareTypes([.string], owner: nil)
        request("deferred", version: slow)
        try expect(loader.isPending && board.changeCount == slow, "Wait for promised contents before replacing them")
        try expect(board.setString("late", forType: .string) && board.changeCount == slow, "Publish without a new owner")
        try await finish()
        try expect(received == ["incoming", "late"] && replaced.last == "deferred",
                   "The delayed read finishes before handoff")

        let stale = board.declareTypes([.string], owner: nil)
        request("stale", version: stale)
        let newest = board.declareTypes([.string], owner: nil)
        try expect(board.setString("newest", forType: .string), "Publish a newer copy")
        try await finish()
        request("also stale", version: stale)
        try expect(board.changeCount == newest && board.string(forType: .string) == "newest",
                   "A new owner invalidates a pending or stale request")
        try expect(!monitor.writeText("stale link", expectingChangeCount: stale) &&
                   AppDelegate.copyConfirmation(for: .copyLink, count: 1, on: monitor) == nil &&
                   AppDelegate.copyConfirmation(for: .copy, count: 3, on: monitor) == nil,
                   "Failed writes and a superseding owner must not confirm a copy")
        monitor.refreshIfChanged()
        _ = await monitor.waitForCapture(expectedChangeCount: newest)
        try expect(received == ["incoming", "late", "newest"], "A superseding copy still reaches history exactly once")

        let cancelled = board.declareTypes([.string], owner: nil)
        request("cancelled", version: cancelled)
        loader.cancel()
        try expect(board.setString("cancelled handoff", forType: .string), "Finish the source after cancellation")
        let settled = await monitor.waitForCapture(expectedChangeCount: cancelled)
        try expect(settled && !loader.isPending && board.changeCount == cancelled && received.last == "cancelled handoff",
                   "Cancelling a paste must not cancel capture or replace the system copy")
        try expect(AppDelegate.copyConfirmation(for: .copyLink, count: 1, on: monitor) == nil,
                   "A cancelled clipboard replacement cannot confirm a copied link")

        let hidden = board.declareTypes([.string, MacClipboard.concealedType], owner: nil)
        try expect(board.setData(Data(), forType: MacClipboard.concealedType) && board.setString("private", forType: .string),
                   "Set concealed copy")
        request("public", version: hidden)
        try await finish()
        monitor.isPaused = true
        let paused = board.declareTypes([.string], owner: nil)
        try expect(board.setString("paused", forType: .string), "Publish while monitoring is paused")
        request("manual", version: paused)
        try expect(received == ["incoming", "late", "newest", "cancelled handoff"] &&
                   replaced == ["chosen", "another", "deferred", "public", "manual"] && !loader.isPending,
                   "Respect concealment and pause on the pre-write path")
        print("PASS fresh and delayed copies during confirmation, changed owner, cancellation, concealment and pause")
    }
}
