import CSQLite
import Foundation

extension SQLiteConnection {
    func installPasteNowTextMatcher() throws {
        try check(sqlite3_create_function_v2(handle, "openclipboard_pastenow_match", 6, SQLITE_UTF8 | SQLITE_DETERMINISTIC,
                                             nil, { context, count, arguments in
            guard let context, count == 6, let arguments else { return }
            #if canImport(Darwin)
            let result = autoreleasepool { PasteNowTextMatcher.matches(arguments) }
            #else
            let result = PasteNowTextMatcher.matches(arguments)
            #endif
            sqlite3_result_int(context, result ? 1 : 0)
        }, nil, nil, nil))
    }
}

private enum PasteNowTextMatcher {
    static func matches(_ arguments: UnsafeMutablePointer<OpaquePointer?>) -> Bool {
        let fileSuffix = sqlite3_value_int(arguments[0]) != 0
        guard let needle = text(arguments[1]), !needle.isEmpty else { return false }

        let subject: (body: String?, isFileURL: Bool)
        if sqlite3_value_type(arguments[3]) == SQLITE_NULL || sqlite3_value_int(arguments[3]) == 2 {
            guard let bytes = sqlite3_value_blob(arguments[5]),
                  let payload = try? HistoryStore.decodePayload(Data(bytes: bytes, count: Int(sqlite3_value_bytes(arguments[5])))) else {
                return false
            }
            subject = HistoryStore.pasteNowLocalSubject(payload)
        } else {
            subject = (text(arguments[4]), sqlite3_value_int(arguments[2]) != 0)
        }
        guard !fileSuffix || subject.isFileURL, let raw = subject.body else { return false }
        let body = cStringPrefix(raw) as NSString
        var options: NSString.CompareOptions = [.caseInsensitive, .widthInsensitive, .literal]
        if fileSuffix { options.formUnion([.backwards, .anchored]) }
        return body.range(of: needle, options: options, range: NSRange(location: 0, length: body.length), locale: nil).location != NSNotFound
    }

    private static func text(_ value: OpaquePointer?) -> String? {
        guard let bytes = sqlite3_value_text(value) else { return nil }
        let buffer = UnsafeBufferPointer(start: bytes, count: Int(sqlite3_value_bytes(value)))
        return String(decoding: buffer.prefix(while: { $0 != 0 }), as: UTF8.self)
    }

    private static func cStringPrefix(_ text: String) -> String {
        guard let end = text.utf8.firstIndex(of: 0) else { return text }
        return String(decoding: text.utf8[..<end], as: UTF8.self)
    }
}
