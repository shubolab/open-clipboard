import AppKit
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkExactExclusions() throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        typealias Rule = ClipboardExclusionRule
        typealias Format = ClipboardRepresentation
        typealias Example = (entry: ClipSummary, draft: ClipDraft)
        func record(_ kind: ClipKind, _ formats: [[Format]], text: String? = nil) throws -> Example {
            let payload = ClipboardPayload(items: formats.map { .init(representations: $0) })
            let draft = ClipDraft(kind: kind, title: "Edited title", text: text, payload: payload)
            let id = try store.record(draft)
            guard let entry = try store.entry(for: id) else { throw Failure(message: "Missing exclusion fixture") }
            return (entry, draft)
        }
        func check(_ example: Example, _ pattern: String, _ action: Rule.Suggestion = .exactMatch) throws {
            guard let rule = try Rule.suggestion(action, for: example.entry, in: store),
                  let original = Rule.suggestion(action, for: example.entry, payload: example.draft.payload) else {
                throw Failure(message: "Missing exclusion suggestion for \(example.entry.kind) / \(action)")
            }
            try expect(rule.pattern == pattern && rule.hasSameCondition(as: original),
                       "Projected suggestions must preserve the original condition")
            try expect(ClipboardExclusionMatcher([rule]).excludes(example.draft),
                       "A suggestion must match a subsequent copy of the same data")
        }
        func reject(_ example: Example) throws {
            let rule = try Rule.suggestion(.exactMatch, for: example.entry, in: store)
            try expect(rule == nil, "Never offer a partial or stale exact match")
        }
        func string(_ text: String, _ type: String = "public.utf8-plain-text") -> Format {
            .init(type: type, data: Data(text.utf8))
        }

        let large = Data(repeating: 0x61, count: 1_048_577)
        let picture = Format(type: "public.tiff", data: large)
        let boundary = String(repeating: "剪", count: 341) + "!"
        try check(record(.richText, [[.init(type: "public.html", data: large), string(boundary), picture]],
                         text: boundary), boundary)
        try reject(record(.text, [[string(boundary + "!")]]))
        try reject(record(.text, [[string("first")], [.init(type: "public.utf8-plain-text", data: large),
                                                     string("<b>short</b>", "public.html")]]))
        try reject(record(.richText, [[string("first")], [.init(type: "public.html", data: large)]]))
        try reject(record(.richText, [[.init(type: "public.rtf", data: large), string("<b>short</b>", "public.html")]]))
        try reject(record(.richText, Array(repeating: [string("<p>item</p>", "public.html")], count: 17)))
        try reject(record(.richText, [[string("first")], [picture]]))
        try check(record(.richText, [[string("first")], [string("<p>第二项</p>", "public.html")], [string("")]],
                         text: "first\n第二项\n"), "first\n第二项\n")
        try check(record(.richText, [[string(#"{\rtf1\ansi hello}"#, "public.rtf")]], text: "hello"), "hello")

        let red = NSColor(srgbRed: 1, green: 0, blue: 0, alpha: 1)
        let bytes = try NSKeyedArchiver.archivedData(withRootObject: red, requiringSecureCoding: true)
        let color = Format(type: NSPasteboard.PasteboardType.color.rawValue, data: bytes)
        try check(record(.color, [[color, string("red")]], text: "#FF0000"), "#FF0000")
        try check(record(.text, [[color, string("red label")]], text: "red label"), "red label")

        let image = try record(.image, [[picture], [string("png", "public.png")]])
        try check(image, "public.png")
        try check(image, "public.image", .allImages)
        try check(record(.other, [[string("metadata", "org.example.private")]]), "org.example.private")
        let file = try record(.file, [[picture, string("file:///tmp/Folder/Report.csv", "public.file-url")],
                                      [string("file:///tmp/Other.json", "public.file-url")]])
        try check(file, "Report.csv")
        try check(file, ".csv", .fileExtension)
        try check(file, "/tmp/Folder/", .parentFolder)

        let one = "https://example.invalid/one", two = "https://example.invalid/two"
        let first = string(one, "public.url"), last = string(two, "public.url")
        try check(record(.link, [[first, string("label")]], text: "label\n\(one)"), one)
        let group = "A\n\(one)\nB\n\(two)"
        try check(record(.link, [[first, string("A"), picture], [last, string("B")]], text: group), group)
        let longName = String(repeating: "n", count: 9_000)
        let described = try record(.link, [[first, string(longName)], [last]], text: "Older excerpt")
        try reject(described)
        let preview = try ClipReference.readLinkForPreview(described.entry, in: store)
        try expect(preview.flatMap(LinkTitles.linkGroup(in:))?.links?.count == 2,
                   "A long description cannot prevent browsing the link group")
        try check(record(.link, [[first, string(longName), picture]], text: "\(longName)\n\(one)"), one)
        try reject(record(.link, [[first], [string("broken", "public.url")]]))
        try store.rename(image.entry.id, title: "Changed")
        try reject(image)
        let stale = try Rule.suggestion(.allImages, for: image.entry, in: store)
        try expect(stale == nil, "Check the current selection before suggesting a generic image rule")
        print("PASS bounded exact exclusions for plain, rich, image, color, file and grouped link records")
    }
}
