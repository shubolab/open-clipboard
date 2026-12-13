import AppKit
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkCardSearch() throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        func clip(_ value: String, heading: String? = nil) throws -> ClipSummary {
            let data = ClipboardRepresentation(type: "public.utf8-plain-text", data: Data(value.utf8))
            let id = try store.record(.init(kind: .text, title: "Notes", text: value,
                                            payload: .init(items: [.init(representations: [data])])))
            if let heading { try store.rename(id, title: heading) }
            guard let entry = try store.entry(for: id) else { throw Failure(message: "No search fixture") }
            return entry
        }
        func marked(_ field: NSTextField?, _ needle: String) -> Bool {
            guard let value = field?.attributedStringValue else { return false }
            let range = (value.string as NSString).range(of: needle)
            return range.location != NSNotFound && (range.location..<NSMaxRange(range)).allSatisfy {
                value.attribute(.backgroundColor, at: $0, effectiveRange: nil) != nil &&
                    (value.attribute(.foregroundColor, at: $0, effectiveRange: nil) as? NSColor) == .black
            }
        }
        let combined = "Cafe\u{301}４２"
        let short = try clip(String(repeating: "开头\n", count: 190) + "👨‍👩‍👧‍👦 " + combined + " 预算", heading: "项目确认")
        let other = try clip("预算")
        let long = try clip(String(repeating: "笔记 ", count: 1_300) + "only-tail")
        let url = "https://developer.apple.com/swift/"
        let link = try clip(url)
        func files(_ paths: [String], renamed: Bool = false) throws -> ClipSummary {
            let items = paths.map { path -> ClipboardItem in
                let url = URL(fileURLWithPath: path, isDirectory: false)
                return .init(representations: [.init(type: "public.file-url", data: Data(url.absoluteString.utf8))])
            }
            let id = try store.record(.init(kind: .file, title: (paths[0] as NSString).lastPathComponent,
                text: paths.joined(separator: "\n"), payload: .init(items: items)))
            if renamed { try store.rename(id, title: "Project files") }
            guard let entry = try store.entry(for: id) else { throw Failure(message: "Missing file fixture") }
            return entry
        }
        let folder = "/Sample/预算/" + String(repeating: "长路径/", count: 16)
        let single = try files([folder + "report.pdf"])
        let group = try files(["/Sample/first.pdf", "/Sample/" + combined + ".pdf"])
        let sameName = try files(["/Sample/April/report.pdf", "/Sample/May/report.pdf"])
        let deep = try files((0..<40).map { folder + "report-\($0).pdf" } + ["/Sample/" + combined + ".pdf"], renamed: true)
        let fileSearch = HistoryCardSearch("pdf cafe42") { entry, term in
            guard entry.id == deep.id, term.contains("cafe42") else { return nil }
            return "/Sample/" + combined + ".pdf"
        }
        let first = HistoryCardSearch("CAFE42 \n预算 项目 cafe42")
        try expect(HistoryCardSearch(" \t\n") == nil && first?.matches(combined) == true,
                   "Use the search index's fold and whitespace rules")
        let rich = NSAttributedString(string: "let 预算 = 42", attributes: [
            .font: NSFont.monospacedSystemFont(ofSize: 12, weight: .regular), .foregroundColor: NSColor.orange
        ])
        let copy = NSAttributedString(attributedString: rich)
        func waitFor(_ done: () -> Bool) throws {
            let end = Date().addingTimeInterval(4)
            while !done() {
                guard Date() < end else { throw Failure(message: "Timeout waiting for a context reader") }
                RunLoop.main.run(until: Date().addingTimeInterval(0.01))
            }
        }
        for layout in HistoryPanelStyle.allCases {
            let row = HistoryCell(), item = HistoryCard()
            row.frame = NSRect(x: 0, y: 0, width: 360, height: 90)
            item.view.frame = NSRect(x: 0, y: 0, width: 160, height: 165)
            let view = layout == .grid ? item.view : row
            func update(_ clip: ClipSummary, _ search: HistoryCardSearch?, excerpt: NSAttributedString? = nil) {
                if layout == .grid { item.update(clip, image: nil, excerpt: excerpt, search: search) }
                else { row.update(clip, rich: layout == .rich, thumbnail: nil, excerpt: excerpt, search: search) }
                view.layoutSubtreeIfNeeded()
            }
            func field(_ term: String) -> NSTextField? {
                let labels = (layout == .grid ? view.subviews : row.subviews.first?.subviews ?? [])
                return labels.compactMap { $0 as? NSTextField }.first { !$0.isHidden && $0.stringValue.contains(term) }
            }
            update(group, fileSearch)
            try expect(marked(field(combined), combined) && field("first.pdf") == nil,
                       "Show the matching file in a group in \(layout)")
            update(sameName, HistoryCardSearch("may pdf"))
            try expect(marked(field("May"), "May") && marked(field("report.pdf"), "pdf") && field("April") == nil,
                       "Show the matching directory along with the common filename in \(layout)")
            update(single, HistoryCardSearch("预算"))
            try expect(marked(field("预算"), "预算") && field("report.pdf") != nil,
                       "Keep the matched parent and filename visible in \(layout)")
            update(deep, fileSearch)
            try waitFor { field(combined) != nil }
            try expect(marked(field(combined), combined) && field("Project files") != nil,
                       "Search past the file excerpt without replacing a custom title")
            update(group, nil)
            try expect(field(combined) == nil && field("first.pdf") != nil,
                       "Clearing file search restores the original caption")
            update(link, HistoryCardSearch("swift"))
            try expect(marked(field(url), "swift"), "A complete short URL should fit in \(layout)")
            update(short, first, excerpt: NSAttributedString(string: "No match"))
            let body = field(combined)
            try expect(body?.stringValue.first == "…" && body?.stringValue.contains("👨‍👩‍👧‍👦") == true
                       && marked(body, combined) && marked(body, "预算") && marked(field("项目确认"), "项目"),
                       "Display the original graphemes and heading near a match in \(layout)")
            update(other, first, excerpt: rich)
            try expect(marked(field("预算"), "预算") && rich.isEqual(to: copy),
                       "Render highlights without altering the cached attributed string")
            if layout != .compact {
                let font = field("预算")?.attributedStringValue.attribute(.font, at: 0, effectiveRange: nil) as? NSFont
                try expect(font?.isFixedPitch == true, "Preserve rich typography around a match")
            }
            update(other, nil)
            try expect(field("预算")?.attributedStringValue.attribute(.backgroundColor, at: 0, effectiveRange: nil) == nil,
                       "Clearing the query removes highlights from reused views")
            var pending: CheckedContinuation<String?, Never>?
            var cancelled: Bool?
            let late = HistoryCardSearch("only-tail") { entry, term in
                guard entry.id == long.id, term == "only-tail" else { return nil }
                let value = await withCheckedContinuation { pending = $0 }
                cancelled = Task.isCancelled
                return value
            }
            update(long, late)
            try waitFor { pending != nil }
            if layout == .grid { item.prepareForReuse() } else { row.prepareForReuse() }
            update(other, nil)
            pending?.resume(returning: "…only-tail")
            try waitFor { cancelled != nil }
            try expect(cancelled == true && field("only-tail") == nil && field("预算") != nil,
                       "A late match cannot overwrite a new clip")
        }
        print("PASS contextual search across all layouts, original Unicode, rich styling, cancellation and cell reuse")
    }
}
