import AppKit
import Carbon
import ClipboardCore
import PDFKit
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func bitmap(width: Int, height: Int, tiff: Bool = false) throws -> ClipboardRepresentation {
        guard let canvas = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8,
                                     bytesPerRow: width * 4, space: CGColorSpaceCreateDeviceRGB(),
                                     bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue),
              let image = canvas.makeImage() else { throw Failure(message: "Missing group bitmap") }
        let rep = NSBitmapImageRep(cgImage: image)
        let data = tiff ? rep.tiffRepresentation(using: .none, factor: 1) : rep.representation(using: .png, properties: [:])
        guard let data else { throw Failure(message: "Missing encoded bitmap") }
        return .init(type: tiff ? "public.tiff" : "public.png", data: data)
    }

    private static func checkGroupCover(in store: HistoryStore, largeTIFF: ClipboardRepresentation,
                                        widePNG: ClipboardRepresentation) async throws {
        let decoder = HistoryThumbnailDecoder()
        let smallTIFF = try bitmap(width: 60, height: 120, tiff: true)
        let png = ClipboardItem(representations: [widePNG])
        for tiff in [smallTIFF, largeTIFF] {
            let portrait = ClipboardItem(representations: [tiff])
            let alternatives = ClipboardItem(representations: [tiff, widePNG])
            let cases = [([portrait, png], true), ([png, portrait], false), ([alternatives, portrait], false)]
            var ids = Set<Int64>()
            for (items, isPortrait) in cases {
                let id = try store.record(.init(kind: .image, title: "Cover", payload: .init(items: items)))
                let inline = try store.payload(for: id, maximumEncodedBytes: ClipPresentation.inlineImageLimit)
                try expect((inline != nil) == (tiff == smallTIFF), "Exercise both inline and streamed card decodes")
                try expect(ids.insert(id).inserted, "A different image order must use a distinct thumbnail cache key")
                guard let cover = await decoder.decode(id, in: store),
                      let group = try await ClipPreviewLoader.shared.load(id, in: store)?.imageGroup,
                      case .image(let page) = await ClipPreviewLoader.shared.page(in: group, at: 0) else {
                    throw Failure(message: "Missing image group cover or first preview page")
                }
                try expect((cover.size.height > cover.size.width) == isPortrait
                           && (page.size.height > page.size.width) == isPortrait
                           && max(cover.size.width, cover.size.height) <= 220,
                           "The card follows the first preview page and prefers PNG only within that item")
            }
        }
        print("PASS inline and streamed group thumbnails follow page order and per-item PNG preference")
    }

    static func checkImageGroups() async throws {
        let files = FileManager.default
        let directory = files.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? files.removeItem(at: directory) }
        let store = try HistoryStore(url: directory.appendingPathComponent("images.sqlite"))
        let folder = directory.appendingPathComponent("output")
        try files.createDirectory(at: folder, withIntermediateDirectories: false)
        let wide = try bitmap(width: 180, height: 90)
        let tall = try bitmap(width: 320, height: 512, tiff: true)
        try await checkGroupCover(in: store, largeTIFF: tall, widePNG: wide)
        let page = NSView(frame: NSRect(x: 0, y: 0, width: 200, height: 150))
        let pdf = page.dataWithPDF(inside: page.bounds)
        let payload = ClipboardPayload(items: [
            .init(representations: [tall, wide]),
            .init(representations: [tall]),
            .init(representations: [.init(type: "com.adobe.pdf", data: pdf)])
        ])
        let id = try store.record(.init(kind: .image, title: "Group", payload: payload))
        guard let loaded = try await ClipPreviewLoader.shared.load(id, in: store),
              let group = loaded.imageGroup, case .indexed = group else {
            throw Failure(message: "The preview should defer large groups by revision")
        }
        try expect(loaded.image == nil && loaded.payload.items.isEmpty && group.count == 3,
                   "The pinned preview doesn't hold all image data")
        weak var heldPart: ClipboardImagePart?
        let cached: NSImage = try autoreleasepool {
            guard let parts = try store.imageParts(for: id),
                  let image = ClipPresentation.imagePart(parts[0]),
                  let thumbnail = ClipPresentation.thumbnail(image, maxPixelSize: 220),
                  let firstPDFPage = ClipPresentation.thumbnail(parts[2][0], maxPixelSize: 220),
                  firstPDFPage.size == NSSize(width: 220, height: 165) else {
                throw Failure(message: "Cannot read a thumbnail directly from the selected data format")
            }
            heldPart = image
            return thumbnail
        }
        try expect(heldPart == nil && cached.size == NSSize(width: 180, height: 90),
                   "Cached thumbnails must not keep the source database snapshot alive")
        let single = try store.record(.init(kind: .image, title: "Two formats", payload: .init(items: [payload.items[0]])))
        let card = await HistoryThumbnailDecoder().decode(single, in: store)
        let singlePreview = try await ClipPreviewLoader.shared.load(single, in: store)
        try expect(card?.size == cached.size && singlePreview?.image?.size == cached.size && singlePreview?.payload.items.isEmpty == true,
                   "Use PNG without loading the large secondary TIFF on cards and single-image previews")
        print("PASS incremental thumbnails, PDF sizing and releasing the database snapshot before caching")
        let small = ClipPreviewLoader.Content(entry: loaded.entry, payload: .init(items: [
            .init(representations: [wide]), .init(representations: [wide])
        ]))
        guard let embedded = small.imageGroup, case .embedded = embedded else {
            throw Failure(message: "Missing fallback for unindexed images")
        }
        let fallback = try embedded.representation(at: 1)
        try expect(fallback?.data == wide.data && embedded.count == 2, "Unindexed groups keep their original order")

        let preview = ClipPreview(entry: loaded.entry)
        preview.update(small)
        var navigation = [Int]()
        preview.onNavigate = { navigation.append($0); return true }
        try expect(!preview.handleVimKey("j") && !preview.handleVimKey("l"), "Vim navigation is opt-in")
        preview.isVimNavigationEnabled = { true }
        try expect(preview.handleVimKey("j") && preview.handleVimKey("k") && preview.handleVimKey("l") &&
                   preview.handleVimKey("h") && navigation == [1, -1], "Only J and K navigate away from the clip")
        preview.isCurrentSelection = { _ in false }
        try expect(!preview.handleVimKey("l") && preview.handleVimKey("j") && navigation == [1, -1, 1],
                   "While switching clips only navigation between clips remains available")
        preview.close()
        try expect(!preview.handleVimKey("k"), "Closing the quick preview disconnects navigation")

        let view = ImageGroupPreview(frame: NSRect(x: 0, y: 0, width: 440, height: 320), group: group)
        defer { view.close() }
        @MainActor func key(_ code: Int, modifiers: NSEvent.ModifierFlags = []) -> NSEvent {
            NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: modifiers, timestamp: 0,
                             windowNumber: 0, context: nil, characters: "", charactersIgnoringModifiers: "",
                             isARepeat: false, keyCode: UInt16(code))!
        }
        @MainActor func children(_ root: NSView) -> [NSView] {
            root.subviews.flatMap { [$0] + children($0) }
        }
        @MainActor func waitFor(_ label: String, in root: NSView, _ match: ([NSView]) -> Bool) async throws {
            for _ in 0..<500 {
                if match(children(root)) { return }
                try await Task.sleep(nanoseconds: 10_000_000)
            }
            throw Failure(message: "Group preview did not display \(label)")
        }
        let right = key(kVK_RightArrow), left = key(kVK_LeftArrow)
        try await waitFor("PNG", in: view) { views in views.contains { ($0 as? NSImageView)?.image?.size == NSSize(width: 180, height: 90) } }
        try expect(!view.handleArrow(key(kVK_RightArrow, modifiers: .command)) && view.handleArrow(left)
                   && view.selectedIndex == 0, "Don't wrap at the beginning or steal modified arrows")
        try expect(view.handleVimKey("h") && view.selectedIndex == 0 &&
                   view.handleVimKey("l") && view.selectedIndex == 1 &&
                   !view.handleVimKey("j") && !view.handleVimKey("k") && view.selectedIndex == 1 &&
                   view.handleVimKey("h") && view.selectedIndex == 0,
                   "H and L step through images while J and K remain available for clip navigation")
        for _ in 0..<10 { _ = view.handleArrow(right); _ = view.handleArrow(left) }
        try expect(view.handleArrow(right) && view.selectedIndex == 1, "Select second image")
        try await waitFor("TIFF", in: view) { views in
            views.compactMap { ($0 as? NSImageView)?.image?.size } == [NSSize(width: 320, height: 512)]
        }
        try expect(view.handleArrow(right) && view.handleArrow(right) && view.selectedIndex == 2, "Stop at the last image")
        try await waitFor("PDF", in: view) { views in views.contains { ($0 as? PDFView)?.document?.pageCount == 1 } }

        let title = uiText("Clipboard Images")
        let sentinel = folder.appendingPathComponent(title)
        try Data("existing".utf8).write(to: sentinel)
        let exported = try ImageGroupExport.save(group, in: folder)
        let names = try files.contentsOfDirectory(atPath: exported.path).sorted()
        let saved = try names.map { try Data(contentsOf: exported.appendingPathComponent($0)) }
        let existing = try Data(contentsOf: sentinel)
        try expect(exported.lastPathComponent == title + " 2" && existing == Data("existing".utf8)
                   && names == ["001.png", "002.tiff", "003.pdf"] && saved == [wide.data, tall.data, pdf],
                   "Export one preferred original per item and never overwrite existing data")
        try store.delete(id)
        _ = view.handleArrow(left)
        try await waitFor("missing data", in: view) { views in
            views.contains { ($0 as? NSTextField)?.stringValue == uiText("Preview unavailable for this format.") }
        }
        for invalid in [group, .embedded([wide, nil])] {
            do {
                _ = try ImageGroupExport.save(invalid, in: folder)
                throw Failure(message: "Incomplete group export succeeded")
            } catch is ImageGroupExport.Unavailable {}
        }
        let remaining = try files.contentsOfDirectory(atPath: folder.path)
        try expect(remaining.count == 2, "Failed exports must leave no partial or staging folder")
        _ = view.handleArrow(right)
        view.close()
        await Task.yield()
        try expect(!children(view).contains { $0 is PDFView || $0 is NSImageView }, "Closed preview rejects late pages")
        print("PASS grouped image and PDF preview, rapid navigation, removal, original bytes and atomic export")

        func missing(_ name: String) -> ClipboardRepresentation {
            let path = directory.appendingPathComponent(name).absoluteString
            return .init(type: "public.file-url", data: Data(path.utf8))
        }
        let references = ClipboardPayload(items: [
            .init(representations: [missing("missing.png")]),
            .init(representations: [missing("moved.png"), wide])
        ])
        guard let originalGroup = FilePreviewGroup(payload: references) else { throw Failure(message: "Missing file paths") }
        let browser = FileClipPreview(frame: view.frame, files: originalGroup)
        guard let picker = browser.subviews.compactMap({ $0 as? NSPopUpButton }).first else {
            throw Failure(message: "Missing multi-file picker")
        }
        try await waitFor("missing file path", in: browser) { views in
            views.contains { ($0 as? NSTextView)?.string.contains("missing.png") == true }
        }
        try expect(browser.moveSelection(by: -1) && picker.indexOfSelectedItem == 0 &&
                   browser.moveSelection(by: 1) && browser.moveSelection(by: 1) &&
                   picker.indexOfSelectedItem == 1 && picker.toolTip?.hasSuffix("/moved.png") == true,
                   "Arrow navigation follows file order, updates the picker and stops at both ends")
        try await waitFor("keyboard snapshot", in: browser) { views in
            views.contains { ($0 as? NSImageView)?.image?.size == NSSize(width: 180, height: 90) }
        }
        try expect(browser.moveSelection(by: -1) && picker.indexOfSelectedItem == 0,
                   "The previous file can still be opened")
        @MainActor func select(_ index: Int) {
            picker.selectItem(at: index)
            picker.sendAction(picker.action, to: picker.target)
        }
        select(1)
        select(0)
        select(1)
        try await waitFor("the selected file's snapshot", in: browser) { views in
            views.contains { ($0 as? NSImageView)?.image?.size == NSSize(width: 180, height: 90) }
        }
        select(0)
        browser.close()
        try expect(!browser.moveSelection(by: 1), "A closed file group cannot start a new request")
        try await Task.sleep(nanoseconds: 20_000_000)
        try expect(!children(browser).contains { $0 is NSImageView || $0 is NSTextView },
                   "Pending file metadata cannot reopen closed content")
        print("PASS asynchronous file lookup, snapshot fallback and stale selection cancellation")
        let fileID = try store.record(.init(kind: .file, title: "File group", payload: references))
        guard let summary = try store.entry(for: fileID) else { throw Failure(message: "Missing file summary") }
        guard let content = try await ClipPreviewLoader.shared.load(fileID, in: store, query: "png MOVED"),
              let matched = content.files else { throw Failure(message: "Missing file search result") }
        try expect(matched.initialIndex == 1 && matched.entries[1].retainedImage == wide &&
                   matched.entries.map(\.url) == originalGroup.entries.map(\.url) &&
                   FilePreviewGroup(payload: references, query: "title-only")?.initialIndex == 0,
                   "Select the best match without reordering, falling back to the first file for a title match")
        let found = FileClipPreview(frame: view.frame, files: matched)
        try await waitFor("search-selected image snapshot", in: found) { views in
            views.contains { ($0 as? NSImageView)?.image?.size == NSSize(width: 180, height: 90) }
        }
        found.close()
        print("PASS search-selected file preview with retained Finder image and stable order")
        let filesPreview = ClipPreview(entry: summary)
        defer { filesPreview.close() }
        var steps = [Int]()
        filesPreview.onNavigate = { steps.append($0); return true }
        try expect(filesPreview.handleResultKey(key(kVK_DownArrow)) && filesPreview.handleResultKey(key(kVK_UpArrow)) &&
                   !filesPreview.handleResultKey(key(kVK_DownArrow, modifiers: .shift)) && steps == [1, -1],
                   "Vertical navigation works before the first payload arrives without taking Shift selection")
        filesPreview.update(entry: summary, payload: references)
        filesPreview.isVimNavigationEnabled = { true }
        try expect(filesPreview.handleResultKey(right) && filesPreview.handleVimKey("h") &&
                   !filesPreview.handleResultKey(key(kVK_RightArrow, modifiers: .shift)),
                   "A file group owns plain horizontal keys and Vim keys")
        filesPreview.update(entry: summary, payload: .init(items: [references.items[0]]))
        try expect(!filesPreview.handleResultKey(right) && !filesPreview.handleVimKey("h"),
                   "A single file leaves horizontal keys to the history panel")
        print("PASS quick preview navigation before display, grouped file keys and single-file fallback")
        try await checkFilePreviewPicker(in: directory)
    }
}
