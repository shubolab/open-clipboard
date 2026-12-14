import AppKit
@testable import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    private static func checkListFormatting() throws {
        func plain(_ text: String) -> ClipboardPayload {
            AppDelegate.textDraft(text).payload
        }
        let marked = plain("1. 版本 1. 发布\r\n- 设计 - 开发\r\n* 2 * 3\r\n\r\n5. 完成\r\n")
        let expected = "版本 1. 发布\n设计 - 开发\n2 * 3\n\n完成\n"
        try expect(BatchPaste.textListStyles(for: marked) == [.withoutBullet] &&
                   BatchPaste.textListPayload(marked, style: .withoutBullet) == plain(expected),
                   "Strip just one leading marker, keep matching text in the body and count CRLF once")
        let lines = plain("first\r\n \r\nthird\rfourth\u{2028}fifth")
        try expect(BatchPaste.textListPayload(lines, style: .numbered) ==
                   plain("1. first\n3. third\n4. fourth\n5. fifth\n"),
                   "Numbering follows source line numbers, including empty lines and Unicode line breaks")
        let numbered = plain("first\r\n2. second")
        try expect(BatchPaste.textListStyles(for: numbered) == [.withoutBullet],
                   "The menu recognizes the second line's marker after CRLF")
        let text = plain("猫\n🌱")
        let exact = "* 猫\n* 🌱\n"
        try expect(BatchPaste.textListPayload(text, style: .star, maximumBytes: exact.utf8.count) == plain(exact) &&
                   BatchPaste.textListPayload(text, style: .star, maximumBytes: exact.utf8.count - 1) == nil,
                   "Markers, UTF-8 characters and final newline all count toward the output limit")
        let token = HistorySearchCancellation()
        token.cancel()
        try expect(BatchPaste.textListPayload(text, style: .star, cancellation: token) == nil &&
                   BatchPaste.textListStyles(for: text, cancellation: token).isEmpty,
                   "Cancelled menu and formatting requests never return partial output")
        let hidden = ClipboardItem(representations: [
            .init(type: NSPasteboard.PasteboardType.string.rawValue, data: Data("secret".utf8)),
            .init(type: MacClipboard.concealedType.rawValue, data: Data())
        ])
        let group = ClipboardPayload(items: plain("visible").items + [hidden])
        let converted = BatchPaste.textListPayload(group, style: .dash)
        try expect(converted?.items.count == 1 && converted?.items.first?.representations ==
                   [.init(type: NSPasteboard.PasteboardType.string.rawValue, data: Data("- visible\n- secret\n".utf8)),
                    .init(type: MacClipboard.concealedType.rawValue, data: Data())],
                   "Conceal the entire formatted clip if one of its items is marked private")
        print("PASS list marker removal, mixed line endings, source numbering, byte budget and concealment")
    }

    private static func checkPlainTextLoading(in store: HistoryStore) async throws {
        let loader = PasteSelectionLoader()
        let limit = 2 * 1024 * 1024
        func load(_ entries: [ClipSummary], plain ids: Set<Int64>, budget: Int) async throws -> [ClipboardPayload] {
            var result: PasteSelectionLoader.Output?
            loader.load(entries, from: store, limit: budget, plainTextIDs: ids) { result = $0 }
            for _ in 0..<500 {
                if !loader.isPending { break }
                try await Task.sleep(for: .milliseconds(10))
            }
            guard let loaded = try result?.get(), loaded.count == entries.count else {
                throw Failure(message: "Missing or incomplete plain text selection")
            }
            return loaded
        }

        let text = ClipboardRepresentation(type: NSPasteboard.PasteboardType.string.rawValue, data: Data("正文".utf8))
        let marker = ClipboardRepresentation(type: MacClipboard.concealedType.rawValue, data: Data([3, 7]))
        let html = ClipboardRepresentation(type: NSPasteboard.PasteboardType.html.rawValue, data: Data("<b>HTML</b>".utf8))
        let image = ClipboardRepresentation(type: NSPasteboard.PasteboardType.tiff.rawValue, data: Data(repeating: 8, count: 600_000))
        let rich = ClipboardItem(representations: [image, html, marker, text])
        var reads: [Int] = []
        let direct = BatchPaste.plainTextItem(types: rich.representations.map(\.type)) { index in
            reads.append(index)
            return rich.representations[index].data
        }
        try expect(reads == [3, 2] && direct?.representations == [text, marker],
                   "The preferred plain representation and private marker suffice without reading TIFF or HTML")
        let empty = ClipboardRepresentation(type: text.type, data: Data())
        let emptyRich = ClipboardPayload(items: [.init(representations: [empty, html, image])])
        try expect(BatchPaste.preferringPlainText(emptyRich) == emptyRich, "An empty preferred string preserves the original")
        let bookmarks = try PropertyListSerialization.data(fromPropertyList: [
            ["https://example.org/a", "https://example.org/b"], ["A", "B"]
        ], format: .binary, options: 0)
        let group = ClipboardRepresentation(type: LinkTitles.webURLsWithTitles[0], data: bookmarks)
        let file = ClipboardRepresentation(type: NSPasteboard.PasteboardType.fileURL.rawValue, data: Data("file:///fixture".utf8))
        let opaque = ClipboardRepresentation(type: "public.data", data: Data([11, 12]))
        let originals = [
            ClipboardPayload(items: [rich]),
            ClipboardPayload(items: [rich, .init(representations: [text, html, group])]),
            ClipboardPayload(items: [.init(representations: [text, image]),
                                     .init(representations: [.init(type: html.type, data: Data()), opaque, marker])]),
            ClipboardPayload(items: [.init(representations: [file, text, html])]),
            ClipboardPayload(items: [.init(representations: [text, html])])
        ]
        let ids = try store.recordBatch(originals.map { ClipDraft(kind: .richText, title: "Plain fixture", payload: $0) })
        let entries = try ids.compactMap { try store.entry(for: $0) }
        try expect(entries.count == originals.count, "Load the plain text fixtures")
        var cancelledCalls = 0
        loader.load([entries[0]], from: store, limit: limit, plainTextIDs: [ids[0]]) { _ in cancelledCalls += 1 }
        try expect(loader.isPending, "Large plain text requests return control before preparing the selection")
        loader.cancel()
        let reduced = try await load([entries[0]], plain: [ids[0]], budget: limit)
        try expect(cancelledCalls == 0 && reduced == [.init(items: [.init(representations: [text, marker])])],
                   "Prepare only the preferred string and original privacy bytes without publishing cancelled work")
        let mixed = try await load(entries, plain: Set(ids.dropFirst()), budget: limit)
        try expect(mixed[0] == originals[0], "A mixed selection must retain every format of the unrequested clip")
        try expect(mixed[2] == originals[2] && mixed[3] == originals[3],
                   "Plain alternatives without rich data, unconvertible items and files retain every format")
        for index in 1..<originals.count {
            try expect(BatchPaste.preferringPlainText(mixed[index]) == BatchPaste.preferringPlainText(originals[index]),
                       "Preserve item order, bookmark groups and original formats on fallback at index \(index)")
        }
        let original = try await load([entries[0]], plain: [], budget: limit)
        try expect(original == [originals[0]], "A later original-format request still includes the image")
        let small = try await load([entries[4]], plain: [ids[4]], budget: limit)
        try expect(BatchPaste.preferringPlainText(small[0]) == BatchPaste.preferringPlainText(originals[4]),
                   "A small standalone request has the same plain text result as a mixed selection")
        let largeHTML = ClipboardRepresentation(type: html.type, data: image.data)
        try store.editText("small", id: ids[4], formatted: largeHTML)
        do {
            _ = try await load([entries[4]], plain: [ids[4]], budget: 550_000)
            throw Failure(message: "A tiny plain alternative must not bypass the live size budget after an edit")
        } catch HistoryStoreError.selectionTooLarge {}
        print("PASS selective plain text loading, private markers, mixed formats, fallback and live size limits")
    }

    private static func checkCompleteFilePaths() throws {
        let type = NSPasteboard.PasteboardType.fileURL.rawValue
        let url = ClipboardRepresentation(type: type, data: Data("file:///fixture/a%20b.txt".utf8))
        let badURL = ClipboardRepresentation(type: type, data: Data("https://example.invalid/".utf8))
        let file = ClipboardItem(representations: [url])
        func legacy(_ paths: [String]) throws -> ClipboardRepresentation {
            let data = try PropertyListSerialization.data(fromPropertyList: paths, format: .binary, options: 0)
            return ClipboardRepresentation(type: ClipPresentation.legacyFileType, data: data)
        }
        let paths = ["/fixture/二.txt", "/fixture/二.txt", "/fixture/third.pdf"]
        let list = try legacy(paths)
        let mixed = ClipboardPayload(items: [
            .init(representations: [url, list]), .init(representations: [badURL, list]), file
        ])
        let expected = ["/fixture/a b.txt"] + paths + ["/fixture/a b.txt"]
        try expect(ClipPresentation.completeFilePaths(mixed) == expected.joined(separator: "\n"),
                   "Keep repeated files and item order, using each legacy list only as a fallback")
        let output = expected.joined(separator: "\n")
        let bytes = output.utf8.count
        try expect(ClipPresentation.completeFilePaths(mixed, maximumBytes: bytes) == output
                   && ClipPresentation.completeFilePaths(mixed, maximumBytes: bytes - 1) == nil,
                   "Count the UTF-8 bytes of decoded paths and every separator across items")
        let chinese = ClipboardPayload(items: [.init(representations: [try legacy(["/文", "/件"])])])
        try expect(ClipPresentation.completeFilePaths(chinese, maximumBytes: 9) == "/文\n/件"
                   && ClipPresentation.completeFilePaths(chinese, maximumBytes: 8) == nil
                   && ClipPresentation.completeFilePaths(chinese, maximumBytes: 0) == nil,
                   "The newline between two legacy paths needs its own byte")
        let longPath = "/fixture/" + String(repeating: "长", count: 200) + ".txt"
        let repeated = try legacy(Array(repeating: longPath, count: 512))
        let expanded = ClipboardPayload(items: [.init(representations: [repeated])])
        try expect(ClipPresentation.completeFilePaths(expanded, maximumBytes: 2 * longPath.utf8.count + 1) == nil,
                   "Repeated references to a long plist string must each consume the output budget")
        let mixedTypes = try PropertyListSerialization.data(fromPropertyList: ["/ok", 7] as [Any],
                                                             format: .binary, options: 0)
        let invalid: [[ClipboardRepresentation]] = [
            [], [badURL], [url, badURL], [try legacy([])], [try legacy(["/ok", "relative"])],
            [try legacy(["/ok", ""])], [try legacy(["/ok", "/bad\0path"])],
            [.init(type: ClipPresentation.legacyFileType, data: mixedTypes)],
            [.init(type: ClipPresentation.legacyFileType, data: Data([1, 2, 3]))],
            [.init(type: NSPasteboard.PasteboardType.string.rawValue, data: Data("/fixture/text".utf8))]
        ]
        for formats in invalid {
            let partial = ClipboardPayload(items: [file, .init(representations: formats), file])
            try expect(ClipPresentation.completeFilePaths(partial) == nil,
                       "A broken file or legacy list must cancel the entire path conversion")
        }
        try expect(ClipPresentation.completeFilePaths(ClipboardPayload(items: [])) == nil,
                   "Empty selections have no path output")
    }

    private static func checkReferenceLoading(in store: HistoryStore) async throws {
        let image = ClipboardRepresentation(type: NSPasteboard.PasteboardType.tiff.rawValue,
                                            data: Data(repeating: 7, count: 1_100_000))
        let linkMarker = ClipboardRepresentation(type: "com.agilebits.onepassword", data: Data([8, 5]))
        let fileMarker = ClipboardRepresentation(type: "net.antelle.keeweb", data: Data([3, 2]))
        let urls = ["https://example.invalid/a", "https://example.invalid/b"]
        let first = ClipboardRepresentation(type: NSPasteboard.PasteboardType.URL.rawValue, data: Data(urls[0].utf8))
        let name = ClipboardRepresentation(type: LinkTitles.urlName, data: Data("First title".utf8))
        let oversizedName = ClipboardRepresentation(type: LinkTitles.urlName, data: image.data)
        let fallback = ClipboardRepresentation(type: NSPasteboard.PasteboardType.string.rawValue,
                                               data: Data("https://example.invalid/fallback".utf8))
        let bookmarks = ClipboardRepresentation(type: LinkTitles.webURLsWithTitles[1],
            data: try PropertyListSerialization.data(fromPropertyList: [urls, ["A", "B"]], format: .binary, options: 0))
        let path = ClipboardRepresentation(type: NSPasteboard.PasteboardType.fileURL.rawValue,
                                           data: Data("file:///fixture/first%20file.png".utf8))
        let paths = ["/fixture/二.txt", "/fixture/third.pdf"]
        let legacy = ClipboardRepresentation(type: ClipPresentation.legacyFileType,
            data: try PropertyListSerialization.data(fromPropertyList: paths, format: .binary, options: 0))
        let group = ClipboardItem(representations: [image, first, linkMarker, bookmarks, fallback, oversizedName])
        let file = ClipboardItem(representations: [fallback, fileMarker, image, path])
        let reducedGroup = ClipboardItem(representations: [first, linkMarker, bookmarks, fallback])
        let reducedFile = ClipboardItem(representations: [fileMarker, path])
        let projections = [(ClipReference.file, file, reducedFile), (ClipReference.link, group, reducedGroup)]
        for (reference, source, expected) in projections {
            let formats = source.representations
            let selected = try reference.item(types: formats.map(\.type), sizes: formats.map(\.data.count)) { index in
                guard formats[index].type != LinkTitles.urlName || formats[index].data.count <= 8192 else {
                    throw Failure(message: "An oversized title was read before checking its size")
                }
                guard formats[index].type != image.type else { throw Failure(message: "Requested an unrelated TIFF") }
                return formats[index].data
            }
            try expect(selected == expected, "Request only reference data and preserve marker bytes and format order")
        }
        let files = ClipboardPayload(items: [file, .init(representations: [legacy])])
        let links = ClipboardPayload(items: [group])
        let single = ClipboardPayload(items: [.init(representations: [fallback, image, first, name])])
        let expectedFiles = ClipboardPayload(items: [reducedFile, .init(representations: [legacy])])
        let expectedLinks = ClipboardPayload(items: [reducedGroup])
        let expectedSingle = ClipboardPayload(items: [.init(representations: [fallback, first, name])])
        let ids = try store.recordBatch([
            .init(kind: .file, title: "Files", payload: files),
            .init(kind: .link, title: "Group", payload: links),
            .init(kind: .link, title: "Single", payload: single)
        ])
        let entries = try ids.compactMap { try store.entry(for: $0) }
        try expect(entries.count == 3 && entries.allSatisfy { $0.byteCount > 1_048_576 },
                   "Each reference fixture exceeds the menu read limit")
        let menuFiles = try ClipReference.read(entries[0], in: store, forMenu: true)
        let menuGroups = try ClipReference.read(entries[1], in: store, forMenu: true)
        let openedLink = try ClipReference.read(entries[2], in: store)
        try expect(menuFiles == expectedFiles && menuGroups == expectedLinks && openedLink == expectedSingle,
                   "Menu and open actions can read paths and links without retrieving stored snapshots")

        func linkEntry(_ items: [ClipboardItem]) throws -> ClipSummary {
            let id = try store.record(.init(kind: .link, title: "Link projection", payload: .init(items: items)))
            guard let entry = try store.entry(for: id) else { throw Failure(message: "Missing projected link") }
            return entry
        }
        let caption = ClipboardRepresentation(type: fallback.type, data: Data(repeating: 65, count: 8_192))
        let longText = ClipboardRepresentation(type: fallback.type, data: Data(repeating: 66, count: 1_100_000))
        let html = ClipboardRepresentation(type: NSPasteboard.PasteboardType.html.rawValue, data: image.data)
        let firstItem = ClipboardItem(representations: [html, first, image, longText, name, linkMarker])
        let formats = firstItem.representations
        let reduced = try ClipReference.link.item(types: formats.map(\.type), sizes: formats.map(\.data.count)) { index in
            guard formats[index].data.count <= 8192 else { throw Failure(message: "Fetched an oversized link alternative") }
            return formats[index].data
        }
        try expect(reduced?.representations == [first, name, linkMarker],
                   "Markdown projection skips large string and HTML alternatives when a URL exists")
        let secondItem = ClipboardItem(representations: [caption, bookmarks, oversizedName, image])
        let onlyText = ClipboardItem(representations: [fallback])
        let multi = try linkEntry([firstItem, secondItem, onlyText])
        let projected = ClipboardPayload(items: [
            .init(representations: [first, name, linkMarker]),
            .init(representations: [caption, bookmarks]), onlyText
        ])
        let menu = try ClipReference.read(multi, in: store, forMenu: true)
        let opened = try ClipReference.read(multi, in: store)
        let preview = try ClipReference.readLinkForPreview(multi, in: store)
        try expect(menu == projected && opened == projected && preview == projected,
                   "Choose formats per item, retaining URL names, short captions, groups and text-only destinations")
        try store.rename(multi.id, title: "Renamed")
        let stale = try ClipReference.read(multi, in: store)
        try expect(stale == nil, "A stale link summary cannot fall back to an unversioned full payload")
        let long = try linkEntry([.init(representations: [image, longText])])
        let body = try ClipReference.readLinkForPreview(long, in: store)
        let menuBody = try ClipReference.read(long, in: store, forMenu: true)
        try expect(body?.items == [.init(representations: [longText])] && menuBody == nil,
                   "A long single text-only preview has a separate budget from link menus")
        let oversizedURL = ClipboardRepresentation(type: first.type, data: Data(repeating: 65, count: 8_193))
        let oversizedGroup = ClipboardRepresentation(type: bookmarks.type,
            data: Data(repeating: 65, count: LinkTitles.maximumWebKitBytes + 1))
        for broken in [[first, oversizedGroup], [oversizedURL, fallback], [linkMarker, image], [longText]] {
            let incomplete = try linkEntry([firstItem, .init(representations: broken)])
            let opened = try ClipReference.read(incomplete, in: store)
            let preview = try ClipReference.readLinkForPreview(incomplete, in: store)
            try expect(opened == nil && preview == nil, "A rejected item cannot collapse a group to its first URL")
        }
        // More than 32 representations use the bounded legacy decoder.
        let extras = (0..<32).map { ClipboardRepresentation(type: "test.extra.\($0)", data: Data()) }
        let legacyLink = try linkEntry([.init(representations: extras + [first, name])])
        let legacyBody = try ClipReference.readLinkForPreview(legacyLink, in: store)
        let legacyLarge = try linkEntry([.init(representations: extras + [image, first])])
        let legacyOversized = try ClipReference.read(legacyLarge, in: store)
        try expect(legacyBody?.items == [.init(representations: [first, name])] && legacyOversized == nil,
                   "Unsupported layouts still project small links without decoding large unknown blobs")
        print("PASS bounded link projections for menus, previews, large alternate formats and legacy records")

        let loader = PasteSelectionLoader()
        defer { loader.cancel() }
        func load(_ selection: [ClipSummary], as reference: ClipReference) async throws -> [ClipboardPayload] {
            var result: PasteSelectionLoader.Output?
            loader.load(selection, from: store, limit: 4 * 1024 * 1024, reference: reference) { result = $0 }
            try expect(loader.isPending, "Read large references off the main thread")
            for _ in 0..<500 {
                if !loader.isPending { break }
                try await Task.sleep(for: .milliseconds(10))
            }
            guard let values = try result?.get(), values.count == selection.count else {
                throw Failure(message: "Missing reference selection")
            }
            return values
        }
        let loadedFiles = try await load([entries[0]], as: .file)
        let filePaths = ["/fixture/first file.png"] + paths
        try expect(loadedFiles == [expectedFiles] && ClipPresentation.fileURLs(loadedFiles[0]).map(\.path) == filePaths
                   && ClipPresentation.completeFilePaths(loadedFiles[0]) == filePaths.joined(separator: "\n"),
                   "Preserve Finder URL and legacy path order without the TIFF")
        let loadedLinks = try await load([entries[2], entries[1]], as: .link)
        try expect(loadedLinks == [expectedSingle, expectedLinks]
                   && LinkTitles.markdown(for: loadedLinks[0], title: "Single") == "[Single](\(urls[0]))"
                   && LinkTitles.markdown(for: loadedLinks[1], title: "Group") == "[A](\(urls[0]))\n[B](\(urls[1]))",
                   "Keep reversed selection order, prefer the original URL and convert all grouped bookmarks")
        let combinedLinks = ClipboardPayload(items: loadedLinks.flatMap(\.items))
        try expect(ClipReference.isConcealed(loadedFiles[0]) && ClipReference.isConcealed(combinedLinks)
                   && !ClipReference.isConcealed(loadedLinks[0]) && ClipReference.isConcealed(loadedLinks[1]),
                   "Preserve imported privacy markers individually and across the whole selection")
        let board = NSPasteboard.withUniqueName()
        defer { board.releaseGlobally() }
        let writer = MacClipboard(pasteboard: board) { _, _, _ in }
        let standard = ClipboardRepresentation(type: MacClipboard.concealedType.rawValue, data: Data())
        for marker in [fileMarker, linkMarker, standard] {
            let small = ClipboardPayload(items: [.init(representations: [first]), .init(representations: [first, marker])])
            guard let text = LinkTitles.markdown(for: small, title: "Imported"),
                  writer.writeText(text, concealed: ClipReference.isConcealed(small)) else {
                throw Failure(message: "Write a small converted link selection to a private pasteboard")
            }
            try expect(board.types?.contains(MacClipboard.concealedType) == true,
                       "Normalize even a final imported marker to the standard concealed pasteboard type")
        }
        try expect(LinkTitles.markdown(for: combinedLinks, title: "Bookmarks")
                   == "[First title](\(urls[0]))\n[A](\(urls[0]))\n[B](\(urls[1]))",
                   "Keep per-item native titles alongside grouped bookmarks after projecting large links")
        // Small selections can still contain icons after the synchronous load.
        let originals = [(entries[2], single), (entries[1], links)]
        try expect(DocumentPasteSequence.mode(for: originals, targetBundleID: nil) == .images
                   && DocumentPasteSequence.mode(for: originals, targetBundleID: nil, markdown: true) == nil
                   && DocumentPasteSequence.mode(for: originals, targetBundleID: "com.microsoft.Word", markdown: true)
                       == .withSeparators, "Markdown uses text delivery even when every link also has an image")
        let unchanged = try store.payload(for: ids[1])
        try expect(unchanged == links, "Selecting link formats must not rewrite the original clip")
        print("PASS selective Finder and link reads, privacy markers, grouped Markdown and image delivery exclusion")
    }

    static func checkPasteLoading() async throws {
        try checkListFormatting()
        try checkCompleteFilePaths()
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        try await checkPlainTextLoading(in: store)
        try await checkReferenceLoading(in: store)
        let drafts = (0..<24).map { i -> ClipDraft in
            let text = "Private fixture \(i)"
            let rep = ClipboardRepresentation(type: "public.utf8-plain-text", data: Data(text.utf8))
            return ClipDraft(kind: .text, title: text, text: text,
                             payload: .init(items: [.init(representations: [rep])]))
        }
        let ids = try store.recordBatch(drafts)
        let entries = try ids.compactMap { try store.entry(for: $0) }
        let limit = 2 * 1024 * 1024
        let withImage = ClipboardItem(representations: [
            .init(type: NSPasteboard.PasteboardType.tiff.rawValue, data: Data(repeating: 7, count: 256 * 1024)),
            .init(type: NSPasteboard.PasteboardType.string.rawValue, data: Data("- Design - Build".utf8)),
            .init(type: MacClipboard.concealedType.rawValue, data: Data())
        ])
        let indexedID = try store.record(.init(kind: .text, title: "Indexed list", payload: .init(items: [withImage])))
        let selectedIDs = [entries[3].id, indexedID]
        let scan = try BatchPaste.textList(for: selectedIDs, in: store, limit: limit, cancellation: .init())
        let stripped = try BatchPaste.textList(for: selectedIDs, in: store, limit: limit,
                                               style: .withoutBullet, cancellation: .init())
        try expect(scan?.styles == [.withoutBullet] && stripped?.payload?.items.first?.representations == [
            .init(type: "public.utf8-plain-text", data: Data("Private fixture 3\nDesign - Build\n".utf8)),
            .init(type: MacClipboard.concealedType.rawValue, data: Data())
        ], "Read markers in later rows and preserve privacy across a mixed selection")
        do {
            _ = try BatchPaste.textList(for: selectedIDs, in: store, limit: 1024, cancellation: .init())
            throw Failure(message: "A small text alternative cannot bypass the paste budget")
        } catch HistoryStoreError.selectionTooLarge {}
        let other = try store.record(.init(kind: .other, title: "Unknown",
            payload: .init(items: [.init(representations: [.init(type: "dev.test.opaque", data: Data([7]))])])))
        do {
            _ = try BatchPaste.textList(for: [indexedID, other], in: store, limit: limit, cancellation: .init())
            throw Failure(message: "Even a marker in the first row cannot hide an unreadable item")
        } catch PasteSelectionLoader.PreparationError.textList {}
        try store.stageDeletion([indexedID, other])
        let removed = try BatchPaste.textList(for: selectedIDs, in: store, limit: limit,
                                              style: .dash, cancellation: .init())
        try expect(removed == nil, "A missing last row invalidates the whole list")
        try store.commitDeletion()
        print("PASS indexed list preparation keeps privacy, skips images and respects storage and size guards")
        let loader = PasteSelectionLoader()
        var result: PasteSelectionLoader.Output?
        loader.load([entries[0]], from: store, limit: limit) { result = $0 }
        let single = try result?.get()
        try expect(!loader.isPending && single == [drafts[0].payload], "Small copies are immediately available")
        var staleCalls = 0
        loader.load(entries, from: store, limit: limit) { _ in staleCalls += 1 }
        try expect(loader.isPending, "The batch must return control to the main actor before decoding")
        loader.cancel()
        try expect(!loader.isPending, "Closing the picker cancels preparation")
        loader.load(entries, from: store, limit: limit) { _ in staleCalls += 1 }
        result = nil
        loader.load([entries[3]], from: store, limit: limit) { result = $0 }
        let replacement = try result?.get()
        try expect(!loader.isPending && replacement == [drafts[3].payload],
                   "An immediate copy supersedes a slow selection before its completion runs")
        loader.load(entries, from: store, limit: limit) { _ in staleCalls += 1 }
        result = nil
        loader.load(entries.reversed(), from: store, limit: limit) { result = $0 }
        try expect(loader.isPending && result == nil, "A new selection replaces the pending request")
        func settle() async throws {
            for _ in 0..<500 {
                if !loader.isPending { return }
                try await Task.sleep(for: .milliseconds(10))
            }
            throw Failure(message: "Timed out loading the selection")
        }
        try await settle()
        let batch = try result?.get()
        try expect(batch == drafts.reversed().map(\.payload) && staleCalls == 0, "Deliver only the latest ordered selection")
        result = nil
        loader.load(entries.reversed(), from: store, limit: limit, listStyle: .numbered) { result = $0 }
        try expect(loader.isPending, "Multi-row conversion must leave the main thread")
        try await settle()
        let combined = try result?.get()
        let numbered = entries.indices.reversed().enumerated().map { "\($0.offset + 1). Private fixture \($0.element)\n" }.joined()
        try expect(combined == [AppDelegate.textDraft(numbered).payload], "Number continuously across database batches")
        print("PASS multi-row text lists preserve display order across batches and reject incomplete selections")
        let release = DispatchSemaphore(value: 0)
        let timedOut = DispatchSemaphore(value: 0)
        await withCheckedContinuation { ready in
            DispatchQueue.global(qos: .utility).async {
                store.synchronized {
                    ready.resume()
                    if release.wait(timeout: .now() + 3) == .timedOut { timedOut.signal() }
                }
            }
        }
        result = nil
        loader.load([entries[0]], from: store, limit: limit) { _ in staleCalls += 1 }
        loader.load([entries[1]], from: store, limit: limit) { result = $0 }
        release.signal()
        try expect(loader.isPending && result == nil && timedOut.wait(timeout: .now()) == .timedOut,
                   "A writer cannot stall a small, previously loaded clip or its replacement")
        try await settle()
        let latest = try result?.get()
        try expect(latest == [drafts[1].payload] && staleCalls == 0, "Only the final confirmation survives a busy writer")
        // An edit can outgrow a short-text summary without changing its ID.
        let grownText = String(repeating: "x", count: 600_000)
        try store.editText(grownText, id: entries[0].id)
        result = nil
        loader.load([entries[0]], from: store, limit: limit) { result = $0 }
        try expect(loader.isPending && result == nil, "Use a background read if the live clip outgrew its summary")
        try await settle()
        let grown = try result?.get()
        try expect(grown?.first?.items.first?.representations.first?.data == Data(grownText.utf8),
                   "The larger live clip remains available within the full paste budget")
        result = nil
        loader.load([entries[0]], from: store, limit: 540_000) { result = $0 }
        try await settle()
        guard case .failure(HistoryStoreError.selectionTooLarge) = result else {
            throw Failure(message: "Retrying a stale summary must still enforce the actual size limit")
        }
        print("PASS nonblocking small paste, supersession and stale summaries exceeding the immediate read budget")
        let data = Data(repeating: 42, count: 650_000)
        let big = ClipDraft(kind: .other, title: "Large fixture", payload: .init(items: [
            .init(representations: [.init(type: "public.data", data: data)])
        ]))
        guard let large = try store.entry(for: store.record(big)) else { throw Failure(message: "Missing large fixture") }
        result = nil
        loader.load([large], from: store, limit: limit) { result = $0 }
        try expect(loader.isPending && result == nil, "Large single clips are read off the main thread")
        try await settle()
        let loaded = try result?.get()
        try expect(loaded == [big.payload], "Large representations survive background loading")
        result = nil
        loader.load([large], from: store, limit: 256) { result = $0 }
        guard case .failure(HistoryStoreError.selectionTooLarge) = result else {
            throw Failure(message: "Reject oversized selections before starting work")
        }
        try store.stageDeletion([ids[2]])
        result = nil
        loader.load([entries[2]], from: store, limit: limit) { result = $0 }
        guard case .success(nil) = result, !loader.isPending else {
            throw Failure(message: "Missing clips are not busy database reads")
        }
        result = nil
        loader.load(entries, from: store, limit: limit) { result = $0 }
        try await settle()
        guard case .success(nil) = result else { throw Failure(message: "Do not paste part of a deleted selection") }

        let picker = HistoryWindow()
        guard let window = picker.window else { throw Failure(message: "Missing picker") }
        window.alphaValue = 0
        window.ignoresMouseEvents = true
        picker.onFilter = { _, _, _, _ in entries }
        picker.navigate(.all)
        window.orderBack(nil)
        defer { picker.dismiss() }
        let initial = picker.pasteContext
        try expect(initial != nil && picker.selectContextTarget(at: 4) && picker.pasteContext != initial,
                   "Changing the selected row invalidates a pending paste")
        picker.onInvalidatePaste = { loader.cancel(in: $0) }
        let selected = picker.pasteContext
        loader.load([entries[4]], from: store, limit: limit, in: picker, listStyle: .dash) { _ in staleCalls += 1 }
        try expect(loader.isPending, "Even small list conversions must leave the main actor")
        try expect(picker.selectContextTarget(at: 3) && picker.selectContextTarget(at: 4)
                   && picker.pasteContext?.ids == selected?.ids && picker.pasteContext != selected && !loader.isPending,
                   "Moving away and back cannot resurrect a pending paste")
        let board = NSPasteboard.withUniqueName()
        defer { board.releaseGlobally() }
        let writer = MacClipboard(pasteboard: board) { _, _, _ in }
        let owner = board.changeCount
        result = nil
        loader.load([entries[4]], from: store, limit: limit, in: picker, listStyle: .dash) { result = $0 }
        try expect(writer.writeText("newer copy"), "Set a new clipboard owner while formatting")
        try await settle()
        guard let prepared = try result?.get()?.first else { throw Failure(message: "Missing prepared list") }
        try expect(staleCalls == 0 && !writer.write(prepared, expectingChangeCount: owner)
                   && board.string(forType: .string) == "newer copy", "A pending list cannot overwrite a newer copy")
        try expect(writer.write(prepared, expectingChangeCount: board.changeCount)
                   && board.string(forType: .string) == "- Private fixture 4\n",
                   "The current owner can publish the prepared UTF-8 list directly")
        print("PASS asynchronous list preparation, picker cancellation and private clipboard ownership")
        let beforeRefresh = picker.pasteContext
        picker.onFilter = { _, _, _, _ in Array(entries.dropFirst()) }
        picker.refresh()
        try expect(picker.pasteContext == beforeRefresh, "A refresh that moves the same selected clip preserves intent")
        let beforeQueryChange = picker.pasteContext
        picker.navigate(.all, search: "other")
        picker.navigate(.all)
        _ = picker.selectContextTarget(at: 3)
        try expect(picker.pasteContext?.ids == beforeQueryChange?.ids && picker.pasteContext != beforeQueryChange,
                   "Restoring a previous query with the same selection does not confirm it again")
        picker.navigate(.pinned)
        try expect(picker.pasteContext != selected, "Changing groups invalidates a pending paste")
        picker.dismiss()
        try expect(picker.pasteContext == nil, "Closed panels cannot use pending paste data")
        print("PASS deferred paste loading, cancellation, selection, size limits and missing members")
    }
}
