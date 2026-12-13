import AppKit
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkTextEditInput() throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: folder) }
        let store = try HistoryStore(url: folder.appendingPathComponent("text-edit.sqlite"))
        let large = ClipboardRepresentation(type: "public.tiff", data: Data(repeating: 12, count: 700_000))
        let text = ClipboardRepresentation(type: NSPasteboard.PasteboardType.string.rawValue, data: Data("Stored text".utf8))
        let marker = ClipboardRepresentation(type: MacClipboard.concealedType.rawValue, data: Data())
        let limit = 2 * 1_024 * 1_024
        func input(_ items: [[ClipboardRepresentation]], kind: ClipKind = .text) throws -> TextEditInput {
            let payload = ClipboardPayload(items: items.map { ClipboardItem(representations: $0) })
            let id = try store.record(.init(kind: kind, title: "Editor input", payload: payload))
            guard let row = try store.entry(for: id) else { throw Failure(message: "Missing text editing fixture") }
            return try TextEditInput(entry: row, in: store, maximumBytes: limit, cancellation: .init())
        }
        let first = try input([[large, text, marker]])
        guard case .indexed(let layout) = first.target else { throw Failure(message: "Large clip retained its original payload") }
        let bytes = try store.payload(matching: layout, including: EditableClipText.accepts)
        try expect(bytes?.items.first?.representations == [text, marker], "Exclude large alternate images but keep concealment")
        let (body, source) = try first.editorContents()
        try expect(body == "Stored text" && source.concealed && source.formattedText == nil, "Complete concealed plain edit")
        try first.target.save("Modified", formatted: nil, concealed: source.concealed, recognizesHexColors: false, in: store)
        let updated = try store.payload(for: layout.id)
        try expect(updated?.items.first?.representations.last == marker, "Keep the marker on write")
        do {
            try first.target.save("Stale", formatted: nil, concealed: false, recognizesHexColors: false, in: store)
            throw Failure(message: "A stale text revision replaced the new clip")
        } catch ClipEditError.changedClip {}
        let web = ClipboardRepresentation(type: "public.html", data: Data("<b>Formatted</b>".utf8))
        let (_, html) = try input([[large, web]], kind: .richText).editorContents()
        try expect(html.usesHTMLFormatting && html.formattedText?.string == "Formatted", "HTML stays editable after format filtering")
        let (grouped, groupedSource) = try input([[text], [web, large]], kind: .richText).editorContents()
        try expect(grouped == "Stored text\nFormatted" && groupedSource.requiresConversion,
                   "Combined content needs an explicit conversion and retains every item")
        do {
            _ = try input([[text], [large]]).editorContents()
            throw Failure(message: "A partial text group could discard its unreadable item")
        } catch ClipEditError.incompleteText {}
        let small = try input([[text]])
        guard case .original(let id, _) = small.target, let row = try store.entry(for: id) else {
            throw Failure(message: "Small clip has no exact original")
        }
        let cancelled = HistorySearchCancellation()
        cancelled.cancel()
        do {
            _ = try TextEditInput(entry: row, in: store, maximumBytes: limit, cancellation: cancelled)
            throw Failure(message: "An abandoned text request was decoded")
        } catch is CancellationError {}
        print("PASS selective editor reads, HTML formatting, guarded saves, complete groups and cancelled requests")
    }
}
