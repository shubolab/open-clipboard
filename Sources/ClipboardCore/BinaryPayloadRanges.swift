import Foundation

/// Reads only the structure of a binary PropertyListEncoder ClipboardPayload.
/// Data bodies stay in the reader's snapshot, including shared and empty values.
package struct BinaryPayloadRanges {
    package struct Format {
        package let type: String
        package let range: Range<Int>
    }

    private enum Invalid: Error { case layout }

    package static func read(size: Int, read: (Range<Int>) throws -> Data) throws -> [[Format]]? {
        guard (42...Int(Int32.max)).contains(size) else { return nil }
        var budget = 2 * 1024 * 1024
        func bytes(_ range: Range<Int>) throws -> Data {
            guard range.lowerBound >= 0, range.upperBound <= size, range.count <= budget else { throw Invalid.layout }
            budget -= range.count
            let data = try read(range)
            guard data.count == range.count else { throw Invalid.layout }
            return data
        }
        // All integers in the trailer, offset table and references are big-endian.
        func number(_ data: Data, _ offset: Int, _ width: Int) throws -> Int {
            guard (1...8).contains(width), offset >= 0, offset <= data.count - width else { throw Invalid.layout }
            let start = data.startIndex + offset
            var value: UInt64 = 0
            for byte in data[start..<(start + width)] { value = (value << 8) | UInt64(byte) }
            guard let result = Int(exactly: value) else { throw Invalid.layout }
            return result
        }

        do {
            guard try bytes(0..<8) == Data("bplist00".utf8) else { return nil }
            let trailer = try bytes((size - 32)..<size)
            let offsetWidth = try number(trailer, 6, 1)
            let refWidth = try number(trailer, 7, 1)
            let count = try number(trailer, 8, 8)
            let root = try number(trailer, 16, 8)
            let tableStart = try number(trailer, 24, 8)
            guard (1...8).contains(offsetWidth), (1...8).contains(refWidth),
                  (1...65_536).contains(count), root < count,
                  tableStart > 8, tableStart == size - 32 - count * offsetWidth else { return nil }
            let table = try bytes(tableStart..<(size - 32))
            let offsets = try (0..<count).map { try number(table, $0 * offsetWidth, offsetWidth) }
            // An object must fit exactly between adjacent physical offsets.
            // Do not trust a length that points into a sibling or the table.
            var spans = Array(repeating: 0..<0, count: count)
            var end = tableStart
            for index in offsets.indices.sorted(by: { offsets[$0] > offsets[$1] }) {
                let start = offsets[index]
                guard start >= 8, start < end else { return nil }
                spans[index] = start..<end
                end = start
            }
            guard end == 8 else { return nil }

            var visited = Set<Int>()
            func header(_ index: Int) throws -> (kind: Int, count: Int, body: Range<Int>) {
                guard spans.indices.contains(index) else { throw Invalid.layout }
                visited.insert(index)
                let span = spans[index]
                var cursor = span.lowerBound
                func take(_ width: Int) throws -> Int {
                    guard width <= span.upperBound - cursor else { throw Invalid.layout }
                    defer { cursor += width }
                    return try number(bytes(cursor..<(cursor + width)), 0, width)
                }
                let marker = try take(1)
                var length = marker & 15
                if length == 15 {
                    let integer = try take(1)
                    guard (0x10...0x13).contains(integer) else { throw Invalid.layout }
                    length = try take(1 << (integer & 15))
                }
                return (marker >> 4, length, cursor..<span.upperBound)
            }

            func references(_ index: Int, kind: Int, limit: Int) throws -> [Int] {
                let object = try header(index)
                guard object.kind == kind, (1...limit).contains(object.count) else { throw Invalid.layout }
                // Dictionaries store all key references before all value references.
                let slots = object.count * (kind == 0xd ? 2 : 1)
                guard object.body.count == slots * refWidth else { throw Invalid.layout }
                let data = try bytes(object.body)
                return try (0..<slots).map { try number(data, $0 * refWidth, refWidth) }
            }

            var strings: [Int: String] = [:]
            func string(_ index: Int) throws -> String {
                if let cached = strings[index] { return cached }
                let object = try header(index)
                guard (1...1_024).contains(object.count), object.kind == 5 || object.kind == 6,
                      object.body.count == object.count * (object.kind == 6 ? 2 : 1),
                      let value = String(data: try bytes(object.body), encoding: object.kind == 6 ? .utf16BigEndian : .ascii),
                      (1...1_024).contains(value.utf8.count), !value.utf8.contains(0) else { throw Invalid.layout }
                strings[index] = value
                return value
            }

            func array(_ index: Int, key: String, limit: Int) throws -> [Int] {
                let pair = try references(index, kind: 0xd, limit: 1)
                guard try string(pair[0]) == key else { throw Invalid.layout }
                return try references(pair[1], kind: 0xa, limit: limit)
            }

            // The fixed schema bounds both traversal depth and repeated references.
            let items = try array(root, key: "items", limit: 256)
            let result = try items.map { item in
                try array(item, key: "representations", limit: 32).map { index in
                    let fields = try references(index, kind: 0xd, limit: 2)
                    guard fields.count == 4 else { throw Invalid.layout }
                    let refs: (type: Int, data: Int)
                    switch try (string(fields[0]), string(fields[1])) {
                    case ("type", "data"): refs = (fields[2], fields[3])
                    case ("data", "type"): refs = (fields[3], fields[2])
                    default: throw Invalid.layout
                    }
                    let value = try header(refs.data)
                    guard value.kind == 4, value.body.count == value.count else { throw Invalid.layout }
                    return Format(type: try string(refs.type), range: value.body)
                }
            }
            return visited.count == count ? result : nil
        } catch Invalid.layout {
            return nil
        }
    }
}
