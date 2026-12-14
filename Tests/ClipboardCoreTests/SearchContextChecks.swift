import ClipboardCore
import Foundation

extension ClipboardCoreChecks {
    func testTextPreviewPages(_ directory: URL) throws {
        struct Failure: Error { let line: Int }
        func check(_ value: Bool, line: Int = #line) throws {
            if !value { throw Failure(line: line) }
        }
        func require<T>(_ value: T?, line: Int = #line) throws -> T {
            guard let value else { throw Failure(line: line) }
            return value
        }

        let store = try HistoryStore(url: directory.appendingPathComponent("preview-pages.sqlite"))
        let size = 65_536
        let hit = "Café４２"
        // A 4 KiB lookbehind from "needle" would start one byte into the first scalar.
        let prefix = "📄\n" + String(repeating: "a", count: 4_092) + "needle"
        // Fixed-size reads end inside the é, then inside the first scalar of the joined emoji.
        var body = prefix + String(repeating: "a", count: size - 4 - prefix.utf8.count) + hit
        body += String(repeating: "b", count: 2 * size - body.utf8.count - 2)
        body += "🧑🏽‍💻\ne\u{301}\r\n" + String(repeating: "档", count: 27_000) + "End"
        let plain = ClipboardRepresentation(type: "public.utf8-plain-text", data: Data(body.utf8))
        let payload = ClipboardPayload(items: [.init(representations: [plain])])
        let id = try store.record(.init(kind: .text, title: "📄", text: body, payload: payload))
        let entry = try require(store.entry(for: id))
        let early = try require(store.textPreviewPage(for: entry, query: "needle"))
        try check(!early.hasPrevious && early.index == 0 && early.text.hasPrefix(prefix))
        let match = try require(store.textPreviewPage(for: entry, query: "cafe42"))
        try check(match.hasPrevious && match.text.contains(hit) && match.text.utf8.count <= 80 * 1024)

        let first = try require(store.textPreviewPage(for: entry))
        try check(first.index == 0 && first.count == 4 && !first.hasPrevious && first.hasNext)
        for start in [first, match] {
            var page = start
            var bytes = Data()
            var sawEmoji = false
            for index in 0..<start.count {
                if page.index != index {
                    page = try require(store.textPreviewPage(for: entry, from: page, index: index))
                }
                try check(page.index == index && page.count == start.count)
                try check(page.hasPrevious == (index > 0) && page.hasNext == (index + 1 < start.count))
                try check(!page.text.isEmpty && page.text.utf8.count <= 80 * 1024)
                if page.text.contains("🧑🏽‍💻") { sawEmoji = true }
                bytes.append(contentsOf: page.text.utf8)
            }
            try check(sawEmoji && bytes == plain.data)
            try check(try store.textPreviewPage(for: entry, from: page, index: page.count) == nil)
        }

        // A middle-only edit keeps the summary, length and sampled fingerprint identical.
        let edited = body.replacingOccurrences(of: hit, with: "Café４３")
        try check(try store.editText(edited, id: id))
        try check(try store.entry(for: id) == entry)
        try check(try store.textPreviewPage(for: entry, from: first, index: 1) == nil)
        let updated = try require(store.textPreviewPage(for: entry, query: "cafe43"))
        try check(updated.text.contains("Café４３") && !updated.text.contains(hit))
        try store.delete(id)
        try check(try store.textPreviewPage(for: entry, from: updated, index: 0) == nil)
        try check(try store.textPreviewPage(for: entry) == nil)

        let html = ClipboardRepresentation(type: "public.html", data: Data("<b>Log</b>".utf8))
        let image = ClipboardRepresentation(type: "public.tiff", data: Data(repeating: 0x20, count: 1_000_000))
        let mixed = ClipboardPayload(items: [.init(representations: [image, html, plain])])
        let richID = try store.record(.init(kind: .richText, title: "Log", text: body, payload: mixed))
        let rich = try require(store.entry(for: richID))
        let richPage = try require(store.textPreviewPage(for: rich, query: "cafe42"))
        try check(richPage.text.contains(hit) && richPage.count == match.count)
        let selected = ClipboardPayload(items: [.init(representations: [html, plain])])
        func formats(limit: Int) throws -> ClipboardPayload? {
            try store.previewFormats(for: rich, including: { type, count in
                (type == html.type || type == plain.type) && count <= plain.data.count
            }, maximumBytes: limit)
        }
        try check(try formats(limit: selected.byteCount) == selected)
        try check(try formats(limit: selected.byteCount - 1) == nil)
        try check(try store.payload(for: richID) == mixed)
        try store.stageDeletion([richID])
        try check(try formats(limit: selected.byteCount) == nil)
        try check(try store.textPreviewPage(for: rich, from: richPage, index: 0) == nil)
        try check(try store.undoDeletion())

        // An open preview keeps the entry it was given. Copying from it can
        // change recency, and the user can pin or rename it in the picker.
        try store.touch(richID, at: rich.createdAt.addingTimeInterval(60))
        let head = try require(store.textPreviewPage(for: rich, from: richPage, index: 0))
        try check(head.text.hasPrefix(prefix))
        try store.setPinned(true, id: richID)
        let tail = try require(store.textPreviewPage(for: rich, from: head, index: head.count - 1))
        try check(tail.text.hasSuffix("End"))
        try store.rename(richID, title: "Pinned log")
        let resumed = try require(store.textPreviewPage(for: rich, from: tail, index: richPage.index))
        try check(resumed.text == richPage.text)
        // A fresh request still needs the current summary.
        try check(try store.textPreviewPage(for: rich) == nil)
        try check(try formats(limit: selected.byteCount) == nil)
        try store.stageDeletion([richID])
        try check(try store.textPreviewPage(for: rich, from: resumed, index: 0) == nil)
        try store.commitDeletion()
        try check(try store.textPreviewPage(for: rich, from: resumed, index: 0) == nil)
    }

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

        // Finder can repeat a path by reference. A complete filename match
        // must stop the visitor without constructing the rest of the group.
        let repeated = "/Archive/" + String(repeating: "folder/", count: 420) + "2024.pdf"
        let names = [target] + Array(repeating: repeated, count: 512) + ["/Archive/Final-2025.pdf"]
        let data = try PropertyListSerialization.data(fromPropertyList: names, format: .binary, options: 0)
        let list = ClipboardRepresentation(type: "NSFilenamesPboardType", data: data)
        var match = FileSearchMatch("cafe42 pdf")
        var visited = 0
        let valid = HistoryStore.visitLegacyFilePaths([list]) { path in
            visited += 1
            match.include(path)
            return !match.isComplete
        }
        guard valid, visited == 1, match.path == target else { throw CocoaError(.fileReadCorruptFile) }

        var count = 0
        do {
            _ = try HistoryStore.visitLegacyFilePaths([list]) { _ in
                count += 1
                if count == 3 { throw CancellationError() }
                return true
            }
            throw CocoaError(.fileReadUnknown)
        } catch is CancellationError {
            guard count == 3 else { throw CocoaError(.fileReadUnknown) }
        }

        let group = ClipboardPayload(items: [.init(representations: [list])])
        let id = try store.record(.init(kind: .file, title: "Repeated paths", payload: group))
        guard let entry = try store.entry(for: id),
              try store.searchContext(for: entry, term: "final-2025 pdf") == names.last,
              try store.searchContext(for: entry, term: "2024") == repeated else { throw CocoaError(.fileReadUnknown) }

        // Prefer an actual file URL even when the fallback list is first.
        let combined = ClipboardPayload(items: [.init(representations: [list] + modern[0].representations)])
        let combinedID = try store.record(.init(kind: .file, title: "Two formats", payload: combined))
        guard let both = try store.entry(for: combinedID),
              try store.searchContext(for: both, term: "final-2025") == nil,
              try store.searchContext(for: both, term: "0.pdf") == paths.first else { throw CocoaError(.fileReadUnknown) }
        print("PASS legacy file path streaming, early match, cancellation, repeated references and native URL priority")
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
