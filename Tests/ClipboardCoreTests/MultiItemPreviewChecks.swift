import ClipboardCore
import Foundation

extension ClipboardCoreChecks {
    func testMultiItemPreview(_ directory: URL) throws {
        struct Failure: Error { let line: Int }
        func check(_ value: Bool, line: Int = #line) throws {
            if !value { throw Failure(line: line) }
        }
        func require<T>(_ value: T?, line: Int = #line) throws -> T {
            guard let value else { throw Failure(line: line) }
            return value
        }
        func item(_ text: String, extras: [ClipboardRepresentation] = []) -> ClipboardItem {
            let plain = ClipboardRepresentation(type: "public.utf8-plain-text", data: Data(text.utf8))
            return ClipboardItem(representations: extras + [plain])
        }

        let store = try HistoryStore(url: directory.appendingPathComponent("multi-preview.sqlite"))
        let size = TextPreviewPage.byteLimit
        // The inserted LF pairs with the first item's CR at a normal page
        // boundary. The only search hit is past the old 1 MiB display limit.
        let head = String(repeating: "a", count: 19 * size - 1) + "\r"
        let term = "后项命中"
        let tail = term + String(repeating: "📋", count: size / 4) + "尾"
        let body = head + "\n" + tail
        let alternate = ClipboardRepresentation(type: "public.tiff", data: Data(repeating: 0xaa, count: 512 * 1024))
        let payload = ClipboardPayload(items: [item(head, extras: [alternate]), item(tail)])
        let id = try store.record(.init(kind: .richText, title: "Group", text: body, payload: payload))
        let entry = try require(store.entries(search: term, searchScope: .titleAndBody).first)
        try check(entry.id == id && entry.text?.contains(term) == false)
        let match = try require(store.textPreviewPage(for: entry, query: term))
        try check(match.hasPrevious && match.hasNext && match.text.contains("\r\n" + term))
        try check(match.text.utf8.count <= size + 4)
        let first = try require(store.textPreviewPage(for: entry))
        let boundary = try require(store.textPreviewPage(for: entry, from: first, index: 19))
        try check(boundary.text.hasPrefix("\r\n" + term))
        var bytes = Data()
        for index in 0..<first.count {
            let page = try require(store.textPreviewPage(for: entry, from: first, index: index))
            try check(page.index == index && page.count == first.count)
            bytes.append(contentsOf: page.text.utf8)
        }
        try check(bytes.elementsEqual(body.utf8))
        try check(try store.payload(for: id) == payload)
        try check(try store.editText(body, id: id, ifUnchanged: payload))
        let edited = try require(store.entry(for: id))
        try check(try store.textPreviewPage(for: edited, from: match, index: 0) == nil)
        try check(try store.textPreviewPage(for: edited, query: term)?.text.contains(term) == true)

        // Only the combined text exceeds the threshold. Start the second
        // page on a separator and preserve empty and repeated items exactly.
        let part = String(repeating: "x", count: size / 2 - 1)
        let pieces = ["", part, part, "", "e\u{301}\0🧑🏽‍💻", ""]
        let joined = pieces.joined(separator: "\n")
        let group = ClipboardPayload(items: pieces.map { item($0) })
        let groupID = try store.record(.init(kind: .text, title: "Small parts", text: joined, payload: group))
        let grouped = try require(store.entry(for: groupID))
        let start = try require(store.textPreviewPage(for: grouped))
        let end = try require(store.textPreviewPage(for: grouped, from: start, index: 1))
        try check(start.count == 2 && start.text.utf8.count == size && end.text.hasPrefix("\n\n"))
        try check((start.text + end.text).utf8.elementsEqual(joined.utf8))

        let html = ClipboardRepresentation(type: "public.html", data: Data("<b>Other</b>".utf8))
        let partial = ClipboardPayload(items: [item(tail), .init(representations: [html])])
        let partialID = try store.record(.init(kind: .richText, title: "Mixed", text: tail + "\nOther", payload: partial))
        let mixed = try require(store.entry(for: partialID))
        try check(try store.textPreviewPage(for: mixed) == nil)
    }
}
