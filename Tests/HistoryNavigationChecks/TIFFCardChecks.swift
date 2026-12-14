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
    }

    private static func littleTIFF(_ channels: Int, orientation: Int = 1) -> Data {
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
        let length = 512 * 384 * channels
        short(0x4949); short(42); long(8); short(count)
        field(256, 512); field(257, 384); field(258, samples, count: channels)
        field(259, 1); field(262, 2); field(273, start, type: 4)
        field(274, orientation); field(277, channels); field(278, 384); field(279, length, type: 4)
        if channels == 4 { field(338, 2) }
        long(0)
        for _ in 0..<channels { short(8) }
        var pixels = Data(count: length)
        pixels.withUnsafeMutableBytes { (buffer: UnsafeMutableRawBufferPointer) in
            for i in stride(from: 0, to: length, by: channels) {
                buffer[i + (i < length / 2 ? 0 : 2)] = 255
                if channels == 4 { buffer[i + 3] = 128 }
            }
        }
        bytes.append(pixels)
        return bytes
    }
}
