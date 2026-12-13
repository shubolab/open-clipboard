import AppKit
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkHTMLCardStyles() throws {
        func payload(_ fragment: String) -> ClipboardPayload {
            let data = Data("<html><body>\(fragment)</body></html>".utf8)
            return .init(items: [.init(representations: [.init(type: "public.html", data: data)])])
        }
        func card(_ fragment: String) throws -> NSAttributedString {
            guard let text = RichTextPreview.excerpt(payload(fragment)) else {
                throw Failure(message: "Expected an HTML excerpt")
            }
            return text
        }
        typealias Attributes = [NSAttributedString.Key: Any]
        func run(_ text: NSAttributedString, _ token: String) throws -> Attributes {
            let index = (text.string as NSString).range(of: token).location
            guard index != NSNotFound else { throw Failure(message: "Missing HTML fixture token \(token)") }
            return text.attributes(at: index, effectiveRange: nil)
        }
        func matches(_ attributes: Attributes, _ key: NSAttributedString.Key,
                     _ r: CGFloat, _ g: CGFloat, _ b: CGFloat, alpha: CGFloat = 1) -> Bool {
            guard let color = (attributes[key] as? NSColor)?.usingColorSpace(.sRGB) else { return false }
            return abs(color.redComponent * 255 - r) < 0.6 && abs(color.greenComponent * 255 - g) < 0.6
                && abs(color.blueComponent * 255 - b) < 0.6 && abs(color.alphaComponent - alpha) < 0.003
        }

        let code = try card("""
            <div style="font-family: 'JetBrains Mono'; white-space: pre-wrap; background: #102030; color: rgb(190, 205, 220)">\
            <span style="color: rgba(255, 64, 32, .85); font-weight: 700">let</span>  n = \
            <span style="background: #fff; background-color: rgb(0 0 100% / 50%); color: rgb(20% 60% 100%)">42</span>\
            <span style="background: transparent; color: inherit; white-space: inherit">&#10;&#9;n  += 1</span></div>
            """)
        try expect(code.string == "let  n = 42\n\tn  += 1", "Keep code indentation and spaces across nested spans")
        let keyword = try run(code, "let")
        let number = try run(code, "42")
        let suffix = try run(code, "n  +=")
        guard let font = keyword[.font] as? NSFont else { throw Failure(message: "Missing code font") }
        try expect(font.isFixedPitch && NSFontManager.shared.traits(of: font).contains(.boldFontMask)
                   && (suffix[.font] as? NSFont)?.isFixedPitch == true, "Use a system monospace font and keep bold keywords")
        try expect(matches(keyword, .foregroundColor, 255, 64, 32, alpha: 0.85)
                   && matches(number, .foregroundColor, 51, 153, 255)
                   && matches(suffix, .foregroundColor, 190, 205, 220), "Keep each token's color and restore its parent")
        try expect(matches(keyword, .backgroundColor, 16, 32, 48)
                   && matches(number, .backgroundColor, 8, 16, 151.5)
                   && matches(suffix, .backgroundColor, 16, 32, 48), "Composite the final background declaration once")

        let indented = """
            <pre><span> &#10;&#9;&#10;</span>  <b style="color:#ffaa33">let</b> n = 1&#10;&#10;&#9;return n</pre>
            """
        let snippet = try card(indented)
        let styled = try run(snippet, "let")
        let body = "  let n = 1\n\n\treturn n"
        try expect(snippet.string == body && matches(styled, .foregroundColor, 255, 170, 51)
                   && RichTextPreview.decode(payload(indented))?.string == " \n\t\n" + body,
                   "Only the card skips blank leading lines, preserving indentation, inner blank lines and colors")

        let mixed = try card("""
            <p>A   <span style="white-space: break-spaces; font-family: unknown, Menlo; color: #0f08">  B  C</span>D</p>\
            <pre><span style="font-family: sans-serif; white-space: normal; background: #ff550080">a    b</span>!&#10;</pre>
            """)
        try expect(mixed.string == "A   B  CD\na b!\n", "Collapse ordinary whitespace and preserve explicit code newlines")
        let fixed = try run(mixed, "B")
        let ordinary = try run(mixed, "a b")
        try expect((fixed[.font] as? NSFont)?.isFixedPitch == true && matches(fixed, .foregroundColor, 0, 255, 0, alpha: 136/255)
                   && (ordinary[.font] as? NSFont)?.isFixedPitch == false
                   && matches(ordinary, .backgroundColor, 255, 85, 0, alpha: 128/255),
                   "Resolve fallback font families, proportional overrides and short and long alpha hex colors")

        let untrusted = """
            <div style="color: #aabbcc; white-space: pre"><span style="color: rgb(); color: rgba(255,,0,1); \
            background: url('https://example.invalid/file;color:red;background:blue;'); font-family: url('file:///font'); \
            color: rgba(0,0,0,NaN); white-space: broken; background-color: #12345">safe  text</span>\
            <img src="file:///missing.png" alt="alt"><a href="javascript:void(0)">unsafe</a>\
            <a href="https://example.invalid/">link</a><span style="display:none">hidden</span></div>
            """
        let sample = try card(untrusted)
        let safe = try run(sample, "safe")
        try expect(sample.string == "safe  textaltunsafelink" && matches(safe, .foregroundColor, 170, 187, 204)
                   && safe[.backgroundColor] == nil, "Malformed declarations and resource URLs cannot supply styles")
        guard let full = RichTextPreview.decode(payload(untrusted)) else { throw Failure(message: "Missing full preview") }
        let image = try run(full, "alt")
        let unsafe = try run(full, "unsafe")
        let link = try run(full, "link")
        let excerptLink = try run(sample, "link")
        try expect(image[.attachment] == nil && unsafe[.link] == nil && link[.link] != nil && excerptLink[.link] == nil,
                   "Use image alt text and keep only web links in the full preview")

        let bounded = try card("<span style='font-family: ui-monospace'>\(String(repeating: "x", count: 319))&#x1f600;</span>")
        try expect(bounded.length == 319 && RichTextPreview.excerpt(payload(String(repeating: "x", count: 32 * 1024))) == nil,
                   "HTML card limits respect surrogate pairs and reject oversized representations")
        try checkRichCardSource(html: payload(indented), expected: snippet)
        print("PASS offline HTML code colors, alpha, monospace inheritance, whitespace, resource filtering and bounds")
    }

    private static func checkRichCardSource(html: ClipboardPayload, expected: NSAttributedString) throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let mixed = ClipboardPayload(items: [.init(representations: [
            .init(type: "public.tiff", data: Data(repeating: 0, count: 2_000_000)),
            .init(type: "public.rtf", data: Data(repeating: 0, count: 32 * 1024 + 1)),
            .init(type: "public.utf8-plain-text", data: Data(expected.string.utf8)),
            html.items[0].representations[0]
        ])])
        let id = try store.record(.init(kind: .richText, title: "Code", text: expected.string, payload: mixed))
        guard let entry = try store.entry(for: id), let selected = try RichCardSource.read(entry, in: store),
              let excerpt = RichTextPreview.excerpt(selected) else {
            throw Failure(message: "A large TIFF hid the short HTML excerpt")
        }
        try expect(selected == html && excerpt.isEqual(to: expected),
                   "Only read the small HTML representation and preserve its syntax colors and indentation")

        let history = HistoryWindow()
        history.resolveStyle = { _ in .rich }
        history.onFilter = { _, _, _, _ in [entry] }
        var requested: Int64?
        history.onRichTextExcerpt = { requested = $0.id; return excerpt }
        history.navigate(.all)
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        guard let root = history.window?.contentView,
              let table = descendants(root).compactMap({ $0 as? NSTableView }).first(where: { $0.doubleAction != nil })
        else { throw Failure(message: "Missing rich history list") }
        _ = history.tableView(table, viewFor: nil, row: 0)
        try expect(requested == id, "The history list requests styling even when the combined clip is large")

        let items = (0..<4).map { index in
            let bytes = Data(repeating: UInt8(65 + index), count: 25 * 1024)
            return ClipboardItem(representations: [.init(type: "public.html", data: bytes)])
        }
        let group = try store.record(.init(kind: .link, title: "Large group", payload: .init(items: items)))
        guard let link = try store.entry(for: group) else { throw Failure(message: "Missing link group") }
        let oversized = try RichCardSource.read(link, in: store)
        try expect(oversized == nil, "Enforce the 96 KiB budget across all eligible items in a card")
    }
}
