import AppKit
import ClipboardCore

/// A seekable provider still leads ImageIO to materialize the entire TIFF
/// before it scales the image. For the interleaved RGB strips produced by
/// AppKit, sample rows directly from the read-only SQLite snapshot instead.
/// Unknown encodings and transforms stay on the system image path.
struct TIFFCardThumbnail {
    private let part: ClipboardImagePart
    private let littleEndian: Bool
    private let directory: Data
    private let tags: [Int: Int]

    private static func bytes(_ part: ClipboardImagePart, at offset: Int, count: Int) throws -> Data {
        try Task.checkCancellation()
        guard offset >= 0, count > 0, offset <= part.byteCount - count else { throw Failure.invalid }
        var data = Data(count: count)
        let read = try data.withUnsafeMutableBytes { try part.read(at: offset, into: $0) }
        guard read == count else { throw Failure.invalid }
        return data
    }

    private enum Failure: Error { case invalid }

    init(_ part: ClipboardImagePart) throws {
        guard part.type == "public.tiff", part.byteCount > ClipPresentation.inlineImageLimit else { throw Failure.invalid }
        self.part = part
        let header = try Self.bytes(part, at: 0, count: 8)
        let little = header[0] == 0x49
        guard (little || header[0] == 0x4d), header[1] == header[0],
              header.short(2, little) == 42 else { throw Failure.invalid }
        littleEndian = little
        let offset = header.long(4, little)
        guard offset >= 8 else { throw Failure.invalid }
        let count = try Self.bytes(part, at: offset, count: 2).short(0, little)
        guard (1...128).contains(count) else { throw Failure.invalid }
        directory = try Self.bytes(part, at: offset + 2, count: count * 12 + 4)
        guard directory.long(count * 12, little) == 0 else { throw Failure.invalid }
        var tags: [Int: Int] = [:]
        for index in 0..<count {
            let position = index * 12
            let tag = directory.short(position, little)
            guard tags.updateValue(position, forKey: tag) == nil else { throw Failure.invalid }
        }
        self.tags = tags
    }

    // Classic TIFF SHORT / LONG fields. Check the expected count before
    // following any offset or allocating an array of strip descriptors.
    private func values(_ tag: Int, count: Int) throws -> [Int] {
        guard let pos = tags[tag], directory.long(pos + 4, littleEndian) == count else { throw Failure.invalid }
        let type = directory.short(pos + 2, littleEndian)
        guard type == 3 || type == 4 else { throw Failure.invalid }
        let size = type == 3 ? 2 : 4
        let data: Data
        let start: Int
        if count * size <= 4 {
            data = directory
            start = pos + 8
        } else {
            let offset = directory.long(pos + 8, littleEndian)
            data = try Self.bytes(part, at: offset, count: count * size)
            start = 0
        }
        return (0..<count).map { index in
            let at = start + index * size
            return size == 2 ? data.short(at, littleEndian) : data.long(at, littleEndian)
        }
    }

    private func scalar(_ tag: Int, default fallback: Int = 0) throws -> Int {
        guard tags[tag] != nil else { return fallback }
        return try values(tag, count: 1)[0]
    }

    private func colorSpace() throws -> CGColorSpace {
        guard let pos = tags[34675] else { return CGColorSpaceCreateDeviceRGB() }
        let length = directory.long(pos + 4, littleEndian)
        guard directory.short(pos + 2, littleEndian) == 7, (128...262_144).contains(length) else { throw Failure.invalid }
        let profile = try Self.bytes(part, at: directory.long(pos + 8, littleEndian), count: length)
        guard let space = CGColorSpace(iccData: profile as CFData), space.model == .rgb else { throw Failure.invalid }
        return space
    }

    func image(maxPixelSize: Int) throws -> NSImage {
        let width = try scalar(256), height = try scalar(257), channels = try scalar(277)
        guard (1...220).contains(maxPixelSize), (1...65_536).contains(width), (1...65_536).contains(height),
              max(width, height) > maxPixelSize, channels == 3 || channels == 4,
              try scalar(262) == 2, try values(258, count: channels).allSatisfy({ $0 == 8 }),
              tags[322] == nil, tags[324] == nil, tags[301] == nil else { throw Failure.invalid }
        // Compression, fill order, orientation, planar configuration and predictor.
        for tag in [259, 266, 274, 284, 317] where try scalar(tag, default: 1) != 1 { throw Failure.invalid }
        if tags[339] != nil, try !values(339, count: channels).allSatisfy({ $0 == 1 }) { throw Failure.invalid }
        let alpha = try scalar(338)
        guard channels == 3 ? tags[338] == nil : (alpha == 1 || alpha == 2) else { throw Failure.invalid }
        let stride = width * channels
        let rows = try scalar(278, default: height)
        guard rows > 0, stride * height <= part.byteCount else { throw Failure.invalid }
        let strips = (height + rows - 1) / rows
        let offsets = try values(273, count: strips)
        let sizes = try values(279, count: strips)
        var end = 8
        for index in offsets.indices {
            guard sizes[index] == min(rows, height - index * rows) * stride, offsets[index] >= end,
                  offsets[index] <= part.byteCount - sizes[index] else { throw Failure.invalid }
            end = offsets[index] + sizes[index]
        }

        let space = try colorSpace()
        let side = max(width, height)
        let w = max(1, (width * maxPixelSize + side / 2) / side)
        let h = max(1, (height * maxPixelSize + side / 2) / side)
        // Average a regular grid inside each output pixel, including alpha.
        // Only one source scanline and one row of sums are live at a time.
        let nx = min(4, width / w), ny = min(4, height / h)
        let columns = (0..<(w * nx)).map { (2 * $0 + 1) * width / (2 * w * nx) * channels }
        let samples = nx * ny
        var line = [UInt8](repeating: 0, count: stride)
        var sums = [Int](repeating: 0, count: w * 4)
        var output = Data(count: w * h * 4)
        for y in 0..<h {
            try Task.checkCancellation()
            for sample in 0..<ny {
                let row = (2 * (y * ny + sample) + 1) * height / (2 * h * ny)
                let offset = offsets[row / rows] + (row % rows) * stride
                let read = try line.withUnsafeMutableBytes { try part.read(at: offset, into: $0) }
                guard read == stride else { throw Failure.invalid }
                for (column, start) in columns.enumerated() {
                    let i = (column / nx) * 4
                    let a = channels == 4 ? Int(line[start + 3]) : 255
                    for c in 0..<3 {
                        let channel = Int(line[start + c])
                        sums[i + c] += alpha == 2 ? (channel * a + 127) / 255 : min(channel, a)
                    }
                    sums[i + 3] += a
                }
            }
            for i in sums.indices {
                output[y * w * 4 + i] = UInt8((sums[i] + samples / 2) / samples)
                sums[i] = 0
            }
        }
        guard let provider = CGDataProvider(data: output as CFData),
              let image = CGImage(width: w, height: h, bitsPerComponent: 8, bitsPerPixel: 32, bytesPerRow: 4 * w,
                                  space: space, bitmapInfo: .init(rawValue: CGImageAlphaInfo.premultipliedLast.rawValue),
                                  provider: provider, decode: nil, shouldInterpolate: true, intent: .defaultIntent)
        else { throw Failure.invalid }
        return NSImage(cgImage: image, size: NSSize(width: w, height: h))
    }
}

private extension Data {
    func short(_ position: Int, _ little: Bool) -> Int {
        let a = Int(self[position]), b = Int(self[position + 1])
        return little ? a | b << 8 : a << 8 | b
    }

    func long(_ position: Int, _ little: Bool) -> Int {
        let a = short(position, little), b = short(position + 2, little)
        return little ? a | b << 16 : a << 16 | b
    }
}
