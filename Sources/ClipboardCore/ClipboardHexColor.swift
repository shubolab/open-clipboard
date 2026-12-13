import Foundation

public struct ClipboardHexColor: Equatable, Sendable {
    public let red: UInt8
    public let green: UInt8
    public let blue: UInt8
    public let alpha: UInt8

    private static let recognition = try? NSRegularExpression(pattern: #"^#?([0-9a-fA-F]{6})$"#)

    public init(red: UInt8, green: UInt8, blue: UInt8, alpha: UInt8 = 255) {
        self.red = red
        self.green = green
        self.blue = blue
        self.alpha = alpha
    }

    /// Parses six-digit RGB and the marked shorthand and alpha forms stored in older history.
    public init?(text: String) {
        let token = text.trimmingCharacters(in: .whitespacesAndNewlines)
        let hasPrefix = token.utf8.first == 35
        let digits = token.utf8.dropFirst(hasPrefix ? 1 : 0)
        guard hasPrefix || digits.count == 6 else { return nil }
        self.init(digits: digits)
    }

    public static func recognized(in text: String) -> Self? {
        // The end anchor permits a single terminal line break, which can use three UTF-8 bytes.
        let maximumBytes = 10
        guard text.utf8.prefix(maximumBytes + 1).count <= maximumBytes,
              let match = recognition?.firstMatch(in: text, range: NSRange(text.startIndex..., in: text)),
              let digits = Range(match.range(at: 1), in: text) else { return nil }
        return Self(digits: text[digits].utf8)
    }

    public var hexString: String {
        let rgb = String(format: "#%02X%02X%02X", red, green, blue)
        return alpha == 255 ? rgb : rgb + String(format: "%02X", alpha)
    }

    private init?(digits: Substring.UTF8View) {
        let count = digits.count
        guard [3, 4, 6, 8].contains(count) else { return nil }

        var value: UInt32 = 0
        for byte in digits {
            let digit: UInt8
            switch byte {
            case 48...57: digit = byte - 48
            case 65...70: digit = byte - 65 + 10
            case 97...102: digit = byte - 97 + 10
            default: return nil
            }
            value = (value << 4) | UInt32(digit)
        }

        if count <= 4 {
            let rgb = count == 4 ? value >> 4 : value
            self.init(red: Self.expandNibble(rgb >> 8), green: Self.expandNibble(rgb >> 4),
                      blue: Self.expandNibble(rgb), alpha: count == 4 ? Self.expandNibble(value) : 255)
        } else {
            let rgb = count == 8 ? value >> 8 : value
            self.init(red: UInt8(truncatingIfNeeded: rgb >> 16), green: UInt8(truncatingIfNeeded: rgb >> 8),
                      blue: UInt8(truncatingIfNeeded: rgb), alpha: count == 8 ? UInt8(truncatingIfNeeded: value) : 255)
        }
    }

    private static func expandNibble(_ value: UInt32) -> UInt8 {
        UInt8(value & 0xF) * 17
    }
}
