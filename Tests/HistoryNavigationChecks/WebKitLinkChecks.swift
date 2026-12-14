import AppKit
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkWebKitLinkGroups() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: root) }
        let store = try HistoryStore(url: root.appendingPathComponent("history.sqlite"))
        store.setGroupedLinkTextProvider { LinkTitles.indexedGroupText(in: $0) }
        let board = NSPasteboard.withUniqueName()
        defer { board.releaseGlobally() }
        let first = "https://example.org/first"
        let second = "https://example.org/second-needle"
        let secondTitle = String(repeating: "x", count: 128) + " [Beta]"
        func encoded(_ urls: [String], _ titles: [String]) throws -> Data {
            try PropertyListSerialization.data(fromPropertyList: [urls, titles], format: .binary, options: 0)
        }
        func payload(_ urls: [String], _ titles: [String]) throws -> ClipboardPayload {
            let list = try encoded(urls, titles)
            return .init(items: [.init(representations: [
                .init(type: "public.url", data: Data(first.utf8)),
                .init(type: LinkTitles.webURLsWithTitles[0], data: list)
            ])])
        }

        // One native pasteboard item, with the first URL as a compatibility alternative.
        let data = try encoded([first, second], ["Alpha", secondTitle])
        let type = NSPasteboard.PasteboardType(LinkTitles.webURLsWithTitles[1])
        let item = NSPasteboardItem()
        board.clearContents()
        guard item.setData(data, forType: type), item.setString(first, forType: .URL),
              board.writeObjects([item]), let draft = MacClipboard.draft(from: board, maximumBytes: 65_536) else {
            throw Failure(message: "Capture a synthetic WebKit bookmark group")
        }
        let text = ["Alpha", first, secondTitle, second].joined(separator: "\n")
        let plain = BatchPaste.preferringPlainText(draft.payload)
        try expect(plain.items.first?.representations.first?.type == NSPasteboard.PasteboardType.string.rawValue
                   && ClipPresentation.plainText(plain) == text, "Plain text keeps every WebKit bookmark")
        try expect(draft.kind == .link && draft.title == "Alpha" && draft.text == text,
                   "Index every title and address without duplicating the primary URL")
        let rule = ClipboardExclusionRule(field: .text, operation: .isExactly, pattern: second)
        try expect(ClipboardExclusionMatcher([rule]).firstMatchingRule(draft)?.id == rule.id,
                   "An exact exclusion must see the second URL")
        let id = try store.record(draft)
        let list = try store.createList(name: "Second title", rule: .init(matchMode: .all, conditions: [.containsText("Beta")]))
        let matches = try store.entries(search: "second-needle", listID: list)
        guard let entry = matches.first, entry.id == id, let source = try store.payload(for: id) else {
            throw Failure(message: "Search the second URL within a collection matching its title")
        }
        try expect(source == draft.payload && source.items[0].representations.contains {
            $0.type == type.rawValue && $0.data == data
        }, "Search indexing must not change the native bookmark data")
        board.clearContents()
        let only = NSPasteboardItem()
        guard only.setData(data, forType: type), board.writeObjects([only]),
              let webKitOnly = MacClipboard.draft(from: board, maximumBytes: 65_536) else {
            throw Failure(message: "Missing group without a public.url fallback")
        }
        let onlyID = try store.record(webKitOnly)
        let web = try store.entries(search: "second-needle", pasteNowUniformType: "public.url")
        try expect(onlyID != id && Set(web.map(\.id)) == Set([onlyID, id]),
                   "Both variants must appear in the Links filter")
        let content = ClipPreviewLoader.Content(entry: entry, payload: source)
        try expect(content.combinedText == text && content.payload.items.isEmpty
                   && ClipPresentation.openDestination(for: .link, in: source) == nil,
                   "Preview all bookmarks as text without opening a website")
        let noTitles = try payload([first, second], ["", ""])
        try expect(LinkTitles.lookupURL(for: .init(kind: .link, title: first, payload: noTitles)) == nil,
                   "A group must never start a background title lookup")
        let escaped = String(repeating: "x", count: 128) + #" \[Beta\]"#
        try expect(LinkTitles.markdown(for: source, title: "Group") == "[Alpha](\(first))\n[\(escaped)](\(second))",
                   "Use the correct escaped title for each Markdown link")
        let share = try PreviewShareItem.prepare(entry: entry, payload: source, keeping: [], stagingRoot: root)
        try expect(share.urls.map(\.absoluteString) == [first, second] && share.stagingDirectory == nil,
                   "Share the entire set of web URLs in order")
        let alternative = ClipboardRepresentation(type: NSPasteboard.PasteboardType.html.rawValue, data: Data("<b>First only</b>".utf8))
        let withHTML = ClipboardPayload(items: [.init(representations: source.items[0].representations + [alternative])])
        let editor = EditableClipText(payload: withHTML, maximumBytes: 65_536, allowsHTMLFormatting: true)
        let editable = try editor.initialText(for: withHTML, kind: .link)
        try expect(editor.formattedText == nil && editor.requiresConversion && editable == text,
                   "Do not open a single-link HTML fallback as the whole document")
        let batch = BatchPaste.concatenateText([withHTML, source])
        try expect(batch.flatMap(ClipPresentation.plainText) == text + "\n" + text,
                   "Joining records must include every bookmark even with rich alternatives")
        let history = HistoryWindow()
        guard let window = history.window else { throw Failure(message: "Missing link picker") }
        window.alphaValue = 0
        window.ignoresMouseEvents = true
        defer { history.dismiss() }
        let otherID = try store.record(.init(kind: .text, title: "Other", text: "Other", payload: .init(items: [
            .init(representations: [.init(type: "public.utf8-plain-text", data: Data("Other".utf8))])
        ])))
        guard let other = try store.entry(for: otherID), let group = LinkTitles.webKitGroup(in: source) else {
            throw Failure(message: "Missing selection fixtures")
        }
        history.onFilter = { _, _, _, _ in [entry, other] }
        history.present(anchor: .centered, lists: [], startIn: .all)
        window.contentView?.layoutSubtreeIfNeeded()
        let repeated = LinkTitles.LinkGroup(links: [(first, "Same"), (second, "Same")])
        guard let menu = HistoryDestinationMenu(group: repeated), let context = history.pasteContext else {
            throw Failure(message: "Missing grouped links menu")
        }
        var blocksPaste = false
        let selected = history.chooseDestination(in: menu, for: entry, context: context) { picker, _, _ in
            blocksPaste = history.pasteContext == nil
            picker.performActionForItem(at: 1)
        }
        try expect(blocksPaste && selected?.absoluteString == second && menu.items.map(\.toolTip) == [first, second],
                   "Disambiguate repeated titles by URL and block queued paste during link tracking")
        let cancelled = history.chooseDestination(in: HistoryDestinationMenu(group: group)!, for: entry, context: history.pasteContext!) { _, _, _ in }
        try expect(cancelled == nil && history.pasteContext != nil, "Closing the menu cannot open a URL")
        let stale = history.chooseDestination(in: HistoryDestinationMenu(group: group)!, for: entry, context: history.pasteContext!) { picker, _, _ in
            history.selectContextTarget(at: 1)
            picker.performActionForItem(at: 0)
        }
        try expect(stale == nil, "Discard the choice when the clip changes during menu tracking")
        try expect(history.selectContextTarget(at: 0), "Select the grouped record again")
        let closed = history.chooseDestination(in: HistoryDestinationMenu(group: group)!, for: entry, context: history.pasteContext!) { picker, _, _ in
            history.dismiss()
            picker.performActionForItem(at: 1)
        }
        try expect(closed == nil, "Dismissing history cancels the active link picker")
        print("PASS grouped URL choice, duplicate titles, editing, cancellation and window dismissal")
        let single = try payload([first], ["Alpha"])
        try expect(LinkTitles.webKitGroup(in: single) == nil && LinkTitles.nativeTitle(in: single, for: first) == "Alpha"
                   && LinkTitles.markdown(for: single, title: "Renamed") == "[Renamed](\(first))",
                   "A single URL keeps its original behavior and editable title")
        let named = ClipboardItem(representations: [
            .init(type: "public.url", data: Data(second.utf8)),
            .init(type: LinkTitles.urlName, data: Data(secondTitle.utf8))
        ])
        let unnamed = ClipboardItem(representations: [.init(type: "public.url", data: Data(first.utf8))])
        let plainLink = ClipboardItem(representations: [.init(type: "public.utf8-plain-text", data: Data(second.utf8))])
        let mixed = ClipboardPayload(items: [named, source.items[0], unnamed, single.items[0], plainLink])
        let expected = [
            "[\(escaped)](\(second))", "[Alpha](\(first))", "[\(escaped)](\(second))",
            "[\(first)](\(first))", "[Alpha](\(first))", "[\(second)](\(second))"
        ].joined(separator: "\n")
        let budget = expected.utf8.count
        try expect(LinkTitles.markdown(for: mixed, title: "Collection", maximumBytes: budget) == expected &&
                   LinkTitles.markdown(for: mixed, title: "Collection", maximumBytes: budget - 1) == nil,
                   "The output budget includes every Markdown label, escaped character and newline")
        try expect(LinkTitles.markdown(for: mixed, title: "Collection") == expected,
                   "Preserve item order, individual titles and repeated URLs while expanding each group only once")
        let invalidItem = ClipboardItem(representations: [.init(type: "public.url", data: Data("file:///tmp/fixture".utf8))])
        for other in [invalidItem, ClipboardItem(representations: [])] {
            let partial = ClipboardPayload(items: [named, other, unnamed])
            try expect(LinkTitles.markdown(for: partial, title: "Collection") == nil,
                       "Reject the full collection when a native item is missing a valid web link")
        }
        let invalid = try [
            payload([first, second], ["Missing one"]),
            payload([first, "file:///tmp/fixture"], ["Alpha", "Local"]),
            payload(Array(repeating: first, count: 129), Array(repeating: "Alpha", count: 129))
        ]
        for group in invalid {
            try expect(LinkTitles.webKitGroup(in: group).flatMap(HistoryDestinationMenu.init(group:)) == nil,
                       "Do not offer a partial or non-web group")
            try expect(LinkTitles.markdown(for: group, title: "Group") == nil,
                       "Malformed, non-web and oversized groups cannot export partial Markdown")
            let collection = ClipboardPayload(items: [named, group.items[0], unnamed])
            try expect(LinkTitles.markdown(for: collection, title: "Collection") == nil,
                       "A damaged nested group cannot fall back to its compatibility URL")
            do {
                let partial = try PreviewShareItem.prepare(entry: entry, payload: group, keeping: [], stagingRoot: root)
                partial.discardStagedFile()
                throw Failure(message: "Do not share the compatibility URL instead of the full group")
            } catch PreviewShareError.incomplete {}
        }
        try checkNativeLinkGroups(store: store, stage: root, web: source)
        print("PASS WebKit group capture, complete search, exact exclusion, safe preview, Markdown and sharing")
    }

    private static func checkNativeLinkGroups(store: HistoryStore, stage: URL, web: ClipboardPayload) throws {
        let first = "https://example.invalid/notes"
        let last = "https://example.invalid/team-result"
        let other = "https://example.invalid/notes/result"
        func item(_ url: String, _ title: String?, _ description: String?, icon: Bool = false) -> ClipboardItem {
            var formats = [ClipboardRepresentation(type: "public.url", data: Data(url.utf8))]
            if let title { formats.append(.init(type: LinkTitles.urlName, data: Data(title.utf8))) }
            if let description { formats.append(.init(type: "public.utf8-plain-text", data: Data(description.utf8))) }
            if icon {
                formats.append(.init(type: "public.png", data: Data(repeating: 7, count: 1_100_000)))
                formats.append(.init(type: "net.antelle.keeweb", data: Data()))
            }
            return ClipboardItem(representations: formats)
        }
        let bare = ClipboardPayload(items: [item(first, nil, nil)])
        let bareText = BatchPaste.preferringPlainText(bare, kind: .link)
        try expect(bareText.items.first?.representations == [
            ClipboardRepresentation(type: "public.utf8-plain-text", data: Data(first.utf8))
        ], "An explicit plain copy of a native address must emit text even without HTML")
        let utf16 = ClipboardItem(representations: [
            .init(type: "public.utf16-plain-text", data: last.data(using: .utf16)!)
        ])
        let utf16Links = ClipboardPayload(items: bare.items + [utf16])
        try expect(LinkTitles.linkGroup(in: utf16Links)?.text == first + "\n" + last,
                   "A UTF-16 plain-text fallback is an address, not an image or an omitted link")
        let named = item(first, "Notes", "Notes")
        let found = item(last, "Café４２", "Team board", icon: true)
        let payload = ClipboardPayload(items: [named, item(other, nil, "Result"), found])
        let text = "Notes\n\(first)\nResult\n\(other)\nCafé４２\nTeam board\n\(last)"
        let draft = ClipDraft(kind: .link, title: "Collection", text: first, payload: payload)
        let id = try store.record(draft)
        guard let entry = try store.entry(for: id), let group = LinkTitles.linkGroup(in: payload),
              let selected = try ClipReference.readLinkForPreview(entry, in: store) else {
            throw Failure(message: "Missing native link group")
        }
        let content = ClipPreviewLoader.Content(entry: entry, payload: selected, query: "cafe42 team-result")
        let hit = try store.entries(search: "cafe42 team-result", pasteNowUniformType: "public.url")
        try expect(hit.contains(where: { $0.id == id }) && entry.text == text,
                   "Index each address, label and compatibility description")
        try expect(content.combinedText == text && content.payload.items.isEmpty && content.image == nil &&
                   ClipPresentation.linkText(payload) == text && LinkTitles.lookupURL(for: draft) == nil &&
                   ClipPresentation.openDestination(for: .link, in: payload) == nil,
                   "Do not implicitly open a page for a multi-item link clip")
        let initial = group.preferredIndex(for: "result cafe42")
        let menu = HistoryDestinationMenu(group: group, preferredIndex: initial)
        try expect(initial == 2 && menu?.preferredItem?.tag == 2 &&
                   menu?.items.map(\.toolTip) == [first, other, last] &&
                   group.preferredIndex(for: "notes") == 0 && group.preferredIndex(for: "board") == 2 &&
                   group.preferredIndex(for: "absent") == nil && group.preferredIndex(for: "") == nil,
                   "Prefer the most matching terms, folding width, case and accents and breaking ties in clipboard order")
        let share = try PreviewShareItem.prepare(entry: entry, payload: payload, keeping: [], stagingRoot: stage)
        let editable = try EditableClipText.completeText(for: payload, kind: .link)
        let plain = BatchPaste.preferringPlainText(payload, kind: .link)
        try expect(share.urls.map(\.absoluteString) == [first, other, last] && share.sharingItems as? [String] == [text] &&
                   share.stagingDirectory == nil && editable == text && ClipPresentation.plainText(plain) == text &&
                   ClipReference.isConcealed(plain), "Share and convert a complete group without staging its icons")
        let list = try BatchPaste.textList(for: [id], in: store, limit: .max, style: .dash, cancellation: .init())
        let expected = text.split(separator: "\n").map { "- " + $0 + "\n" }.joined()
        try expect(list?.payload.flatMap(ClipPresentation.plainText) == expected, "List formatting includes every name and URL")
        let mixed = ClipboardPayload(items: [named] + web.items + [found, named])
        let addresses = LinkTitles.linkGroup(in: mixed)?.destinations?.map { $0.url.absoluteString }
        try expect(addresses == [first, "https://example.org/first", "https://example.org/second-needle", last, first],
                   "Keep repeats and flatten a WebKit item once between native URL items")
        let invalid = ClipboardPayload(items: [named, item("file:///tmp/secret", "File", nil)])
        try expect(LinkTitles.linkGroup(in: invalid)?.links == nil && ClipPresentation.linkText(invalid) == nil &&
                   ClipPresentation.openDestination(for: .link, in: invalid) == nil,
                   "A local file in a web group cannot expose the first destination")
        do {
            _ = try PreviewShareItem.prepare(entry: entry, payload: invalid, keeping: [], stagingRoot: stage)
            throw Failure(message: "Invalid link groups cannot share a partial list")
        } catch PreviewShareError.incomplete {}
        let original = try store.payload(for: id)
        try expect(original == payload, "Link conversions cannot rewrite the stored formats")
        print("PASS native and mixed link groups, matching menu row, complete preview, plain text, editing and sharing")
    }
}
