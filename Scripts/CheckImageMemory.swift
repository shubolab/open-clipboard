import AppKit
import ClipboardCore
@testable import OpenClipboard

/// Each mode starts in a fresh process. Never sample the fixture encoder or
/// reuse its decoded images while measuring an actual card or quick preview.
@main @MainActor
struct CheckImageMemory {
    private static func peakMiB() -> Double {
        var info = task_vm_info_data_t()
        var count = mach_msg_type_number_t(MemoryLayout.size(ofValue: info) / MemoryLayout<integer_t>.stride)
        let status = withUnsafeMutablePointer(to: &info) {
            $0.withMemoryRebound(to: integer_t.self, capacity: Int(count)) {
                task_info(mach_task_self_, task_flavor_t(TASK_VM_INFO), $0, &count)
            }
        }
        precondition(status == KERN_SUCCESS)
        return Double(info.ledger_phys_footprint_peak) / 1_048_576
    }

    private static func seed(_ store: HistoryStore) throws {
        let bitmap = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: 3072, pixelsHigh: 2048,
                                      bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false,
                                      colorSpaceName: .deviceRGB, bytesPerRow: 12288, bitsPerPixel: 32)!
        bitmap.bitmapData!.initialize(repeating: 255, count: bitmap.bytesPerRow * bitmap.pixelsHigh)
        let tiff = ClipboardRepresentation(type: "public.tiff", data: bitmap.tiffRepresentation(using: .none, factor: 0)!)
        let png = ClipboardRepresentation(type: "public.png", data: bitmap.representation(using: .png, properties: [:])!)
        for (name, formats) in [("both", [tiff, png]), ("single", [tiff])] {
            let payload = ClipboardPayload(items: [.init(representations: formats)])
            try store.record(.init(kind: .image, title: name, payload: payload))
        }
        let group = ClipboardPayload(items: [.init(representations: [tiff]), .init(representations: [png])])
        try store.record(.init(kind: .image, title: "group", payload: group))
        let text = ClipboardRepresentation(type: "public.utf8-plain-text", data: Data("Caption".utf8))
        let alternate = ClipboardPayload(items: [.init(representations: [tiff, text])])
        try store.record(.init(kind: .text, title: "caption", text: "Caption", payload: alternate))
        let html = ClipboardRepresentation(type: "public.html", data: Data("<strong>Caption</strong>".utf8))
        let marker = ClipboardRepresentation(type: MacClipboard.concealedType.rawValue, data: Data([1]))
        let rich = ClipboardPayload(items: [.init(representations: [tiff, html, text, marker])])
        try store.record(.init(kind: .richText, title: "rich", text: "Caption", payload: rich))
        let links = ClipboardPayload(items: [
            .init(representations: [tiff, html, text,
                .init(type: "public.url", data: Data("https://example.invalid/first".utf8))]),
            .init(representations: [marker,
                .init(type: "public.url-name", data: Data("Café４２".utf8)),
                .init(type: "public.url", data: Data("https://example.invalid/second".utf8))])
        ])
        try store.record(.init(kind: .link, title: "links", text: LinkTitles.indexedGroupText(in: links), payload: links))
        let small = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: 160, pixelsHigh: 90,
                                     bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false,
                                     colorSpaceName: .deviceRGB, bytesPerRow: 640, bitsPerPixel: 32)!
        small.bitmapData!.initialize(repeating: 255, count: small.bytesPerRow * small.pixelsHigh)
        let saved = ClipboardRepresentation(type: "public.png", data: small.representation(using: .png, properties: [:])!)
        let files = ClipboardPayload(items: [
            .init(representations: [.init(type: "public.file-url", data: Data("file:///tmp/one/note.png".utf8)), tiff]),
            .init(representations: [.init(type: "public.file-url", data: Data("file:///tmp/preferred/note.png".utf8)), saved])
        ])
        try store.record(.init(kind: .file, title: "files", payload: files))
    }

    private static func seedLongText(_ store: HistoryStore) throws {
        let text = String(repeating: "0123456789abcde\n", count: 6 * 65_536 - 1) + "Café４２"
        let format = ClipboardRepresentation(type: "public.utf8-plain-text", data: Data(text.utf8))
        let payload = ClipboardPayload(items: [.init(representations: [format])])
        let id = try store.record(.init(kind: .text, title: "long", text: text, payload: payload))
        guard try store.entries(search: "cafe42", searchScope: .titleAndBody).first?.id == id else {
            throw CocoaError(.fileReadCorruptFile)
        }
        let head = "CAFE42\n"
        let alternate = ClipboardRepresentation(type: "public.tiff", data: Data(repeating: 0xcc, count: 24 * 1_048_576))
        let group = ClipboardPayload(items: [
            .init(representations: [alternate, .init(type: "public.utf8-plain-text", data: Data(head.utf8))]),
            .init(representations: [format])
        ])
        try store.record(.init(kind: .richText, title: "two items", text: head + "\n" + text, payload: group))
    }

    static func main() async throws {
        NSApplication.shared.setActivationPolicy(.prohibited)
        let arguments = CommandLine.arguments
        guard arguments.count == 3 else { throw CocoaError(.fileNoSuchFile) }
        let mode = arguments[1]
        let url = URL(fileURLWithPath: arguments[2], isDirectory: true).appendingPathComponent("images.sqlite")
        let store = try HistoryStore(url: url)
        if mode == "seed" {
            try seed(store)
            try seedLongText(store)
        } else if mode == "richcard" || mode == "richpreview" {
            let row = try store.entries().first { $0.title == "rich" }!
            precondition(row.byteCount > 24 * 1_048_576)
            let base = peakMiB()
            let source: ClipboardPayload?
            if mode == "richcard" {
                source = try RichCardSource.read(row, in: store)
            } else {
                source = try await ClipPreviewLoader.shared.load(row.id, in: store)?.payload
            }
            guard let source, source.items.count == 1,
                  source.items[0].representations.contains(where: { $0.type == "public.html" }),
                  !source.items[0].representations.contains(where: { $0.type == "public.tiff" }) else {
                throw CocoaError(.fileReadCorruptFile)
            }
            let styled = mode == "richcard" ? RichTextPreview.excerpt(source) : RichTextPreview.decode(source)
            guard styled?.string == "Caption" else { throw CocoaError(.fileReadCorruptFile) }
            let peak = peakMiB()
            print(String(format: "Image %@, %.2f MiB encoded, %.2f MiB peak, %.2f MiB added to peak",
                         mode, Double(row.byteCount) / 1_048_576, peak, peak - base))
        } else if mode == "links" {
            let row = try store.entries(search: "cafe42 second").first { $0.title == "links" }!
            precondition(row.byteCount > 24 * 1_048_576)
            let base = peakMiB()
            guard let loaded = try await ClipPreviewLoader.shared.load(row.id, in: store, query: "cafe42"),
                  loaded.combinedText == "Caption\nhttps://example.invalid/first\nCafé４２\nhttps://example.invalid/second",
                  loaded.payload.items.isEmpty, loaded.image == nil,
                  let source = try ClipReference.read(row, in: store, forMenu: true), source.byteCount < 256,
                  let group = LinkTitles.linkGroup(in: source), group.preferredIndex(for: "cafe42") == 1,
                  ClipReference.isConcealed(source) else { throw CocoaError(.fileReadCorruptFile) }
            let share = try PreviewShareItem.prepare(entry: row, payload: source, keeping: [])
            guard share.stagingDirectory == nil && share.urls.count == 2 else { throw CocoaError(.fileReadCorruptFile) }
            let peak = peakMiB()
            print(String(format: "Image links, %.2f MiB encoded, %.2f MiB peak, %.2f MiB added to peak",
                         Double(row.byteCount) / 1_048_576, peak, peak - base))
        } else if mode == "files" {
            let row = try store.entries().first { $0.title == "files" }!
            precondition(row.byteCount > 24 * 1_048_576)
            let base = peakMiB()
            guard let loaded = try await ClipPreviewLoader.shared.load(row.id, in: store, query: "preferred"),
                  loaded.payload.items.isEmpty, let files = loaded.files, files.entries.count == 2,
                  files.initialIndex == 1, !files.entries[0].hasSnapshot,
                  files.entries[1].retainedImage == nil, files.entries[1].hasSnapshot,
                  let menu = HistoryDestinationMenu(files: files, preferredIndex: nil),
                  menu.preferredItem?.tag == 1,
                  let image = await ClipPreviewLoader.shared.fileThumbnail(for: files.entries[1]),
                  image.size == NSSize(width: 160, height: 90) else { throw CocoaError(.fileReadCorruptFile) }
            let peak = peakMiB()
            guard peak - base < 16 else { throw CocoaError(.fileReadTooLarge) }
            print(String(format: "Image files, %.2f MiB encoded, %.2f MiB peak, %.2f MiB added to peak",
                         Double(row.byteCount) / 1_048_576, peak, peak - base))
        } else if mode == "exclusion" {
            let rows = try store.entries()
            let group = rows.first { $0.title == "two items" }!
            let image = rows.first { $0.title == "both" }!
            let caption = rows.first { $0.title == "caption" }!
            let base = peakMiB()
            guard try QuickExclusionCandidate.candidates(for: group, in: store)?.first?.value == "CAFE42",
                  try ClipboardExclusionRule.suggestion(.exactMatch, for: group, in: store) == nil,
                  try QuickExclusionCandidate.candidates(for: image, in: store)?.first?.kind == .images,
                  try ClipboardExclusionRule.suggestion(.exactMatch, for: image, in: store)?.pattern == "public.png",
                  try ClipboardExclusionRule.suggestion(.exactMatch, for: caption, in: store)?.pattern == "Caption"
            else { throw CocoaError(.fileReadCorruptFile) }
            let peak = peakMiB()
            guard peak - base < 12 else { throw CocoaError(.fileReadTooLarge) }
            print(String(format: "Image exclusion, %.2f MiB encoded, %.2f MiB peak, %.2f MiB added to peak",
                         Double(group.byteCount + image.byteCount + caption.byteCount) / 1_048_576, peak, peak - base))
        } else if mode == "textmatches" {
            let row = try store.entries().first { $0.title == "two items" }!
            let loader = ClipPreviewLoader.shared
            let base = peakMiB()
            guard let loaded = try await loader.load(row.id, in: store, query: "cafe42"),
                  var page = loaded.textPage, !page.hasPrevious, page.text.hasPrefix("CAFE42"),
                  loaded.combinedText == nil, loaded.payload.items.isEmpty else {
                throw CocoaError(.fileReadCorruptFile)
            }
            var active = NSRange(location: 0, length: 6)
            for backwards in [false, true] {
                let result = try await loader.loadMatch(for: row, in: store, query: "cafe42",
                                                        from: page, after: active, backwards: backwards)
                guard let result, let hit = result.hit, let range = Range(hit, in: result.page.text),
                      result.page.text[range] == (backwards ? "CAFE42" : "Café４２"),
                      result.page.hasPrevious != backwards, result.page.text.utf8.count <= 80 * 1_024 else {
                    throw CocoaError(.fileReadCorruptFile)
                }
                active = hit
                page = result.page
            }
            let peak = peakMiB()
            print(String(format: "Image textmatches, %.2f MiB encoded, %.2f MiB peak, %.2f MiB added to peak",
                         Double(row.byteCount) / 1_048_576, peak, peak - base))
        } else if mode == "textpage" {
            let row = try store.entries().first { $0.title == "long" }!
            precondition(row.byteCount > 6 * 1_048_576)
            let base = peakMiB()
            guard let loaded = try await ClipPreviewLoader.shared.load(row.id, in: store, query: "cafe42"),
                  let page = loaded.textPage, page.hasPrevious, page.text.utf8.count <= 80 * 1_024,
                  page.text.contains("Café４２"), loaded.payload.items.isEmpty else {
                throw CocoaError(.fileReadCorruptFile)
            }
            let peak = peakMiB()
            print(String(format: "Image textpage, %.2f MiB encoded, %.2f MiB peak, %.2f MiB added to peak",
                         Double(row.byteCount) / 1_048_576, peak, peak - base))
        } else if mode == "plain" || mode == "original" || mode == "full" {
            let row = try store.entries().first { $0.title == "rich" }!
            precondition(row.byteCount > 24 * 1_048_576)
            let loader = PasteSelectionLoader()
            defer { loader.cancel() }
            let base = peakMiB()
            let result: PasteSelectionLoader.Output = await withCheckedContinuation { continuation in
                if mode == "full" {
                    DispatchQueue.global(qos: .userInitiated).async {
                        continuation.resume(returning: Result {
                            try store.payloads(for: [row.id], maximumEncodedBytes: 32 * 1_048_576, cancellation: .init())
                        })
                    }
                    return
                }
                loader.load([row], from: store, limit: 32 * 1_048_576, plainTextIDs: mode == "plain" ? [row.id] : []) {
                    continuation.resume(returning: $0)
                }
            }
            let formats = try result.get()?.first?.items.first?.representations ?? []
            let peak = peakMiB()
            let expected = [ClipboardRepresentation(type: "public.utf8-plain-text", data: Data("Caption".utf8)),
                            ClipboardRepresentation(type: MacClipboard.concealedType.rawValue, data: Data([1]))]
            if mode != "plain" {
                guard formats.count == 4, formats[0].type == "public.tiff", formats[0].data.count >= 24 * 1_048_576,
                      formats[1].type == "public.html", Array(formats.suffix(2)) == expected else {
                    throw CocoaError(.fileReadCorruptFile)
                }
            } else if formats != expected {
                throw CocoaError(.fileReadCorruptFile)
            }
            print(String(format: "Image %@, %.2f MiB encoded, %.2f MiB peak, %.2f MiB added to peak",
                         mode, Double(row.byteCount) / 1_048_576, peak, peak - base))
        } else if mode == "text" {
            let row = try store.entries().first { $0.title == "caption" }!
            precondition(row.byteCount > 24 * 1_048_576)
            let base = peakMiB()
            let input = try TextEditInput(entry: row, in: store, maximumBytes: 32 * 1_048_576, cancellation: .init())
            let (body, source) = try input.editorContents()
            guard body == "Caption", source.formattedText == nil, case .indexed = input.target else {
                throw CocoaError(.fileReadCorruptFile)
            }
            let peak = peakMiB()
            print(String(format: "Image text, %.2f MiB encoded, %.2f MiB peak, %.2f MiB added to peak",
                         Double(row.byteCount) / 1_048_576, peak, peak - base))
        } else if mode == "list" {
            let row = try store.entries().first { $0.title == "caption" }!
            precondition(row.byteCount > 24 * 1_048_576)
            let base = peakMiB()
            let limit = 32 * 1_048_576
            guard let scan = try BatchPaste.textList(for: [row.id], in: store, limit: limit, cancellation: .init()),
                  scan.styles.contains(.numbered),
                  let list = try BatchPaste.textList(for: [row.id], in: store, limit: limit,
                                                     style: .numbered, cancellation: .init()),
                  list.payload?.items.first?.representations.first?.data == Data("1. Caption\n".utf8) else {
                throw CocoaError(.fileReadCorruptFile)
            }
            let peak = peakMiB()
            print(String(format: "Image list, %.2f MiB encoded, %.2f MiB peak, %.2f MiB added to peak",
                         Double(row.byteCount) / 1_048_576, peak, peak - base))
        } else if mode == "edit" {
            let row = try store.entries().first { $0.title == "group" }!
            precondition(row.byteCount > 24 * 1_048_576)
            let base = peakMiB()
            let source = try ImageEditSource(entry: row, in: store, displayed: nil)
            guard source.group?.count == 2 else { throw CocoaError(.fileReadCorruptFile) }
            let file = try autoreleasepool {
                let input = try source.prepare(index: 1, maximumBytes: 32 * 1_048_576)
                let count = try input.url.resourceValues(forKeys: [.fileSizeKey]).fileSize ?? 0
                guard input.url.pathExtension == "png", (1..<1_048_576).contains(count) else {
                    throw CocoaError(.fileReadCorruptFile)
                }
                return input.url
            }
            precondition(!FileManager.default.fileExists(atPath: file.path))
            let peak = peakMiB()
            print(String(format: "Image edit, %.2f MiB encoded, %.2f MiB peak, %.2f MiB added to peak",
                         Double(row.byteCount) / 1_048_576, peak, peak - base))
        } else if mode == "inspector" {
            let row = try store.entries().first { $0.title == "single" }!
            guard let source = try store.imageParts(for: row.id)?.first?.first,
                  source.type == "public.tiff" else { throw CocoaError(.fileReadCorruptFile) }
            // AppKit hands the viewer the complete selected representation.
            // Include these bytes in the peak and isolate the additional cost.
            let data = try source.data()
            let base = peakMiB()
            let preview = InspectorPreview(data: data, type: .tiff)
            guard preview.artwork?.image.width == 1600, preview.artwork?.image.height == 1067,
                  preview.raw.contains("0FF8"), preview.byteCount == data.count else {
                throw CocoaError(.fileReadCorruptFile)
            }
            let peak = peakMiB()
            guard peak - base < 20 else { throw CocoaError(.fileReadTooLarge) }
            print(String(format: "Image inspector, %.2f MiB input, %.2f MiB peak, %.2f MiB added to peak",
                         Double(data.count) / 1_048_576, peak, peak - base))
        } else {
            let name = mode == "group-preview" ? "group" : mode.hasPrefix("tiff") ? "single" : "both"
            let row = try store.entries().first { $0.title == name }!
            precondition(row.byteCount > 24 * 1024 * 1024)
            let base = peakMiB()
            let image: NSImage?
            switch mode {
            case "card", "tiff": image = await HistoryThumbnailDecoder().decode(row.id, in: store)
            case "preview", "tiff-preview": image = try await ClipPreviewLoader.shared.load(row.id, in: store)?.image
            case "group-preview":
                guard let group = try await ClipPreviewLoader.shared.load(row.id, in: store)?.imageGroup,
                      case .image(let page) = await ClipPreviewLoader.shared.page(in: group, at: 0)
                else { throw CocoaError(.fileReadCorruptFile) }
                image = page
            case "whole":
                let payload = try store.payload(for: row.id)!
                image = ClipPresentation.thumbnail(payload)
            default: fatalError("Unknown image check")
            }
            guard let image, image.size.width == (mode.hasSuffix("preview") ? 1600 : 220),
                  image.cgImage(forProposedRect: nil, context: nil, hints: nil) != nil else {
                throw CocoaError(.fileReadCorruptFile)
            }
            let peak = peakMiB()
            if mode == "tiff", peak - base >= 12 { throw CocoaError(.fileReadTooLarge) }
            if ["tiff-preview", "group-preview"].contains(mode), peak - base >= 20 {
                throw CocoaError(.fileReadTooLarge)
            }
            print(String(format: "Image %@, %.2f MiB encoded, %.2f MiB peak, %.2f MiB added to peak",
                         mode, Double(row.byteCount) / 1_048_576, peak, peak - base))
        }
        print("Completed image checks")
    }
}
