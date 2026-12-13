import Foundation

enum ClipLink {
    static func url(for id: Int64) -> URL {
        URL(string: "openclipboard://clip/\(id)")!
    }

    static func id(from url: URL) -> Int64? {
        guard let parts = URLComponents(url: url, resolvingAgainstBaseURL: false),
              parts.scheme?.lowercased() == "openclipboard", parts.host?.lowercased() == "clip",
              parts.user == nil, parts.password == nil, parts.port == nil,
              parts.query == nil, parts.fragment == nil else { return nil }
        let path = parts.percentEncodedPath
        guard path.hasPrefix("/") else { return nil }
        return positiveID(path.dropFirst())
    }

    static func idQuery(for id: Int64) -> String { "id:\(id)" }

    static func id(fromQuery query: String) -> Int64? {
        let trimmed = query.trimmingCharacters(in: .whitespacesAndNewlines)
        guard trimmed.lowercased().hasPrefix("id:") else { return nil }
        return positiveID(trimmed.dropFirst(3))
    }

    static func markdown(title: String, destination: String) -> String? {
        let trimmed = destination.trimmingCharacters(in: .whitespacesAndNewlines)
        guard trimmed.utf8.count <= 8_192, !trimmed.contains(where: \.isWhitespace),
              let url = URL(string: trimmed), let scheme = url.scheme?.lowercased(),
              ["http", "https"].contains(scheme), url.host?.isEmpty == false else { return nil }
        var label = ""
        for character in title.split(whereSeparator: \.isNewline).joined(separator: " ") {
            if "\\[]!*_`~<>&".contains(character) { label.append("\\") }
            label.append(character)
        }
        let link = url.absoluteString
            .replacingOccurrences(of: "(", with: "%28")
            .replacingOccurrences(of: ")", with: "%29")
        return "[\(label)](\(link))"
    }

    private static func positiveID(_ raw: Substring) -> Int64? {
        guard !raw.isEmpty, raw.utf8.allSatisfy({ (48...57).contains($0) }),
              let id = Int64(raw), id > 0 else { return nil }
        return id
    }
}
