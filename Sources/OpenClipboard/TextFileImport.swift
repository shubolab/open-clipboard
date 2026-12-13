import Foundation

enum TextFileImport {
    static let maximumLines = 10_000

    static func lines(at url: URL, maximumBytes: Int) throws -> [Substring] {
        guard try url.resourceValues(forKeys: [.isRegularFileKey]).isRegularFile == true else {
            throw CocoaError(.fileReadUnknown)
        }
        let input = try FileHandle(forReadingFrom: url)
        defer { try? input.close() }
        let data = try input.read(upToCount: maximumBytes + 1) ?? Data()
        guard data.count <= maximumBytes else { throw CocoaError(.fileReadTooLarge) }
        guard let text = String(data: data, encoding: .utf8) else {
            throw CocoaError(.fileReadInapplicableStringEncoding)
        }
        let lines = text.split(maxSplits: maximumLines, whereSeparator: \.isNewline)
        guard lines.count <= maximumLines else { throw TooManyLines() }
        return lines
    }

    private struct TooManyLines: LocalizedError {
        var errorDescription: String? { uiText("The file contains more than 10,000 text lines.") }
    }
}
