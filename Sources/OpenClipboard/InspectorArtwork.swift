import AppKit
import ImageIO
import UniformTypeIdentifiers

/// A snapshot of a single representation or PDF page. Keep no reference to
/// its originating pasteboard item, compressed document or other formats.
struct InspectorArtwork {
    static let maxSide = 1_600
    let image: CGImage
    let page: Int
    let pageCount: Int

    var isPDF: Bool { pageCount > 0 }

    static func render(_ data: Data, type: NSPasteboard.PasteboardType, page: Int) -> Self? {
        guard !Task.isCancelled, !data.isEmpty else { return nil }
        if type == .pdf { return renderPDF(data, page: page) }
        guard page == 1, let declared = UTType(type.rawValue), declared.conforms(to: .image) else { return nil }
        if type == .tiff, let image = try? TIFFCardThumbnail(data: data).cgImage(maxPixelSize: maxSide) {
            return Self(image: image, page: 1, pageCount: 0)
        }
        guard !Task.isCancelled, data.count <= 32 * 1_048_576 else { return nil }
        if declared == .svg {
            guard let rendered = FinderImageSnapshot.svgPreview(data, maxPixelSize: maxSide),
                  let image = rendered.cgImage(forProposedRect: nil, context: nil, hints: nil) else { return nil }
            return Self(image: image, page: 1, pageCount: 0)
        }
        guard let source = CGImageSourceCreateWithData(data as CFData, [kCGImageSourceShouldCache: false] as CFDictionary),
              let name = CGImageSourceGetType(source) as String?, let format = UTType(name),
              format.conforms(to: .image), format != .svg,
              format.conforms(to: declared) || declared.conforms(to: format) else { return nil }
        let index = CGImageSourceGetPrimaryImageIndex(source)
        // Some decoders materialize the original before generating a thumbnail.
        guard let properties = CGImageSourceCopyPropertiesAtIndex(source, index, nil) as? [CFString: Any],
              let width = properties[kCGImagePropertyPixelWidth] as? Int, (1...16_384).contains(width),
              let height = properties[kCGImagePropertyPixelHeight] as? Int, (1...16_384).contains(height),
              width * height <= 16_000_000, !Task.isCancelled else { return nil }
        let options: [CFString: Any] = [
            kCGImageSourceCreateThumbnailFromImageAlways: true,
            kCGImageSourceCreateThumbnailWithTransform: true,
            kCGImageSourceThumbnailMaxPixelSize: maxSide,
            kCGImageSourceShouldCacheImmediately: true,
            kCGImageSourceDecodeRequest: kCGImageSourceDecodeToSDR
        ]
        guard let image = CGImageSourceCreateThumbnailAtIndex(source, index, options as CFDictionary),
              CGImageSourceGetStatusAtIndex(source, index) == .statusComplete else { return nil }
        return Self(image: image, page: 1, pageCount: 0)
    }

    private static func renderPDF(_ data: Data, page number: Int) -> Self? {
        guard data.count <= 16 * 1_048_576, number > 0,
              let provider = CGDataProvider(data: data as CFData), let document = CGPDFDocument(provider),
              document.isUnlocked, number <= document.numberOfPages, let page = document.page(at: number) else { return nil }
        guard let image = ClipPresentation.pdfImage(page, maxSide: maxSide) else { return nil }
        return Self(image: image, page: number, pageCount: document.numberOfPages)
    }
}
