import AppKit
import ClipboardCore
import Darwin
import Foundation
import ImageIO
import UniformTypeIdentifiers

enum FinderImageSnapshot {
    static let finderBundleID = "com.apple.finder"
    private static let fileType = UTType.fileURL.identifier
    private static let svgType = UTType.svg.identifier
    private static let rasterTypes: Set<String> = [
        "public.png", "public.jpeg", "public.tiff", "com.compuserve.gif", "com.microsoft.bmp", "public.heic",
        "public.heif", "public.avif", "org.webmproject.webp", "public.jpeg-2000", "com.apple.icns", "com.microsoft.ico"
    ]
    private static let maximumImageBytes = 4 * 1024 * 1024
    private static let maximumSVGBytes = 512 * 1024
    private static let maximumBatchBytes = 8 * 1024 * 1024
    private static let maximumThumbnailFileBytes = 100 * 1024 * 1024
    private static let maximumThumbnailReadBytes = 16 * 1024 * 1024
    private static let maximumThumbnailSourcePixels = 16_000_000
    private static let thumbnailSize = 64
    private static let datalessFlag = UInt32(SF_DATALESS)

    static func retainingImages(in drafts: [ClipDraft], maximumBytes: Int,
                                allowsType: (String) -> Bool) -> [ClipDraft] {
        let referenceLimit = drafts.reduce(0) { $0 + $1.payload.byteCount }
        var remaining = min(maximumBatchBytes, maximumBytes - referenceLimit)
        guard remaining > 0 else { return drafts }
        return drafts.map { draft in
            guard draft.kind == .file, remaining > 0 else { return draft }
            let items = draft.payload.items.flatMap { item in
                retain(in: item, remaining: &remaining, allowsType: allowsType)
            }
            guard items != draft.payload.items else { return draft }
            return ClipDraft(kind: draft.kind, title: draft.title, text: draft.text, sourceApp: draft.sourceApp,
                             sourceBundleID: draft.sourceBundleID, payload: ClipboardPayload(items: items),
                             createdAt: draft.createdAt, nativeTypeOrder: draft.nativeTypeOrder,
                             hasImageFileThumbnail: draft.hasImageFileThumbnail)
        }
    }

    static func image(in item: ClipboardItem) -> ClipboardRepresentation? {
        guard item.representations.contains(where: { $0.type == fileType }) else { return nil }
        return item.representations.first { acceptsImage($0.type, $0.data.count) }
    }

    static func acceptsImage(_ type: String, _ byteCount: Int) -> Bool {
        let svg = type == svgType
        return (svg || rasterTypes.contains(type))
            && (1...(svg ? maximumSVGBytes : maximumImageBytes)).contains(byteCount)
    }

    static func hasImageThumbnail(for draft: ClipDraft, allowsType: (String) -> Bool = { _ in true }) -> Bool {
        guard let reference = draft.payload.items.first?.representations.first(where: { $0.type == fileType }),
              let text = String(data: reference.data, encoding: .utf8), let file = URL(string: text), isLocalURL(file),
              let declared = UTType(filenameExtension: file.pathExtension, conformingTo: .data),
              declared.conforms(to: .image), allowsType(declared.identifier) else { return false }
        return autoreleasepool {
            if declared.identifier == svgType {
                guard let data = readLocalRegularFile(file, limit: maximumSVGBytes) else { return false }
                return svgPreview(data, maxPixelSize: thumbnailSize) != nil
            }
            return withLocalRegularFile(file, limit: maximumThumbnailFileBytes) { descriptor, size in
                guard let source = imageSource(descriptor: descriptor, size: min(size, maximumThumbnailReadBytes)),
                      let identifier = CGImageSourceGetType(source) as String?, let actual = UTType(identifier),
                      actual.conforms(to: .image),
                      actual.conforms(to: declared) || declared.conforms(to: actual), allowsType(identifier) else { return false }
                let index = CGImageSourceGetPrimaryImageIndex(source)
                guard let properties = CGImageSourceCopyPropertiesAtIndex(source, index, nil) as? [CFString: Any],
                      let width = properties[kCGImagePropertyPixelWidth] as? Int,
                      let height = properties[kCGImagePropertyPixelHeight] as? Int,
                      (1...16_384).contains(width), (1...16_384).contains(height),
                      width * height <= maximumThumbnailSourcePixels else { return false }
                let options = [
                    kCGImageSourceCreateThumbnailFromImageAlways: true,
                    kCGImageSourceThumbnailMaxPixelSize: thumbnailSize,
                    kCGImageSourceShouldCacheImmediately: true,
                ] as CFDictionary
                return CGImageSourceCreateThumbnailAtIndex(source, index, options) != nil
                    && CGImageSourceGetStatusAtIndex(source, index) == .statusComplete
            } ?? false
        }
    }

    private static func imageSource(descriptor: Int32, size: Int) -> CGImageSource? {
        // The provider owns a duplicate and supplies bytes from the checked file handle without reopening its path.
        // ImageIO may request the entire provider in one allocation, so its declared size is bounded by the caller.
        let owned = fcntl(descriptor, F_DUPFD_CLOEXEC, 0)
        guard owned >= 0, let context = UnsafeMutableRawPointer(bitPattern: Int(owned) + 1) else { return nil }
        var callbacks = CGDataProviderDirectCallbacks(
            version: 0, getBytePointer: nil, releaseBytePointer: nil,
            getBytesAtPosition: { context, buffer, offset, count in
                guard let context else { return 0 }
                let descriptor = Int32(Int(bitPattern: context) - 1)
                var bytesRead: Int
                repeat { bytesRead = pread(descriptor, buffer, count, offset) }
                while bytesRead < 0 && errno == EINTR
                return max(0, bytesRead)
            }, releaseInfo: { context in
                if let context { close(Int32(Int(bitPattern: context) - 1)) }
            }
        )
        guard let provider = CGDataProvider(directInfo: context, size: off_t(size), callbacks: &callbacks) else {
            close(owned)
            return nil
        }
        return CGImageSourceCreateWithDataProvider(provider, [kCGImageSourceShouldCache: false] as CFDictionary)
    }

    // Render a self-contained vector once on the preview worker. Returning
    // only pixels keeps the source document out of the view's drawing path.
    static func svgPreview(_ data: Data, maxPixelSize: Int) -> NSImage? {
        guard !Task.isCancelled, maxPixelSize > 0, (1...maximumSVGBytes).contains(data.count),
              isSVG(data, forThumbnail: true), !Task.isCancelled,
              let image = NSImage(data: data), let representation = image.representations.first else { return nil }
        let size = representation.size
        guard (1...16_384).contains(size.width), (1...16_384).contains(size.height),
              size.width * size.height <= CGFloat(maximumThumbnailSourcePixels) else { return nil }
        let scale = CGFloat(min(maxPixelSize, 1_600)) / max(size.width, size.height)
        let width = max(1, Int((size.width * scale).rounded()))
        let height = max(1, Int((size.height * scale).rounded()))
        guard !Task.isCancelled,
              let context = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8,
                                      bytesPerRow: 0, space: CGColorSpaceCreateDeviceRGB(),
                                      bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return nil }
        let bounds = CGRect(x: 0, y: 0, width: width, height: height)
        context.clear(bounds)
        NSGraphicsContext.saveGraphicsState()
        defer { NSGraphicsContext.restoreGraphicsState() }
        NSGraphicsContext.current = NSGraphicsContext(cgContext: context, flipped: false)
        guard representation.draw(in: bounds), !Task.isCancelled, let pixels = context.makeImage() else { return nil }
        return NSImage(cgImage: pixels, size: bounds.size)
    }

    static func forClipboard(_ item: ClipboardItem)
        -> (representations: [ClipboardRepresentation], missingSourceImage: ClipboardRepresentation?) {
        guard let snapshot = image(in: item),
              let file = ClipPresentation.fileURLs(ClipboardPayload(items: [item])).first else {
            return (item.representations, nil)
        }
        let sourceExists = file.withUnsafeFileSystemRepresentation { path -> Bool in
            guard let path, isLocalURL(file) else { return false }
            var status = stat()
            return lstat(path, &status) == 0 && status.st_mode & S_IFMT == S_IFREG && status.st_flags & datalessFlag == 0
        }
        if sourceExists {
            return (item.representations.filter { $0.type != snapshot.type }, nil)
        }
        return (item.representations.filter { $0.type != fileType && $0.type != ClipPresentation.legacyFileType }, snapshot)
    }

    private static func retain(in item: ClipboardItem, remaining: inout Int,
                               allowsType: (String) -> Bool) -> [ClipboardItem] {
        guard remaining > 0, image(in: item) == nil else { return [item] }
        let files = ClipPresentation.fileURLs(ClipboardPayload(items: [item]))
        guard !files.isEmpty else { return [item] }
        let originalBudget = remaining
        let fileReferences = files.map { file in
            ClipboardRepresentation(type: fileType, data: Data(file.absoluteString.utf8))
        }
        let metadata = item.representations.filter { $0.type != fileType && $0.type != ClipPresentation.legacyFileType }
        let referenceChange = (fileReferences + metadata).reduce(0) { $0 + $1.data.count }
            - item.representations.reduce(0) { $0 + $1.data.count }
        let referenceCost = max(0, referenceChange)
        guard referenceCost <= remaining else { return [item] }
        remaining -= referenceCost
        var retained = false
        let expanded = zip(files, fileReferences).enumerated().map { index, pair in
            let (file, reference) = pair
            var formats = [reference] + (index == 0 ? metadata : [])
            if let representation = read(file, limit: remaining, allowsType: allowsType) {
                remaining -= representation.data.count
                formats.append(representation)
                retained = true
            }
            return ClipboardItem(representations: formats)
        }
        if !retained { remaining = originalBudget }
        return retained ? expanded : [item]
    }

    private static func read(_ file: URL, limit: Int, allowsType: (String) -> Bool) -> ClipboardRepresentation? {
        guard limit > 0, isLocalURL(file), let extensionType = UTType(filenameExtension: file.pathExtension),
              allowsType(extensionType.identifier) else { return nil }
        let svg = extensionType.identifier == svgType
        guard svg || rasterTypes.contains(extensionType.identifier),
              let data = readLocalRegularFile(file, limit: min(limit, svg ? maximumSVGBytes : maximumImageBytes))
        else { return nil }
        if svg {
            guard isSVG(data) else { return nil }
            return ClipboardRepresentation(type: svgType, data: data)
        }
        guard let source = CGImageSourceCreateWithData(data as CFData, [kCGImageSourceShouldCache: false] as CFDictionary),
              let identifier = CGImageSourceGetType(source) as String?, rasterTypes.contains(identifier),
              let actualType = UTType(identifier),
              actualType.conforms(to: extensionType) || extensionType.conforms(to: actualType),
              allowsType(identifier),
              let properties = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any],
              let width = properties[kCGImagePropertyPixelWidth] as? Int,
              let height = properties[kCGImagePropertyPixelHeight] as? Int,
              (1...16_384).contains(width), (1...16_384).contains(height), width * height <= 40_000_000 else { return nil }
        return ClipboardRepresentation(type: identifier, data: data)
    }

    private static func isLocalURL(_ file: URL) -> Bool {
        let host = file.host?.lowercased()
        return file.isFileURL && (host == nil || host == "" || host == "localhost")
    }

    static func readLocalRegularFile(_ file: URL, limit: Int) -> Data? {
        withLocalRegularFile(file, limit: limit) { descriptor, size in
            let handle = FileHandle(fileDescriptor: descriptor, closeOnDealloc: false)
            guard let data = try? handle.read(upToCount: size), data.count == size else { return nil }
            return data
        }
    }

    private static func withLocalRegularFile<Value>(_ file: URL, limit: Int,
                                                    read: (Int32, Int) -> Value?) -> Value? {
        guard limit > 0, isLocalURL(file) else { return nil }
        return file.withUnsafeFileSystemRepresentation { path in
            guard let path else { return nil }
            var initial = stat()
            // lstat also avoids opening dataless cloud placeholders that could otherwise hydrate.
            guard lstat(path, &initial) == 0, initial.st_mode & S_IFMT == S_IFREG,
                  initial.st_flags & datalessFlag == 0, (1...Int64(limit)).contains(initial.st_size) else { return nil }
            let descriptor = open(path, O_RDONLY | O_CLOEXEC | O_NOFOLLOW | O_NONBLOCK)
            guard descriptor >= 0 else { return nil }
            defer { close(descriptor) }
            var volume = statfs()
            var current = stat()
            guard fstatfs(descriptor, &volume) == 0, volume.f_flags & UInt32(MNT_LOCAL) != 0,
                  fstat(descriptor, &current) == 0, sameFile(current, initial) else { return nil }
            let value = read(descriptor, Int(initial.st_size))
            guard fstat(descriptor, &current) == 0, sameFile(current, initial) else { return nil }
            return value
        }
    }

    private static func sameFile(_ current: stat, _ expected: stat) -> Bool {
        current.st_mode & S_IFMT == S_IFREG && current.st_flags & datalessFlag == 0
            && current.st_dev == expected.st_dev && current.st_ino == expected.st_ino
            && current.st_size == expected.st_size && current.st_mtimespec.tv_sec == expected.st_mtimespec.tv_sec
            && current.st_mtimespec.tv_nsec == expected.st_mtimespec.tv_nsec
    }

    private static func isSVG(_ data: Data, forThumbnail: Bool = false) -> Bool {
        guard let source = String(data: data, encoding: .utf8), !source.utf8.contains(0),
              !source.contains("<!DOCTYPE") else { return false }
        let parser = XMLParser(data: data)
        parser.shouldProcessNamespaces = true
        parser.externalEntityResolvingPolicy = .never
        let validator = SVGRootValidator(forThumbnail: forThumbnail)
        parser.delegate = validator
        return parser.parse() && validator.isSVGRoot == true
    }
}

private final class SVGRootValidator: NSObject, XMLParserDelegate {
    private let forThumbnail: Bool
    private(set) var isSVGRoot: Bool?
    private var elementCount = 0
    private var depth = 0
    private static let staticElements: Set<String> = [
        "svg", "title", "desc", "defs", "g", "path", "rect", "circle", "ellipse", "line", "polyline", "polygon",
        "linearGradient", "radialGradient", "stop", "clipPath", "text", "tspan"
    ]

    init(forThumbnail: Bool) { self.forThumbnail = forThumbnail }

    func parser(_ parser: XMLParser, didStartElement elementName: String, namespaceURI: String?, qualifiedName: String?,
                attributes attributeDict: [String: String] = [:]) {
        let svgNamespace = namespaceURI == nil || namespaceURI == "" || namespaceURI == "http://www.w3.org/2000/svg"
        if isSVGRoot == nil { isSVGRoot = elementName == "svg" && svgNamespace }
        if forThumbnail {
            elementCount += 1
            depth += 1
            // Keep vector rendering self-contained and avoid effects that can use larger intermediate surfaces.
            if Task.isCancelled || elementCount > 4_096 || depth > 64 || !svgNamespace ||
                !Self.staticElements.contains(elementName) ||
                !attributeDict.allSatisfy({ Self.isLocalAttribute($0.key, $0.value) }) {
                isSVGRoot = false
                parser.abortParsing()
            }
        }
    }

    func parser(_ parser: XMLParser, didEndElement elementName: String, namespaceURI: String?, qualifiedName: String?) {
        if forThumbnail { depth -= 1 }
    }

    func parser(_ parser: XMLParser, foundProcessingInstructionWithTarget target: String, data: String?) {
        if forThumbnail {
            isSVGRoot = false
            parser.abortParsing()
        }
    }

    private static func isLocalAttribute(_ name: String, _ value: String) -> Bool {
        let key = name.lowercased()
        let text = value.trimmingCharacters(in: .whitespacesAndNewlines)
        guard key != "xml:base", key != "base", key != "src", !key.hasPrefix("on"),
              !text.contains("\\"), !text.contains("@"), !text.contains("/*") else { return false }
        if key == "href" || key.hasSuffix(":href") { return text.hasPrefix("#") }
        guard key != "filter", key != "mask" else { return false }
        let lower = text.lowercased()
        if key == "style" && (lower.contains("filter") || lower.contains("mask") || lower.contains("image")) {
            return false
        }
        guard lower.contains("url") else { return true }
        let compact = lower.filter { !$0.isWhitespace }
        guard let url = compact.range(of: "url(") else { return true }
        let reference = compact[url.upperBound...].drop(while: { $0 == "\"" || $0 == "'" })
        return reference.hasPrefix("#") && !reference.contains("url(")
    }
}
