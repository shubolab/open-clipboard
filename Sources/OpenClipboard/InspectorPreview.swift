import AppKit
import UniformTypeIdentifiers

/// Only the rendered excerpts survive the user's request to inspect a representation.
struct InspectorPreview {
    static let textLimit = 48_000
    static let byteLimit = 4_096
    static let plistLimit = 256 * 1_024

    let title: String
    let decoded: String?
    let raw: String
    let byteCount: Int

    init(data: Data, type: NSPasteboard.PasteboardType) {
        byteCount = data.count
        raw = Self.hexDump(data)
        let uti = UTType(type.rawValue)
        let isPlist = uti?.conforms(to: .propertyList) == true || type.rawValue == "NSFilenamesPboardType"
            || data.starts(with: "bplist".utf8) || data.starts(with: "<plist".utf8)
            || (data.starts(with: "<?xml".utf8) && data.prefix(1024).range(of: Data("<plist".utf8)) != nil)
        if isPlist, data.count <= Self.plistLimit, let value = PlistExcerpt.render(data) {
            title = settingsText("Property List")
            decoded = value
        } else if !data.starts(with: "bplist".utf8),
                  type == .URL || type == .fileURL || uti?.conforms(to: .text) == true {
            title = settingsText("Text")
            decoded = Self.text(data, type: type)
        } else {
            title = settingsText("Raw Bytes")
            decoded = nil
        }
    }

    private static func text(_ data: Data, type: NSPasteboard.PasteboardType) -> String {
        let excerpt = data.prefix(textLimit)
        let hasBOM = excerpt.starts(with: [0xff, 0xfe]) || excerpt.starts(with: [0xfe, 0xff])
        let encoding: String.Encoding = hasBOM ? .utf16
            : type.rawValue.contains("utf16") ? .utf16LittleEndian : .utf8
        // Don't show a replacement character when the preview ends mid-scalar.
        let length = data.count > textLimit ? 3 : 0
        var text: String?
        for trim in 0...length {
            text = String(data: excerpt.dropLast(trim), encoding: encoding)
            if text != nil { break }
        }
        var value = text ?? String(decoding: excerpt, as: UTF8.self)
        if value.first == "\u{feff}" { value.removeFirst() }
        if excerpt.count < data.count { value += "\n\n" + settingsText("[Preview truncated]") }
        return value
    }

    private static func hexDump(_ data: Data) -> String {
        let bytes = Array(data.prefix(byteLimit))
        let digits = Array("0123456789ABCDEF".utf8)
        var output = [UInt8]()
        output.reserveCapacity(bytes.count * 6)
        for offset in stride(from: 0, to: bytes.count, by: 8) {
            let row = bytes[offset..<min(offset + 8, bytes.count)]
            for shift in [12, 8, 4, 0] { output.append(digits[(offset >> shift) & 15]) }
            output.append(32)
            for byte in row {
                output.append(32)
                output.append(digits[Int(byte >> 4)])
                output.append(digits[Int(byte & 15)])
            }
            output.append(contentsOf: repeatElement(32, count: 2 + 3 * (8 - row.count)))
            for byte in row { output.append((32...126).contains(byte) ? byte : 46) }
            output.append(10)
        }
        var text = String(decoding: output, as: UTF8.self)
        if bytes.count < data.count {
            text += "\n" + settingsText("Showing %lld of %lld bytes.", Int64(bytes.count), Int64(data.count))
        }
        return text
    }
}

/// Limit traversal as well as input bytes. Binary plists can reuse the same subtree many times.
/// Read only plist primitives, never instantiate archived classes or follow URLs.
private struct PlistExcerpt {
    private var output = ""
    private var remaining = InspectorPreview.textLimit
    private var nodes = 1_024
    private var truncated = false

    static func render(_ data: Data) -> String? {
        // The parser may otherwise reinterpret a broken binary header as an OpenStep string.
        var format = CFPropertyListFormat.openStepFormat
        guard let value = CFPropertyListCreateWithData(nil, data as CFData, 0, &format, nil)?.takeRetainedValue(),
              !data.starts(with: "bplist".utf8) || format == .binaryFormat_v1_0 else { return nil }
        var writer = PlistExcerpt()
        writer.write(value, depth: 0)
        if writer.truncated { writer.output += "\n\n" + settingsText("[Preview truncated]") }
        return writer.output
    }

    private mutating func append(_ text: String) {
        let prefix = text.utf8.prefix(remaining)
        output += String(decoding: prefix, as: UTF8.self)
        remaining -= prefix.count
        if remaining == 0 { truncated = true }
    }

    private mutating func write(_ value: AnyObject, depth: Int) {
        guard !truncated, nodes > 0, depth <= 16 else { truncated = true; return }
        nodes -= 1
        let indent = "\n" + String(repeating: "  ", count: depth)
        if let dictionary = value as? NSDictionary {
            guard dictionary.count <= 1_024 else { truncated = true; return }
            append("{")
            let keys = (dictionary.allKeys as? [String] ?? []).sorted()
            for (index, key) in keys.enumerated() {
                if truncated { return }
                append((index == 0 ? "" : ",") + indent + "  " + key.debugDescription + " = ")
                if let child = dictionary.object(forKey: key) { write(child as AnyObject, depth: depth + 1) }
            }
            append((keys.isEmpty ? "" : indent) + "}")
        } else if let array = value as? NSArray {
            append("[")
            for index in 0..<array.count {
                if truncated { return }
                append((index == 0 ? "" : ",") + indent + "  ")
                write(array.object(at: index) as AnyObject, depth: depth + 1)
            }
            append((array.count == 0 ? "" : indent) + "]")
        } else if let bytes = value as? NSData {
            append("<" + settingsText("%lld bytes", Int64(bytes.length)) + ">")
        } else if let string = value as? NSString {
            append(string.substring(to: min(remaining, string.length)).debugDescription)
        } else if CFGetTypeID(value) == CFBooleanGetTypeID() {
            append((value as? NSNumber)?.boolValue == true ? "true" : "false")
        } else if let number = value as? NSNumber {
            append(number.stringValue)
        } else if let date = value as? NSDate {
            append(date.description)
        }
    }
}
