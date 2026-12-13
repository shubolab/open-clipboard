import ClipboardCore
import Foundation

extension ClipboardCoreChecks {
    func testFileSearchContext(_ directory: URL) throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("file-context.sqlite"))
        let folder = "/Sample/" + String(repeating: "文件夹/", count: 14)
        let target = "/Sample/归档/Cafe\u{301}４２.pdf"
        let paths = (0..<36).map { folder + "\($0).pdf" } + [target, "/Sample/Cafe42.pdf"]
        let legacy = try PropertyListSerialization.data(fromPropertyList: paths, format: .binary, options: 0)
        let modern = paths.map { path -> ClipboardItem in
            let url = URL(fileURLWithPath: path, isDirectory: false)
            return .init(representations: [.init(type: "public.file-url", data: Data(url.absoluteString.utf8))])
        }
        let old = ClipboardItem(representations: [
            .init(type: "NSFilenamesPboardType", data: legacy),
            .init(type: "public.utf8-plain-text", data: Data("privatefallback".utf8)),
            .init(type: "public.png", data: Data(repeating: 0x41, count: 2_000_000))
        ])
        for items in [modern, [old]] {
            let payload = ClipboardPayload(items: items)
            let id = try store.record(.init(kind: .file, title: "File group",
                                            text: paths.joined(separator: "\n"), payload: payload))
            guard let entry = try store.entries(search: "pdf cafe42", searchScope: .titleAndBody).first,
                  entry.id == id, entry.text?.contains("归档") == false,
                  try store.searchContext(for: entry, term: "pdf cafe42") == target,
                  try store.searchContext(for: entry, term: "归档") == target,
                  try store.searchContext(for: entry, term: "privatefallback") == nil,
                  try store.payload(for: id) == payload else { throw CocoaError(.fileReadCorruptFile) }
            try store.delete(id)
            guard try store.searchContext(for: entry, term: "cafe42") == nil else { throw CocoaError(.fileReadUnknown) }
        }
    }

    func testSearchContext(_ directory: URL) throws {
        struct Failure: Error { let line: Int }
        func check(_ value: Bool, line: Int = #line) throws {
            if !value { throw Failure(line: line) }
        }
        let store = try HistoryStore(url: directory.appendingPathComponent("context.sqlite"))
        let boundaryHit = "Ｃafe\u{301}"
        let deepHit = "ＦÍＮＤ"
        let before = "案３🪴e\u{301}🧑🏽‍💻Z"
        let suffix = String(repeating: "树", count: 161)
        // The first read ends inside a full-width scalar. The second hit is
        // past the search prefix and follows six multi-scalar graphemes.
        let body = String(repeating: "a", count: 65_535) + boundaryHit + suffix
            + String(repeating: "界", count: 50_000) + before + deepHit + suffix + "LastWord"
        let payload = ClipboardPayload(items: [.init(representations: [
            .init(type: "public.rtf", data: Data("private-control-word".utf8)),
            .init(type: "public.utf8-plain-text", data: Data(body.utf8))
        ])])
        let id = try store.record(.init(kind: .richText, title: "Sample", text: body, payload: payload))
        guard let entry = try store.entries(search: "find").first,
              let boundary = try store.searchContext(for: entry, term: "cafe"),
              let deep = try store.searchContext(for: entry, term: "find") else { throw Failure(line: #line) }
        try check(entry.id == id && entry.text?.utf8.count == 4_096)
        try check(boundary.utf8.elementsEqual(("…aaaaaa" + boundaryHit + String(suffix.prefix(160)) + "…").utf8))
        try check(deep.utf8.elementsEqual(("…" + before + deepHit + String(suffix.prefix(160)) + "…").utf8))
        try check(try store.searchContext(for: entry, term: "lastword") == "…树树树树树树LastWord")
        try check(try store.searchContext(for: entry, term: "private-control-word") == nil)
        try check(try store.searchContext(for: entry, term: "") == nil)
        try check(try store.payload(for: id) == payload)

        let cancelled = DispatchSemaphore(value: 0)
        Task.detached {
            withUnsafeCurrentTask { $0?.cancel() }
            do {
                _ = try store.searchContext(for: entry, term: "find")
            } catch is CancellationError { cancelled.signal() } catch {}
        }
        try check(cancelled.wait(timeout: .now() + 5) == .success)
        let locked = DispatchSemaphore(value: 0)
        let release = DispatchSemaphore(value: 0)
        let writer = DispatchGroup()
        DispatchQueue.global().async(group: writer) {
            _ = store.ifAvailable {
                locked.signal()
                return release.wait(timeout: .now() + 5) == .success
            }
        }
        try check(locked.wait(timeout: .now() + 5) == .success)
        let busy = try store.searchContext(for: entry, term: "find")
        release.signal()
        try check(writer.wait(timeout: .now() + 5) == .success && busy == nil)

        try store.stageDeletion([id])
        try check(try store.searchContext(for: entry, term: "find") == nil)
        try check(try store.undoDeletion())
        try check(try store.searchContext(for: entry, term: "find") == deep)
        try check(try store.editText("Find me", id: id))
        try check(try store.searchContext(for: entry, term: "find") == nil)
        guard let edited = try store.entry(for: id) else { throw Failure(line: #line) }
        try check(try store.searchContext(for: edited, term: "find") == "Find me")
        try store.delete(id)
        try check(try store.searchContext(for: edited, term: "find") == nil)

        let first = "https://example.invalid/first"
        let second = "https://example.invalid/Second-Link"
        let title = String(repeating: "图", count: 1_500)
        let group = "First\n\(first)\n\(title)\n\(second)"
        store.setGroupedLinkTextProvider { _ in group }
        let data = try PropertyListSerialization.data(fromPropertyList: [[first, second], ["First", title]],
                                                      format: .binary, options: 0)
        let links = ClipboardPayload(items: [.init(representations: [
            .init(type: "WebURLsWithTitlesPboardType", data: data),
            .init(type: "public.utf8-plain-text", data: Data(first.utf8))
        ])])
        let groupID = try store.record(.init(kind: .link, title: "First", text: first, payload: links))
        guard let link = try store.entry(for: groupID) else { throw Failure(line: #line) }
        try check(try store.searchContext(for: link, term: "second-link") == "…valid/Second-Link")
    }
}
