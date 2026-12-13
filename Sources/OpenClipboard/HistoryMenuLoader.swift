import AppKit
import ClipboardCore

/// Keep menu and off-page selection reads separate from capture, search and paste.
struct HistoryMenuLoader {
    let store: HistoryStore
    private static let queue = DispatchQueue(label: "dev.openclipboard.history-menu", qos: .userInitiated)

    func selection(_ ids: [Int64], cancellation: HistorySearchCancellation,
                   completion: @escaping ([ClipSummary]?) -> Void) {
        read(cancellation, { try? store.summaries(for: ids, cancellation: cancellation) }, completion)
    }

    func memberships(_ ids: [Int64], cancellation: HistorySearchCancellation,
                     completion: @escaping ([Int64: Int]?) -> Void) {
        read(cancellation, { try? store.membershipCounts(for: ids, cancellation: cancellation) }, completion)
    }

    func listStyles(_ id: Int64, cancellation: HistorySearchCancellation,
                    completion: @escaping ([PlainTextListStyle]) -> Void) {
        read(cancellation, {
            guard let payload = try? BatchPaste.textListSource(for: id, in: store, cancellation: cancellation),
                  !cancellation.isCancelled else { return [] }
            return BatchPaste.textListStyles(for: payload, cancellation: cancellation)
        }, completion)
    }

    private func read<Value: Sendable>(_ cancellation: HistorySearchCancellation,
                                       _ operation: @escaping @Sendable () -> Value,
                                       _ completion: @escaping (Value) -> Void) {
        Self.queue.async {
            guard !cancellation.isCancelled else { return }
            let result = autoreleasepool(invoking: operation)
            guard !cancellation.isCancelled else { return }
            // AppKit runs a nested event loop while a contextual menu is visible.
            RunLoop.main.perform(inModes: [.eventTracking, .default]) {
                if !cancellation.isCancelled { completion(result) }
            }
        }
    }
}
