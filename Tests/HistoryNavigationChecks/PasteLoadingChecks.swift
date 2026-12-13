import AppKit
@testable import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkPasteLoading() async throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let drafts = (0..<24).map { i -> ClipDraft in
            let text = "Private fixture \(i)"
            let rep = ClipboardRepresentation(type: "public.utf8-plain-text", data: Data(text.utf8))
            return ClipDraft(kind: .text, title: text, text: text,
                             payload: .init(items: [.init(representations: [rep])]))
        }
        let ids = try store.recordBatch(drafts)
        let entries = try ids.compactMap { try store.entry(for: $0) }
        let limit = 2 * 1024 * 1024
        let loader = PasteSelectionLoader()
        var result: PasteSelectionLoader.Output?
        loader.load([entries[0]], from: store, limit: limit) { result = $0 }
        let single = try result?.get()
        try expect(!loader.isPending && single == [drafts[0].payload], "Small copies are immediately available")
        var staleCalls = 0
        loader.load(entries, from: store, limit: limit) { _ in staleCalls += 1 }
        try expect(loader.isPending, "The batch must return control to the main actor before decoding")
        loader.cancel()
        try expect(!loader.isPending, "Closing the picker cancels preparation")
        loader.load(entries, from: store, limit: limit) { _ in staleCalls += 1 }
        result = nil
        loader.load([entries[3]], from: store, limit: limit) { result = $0 }
        let replacement = try result?.get()
        try expect(!loader.isPending && replacement == [drafts[3].payload],
                   "An immediate copy supersedes a slow selection before its completion runs")
        loader.load(entries, from: store, limit: limit) { _ in staleCalls += 1 }
        result = nil
        loader.load(entries.reversed(), from: store, limit: limit) { result = $0 }
        try expect(loader.isPending && result == nil, "A new selection replaces the pending request")
        func settle() async throws {
            for _ in 0..<500 {
                if !loader.isPending { return }
                try await Task.sleep(for: .milliseconds(10))
            }
            throw Failure(message: "Timed out loading the selection")
        }
        try await settle()
        let batch = try result?.get()
        try expect(batch == drafts.reversed().map(\.payload) && staleCalls == 0, "Deliver only the latest ordered selection")
        let release = DispatchSemaphore(value: 0)
        let timedOut = DispatchSemaphore(value: 0)
        await withCheckedContinuation { ready in
            DispatchQueue.global(qos: .utility).async {
                store.synchronized {
                    ready.resume()
                    if release.wait(timeout: .now() + 3) == .timedOut { timedOut.signal() }
                }
            }
        }
        result = nil
        loader.load([entries[0]], from: store, limit: limit) { _ in staleCalls += 1 }
        loader.load([entries[1]], from: store, limit: limit) { result = $0 }
        release.signal()
        try expect(loader.isPending && result == nil && timedOut.wait(timeout: .now()) == .timedOut,
                   "A writer cannot stall a small, previously loaded clip or its replacement")
        try await settle()
        let latest = try result?.get()
        try expect(latest == [drafts[1].payload] && staleCalls == 0, "Only the final confirmation survives a busy writer")
        // An edit can outgrow a short-text summary without changing its ID.
        let grownText = String(repeating: "x", count: 600_000)
        try store.editText(grownText, id: entries[0].id)
        result = nil
        loader.load([entries[0]], from: store, limit: limit) { result = $0 }
        try expect(loader.isPending && result == nil, "Use a background read if the live clip outgrew its summary")
        try await settle()
        let grown = try result?.get()
        try expect(grown?.first?.items.first?.representations.first?.data == Data(grownText.utf8),
                   "The larger live clip remains available within the full paste budget")
        result = nil
        loader.load([entries[0]], from: store, limit: 540_000) { result = $0 }
        try await settle()
        guard case .failure(HistoryStoreError.selectionTooLarge) = result else {
            throw Failure(message: "Retrying a stale summary must still enforce the actual size limit")
        }
        print("PASS nonblocking small paste, supersession and stale summaries exceeding the immediate read budget")
        let data = Data(repeating: 42, count: 650_000)
        let big = ClipDraft(kind: .other, title: "Large fixture", payload: .init(items: [
            .init(representations: [.init(type: "public.data", data: data)])
        ]))
        guard let large = try store.entry(for: store.record(big)) else { throw Failure(message: "Missing large fixture") }
        result = nil
        loader.load([large], from: store, limit: limit) { result = $0 }
        try expect(loader.isPending && result == nil, "Large single clips are read off the main thread")
        try await settle()
        let loaded = try result?.get()
        try expect(loaded == [big.payload], "Large representations survive background loading")
        result = nil
        loader.load([large], from: store, limit: 256) { result = $0 }
        guard case .failure(HistoryStoreError.selectionTooLarge) = result else {
            throw Failure(message: "Reject oversized selections before starting work")
        }
        try store.stageDeletion([ids[2]])
        result = nil
        loader.load([entries[2]], from: store, limit: limit) { result = $0 }
        guard case .success(nil) = result, !loader.isPending else {
            throw Failure(message: "Missing clips are not busy database reads")
        }
        result = nil
        loader.load(entries, from: store, limit: limit) { result = $0 }
        try await settle()
        guard case .success(nil) = result else { throw Failure(message: "Do not paste part of a deleted selection") }

        let picker = HistoryWindow()
        guard let window = picker.window else { throw Failure(message: "Missing picker") }
        window.alphaValue = 0
        window.ignoresMouseEvents = true
        picker.onFilter = { _, _, _, _ in entries }
        picker.navigate(.all)
        window.orderBack(nil)
        defer { picker.dismiss() }
        let initial = picker.pasteContext
        try expect(initial != nil && picker.selectContextTarget(at: 4) && picker.pasteContext != initial,
                   "Changing the selected row invalidates a pending paste")
        let selected = picker.pasteContext
        try expect(picker.selectContextTarget(at: 3) && picker.selectContextTarget(at: 4)
                   && picker.pasteContext?.ids == selected?.ids && picker.pasteContext != selected,
                   "Moving away and back cannot resurrect a pending paste")
        let beforeRefresh = picker.pasteContext
        picker.onFilter = { _, _, _, _ in Array(entries.dropFirst()) }
        picker.refresh()
        try expect(picker.pasteContext == beforeRefresh, "A refresh that moves the same selected clip preserves intent")
        let beforeQueryChange = picker.pasteContext
        picker.navigate(.all, search: "other")
        picker.navigate(.all)
        _ = picker.selectContextTarget(at: 3)
        try expect(picker.pasteContext?.ids == beforeQueryChange?.ids && picker.pasteContext != beforeQueryChange,
                   "Restoring a previous query with the same selection does not confirm it again")
        picker.navigate(.pinned)
        try expect(picker.pasteContext != selected, "Changing groups invalidates a pending paste")
        picker.dismiss()
        try expect(picker.pasteContext == nil, "Closed panels cannot use pending paste data")
        print("PASS deferred paste loading, cancellation, selection, size limits and missing members")
    }
}
