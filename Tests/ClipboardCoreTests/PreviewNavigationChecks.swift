import ClipboardCore
import Foundation

extension ClipboardCoreChecks {
    func testPreviewNavigation(_ directory: URL) throws {
        struct Failure: Error { let line: Int }
        func check(_ value: Bool, _ line: Int = #line) throws {
            if !value { throw Failure(line: line) }
        }
        func require<T>(_ value: T?, _ line: Int = #line) throws -> T {
            guard let value else { throw Failure(line: line) }
            return value
        }

        let store = try HistoryStore(url: directory.appendingPathComponent("preview-navigation.sqlite"))
        let stride = TextPreviewPage.byteLimit
        let first = "Café４２", second = "Cafe\u{301}42", third = "结论"
        var body = first + "👩‍💻\n"
        body += String(repeating: " ", count: 2 * stride - 4 - body.utf8.count)
        body += second + String(repeating: "🌏", count: 37_501) + third + "\n" + first
        let data = ClipboardRepresentation(type: "public.utf8-plain-text", data: Data(body.utf8))
        let payload = ClipboardPayload(items: [.init(representations: [data])])
        let id = try store.record(.init(kind: .text, title: "Memo", text: body, payload: payload))
        let entry = try require(store.entry(for: id))
        let query = "结论 cafe42"
        let start = try require(store.textPreviewPage(for: entry, query: query))
        try check(start.index == 0 && start.text.hasPrefix(first))
        var page = start
        var selected: NSRange? = NSRange(location: 0, length: first.utf16.count)
        func jump(to expected: String, previous: Bool = false, offset: Int, line: Int = #line) throws {
            let result = try require(store.textPreviewMatch(for: entry, query: query, from: page,
                                                            after: selected, backwards: previous), line)
            page = result.page
            selected = result.hit
            let hit = try require(selected.flatMap { Range($0, in: page.text) }, line)
            try check(page.text[hit].utf8.elementsEqual(expected.utf8), line)
            try check(page.start + page.text[..<hit.lowerBound].utf8.count == offset, line)
            try check(page.text.utf8.count <= stride + 4_096, line)
        }
        let last = body.utf8.count - first.utf8.count, middle = last - third.utf8.count - 1
        try jump(to: second, offset: 2 * stride - 4)
        try jump(to: third, offset: middle)
        try jump(to: first, offset: last)
        try jump(to: first, offset: 0)
        try jump(to: first, previous: true, offset: last)
        try jump(to: third, previous: true, offset: middle)
        try jump(to: second, previous: true, offset: 2 * stride - 4)
        try jump(to: first, previous: true, offset: 0)

        // Jumping from a section without a highlight must work in both directions.
        let empty = try require(store.textPreviewPage(for: entry, from: start, index: 3))
        page = empty
        selected = nil
        try jump(to: second, previous: true, offset: 2 * stride - 4)
        page = empty
        selected = nil
        try jump(to: third, offset: middle)
        let none = try require(store.textPreviewMatch(for: entry, query: "Memo", from: page, after: nil, backwards: true))
        try check(none.hit == nil && none.page.start == page.start)
        try check(try store.payload(for: id) == payload)
        try check(try store.editText(body.replacingOccurrences(of: second, with: "Cafe\u{301}43"), id: id))
        try check(try store.textPreviewMatch(for: entry, query: query, from: page, after: selected, backwards: true) == nil)
    }
}
