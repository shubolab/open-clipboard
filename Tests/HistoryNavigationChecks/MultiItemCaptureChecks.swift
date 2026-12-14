import AppKit
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkMultiItemTextCapture() async throws {
        let board = NSPasteboard.withUniqueName()
        defer { board.releaseGlobally() }
        var captured: ClipDraft?
        let clipboard = MacClipboard(pasteboard: board) { draft, _, _ in captured = draft }
        let png = try bitmap(width: 3, height: 2).data
        let html = Data("<b>heading</b>".utf8)
        func item(_ text: String, image: Bool = false, rich: Bool = false) throws -> NSPasteboardItem {
            let result = NSPasteboardItem()
            try expect(result.setData(Data(text.utf8), forType: .string), "Provide exact UTF-8 bytes")
            if image { try expect(result.setData(png, forType: .png), "Add image alternative") }
            if rich { try expect(result.setData(html, forType: .html), "Add HTML alternative") }
            return result
        }
        func publish(_ items: [NSPasteboardItem]) throws {
            captured = nil
            board.clearContents()
            try expect(board.writeObjects(items), "Publish multiple items to a private pasteboard")
        }

        let first = "heading\n" + String(repeating: "x", count: 1_100_000)
        let last = "第二项 Needle42"
        try publish([item(first, image: true, rich: true), item(last)])
        guard clipboard.captureCurrent(), let draft = captured,
              draft.kind == .richText, draft.text == first + "\n" + last else {
            throw Failure(message: "An image alternative must not hide another item's text")
        }
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: folder) }
        let store = try HistoryStore(url: folder.appendingPathComponent("capture.sqlite"))
        let ids = try store.recordCaptured([draft])
        let search = "needle42"
        let matches = AppDelegate.query(.all, search: search, offset: 0, store: store)
        guard let id = ids.first, matches.map(\.id) == [id],
              let preview = try await ClipPreviewLoader.shared.load(id, in: store, query: search),
              let page = preview.textPage, page.hasPrevious, page.text.contains(last),
              preview.payload.items.isEmpty, preview.imageGroup == nil else {
            throw Failure(message: "Search and paged preview must reach the second captured item")
        }
        guard let payload = try store.payload(for: id), clipboard.write(payload),
              let restored = board.pasteboardItems, restored.count == 2 else {
            throw Failure(message: "Original-format paste lost an item")
        }
        try expect(restored[0].data(forType: .string) == Data(first.utf8)
                   && restored[0].data(forType: .png) == png && restored[0].data(forType: .html) == html
                   && restored[1].data(forType: .string) == Data(last.utf8),
                   "Preview must leave each original representation intact")

        try publish([item("one"), item("two", image: true)])
        try expect(clipboard.captureCurrent() && captured?.kind == .text, "The image alternative can be last")
        try publish([item(" \u{3000}", image: true), item("\t")])
        try expect(clipboard.captureCurrent() && captured?.kind == .image
                   && captured?.payload.items.first?.representations.contains { $0.data == png } == true,
                   "Ignoring blank text must not discard a picture with a whitespace-only text alternative")
        let tiff = try bitmap(width: 2, height: 4, tiff: true).data
        let secondPicture = try item("two")
        try expect(secondPicture.setData(tiff, forType: .tiff), "Add a distinct second picture")
        try publish([item("one", image: true), secondPicture])
        guard clipboard.captureCurrent(), let pictures = captured, pictures.kind == .image,
              let pictureID = try store.recordCaptured([pictures]).first,
              let picturePayload = try store.payload(for: pictureID), clipboard.write(picturePayload),
              let originals = board.pasteboardItems, originals.count == 2 else {
            throw Failure(message: "Keep groups of captioned images through storage and original-format paste")
        }
        try expect(originals[0].data(forType: .png) == png && originals[0].string(forType: .string) == "one"
                   && originals[1].data(forType: .tiff) == tiff && originals[1].string(forType: .string) == "two",
                   "Each original image format must stay paired with its caption")
        let normalLimit = clipboard.maximumBytes
        let lastPicture = try item("two")
        try expect(lastPicture.setData(tiff, forType: .tiff), "Supply a second image alongside its caption")
        try publish([item("one", image: true, rich: true), lastPicture])
        clipboard.maximumBytes = png.count + tiff.count
        try expect(clipboard.captureCurrent() && captured?.kind == .image
                   && captured?.payload.items.map { $0.representations.map(\.data) } == [[png], [tiff]],
                   "Keep an image from every item before spending bytes on captions")
        clipboard.maximumBytes -= 1
        try expect(!clipboard.captureCurrent(), "Do not capture a partial image group")

        let alternatives = try item("one", image: true)
        try expect(alternatives.setData(tiff, forType: .tiff), "Supply a fallback for the leading PNG")
        try publish([alternatives, item("two", image: true)])
        // Leave room for both captions and another PNG so the optional pass
        // cannot bypass the test simply by running out of bytes.
        let imageLimit = tiff.count + 2 * png.count + 6
        func readAlternatives(firstPNG: Data?) -> (ClipDraft?, Int) {
            var requests = 0
            let draft = MacClipboard.draft(from: board, maximumBytes: imageLimit) { source, type in
                guard type == .png, source.string(forType: .string) == "one" else {
                    return source.data(forType: type)
                }
                requests += 1
                return requests == 1 ? firstPNG : png
            }
            return (draft, requests)
        }
        let (fallback, requests) = readAlternatives(firstPNG: Data(repeating: 0, count: imageLimit + 1))
        try expect(requests == 1 && fallback?.kind == .image
                   && fallback?.payload.items.compactMap { $0.representations.first?.data } == [tiff, png],
                   "Do not fetch an oversized image twice or skip the next item's PNG")
        let (retried, attempts) = readAlternatives(firstPNG: nil)
        try expect(attempts == 2 && retried?.payload.byteCount == imageLimit
                   && retried?.payload.items.first?.representations.contains { $0.data == png } == true,
                   "A temporarily unavailable image can still arrive during the optional pass")

        let urls = ["https://example.invalid/a", "https://example.invalid/b", "https://example.invalid/c"]
        let bookmarks = try PropertyListSerialization.data(
            fromPropertyList: [Array(urls.prefix(2)), ["A", "B"]], format: .binary, options: 0)
        let bookmarkType = NSPasteboard.PasteboardType(LinkTitles.webURLsWithTitles[1])
        let group = try item("first bookmark", image: true)
        let link = try item("last bookmark", image: true)
        guard group.setData(bookmarks, forType: bookmarkType), group.setData(Data(urls[0].utf8), forType: .URL),
              link.setData(Data(urls[2].utf8), forType: .URL) else {
            throw Failure(message: "Create grouped and standalone URLs with icon alternatives")
        }
        try publish([group, link])
        clipboard.maximumBytes = normalLimit
        try expect(clipboard.captureCurrent() && captured?.kind == .link, "Browser icons do not hide link batches")
        guard let described = captured else { throw Failure(message: "Missing described bookmark batch") }
        try expect(described.text == "A\n\(urls[0])\nB\n\(urls[1])\nlast bookmark\n\(urls[2])",
                   "Index addresses hidden behind text alternatives without repeating the first URL")
        for value in [urls[1], urls[2], "B"] {
            let rule = ClipboardExclusionRule(field: .text, operation: .isExactly, pattern: value)
            try expect(ClipboardExclusionMatcher([rule]).firstMatchingRule(described)?.id == rule.id,
                       "An exact exclusion must see each bookmark and each native URL")
        }
        clipboard.maximumBytes = urls[0].utf8.count + bookmarks.count + urls[2].utf8.count
        guard clipboard.captureCurrent(), let links = captured, links.kind == .link else {
            throw Failure(message: "Reserve every URL and grouped bookmark before optional icons and text")
        }
        try expect(links.payload.byteCount == clipboard.maximumBytes &&
                   LinkTitles.markdown(for: links.payload, title: "Links")
                   == "[A](\(urls[0]))\n[B](\(urls[1]))\n[\(urls[2])](\(urls[2]))",
                   "Retain all original destinations, including the second bookmark in one item")
        clipboard.maximumBytes -= 1
        try expect(!clipboard.captureCurrent(), "Do not save only the first URL of a bookmark group")
        let iconOnlyGroup = try item("first bookmark", image: true)
        let lastNative = try item("last bookmark", image: true)
        guard iconOnlyGroup.setData(bookmarks, forType: bookmarkType),
              lastNative.setData(Data(urls[2].utf8), forType: .URL) else {
            throw Failure(message: "Missing mixed bookmark group")
        }
        try publish([iconOnlyGroup, lastNative])
        clipboard.maximumBytes = bookmarks.count + urls[2].utf8.count
        try expect(clipboard.captureCurrent() && captured?.kind == .link &&
                   captured?.text == "A\n\(urls[0])\nB\n\(urls[1])\n\(urls[2])" &&
                   captured?.payload.items.count == 2, "A list without a compatibility URL has priority over its icon")
        clipboard.maximumBytes -= 1
        try expect(!clipboard.captureCurrent(), "An oversized group cannot evict the final URL")
        clipboard.maximumBytes = normalLimit
        let longDescription = String(repeating: "n", count: 9_000) + " long-caption-tail"
        let describedURL = try item(longDescription)
        let anotherURL = try item("Second")
        guard describedURL.setData(Data(urls[0].utf8), forType: .URL),
              anotherURL.setData(Data(urls[2].utf8), forType: .URL) else {
            throw Failure(message: "Missing described link alternatives")
        }
        try publish([describedURL, anotherURL])
        try expect(clipboard.captureCurrent() && captured?.text?.contains("long-caption-tail") == true &&
                   captured?.text?.contains(urls[2]) == true, "The menu title limit must not cut off searchable descriptions")
        let picture = NSPasteboardItem()
        try expect(picture.setData(png, forType: .png), "Supply an item with no plain text")
        try publish([item("one"), picture])
        try expect(clipboard.captureCurrent() && captured?.kind == .image, "Do not hide an image-only item")
        let hidden = try item("two", image: true)
        try expect(hidden.setData(Data(), forType: MacClipboard.concealedType), "Mark only the last item sensitive")
        try publish([item("one"), hidden])
        try expect(!clipboard.captureCurrent(), "A later privacy marker blocks the entire text batch")
        clipboard.skipConcealed = false
        try expect(clipboard.captureCurrent() && captured?.payload.items.first?.representations.contains {
            $0.type == MacClipboard.concealedType.rawValue
        } == true, "Allowed batches keep the privacy marker for the next paste")
        clipboard.skipConcealed = true

        try publish([item("one", rich: true), item("two")])
        clipboard.maximumBytes = 6
        try expect(clipboard.captureCurrent() && captured?.text == "one\ntwo" && captured?.payload.byteCount == 6,
                   "Keep all text at the exact byte limit")
        clipboard.maximumBytes = 3 + html.count
        try expect(clipboard.captureCurrent() && captured?.text == "one\ntwo" && captured?.kind == .text,
                   "The first item's HTML cannot use bytes needed for the second item's text")
        clipboard.maximumBytes = 5
        try expect(!clipboard.captureCurrent(), "Skip the entire text copy if its final item cannot fit")
        try publish([item("too large"), item("two")])
        try expect(!clipboard.captureCurrent(), "Do not retain a suffix after an oversized item")
        clipboard.maximumBytes = 3
        try publish([item("one"), item("")])
        try expect(clipboard.captureCurrent() && captured?.text == "one\n" && captured?.payload.items.count == 2,
                   "A zero-byte final field still has a place in the batch")

        let excel = NSPasteboardItem()
        guard excel.setData(Data(repeating: 0x61, count: 100_001), forType: .html),
              excel.setString("one", forType: .string), excel.setData(png, forType: .png),
              excel.setString("com.microsoft.Excel", forType: .init("org.nspasteboard.source")) else {
            throw Failure(message: "Create Excel clipboard alternatives")
        }
        try publish([excel, item("two", image: true)])
        try expect(!clipboard.captureCurrent(), "Excel plain text must also fit as a whole")
        clipboard.maximumBytes = 6
        try expect(clipboard.captureCurrent() && captured?.kind == .text && captured?.text == "one\ntwo",
                   "Discarded Excel images and HTML cannot displace either text body")
        print("PASS multi-item capture, search, paged preview, native round trip and shared byte limit")
    }
}
