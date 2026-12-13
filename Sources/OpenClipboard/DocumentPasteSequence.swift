import AppKit
import ClipboardCore
import ImageIO
import UniformTypeIdentifiers

@MainActor
enum DocumentPasteSequence {
    enum Mode: Equatable {
        case images, withSeparators
    }

    struct Step {
        let entry: ClipSummary
        let contents: Contents
    }

    enum Contents {
        case original(ClipboardPayload)
        case text(String, concealed: Bool)
    }

    struct Outcome: Equatable {
        let sentCount: Int
        let completed: Bool
    }

    static func mode(for clips: [(ClipSummary, ClipboardPayload)], targetBundleID: String?, markdown: Bool = false) -> Mode? {
        guard clips.count > 1, targetBundleID?.lowercased() != FinderImageSnapshot.finderBundleID else { return nil }
        if !markdown && isImageBatch(clips) { return .images }
        return DocumentBatchPaste.supportsTarget(targetBundleID) ? .withSeparators : nil
    }

    static func isImageBatch(_ clips: [(ClipSummary, ClipboardPayload)]) -> Bool {
        clips.count > 1 && clips.allSatisfy { entry, payload in
            entry.kind != .file && !payload.items.isEmpty && payload.items.allSatisfy { item in
                let formats = item.representations
                return !formats.contains { $0.type == UTType.fileURL.identifier || $0.type == ClipPresentation.legacyFileType }
                    && formats.contains { !$0.data.isEmpty && UTType($0.type)?.conforms(to: .image) == true }
            }
        }
    }

    static func withConcreteImageTypes(_ payload: ClipboardPayload) -> ClipboardPayload {
        ClipboardPayload(items: payload.items.map { item in
            guard item.representations.contains(where: { $0.type == UTType.image.identifier }) else { return item }
            var types = Set(item.representations.map(\.type))
            return ClipboardItem(representations: item.representations.map { representation in
                guard representation.type == UTType.image.identifier,
                      let source = CGImageSourceCreateWithData(representation.data as CFData,
                                                               [kCGImageSourceShouldCache: false] as CFDictionary),
                      let identifier = CGImageSourceGetType(source) as String?,
                      UTType(identifier)?.conforms(to: .image) == true,
                      types.insert(identifier).inserted else { return representation }
                return ClipboardRepresentation(type: identifier, data: representation.data)
            })
        })
    }

    static func originalForWord(_ payload: ClipboardPayload) -> ClipboardPayload {
        ClipboardPayload(items: payload.items.compactMap { item in
            let representations = item.representations.filter { !$0.type.hasPrefix("com.microsoft.ole") }
            return representations.isEmpty ? nil : ClipboardItem(representations: representations)
        })
    }

    static func write(_ step: Step, to board: MacClipboard, expecting owner: Int) -> Int? {
        let written: Bool
        switch step.contents {
        case .original(let payload):
            written = board.write(payload, sourceBundleID: step.entry.sourceBundleID, expectingChangeCount: owner)
        case .text(let text, let concealed):
            written = board.writeText(text, sourceBundleID: step.entry.sourceBundleID, concealed: concealed,
                                      expectingChangeCount: owner)
        }
        return written ? board.writtenChangeCount : nil
    }

    static func run(
        _ steps: [Step], firstOwner: Int,
        mayContinue: (Int) -> Bool,
        writeNext: (Step, Int) -> Int?,
        send: (Int, _ requiresFrontmost: Bool) async -> MacClipboard.PasteResult,
        onFirstDelivery: () -> Void,
        separate: ((Int) -> Bool)?,
        wait: () async throws -> Void = { try await Task.sleep(for: .seconds(1)) }
    ) async -> Outcome {
        var owner = firstOwner
        var sentCount = 0
        for (index, step) in steps.enumerated() {
            if index > 0 {
                do { try await wait() }
                catch { break }
                guard !Task.isCancelled, mayContinue(owner),
                      let nextOwner = writeNext(step, owner) else { break }
                owner = nextOwner
            }
            guard !Task.isCancelled, await send(owner, index > 0) == .eventSent else { break }
            sentCount += 1
            if sentCount == 1 { onFirstDelivery() }
            if let separate, Task.isCancelled || !separate(owner) {
                return Outcome(sentCount: sentCount, completed: false)
            }
        }
        return Outcome(sentCount: sentCount, completed: sentCount == steps.count)
    }
}
