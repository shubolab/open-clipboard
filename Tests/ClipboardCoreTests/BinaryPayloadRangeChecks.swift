import ClipboardCore
import Foundation

extension ClipboardCoreChecks {
    func testBinaryPayloadRanges() throws {
        struct Failure: Error { let line: Int }
        func check(_ condition: Bool, line: Int = #line) throws {
            guard condition else { throw Failure(line: line) }
        }
        func encoded(_ items: [[ClipboardRepresentation]]) throws -> Data {
            let encoder = PropertyListEncoder()
            encoder.outputFormat = .binary
            return try encoder.encode(ClipboardPayload(items: items.map { ClipboardItem(representations: $0) }))
        }
        @discardableResult
        func verify(_ items: [[ClipboardRepresentation]]) throws -> Data {
            let data = try encoded(items)
            var reads: [Range<Int>] = []
            let result = try BinaryPayloadRanges.read(size: data.count) { range in
                try check(range.lowerBound >= 0 && range.upperBound <= data.count)
                reads.append(range)
                return data[range] // Non-zero startIndex is valid for a Data slice.
            }
            guard let result else { throw Failure(line: #line) }
            try check(items.count == result.count)
            for (item, formats) in zip(items, result) {
                try check(item.count == formats.count)
                for (representation, format) in zip(item, formats) {
                    try check(format.type == representation.type)
                    try check(data[format.range] == representation.data)
                    try check(!reads.contains { $0.overlaps(format.range) })
                }
            }
            if data.count > 1_048_576 {
                try check(reads.reduce(0) { $0 + $1.count } < 4_096)
            }
            return data
        }

        let pixel = ClipboardRepresentation(type: "public.png", data: Data([0xab]))
        let single = try verify([[pixel]])
        let large = ClipboardRepresentation(type: "public.tiff", data: Data(repeating: 0x5a, count: 2_097_153))
        let marker = ClipboardRepresentation(type: "org.nspasteboard.ConcealedType", data: Data())
        let sizes = [14, 15, 16, 127, 128, 255, 256, 65_535, 65_536]
        let formats = sizes.map { ClipboardRepresentation(type: "格式.🌱", data: Data(count: $0)) }
        try verify([[large, pixel, marker], formats, [pixel, large, marker]])
        // Both the number of objects and array lengths require wide integers.
        let many = (0..<256).map { index in
            [ClipboardRepresentation(type: "example.\(index)", data: Data([UInt8(index)]))]
        }
        try verify(many)
        try verify([Array(repeating: pixel, count: 32)])

        func reject(_ data: Data, line: Int = #line) throws {
            let result = try BinaryPayloadRanges.read(size: data.count) { range in
                try check(range.lowerBound >= 0 && range.upperBound <= data.count, line: line)
                return data[range]
            }
            try check(result == nil, line: line)
        }
        try reject(encoded([]))
        try reject(encoded([[]]))
        try reject(encoded([Array(repeating: pixel, count: 33)]))
        try reject(encoded(many + [[pixel]]))
        try reject(encoded([[.init(type: String(repeating: "x", count: 1_025), data: Data())]]))
        try reject(Data(single.dropLast()))
        try reject(Data(single.prefix(39)))
        for offset in [0, single.count - 26, single.count - 25, single.count - 24,
                       single.count - 16, single.count - 8, single.count - 33] {
            var bad = single
            bad[offset] = 0xff
            try reject(bad)
        }
        guard let body = single.range(of: Data([0x41, 0xab])) else { throw Failure(line: #line) }
        for tag: UInt8 in [0x40, 0x42, 0x4f, 0x51] {
            var bad = single
            bad[body.lowerBound] = tag
            try reject(bad)
        }
        let incomplete = try BinaryPayloadRanges.read(size: single.count) { range in
            single[range].dropLast()
        }
        try check(incomplete == nil)
        for size in [-1, 0, Int.max] {
            try check(try BinaryPayloadRanges.read(size: size) { _ in throw Failure(line: #line) } == nil)
        }
        enum ReadError: Error { case cancelled }
        do {
            _ = try BinaryPayloadRanges.read(size: single.count) { _ in throw ReadError.cancelled }
            throw Failure(line: #line)
        } catch ReadError.cancelled {}
    }
}
