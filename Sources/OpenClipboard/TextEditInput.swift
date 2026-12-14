import ClipboardCore
import Foundation

/// Keep only a revision for indexed clips. Older clips need an exact comparison
/// of all formats, including any the text editor cannot display.
enum TextEditTarget: Sendable {
    case new(listID: Int64?)
    case indexed(ClipboardPayloadLayout)
    case original(id: Int64, payload: ClipboardPayload)

    var entryID: Int64? {
        switch self {
        case .new: return nil
        case .indexed(let layout): return layout.id
        case .original(let id, _): return id
        }
    }

    func save(_ text: String, formatted: ClipboardRepresentation?, concealed: Bool,
              recognizesHexColors: Bool, in store: HistoryStore) throws {
        let saved: Bool
        switch self {
        case .new(let listID):
            let draft = AppDelegate.textDraft(text, formatted: formatted, recognizesHexColors: recognizesHexColors)
            try store.recordCaptured([draft], listID: listID)
            return
        case .indexed(let layout):
            saved = try store.editText(text, id: layout.id, formatted: formatted, concealed: concealed,
                                       recognizesHexColors: recognizesHexColors, matching: layout)
        case .original(let id, let payload):
            saved = try store.editText(text, id: id, formatted: formatted, concealed: concealed,
                                       recognizesHexColors: recognizesHexColors, ifUnchanged: payload)
        }
        guard saved else { throw ClipEditError.changedClip }
    }
}

struct TextEditInput {
    let target: TextEditTarget
    private let prepared: EditableClipText.Preparation
    private let plain: String?

    init(entry: ClipSummary, in store: HistoryStore, maximumBytes: Int, cancellation: HistorySearchCancellation) throws {
        if cancellation.isCancelled { throw CancellationError() }
        let payload: ClipboardPayload
        if let layout = try store.payloadLayout(for: entry.id, maximumEncodedBytes: entry.byteCount) {
            if cancellation.isCancelled { throw CancellationError() }
            let link = entry.kind == .link
            guard let selection = try store.payload(matching: layout, including: { type in
                EditableClipText.accepts(type) || (link && type == LinkTitles.urlName) || ClipReference.isPrivacyMarker(type)
            }) else {
                throw ClipEditError.changedClip
            }
            target = .indexed(layout)
            payload = selection
        } else {
            if cancellation.isCancelled { throw CancellationError() }
            guard let original = try store.payload(for: entry.id, maximumEncodedBytes: entry.byteCount) else {
                throw ClipEditError.changedClip
            }
            target = .original(id: entry.id, payload: original)
            payload = original
        }
        if cancellation.isCancelled { throw CancellationError() }
        prepared = .init(payload: payload, maximumBytes: maximumBytes, allowsHTMLFormatting: true)
        if cancellation.isCancelled { throw CancellationError() }
        // Pass rich content straight to NSTextStorage. Building a full plain
        // copy first doubles the initial text layout work for long documents.
        plain = prepared.formatted == nil ? try? EditableClipText.completeText(for: payload, kind: entry.kind) : nil
    }

    @MainActor
    func editorContents() throws -> (String, EditableClipText) {
        let source = EditableClipText(prepared: prepared)
        if source.formattedText != nil { return ("", source) }
        guard let plain else { throw ClipEditError.incompleteText }
        return (plain, source)
    }
}
