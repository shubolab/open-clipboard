import AppKit
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkTIFFCards() async throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: root) }
        let store = try HistoryStore(url: root.appendingPathComponent("images.sqlite"))
        let decoder = HistoryThumbnailDecoder()
        func save(_ data: Data) throws -> (Int64, ClipboardImagePart) {
            let item = ClipboardItem(representations: [.init(type: "public.tiff", data: data)])
            let id = try store.record(.init(kind: .image, title: "Strips", payload: .init(items: [item])))
            guard let part = try store.imageParts(for: id)?.first?.first else { throw Failure(message: "Missing TIFF part") }
            return (id, part)
        }
        // Compare an actual AppKit strip table with the small, independent
        // little-endian fixture below. Neither fixture contains clipboard data.
        let standard = try bitmap(width: 771, height: 403, tiff: true)
        let (_, part) = try save(standard.data)
        let image = try TIFFCardThumbnail(part).image(maxPixelSize: 220)
        try expect(image.size == NSSize(width: 220, height: 115), "Scale odd dimensions and handle the last partial strip")
        for channels in [3, 4] {
            let bytes = littleTIFF(channels)
            let (id, source) = try save(bytes)
            let scaled = try TIFFCardThumbnail(source).image(maxPixelSize: 220)
            guard let card = await decoder.decode(id, in: store),
                  let cg = scaled.cgImage(forProposedRect: nil, context: nil, hints: nil),
                  let data = cg.dataProvider?.data, let pixels = CFDataGetBytePtr(data) else {
                throw Failure(message: "Missing card pixels")
            }
            let bottom = (cg.height - 1) * cg.bytesPerRow
            let alpha: UInt8 = channels == 3 ? 255 : 128
            try expect(card.size == NSSize(width: 220, height: 165) && scaled.size == card.size &&
                       cg.bitsPerPixel == 32 && pixels[0] == alpha && pixels[1] == 0 && pixels[3] == alpha &&
                       pixels[bottom] == 0 && pixels[bottom + 2] == alpha && pixels[bottom + 3] == alpha,
                       "RGB and straight alpha strips must keep row order and premultiply colors")
        }
        let (rotated, rotatedSource) = try save(littleTIFF(3, orientation: 6))
        let system = await decoder.decode(rotated, in: store)
        try expect((try? TIFFCardThumbnail(rotatedSource).image(maxPixelSize: 220)) == nil &&
                   system?.size == NSSize(width: 165, height: 220), "Leave orientation transforms to ImageIO")
        for position in [4, 10 + 2 * 12 + 4, 10 + 5 * 12 + 8, 10 + 9 * 12 + 8] {
            var invalid = littleTIFF(3)
            invalid.replaceSubrange(position..<(position + 4), with: [255, 255, 255, 255])
            let (_, source) = try save(invalid)
            try expect((try? TIFFCardThumbnail(source).image(maxPixelSize: 220)) == nil,
                       "Reject malformed directory, sample, offset or length before reading pixels")
        }
        print("PASS bounded TIFF card sampling, both byte orders, opacity, partial strips and orientation fallback")
        try await checkTIFFPreviews(store)
    }

    private static func checkTIFFPreviews(_ store: HistoryStore) async throws {
        // A 3:2 reduction splits both thin strokes across two output pixels.
        // Nearest-neighbour sampling would skip the red column and blue row.
        let rgba = littleTIFF(4, width: 2400, height: 120, strokes: true)
        let rgb = littleTIFF(3, width: 2400, height: 120, strokes: true)
        let loader = ClipPreviewLoader.shared
        let item = ClipboardItem(representations: [.init(type: "public.tiff", data: rgba)])
        let id = try store.record(.init(kind: .image, title: "Lines", payload: .init(items: [item])))
        let png = try bitmap(width: 80, height: 100)
        let pair = ClipboardPayload(items: [
            .init(representations: [.init(type: "public.tiff", data: rgba), png]),
            .init(representations: [.init(type: "public.tiff", data: rgb)])
        ])
        let groupID = try store.record(.init(kind: .image, title: "Group", payload: pair))
        guard let single = try await loader.load(id, in: store), let image = single.image,
              let group = try await loader.load(groupID, in: store)?.imageGroup, case .indexed = group,
              case .image(let first) = await loader.page(in: group, at: 0),
              case .image(let second) = await loader.page(in: group, at: 1) else {
            throw Failure(message: "Expected streamed TIFF previews")
        }
        try expect(single.payload.items.isEmpty && first.size == NSSize(width: 80, height: 100),
                   "Release the source after preview and preserve per-item PNG priority")
        func checkCoverage(_ bitmap: CGImage, transparent: Bool) throws {
            guard bitmap.width == 1600, bitmap.height == 80, bitmap.bitsPerPixel == 32,
                  bitmap.alphaInfo == .premultipliedLast,
                  let data = bitmap.dataProvider?.data, let bytes = CFDataGetBytePtr(data) else {
                throw Failure(message: "Expected a scaled RGBA preview")
            }
            func pixel(_ x: Int, _ y: Int) -> [UInt8] {
                let start = y * bitmap.bytesPerRow + x * 4
                return (0..<4).map { bytes[start + $0] }
            }
            // The crossed pixel gets 2/9 red, 1/3 blue and 4/9 background.
            // Transparent green must not bleed into the visible strokes.
            let crossed: [UInt8] = transparent ? [57, 0, 85, 142] : [57, 113, 85, 255]
            let background: [UInt8] = transparent ? [0, 0, 0, 0] : [0, 255, 0, 255]
            try withExtendedLifetime(data) {
                try expect(pixel(0, 0) == crossed && pixel(1, 1) == crossed && pixel(1599, 79) == background,
                           "Average complete input coverage, premultiplying before both axes are reduced")
            }
        }
        guard let singleCG = image.cgImage(forProposedRect: nil, context: nil, hints: nil),
              let secondCG = second.cgImage(forProposedRect: nil, context: nil, hints: nil) else {
            throw Failure(message: "Missing preview pixels")
        }
        try checkCoverage(singleCG, transparent: true)
        try checkCoverage(secondCG, transparent: false)
        let slice = (Data([0]) + rgba).dropFirst()
        try checkCoverage(TIFFCardThumbnail(data: slice).cgImage(maxPixelSize: 1600), transparent: true)
        print("PASS TIFF previews keep crossed single-pixel lines, straight alpha, RGB, PNG preference and data slices")
        try checkOddTIFFScale()
    }

    // Compute individual output pixels independently from the strip decoder.
    // Use fractional scaling on both axes and a non-uniform alpha gradient.
    private static func checkOddTIFFScale() throws {
        let width = 2017, height = 73
        let length = width * height * 4
        var source = littleTIFF(4, width: width, height: height)
        let start = source.count - length
        for n in 0..<length { source[start + n] = UInt8(truncatingIfNeeded: 71 * n + n / 19) }
        let image = try TIFFCardThumbnail(data: source).cgImage(maxPixelSize: 1600)
        let w = image.width, h = image.height
        guard let data = image.dataProvider?.data, let bytes = CFDataGetBytePtr(data) else {
            throw Failure(message: "Missing gradient preview")
        }
        try withExtendedLifetime(data) {
            for y in [0, 1, h / 2, h - 1] {
                for x in [0, 1, w / 2, w - 1] {
                    var values = [Int](repeating: 0, count: 4)
                    for row in (y * height / h)...(((y + 1) * height - 1) / h) {
                        let dy = min((row + 1) * h, (y + 1) * height) - max(row * h, y * height)
                        for col in (x * width / w)...(((x + 1) * width - 1) / w) {
                            let dx = min((col + 1) * w, (x + 1) * width) - max(col * w, x * width)
                            let offset = start + (row * width + col) * 4
                            let weight = dx * dy * Int(source[offset + 3])
                            for c in 0..<3 { values[c] += weight * Int(source[offset + c]) }
                            values[3] += weight * 255
                        }
                    }
                    let divisor = width * height * 255
                    for c in 0..<4 {
                        let result = bytes[y * image.bytesPerRow + x * 4 + c]
                        try expect(Int(result) == (values[c] + divisor / 2) / divisor, "Exact weighted RGBA at preview edges")
                    }
                }
            }
        }
        print("PASS fractional TIFF preview agrees with independent per-channel area sums")
    }

    private static func littleTIFF(_ channels: Int, orientation: Int = 1,
                                   width: Int = 512, height: Int = 384, strokes: Bool = false) -> Data {
        var bytes = Data()
        func short(_ n: Int) {
            bytes.append(UInt8(truncatingIfNeeded: n))
            bytes.append(UInt8(truncatingIfNeeded: n >> 8))
        }
        func long(_ n: Int) { short(n); short(n >> 16) }
        func field(_ tag: Int, _ value: Int, type: Int = 3, count: Int = 1) {
            short(tag); short(type); long(count); long(value)
        }
        let count = channels == 3 ? 10 : 11
        let samples = 8 + 2 + count * 12 + 4
        let start = samples + 2 * channels
        let length = width * height * channels
        short(0x4949); short(42); long(8); short(count)
        field(256, width); field(257, height); field(258, samples, count: channels)
        field(259, 1); field(262, 2); field(273, start, type: 4)
        field(274, orientation); field(277, channels); field(278, height); field(279, length, type: 4)
        if channels == 4 { field(338, 2) }
        long(0)
        for _ in 0..<channels { short(8) }
        var pixels = Data(count: length)
        pixels.withUnsafeMutableBytes { (buffer: UnsafeMutableRawBufferPointer) in
            for i in stride(from: 0, to: length, by: channels) {
                if strokes {
                    let pixel = i / channels
                    let color = pixel / width == 1 ? 2 : (pixel % width == 1 ? 0 : 1)
                    buffer[i + color] = 255
                    if channels == 4 { buffer[i + 3] = color == 1 ? 0 : 255 }
                } else {
                    buffer[i + (i < length / 2 ? 0 : 2)] = 255
                    if channels == 4 { buffer[i + 3] = 128 }
                }
            }
        }
        bytes.append(pixels)
        return bytes
    }
}
