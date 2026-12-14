import ClipboardCore
import Foundation

/// Keep small copies synchronous only if the store can serve them immediately.
@MainActor
final class PasteSelectionLoader {
    typealias Output = Result<[ClipboardPayload]?, Error>
    enum PreparationError: Error { case textList }
    private lazy var queue = DispatchQueue(label: "dev.openclipboard.paste-read", qos: .userInitiated)
    private var pending: HistorySearchCancellation?
    private var awaitingCapture: Task<Void, Never>?
    private weak var source: HistoryWindow?
    private var progress: Task<Void, Never>?
    var isPending: Bool { pending != nil || awaitingCapture != nil }

    private func track(_ history: HistoryWindow?) {
        guard let history else { return }
        source = history
        progress = Task { [weak history] in
            do { try await Task.sleep(for: .milliseconds(180)) } catch { return }
            guard !Task.isCancelled else { return }
            history?.showsPasteProgress = true
        }
    }

    private func stopTracking() {
        progress?.cancel()
        progress = nil
        source?.showsPasteProgress = false
        source = nil
    }

    func cancel(in history: HistoryWindow) {
        if source === history { cancel() }
    }

    func cancel() {
        stopTracking()
        awaitingCapture?.cancel()
        awaitingCapture = nil
        pending?.cancel()
        pending = nil
    }

    /// An already visible picker can replace a new external copy before the
    /// next poll. Only suspend when the owner still owes us a representation.
    func afterCapture(on board: MacClipboard, version: Int, in history: HistoryWindow? = nil,
                      perform action: @escaping @MainActor () -> Void) {
        cancel()
        guard board.changeCount == version else { return }
        if board.needsCapture(version) {
            board.refreshIfChanged()
            guard board.changeCount == version else { return }
        }
        guard board.needsCapture(version) else {
            action()
            return
        }
        track(history)
        awaitingCapture = Task { [weak self] in
            let current = await board.waitForCapture(expectedChangeCount: version)
            guard !Task.isCancelled, let self else { return }
            self.awaitingCapture = nil
            self.stopTracking()
            if current && board.changeCount == version { action() }
        }
    }

    func load(_ entries: [ClipSummary], from store: HistoryStore, limit: Int, in history: HistoryWindow? = nil,
              listStyle: PlainTextListStyle? = nil, plainTextIDs: Set<Int64> = [], reference: ClipReference? = nil,
              completion: @escaping @MainActor (Output) -> Void) {
        cancel()
        var available = limit
        for entry in entries {
            guard entry.byteCount >= 0, entry.byteCount <= available else {
                completion(.failure(HistoryStoreError.selectionTooLarge))
                return
            }
            available -= entry.byteCount
        }
        let ids = entries.map(\.id)
        let linkIDs = Set(entries.lazy.filter { $0.kind == .link && plainTextIDs.contains($0.id) }.map(\.id))
        let immediateLimit = min(limit, 512 * 1024)
        if listStyle == nil, ids.count <= 16, limit - available <= immediateLimit {
            // A summary can outlive an edit. Bound the actual SQLite read as
            // well as its estimate. Release the lock before calling AppKit.
            let immediate: Output? = store.ifAvailable {
                do {
                    return .success(try store.payloads(for: ids, maximumEncodedBytes: immediateLimit))
                } catch HistoryStoreError.selectionTooLarge where limit > immediateLimit {
                    return nil // Retry with the full budget on the reader queue.
                } catch {
                    return .failure(error)
                }
            }
            if let immediate {
                completion(immediate)
                return
            }
        }
        let token = HistorySearchCancellation()
        pending = token
        track(history)
        queue.async { [weak self] in
            guard !token.isCancelled else { return }
            let result = Output {
                guard let listStyle else {
                    // Even for original-format copies, materialize the individual
                    // representations without also retaining the whole encoded blob.
                    return try store.payloads(for: ids, maximumEncodedBytes: limit, cancellation: token) { id, types, sizes, read in
                        if let reference { return try reference.item(types: types, sizes: sizes, read: read) }
                        guard plainTextIDs.contains(id) else { return nil }
                        // Keep URL names together with each item's URL until all
                        // siblings are known. A string alternate may be only a label.
                        if linkIDs.contains(id), types.contains("public.url") || types.contains(where: LinkTitles.webURLsWithTitles.contains) {
                            return try ClipReference.link.item(types: types, sizes: sizes, read: read)
                        }
                        return try BatchPaste.plainTextItem(types: types, read: read)
                    }
                }
                guard let conversion = try BatchPaste.textList(for: ids, in: store, limit: limit,
                                                                style: listStyle, cancellation: token) else { return nil }
                guard let list = conversion.payload else { throw PreparationError.textList }
                return [list]
            }
            guard !token.isCancelled else { return }
            DispatchQueue.main.async { [weak self] in
                guard let self, self.pending === token else { return }
                self.pending = nil
                self.stopTracking()
                completion(result)
            }
        }
    }
}
