import AppKit
import ClipboardCore
import ImageIO
import UniformTypeIdentifiers

@MainActor
enum DocumentBatchPaste {
    private static let png = NSPasteboard.PasteboardType.png.rawValue
    private static let rtf = NSPasteboard.PasteboardType.rtf.rawValue
    private static let rtfd = NSPasteboard.PasteboardType.rtfd.rawValue
    private static let html = NSPasteboard.PasteboardType.html.rawValue
    private static let limit = 4 * 1024 * 1024
    private static let localImageFileLimit = 16 * 1024 * 1024

    private struct InlinePicture {
        let token = "OCPICTURE" + UUID().uuidString
        let image: Picture
    }

    private struct Picture {
        let encoded: Data
        let type: UTType
        let width: Int
        let height: Int

        var fileExtension: String { type == .jpeg ? "jpg" : "png" }

        func inlineRTF() -> Data {
            let scale = min(15.0, 9_600.0 / Double(width), 12_800.0 / Double(height))
            let format = type == .jpeg ? "jpegblip" : "pngblip"
            var data = Data("{\\pict\\\(format)\\picw\(width)\\pich\(height)\\picwgoal\(Int(Double(width) * scale))\\pichgoal\(Int(Double(height) * scale))\n".utf8)
            data.reserveCapacity(data.count + encoded.count * 2 + 2)
            let digits: [UInt8] = Array("0123456789abcdef".utf8)
            for byte in encoded {
                data.append(digits[Int(byte >> 4)])
                data.append(digits[Int(byte & 15)])
            }
            data.append(contentsOf: [10, 125])
            return data
        }
    }

    static func supportsTarget(_ bundleID: String?) -> Bool {
        guard let id = bundleID?.lowercased() else { return false }
        return ["com.microsoft.word", "com.apple.iwork.pages", "com.apple.pages"].contains(id)
    }

    static func make(_ clips: [(kind: ClipKind, payload: ClipboardPayload)]) -> ClipboardPayload? {
        guard let first = clips.first, clips.count <= 16,
              clips.count > 1 || first.kind == .file || first.kind == .image,
              (2...16).contains(clips.reduce(0) { $0 + $1.payload.items.count }),
              clips.contains(where: { clip in
            clip.kind == .image || clip.kind == .file || clip.payload.items.contains { item in
                item.representations.contains { [rtf, rtfd, html].contains($0.type) }
            }
        }) else { return nil }
        let attachmentText = NSMutableAttributedString(string: "")
        let rtfTemplate = NSMutableAttributedString(string: "")
        var parts: [String] = []
        var pictures: [InlinePicture] = []
        var room = limit
        var itemCount = 0
        var concealed = false
        for clip in clips {
            for item in clip.payload.items {
                itemCount += 1
                if itemCount > 1 {
                    let newline = NSAttributedString(string: "\n")
                    attachmentText.append(newline)
                    rtfTemplate.append(newline)
                }
                concealed = concealed || item.representations.contains { $0.type == MacClipboard.concealedType.rawValue }
                let value = ClipboardPayload(items: [item])
                switch clip.kind {
                case .image, .file:
                    let imageLimit = min(room, limit - pictures.reduce(0) { $0 + $1.image.encoded.count })
                    guard pictures.count < 16,
                          let image = picture(in: value, isFile: clip.kind == .file, limit: imageLimit) else { return nil }
                    room -= image.encoded.count
                    let wrapper = FileWrapper(regularFileWithContents: image.encoded)
                    wrapper.preferredFilename = "Image-\(itemCount).\(image.fileExtension)"
                    attachmentText.append(NSAttributedString(attachment: NSTextAttachment(fileWrapper: wrapper)))
                    let inline = InlinePicture(image: image)
                    rtfTemplate.append(NSAttributedString(string: inline.token))
                    pictures.append(inline)
                case .text, .richText, .color, .link:
                    guard let text = documentText(in: value, limit: &room),
                          let inline = inlineTemplate(for: text, pictures: &pictures) else { return nil }
                    attachmentText.append(text)
                    rtfTemplate.append(inline)
                    let plain = EditableClipText.plainText(text)
                    if !plain.isEmpty { parts.append(plain) }
                case .other:
                    return nil
                }
            }
        }

        guard attachmentText.length > 0,
              let richWithFiles = try? attachmentText.data(
                from: NSRange(location: 0, length: attachmentText.length),
                documentAttributes: [.documentType: NSAttributedString.DocumentType.rtfd]
              ), richWithFiles.count <= limit + 524_288,
              var inline = rtfTemplate.rtf(from: NSRange(location: 0, length: rtfTemplate.length))
        else { return nil }
        for picture in pictures {
            guard let range = inline.range(of: Data(picture.token.utf8)) else { return nil }
            inline.replaceSubrange(range, with: picture.image.inlineRTF())
        }
        guard inline.count <= 2 * limit + 524_288 else { return nil }

        var formats = [ClipboardRepresentation(type: rtf, data: inline),
                       ClipboardRepresentation(type: rtfd, data: richWithFiles)]
        if !parts.isEmpty {
            formats.append(ClipboardRepresentation(type: NSPasteboard.PasteboardType.string.rawValue,
                                                   data: Data(parts.joined(separator: "\n").utf8)))
        }
        if concealed { formats.append(.init(type: MacClipboard.concealedType.rawValue, data: Data())) }
        return ClipboardPayload(items: [ClipboardItem(representations: formats)])
    }

    private static func documentText(in payload: ClipboardPayload, limit: inout Int) -> NSAttributedString? {
        let formats = payload.items.first?.representations ?? []
        let source = [rtfd, rtf, html].lazy.compactMap { type in formats.first { $0.type == type } }.first
        guard let source, LinkTitles.webKitGroup(in: payload) == nil else {
            guard let string = ClipPresentation.plainText(payload), string.utf8.count <= limit else { return nil }
            limit -= string.utf8.count
            return NSAttributedString(string: string)
        }
        guard source.data.count <= limit else { return nil }
        let formatted: NSAttributedString?
        switch source.type {
        case rtfd: formatted = NSAttributedString(rtfd: source.data, documentAttributes: nil)
        case rtf: formatted = NSAttributedString(rtf: source.data, documentAttributes: nil)
        default: formatted = RichTextPreview.decode(ClipboardPayload(items: [.init(representations: [source])]))
        }
        guard let formatted, formatted.string.utf8.count <= limit else { return nil }
        limit -= max(source.data.count, formatted.string.utf8.count)
        return formatted
    }

    private static func inlineTemplate(for text: NSAttributedString, pictures: inout [InlinePicture]) -> NSAttributedString? {
        var replacements: [(range: NSRange, picture: InlinePicture)] = []
        var remaining = limit - pictures.reduce(0) { $0 + $1.image.encoded.count }
        var unsupported = false
        text.enumerateAttribute(.attachment, in: NSRange(location: 0, length: text.length)) { value, range, stop in
            guard let value else { return }
            guard pictures.count + replacements.count < 16, range.length == 1,
                  let wrapper = (value as? NSTextAttachment)?.fileWrapper, wrapper.isRegularFile,
                  let bytes = wrapper.regularFileContents,
                  let picture = picture(from: bytes, limit: remaining) else {
                unsupported = true
                stop.pointee = true
                return
            }
            remaining -= picture.encoded.count
            replacements.append((range, InlinePicture(image: picture)))
        }
        guard !unsupported else { return nil }
        guard !replacements.isEmpty else { return text }
        let template = NSMutableAttributedString(attributedString: text)
        for (range, picture) in replacements.reversed() {
            template.replaceCharacters(in: range, with: NSAttributedString(string: picture.token))
        }
        pictures.append(contentsOf: replacements.map(\.picture))
        return template
    }

    private static func picture(in payload: ClipboardPayload, isFile: Bool, limit: Int) -> Picture? {
        let paths = isFile ? ClipPresentation.fileURLs(payload) : []
        // One native item can contain several legacy file paths. Do not replace it with only one picture.
        guard paths.count <= 1 else { return nil }
        if let representation = ClipPresentation.imageRepresentation(payload) {
            guard representation.type != NSPasteboard.PasteboardType.pdf.rawValue else { return nil }
            return picture(from: representation.data, limit: limit)
        }
        guard limit > 0, let file = paths.first,
              let fileType = UTType(filenameExtension: file.pathExtension),
              fileType.conforms(to: .image), fileType != .svg,
              let data = FinderImageSnapshot.readLocalRegularFile(file, limit: localImageFileLimit) else { return nil }
        return picture(from: data, limit: limit, matching: fileType)
    }

    private static func picture(from data: Data, limit: Int, matching fileType: UTType? = nil) -> Picture? {
        guard limit > 0, fileType != nil || data.count <= limit,
              let source = CGImageSourceCreateWithData(data as CFData,
                                                       [kCGImageSourceShouldCache: false] as CFDictionary),
              CGImageSourceGetCount(source) == 1,
              let properties = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any],
              let width = properties[kCGImagePropertyPixelWidth] as? Int,
              let height = properties[kCGImagePropertyPixelHeight] as? Int,
              width > 0, height > 0, width <= 8_192, height <= 8_192,
              let raw = CGImageSourceGetType(source), let type = UTType(raw as String)
        else { return nil }
        if let fileType {
            guard width * height <= 16_000_000,
                  type.conforms(to: fileType) || fileType.conforms(to: type) else { return nil }
        }
        let orientation = properties[kCGImagePropertyOrientation] as? Int ?? 1
        if (type == .png || type == .jpeg), orientation == 1, data.count <= limit {
            // ImageIO can report dimensions for a damaged file that it cannot draw.
            guard fileType == nil || thumbnail(from: source, maxSide: 64) != nil else { return nil }
            return Picture(encoded: data, type: type, width: width, height: height)
        }
        let longestSide = max(width, height)
        let thumbnailSize: Int
        if fileType != nil {
            guard limit > 256 else { return nil }
            // Allow space for RGBA pixels and PNG overhead within the remaining document budget.
            let aspect = Double(longestSide) / Double(min(width, height))
            let fittingSize = Int((Double(limit - 256) * aspect / 5).squareRoot())
            thumbnailSize = min(longestSide, 1_600, fittingSize)
        } else {
            guard width * height <= 4_000_000 else { return nil }
            thumbnailSize = longestSide
        }
        guard thumbnailSize > 0, let converted = thumbnail(from: source, maxSide: thumbnailSize) else { return nil }
        let data = NSMutableData()
        guard let output = CGImageDestinationCreateWithData(data, png as CFString, 1, nil) else { return nil }
        CGImageDestinationAddImage(output, converted, nil)
        guard CGImageDestinationFinalize(output), data.length <= limit else { return nil }
        return Picture(encoded: data as Data, type: .png, width: converted.width, height: converted.height)
    }

    private static func thumbnail(from source: CGImageSource, maxSide: Int) -> CGImage? {
        CGImageSourceCreateThumbnailAtIndex(source, 0, [
            kCGImageSourceCreateThumbnailFromImageAlways: true,
            kCGImageSourceCreateThumbnailWithTransform: true,
            kCGImageSourceShouldCacheImmediately: true,
            kCGImageSourceThumbnailMaxPixelSize: maxSide
        ] as CFDictionary)
    }
}
