import AppKit
import UniformTypeIdentifiers

/// Isolate promises and decoding from the UI and the capture worker. Do not
/// move AppKit pasteboard items between actors.
actor InspectorReader {
    static let shared = InspectorReader()

    struct Request {
        let name: String
        let generation: Int
        let item: Int
        let format: String
        let localDrag: Bool

        func fetch() -> (Data, Bool)? {
            autoreleasepool {
                guard !Task.isCancelled else { return nil }
                let board = NSPasteboard(name: .init(name))
                let type = NSPasteboard.PasteboardType(format)
                guard board.changeCount == generation, let items = board.pasteboardItems,
                      items.indices.contains(item), items[item].types.contains(type), !Task.isCancelled,
                      board.changeCount == generation, let data = items[item].data(forType: type),
                      board.changeCount == generation, !Task.isCancelled else { return nil }
                let concealed = items.contains { !MacClipboard.concealedTypes.isDisjoint(with: $0.types) }
                return (data, concealed)
            }
        }
    }

    func read(_ request: Request, page: Int) async -> InspectorPreview? {
        // AppKit calls an in-process drag provider synchronously and requires
        // that callback on the main thread. Decode its bytes here as usual.
        let value = request.localDrag ? await MainActor.run { request.fetch() } : request.fetch()
        guard let (data, concealed) = value, !Task.isCancelled else { return nil }
        return autoreleasepool {
            InspectorPreview(data: data, type: .init(request.format), page: page, concealed: concealed)
        }
    }
}

/// Only the rendered excerpts survive the user's request to inspect a representation.
struct InspectorPreview {
    static let textLimit = 48_000
    static let byteLimit = 4_096
    static let plistLimit = 256 * 1_024

    let title: String
    let decoded: String?
    let raw: String
    let byteCount: Int
    let artwork: InspectorArtwork?
    let concealed: Bool
    private(set) var destination: URL?

    init(data: Data, type: NSPasteboard.PasteboardType, page: Int = 1, concealed: Bool = false) {
        self.concealed = concealed
        byteCount = data.count
        raw = Self.hexDump(data)
        artwork = InspectorArtwork.render(data, type: type, page: page)
        if let artwork {
            title = artwork.isPDF ? "PDF" : settingsText("Image Preview")
            decoded = nil
            return
        }
        let uti = UTType(type.rawValue)
        let isPlist = uti?.conforms(to: .propertyList) == true || type.rawValue == "NSFilenamesPboardType"
            || data.starts(with: "bplist".utf8) || data.starts(with: "<plist".utf8)
            || (data.starts(with: "<?xml".utf8) && data.prefix(1024).range(of: Data("<plist".utf8)) != nil)
        if isPlist, data.count <= Self.plistLimit, let value = PlistExcerpt.render(data) {
            title = settingsText("Property List")
            decoded = value
        } else if !data.starts(with: "bplist".utf8),
                  type == .URL || type == .fileURL || uti?.conforms(to: .text) == true {
            let text = Self.text(data, type: type)
            decoded = text
            if (type == .URL || type == .fileURL), data.count <= Self.textLimit,
               !text.contains("\u{fffd}"), !text.contains("%00"), let url = URL(string: text, encodingInvalidCharacters: false) {
                if url.isFileURL, url.host?.isEmpty != false || url.host?.lowercased() == "localhost",
                   url.path.hasPrefix("/"), !url.path.utf8.contains(0), url.user == nil, url.port == nil,
                   url.query == nil, url.fragment == nil {
                    destination = url
                } else if type == .URL, ["http", "https"].contains(url.scheme?.lowercased()),
                          url.host?.isEmpty == false {
                    destination = url
                }
            }
            title = destination == nil ? settingsText("Text") : (destination?.isFileURL == true ? settingsText("File URL") : "URL")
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
