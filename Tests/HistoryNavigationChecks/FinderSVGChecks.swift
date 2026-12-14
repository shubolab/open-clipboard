import AppKit
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkFinderSVG() async throws {
        let root = #"<svg xmlns="http://www.w3.org/2000/svg" width="120" height="60" viewBox="0 0 120 60">"#
        let rect = #"<rect width="60" height="60" fill="red"/>"#
        let source = root + rect + "</svg>"
        let data = Data(source.utf8)
        guard let preview = FinderImageSnapshot.svgPreview(data, maxPixelSize: 96),
              let pixels = preview.cgImage(forProposedRect: nil, context: nil, hints: nil) else {
            throw Failure(message: "Cannot render a self-contained SVG")
        }
        try expect(pixels.width == 96 && pixels.height == 48, "SVG snapshots preserve their aspect ratio")
        let bitmap = NSBitmapImageRep(cgImage: pixels)
        try expect((bitmap.colorAt(x: 20, y: 24)?.alphaComponent ?? 0) > 0.9 &&
                   (bitmap.colorAt(x: 80, y: 24)?.alphaComponent ?? 1) < 0.1,
                   "The saved bitmap preserves the shape and transparent background")

        let files = FileManager.default
        let file = files.temporaryDirectory.appendingPathComponent(UUID().uuidString).appendingPathExtension("svg")
        try data.write(to: file, options: .withoutOverwriting)
        defer { try? files.removeItem(at: file) }
        let reference = ClipboardRepresentation(type: "public.file-url", data: Data(file.absoluteString.utf8))
        let draft = ClipDraft(kind: .file, title: file.lastPathComponent, sourceBundleID: FinderImageSnapshot.finderBundleID,
                              payload: .init(items: [.init(representations: [reference])]))
        try expect(FinderImageSnapshot.hasImageThumbnail(for: draft), "Finder recognizes the same safe SVG")
        let saved = FinderImageSnapshot.retainingImages(in: [draft], maximumBytes: 1_048_576, allowsType: { _ in true })
        try files.removeItem(at: file)
        guard let payload = saved.first?.payload, let entry = FilePreviewGroup(payload: payload)?.entries.first,
              let restored = await ClipPreviewLoader.shared.fileThumbnail(for: entry) else {
            throw Failure(message: "A saved SVG snapshot remains available after its file is removed")
        }
        try expect(restored.size == NSSize(width: 1600, height: 800), "The file preview uses the bounded raster")

        let nested = String(repeating: "<g>", count: 65) + rect + String(repeating: "</g>", count: 65)
        let rejected = [
            "<script/>", "<use href='#node'/>", #"<image href="file:///invalid"/>"#,
            #"<g onload="bad()"/>"#, #"<rect style="filter: blur(9999px)"/>"#,
            #"<rect fill="url(https://example.invalid/a)"/>"#,
            #"<rect fill="u&#114;l(https://example.invalid/a)"/>"#,
            #"<linearGradient href="https://example.invalid/a"/>"#,
            #"<g xml:base="https://example.invalid/"/>"#, #"<g xmlns="urn:foreign"/>"#,
            nested, String(repeating: "<g/>", count: 4_096)
        ]
        for (index, element) in rejected.enumerated() {
            let bytes = Data((root + element + rect + "</svg>").utf8)
            try expect(FinderImageSnapshot.svgPreview(bytes, maxPixelSize: 64) == nil,
                       "Unsafe or excessive SVG must fail before drawing (case \(index))")
        }
        for invalid in ["<!DOCTYPE svg>" + source, "<?xml-stylesheet href='other.css'?>" + source,
                        String(repeating: " ", count: 512 * 1024) + source,
                        #"<svg xmlns="http://www.w3.org/2000/svg" width="9000" height="9000"/>"#] {
            try expect(FinderImageSnapshot.svgPreview(Data(invalid.utf8), maxPixelSize: 64) == nil,
                       "SVG source limits and document restrictions apply to saved images")
        }
        try expect(FinderImageSnapshot.svgPreview(data, maxPixelSize: 0) == nil, "Reject a zero-sized SVG target")
        print("PASS bounded Finder SVG snapshots, missing sources and unsafe document rejection")
    }
}
