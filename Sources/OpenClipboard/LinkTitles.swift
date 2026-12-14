import ClipboardCore
import Darwin
import Foundation
import Network
import Security
import UniformTypeIdentifiers

enum LinkTitles {
    static let urlName = "public.url-name"
    static let maximumURLNameBytes = 8_192
    static let webURLsWithTitles = [
        "WebURLsWithTitlesPboardType",
        "dyn.ah62d4rv4gu8zs3pcnzme2641rf4guzdmsv0gn64uqm10c6xenv61a3k",
    ]
    private static let urlType = "public.url"
    static let maximumWebKitBytes = 32_768
    private static let maximumIndexBytes = 128 * 1_024
    private static let maximumGroupBytes = 1_048_576

    struct LinkGroup {
        // Native items can carry a description distinct from the URL name.
        // Keep it for search even though only one title is shown in the menu.
        let descriptions: [Int: String]
        init(links: [(url: String, title: String)]?, descriptions: [Int: String] = [:]) {
            self.links = links
            self.descriptions = descriptions
        }

        // A damaged or oversized list is still a group. Falling back to its
        // public.url alternative would silently keep only the first bookmark.
        let links: [(url: String, title: String)]?

        var text: String? {
            guard let links else { return nil }
            var result = ""
            for (index, link) in links.enumerated() {
                let name = LinkTitles.polished(link.title, limit: LinkTitles.maximumWebKitBytes)
                for field in [name == link.url ? nil : name, descriptions[index], link.url].compactMap({ $0 }) {
                    if !result.isEmpty { result.append("\n") }
                    result.append(field)
                }
            }
            return result
        }

        func preferredIndex(for query: String?) -> Int? {
            guard let query, let links else { return nil }
            let terms = HistoryStore.searchTerms(query).prefix(16).map(String.init)
            guard !terms.isEmpty else { return nil }
            var best: Int?
            var score = 0
            let options: String.CompareOptions = [.caseInsensitive, .diacriticInsensitive, .widthInsensitive]
            let locale = Locale(identifier: "en_US_POSIX")
            for (index, link) in links.enumerated() {
                let fields = [link.title, link.url, descriptions[index] ?? ""]
                let hits = terms.reduce(0) { count, term in
                    count + (fields.contains { $0.range(of: term, options: options, locale: locale) != nil } ? 1 : 0)
                }
                if hits > score {
                    best = index
                    score = hits
                    if score == terms.count { break }
                }
            }
            return best
        }

        var destinations: [(title: String, url: URL)]? {
            guard let links else { return nil }
            var result: [(String, URL)] = []
            for link in links {
                guard !link.url.contains(where: \.isWhitespace), let url = URL(string: link.url),
                      let scheme = url.scheme?.lowercased(), scheme == "http" || scheme == "https",
                      url.host?.isEmpty == false else { return nil }
                result.append((LinkTitles.polished(link.title) ?? url.host ?? link.url, url))
            }
            return result
        }
    }

    static func webKitGroup(in payload: ClipboardPayload) -> LinkGroup? {
        guard payload.items.count == 1, let item = payload.items.first,
              item.representations.contains(where: { webURLsWithTitles.contains($0.type) }) else { return nil }
        guard let links = webKitLinks(in: item), !links.isEmpty else { return LinkGroup(links: nil) }
        guard links.count > 1 else { return nil }
        // Binary plists can reference the same string repeatedly. Bound the
        // expanded text as well as the encoded representation.
        let size = links.reduce(0) { $0 + $1.url.utf8.count + $1.title.utf8.count }
        return LinkGroup(links: size <= maximumWebKitBytes ? links : nil)
    }

    /// A malformed group is distinct from a single link. Never use the
    /// compatibility URL of the first item as the destination of the group.
    static func linkGroup(in payload: ClipboardPayload) -> LinkGroup? {
        guard payload.items.count > 1 else { return webKitGroup(in: payload) }
        let invalid = LinkGroup(links: nil)
        guard payload.items.count <= 128 else { return invalid }
        var links: [(url: String, title: String)] = []
        var descriptions: [Int: String] = [:]
        var remaining = maximumGroupBytes
        for item in payload.items {
            let single = ClipboardPayload(items: [item])
            if let group = webKitGroup(in: single) {
                guard let members = group.links, members.count <= 128 - links.count else { return invalid }
                for member in members {
                    remaining -= member.url.utf8.count + member.title.utf8.count + 2
                    guard remaining >= 0 else { return invalid }
                    links.append(member)
                }
                continue
            }
            let native = item.representations.first { $0.type == urlType }
            if let native, native.data.isEmpty || native.data.count > 8_192 { return invalid }
            let plain = item.representations.first { $0.type == "public.utf8-plain-text" }
                ?? (native == nil ? item.representations.first {
                    $0.type != urlName && UTType($0.type)?.conforms(to: .plainText) == true
                } : nil)
            let description = plain.flatMap {
                $0.data.count <= maximumURLNameBytes ? decodeString($0.data) : nil
            }
            guard links.count < 128,
                  let value = destination(in: single) ?? description,
                  !value.isEmpty, value.utf8.count <= 8_192 else { return invalid }
            let label = description.flatMap {
                $0 == value ? nil : polished($0, limit: maximumURLNameBytes)
            }
            let title = nativeTitle(in: single, for: value, limit: maximumURLNameBytes) ?? label ?? ""
            if let label, label != title { descriptions[links.count] = label }
            remaining -= value.utf8.count + title.utf8.count + (descriptions[links.count]?.utf8.count ?? 0) + 3
            guard remaining >= 0 else { return invalid }
            links.append((value, title))
        }
        let result = LinkGroup(links: links, descriptions: descriptions)
        guard result.destinations != nil else { return invalid }
        return result
    }

    static func indexedGroupText(in payload: ClipboardPayload) -> String? {
        // The full capture path also indexes long compatibility text. Don't
        // replace it with the smaller menu projection when saving the clip.
        if payload.items.count > 1, payload.items.contains(where: { item in
            item.representations.contains { $0.type == "public.utf8-plain-text" && $0.data.count > maximumURLNameBytes }
        }) { return nil }
        guard let text = linkGroup(in: payload)?.text, text.utf8.count <= maximumIndexBytes else { return nil }
        return text
    }

    static let maximumMarkdownBytes = 32 * 1_024 * 1_024

    static func markdown(for payload: ClipboardPayload, title: String,
                         maximumBytes: Int = maximumMarkdownBytes) -> String? {
        guard !payload.items.isEmpty else { return nil }
        var result = ""
        func append(_ line: String) -> Bool {
            let separator = result.isEmpty ? 0 : 1
            guard line.utf8.count + separator <= maximumBytes - result.utf8.count else { return false }
            if separator > 0 { result.append("\n") }
            result.append(line)
            return true
        }
        for item in payload.items {
            // A WebKit list replaces the compatibility URL on its own pasteboard item only.
            let single = ClipboardPayload(items: [item])
            if let group = webKitGroup(in: single) {
                guard let links = group.links else { return nil }
                for link in links {
                    let label = polished(link.title, limit: maximumWebKitBytes) ?? link.url
                    guard let line = ClipLink.markdown(title: label, destination: link.url), append(line) else { return nil }
                }
                continue
            }
            guard let url = destination(in: single) ?? ClipPresentation.plainText(single) else { return nil }
            let label = payload.items.count == 1
                ? title : nativeTitle(in: single, for: url, limit: maximumWebKitBytes) ?? url
            guard let line = ClipLink.markdown(title: label, destination: url), append(line) else { return nil }
        }
        return result
    }

    static func destination(in payload: ClipboardPayload) -> String? {
        for representation in payload.items.lazy.flatMap(\.representations) where representation.type == urlType {
            if let destination = decodeString(representation.data), !destination.isEmpty { return destination }
        }
        for item in payload.items {
            if let links = webKitLinks(in: item), let destination = links.first?.url { return destination }
        }
        return nil
    }

    static func nativeTitle(in payload: ClipboardPayload, for destination: String?, limit: Int = 120) -> String? {
        guard let destination else { return nil }
        for item in payload.items {
            let direct = item.representations.first { $0.type == urlType }.flatMap { decodeString($0.data) }
            let links = webKitLinks(in: item)
            if direct == destination || (direct == nil && links?.first?.url == destination),
               let representation = item.representations.first(where: { $0.type == urlName }),
               representation.data.count <= maximumURLNameBytes, let value = decodeString(representation.data),
               let title = polished(value, limit: limit), title != destination {
                return title
            }
            if let value = links?.first(where: { $0.url == destination })?.title,
               let title = polished(value, limit: limit), title != destination {
                return title
            }
        }
        return nil
    }

    static func lookupURL(for draft: ClipDraft) -> URL? {
        guard draft.kind == .link, draft.payload.items.count == 1,
              webKitGroup(in: draft.payload) == nil,
              !ClipReference.isConcealed(draft.payload) else { return nil }
        let link = destination(in: draft.payload) ?? draft.text
        guard let link else { return nil }
        let candidate = link.trimmingCharacters(in: .whitespacesAndNewlines)
        // The existing capture title can be the URL itself (or its 120-character display prefix).
        // An actual text or browser title takes priority over a remote lookup.
        guard draft.title == String(candidate.prefix(120)),
              nativeTitle(in: draft.payload, for: candidate) == nil,
              let request = LinkTitleRequest(candidate) else { return nil }
        return request.url
    }

    static func polished(_ source: String, limit: Int = 120) -> String? {
        let scalars = source.unicodeScalars.prefix(max(4_096, limit)).filter {
            let value = $0.value
            guard !(0x202A...0x202E).contains(value), !(0x2066...0x2069).contains(value),
                  value != 0x200E, value != 0x200F, value != 0x061C else { return false }
            return $0.properties.generalCategory != .control || CharacterSet.whitespacesAndNewlines.contains($0)
        }
        let title = String(String.UnicodeScalarView(scalars)).split(whereSeparator: \.isWhitespace)
            .joined(separator: " ")
        guard !title.isEmpty else { return nil }
        return String(title.prefix(limit))
    }

    private static func webKitLinks(in item: ClipboardItem) -> [(url: String, title: String)]? {
        guard let representation = item.representations.first(where: { webURLsWithTitles.contains($0.type) }),
              representation.data.count <= maximumWebKitBytes,
              let arrays = (try? PropertyListSerialization.propertyList(from: representation.data, format: nil)) as? [[String]],
              arrays.count == 2, arrays[0].count == arrays[1].count, arrays[0].count <= 128 else { return nil }
        return Array(zip(arrays[0], arrays[1]))
    }

    private static func decodeString(_ data: Data) -> String? {
        String(data: data, encoding: .utf8) ?? String(data: data, encoding: .utf16)
    }
}

// Restricted to anonymous HTTPS pages; no arbitrary ports, redirects, or URL query credentials.
struct LinkTitleRequest: Sendable {
    let url: URL
    let host: String
    let path: String

    init?(_ string: String) {
        guard string.utf8.count <= 768, !string.contains(where: \.isWhitespace),
              let parts = URLComponents(string: string),
              parts.scheme?.lowercased() == "https", let url = parts.url,
              parts.user == nil, parts.password == nil, parts.query == nil, parts.fragment == nil,
              parts.port == nil || parts.port == 443,
              let host = parts.percentEncodedHost?.lowercased(),
              Self.isPublicHostName(host) else { return nil }
        let path = parts.percentEncodedPath.isEmpty ? "/" : parts.percentEncodedPath
        guard path.hasPrefix("/"), path.utf8.allSatisfy({ (0x21...0x7E).contains($0) }),
              let decodedPath = path.removingPercentEncoding, !decodedPath.hasPrefix("//"),
              decodedPath.unicodeScalars.allSatisfy({ $0.value >= 0x20 && $0.value != 0x7F && $0.value != 0x5C })
        else { return nil }
        self.url = url
        self.host = host
        self.path = path
    }

    private static func isPublicHostName(_ host: String) -> Bool {
        guard host.utf8.count <= 253 else { return false }
        let labels = host.split(separator: ".", omittingEmptySubsequences: false)
        guard labels.count >= 2, let suffix = labels.last, suffix.utf8.count >= 2,
              suffix.utf8.first.map({ (97...122).contains($0) }) == true,
              !["local", "localhost", "internal", "lan", "home", "corp", "arpa", "test", "invalid", "onion"].contains(suffix)
        else { return false }
        return labels.allSatisfy { label in
            (1...63).contains(label.utf8.count) && label.first != "-" && label.last != "-"
                && label.utf8.allSatisfy { (97...122).contains($0) || (48...57).contains($0) || $0 == 45 }
        }
    }
}

enum LinkTitleResolver {
    private static let resolverQueue = DispatchQueue(label: "dev.openclipboard.link-title-dns", qos: .utility)

    static func fetch(_ url: URL) async -> String? {
        guard let request = LinkTitleRequest(url.absoluteString), !Task.isCancelled else { return nil }
        let endpoint = await withCheckedContinuation { continuation in
            resolverQueue.async { continuation.resume(returning: resolvePublicAddress(request.host)) }
        }
        guard let endpoint, !Task.isCancelled else { return nil }
        let connection = LinkTitleConnection(request: request, host: endpoint)
        return await withTaskCancellationHandler {
            await withCheckedContinuation { connection.start($0) }
        } onCancel: {
            connection.cancel()
        }
    }

    // Connect to the validated literal address, not the domain. This closes DNS re-resolution
    // between this check and the request. TLS still verifies the original hostname below.
    private static func resolvePublicAddress(_ host: String) -> NWEndpoint.Host? {
        var hints = addrinfo()
        hints.ai_family = AF_UNSPEC
        hints.ai_socktype = SOCK_STREAM
        hints.ai_protocol = IPPROTO_TCP
        var results: UnsafeMutablePointer<addrinfo>?
        guard getaddrinfo(host + ".", nil, &hints, &results) == 0, let results else { return nil }
        defer { freeaddrinfo(results) }

        var candidate: NWEndpoint.Host?
        var current: UnsafeMutablePointer<addrinfo>? = results
        while let entry = current?.pointee {
            if entry.ai_family == AF_INET, let address = entry.ai_addr {
                guard entry.ai_addrlen >= MemoryLayout<sockaddr_in>.size else { return nil }
                var value = address.withMemoryRebound(to: sockaddr_in.self, capacity: 1) { $0.pointee.sin_addr }
                let data = Data(bytes: &value, count: MemoryLayout<in_addr>.size)
                guard isRoutableAddress(data), let ip = IPv4Address(data) else { return nil }
                if candidate == nil { candidate = .ipv4(ip) }
            } else if entry.ai_family == AF_INET6, let address = entry.ai_addr {
                guard entry.ai_addrlen >= MemoryLayout<sockaddr_in6>.size else { return nil }
                var value = address.withMemoryRebound(to: sockaddr_in6.self, capacity: 1) { $0.pointee.sin6_addr }
                let data = Data(bytes: &value, count: MemoryLayout<in6_addr>.size)
                guard isRoutableAddress(data), let ip = IPv6Address(data) else { return nil }
                if candidate == nil { candidate = .ipv6(ip) }
            }
            current = entry.ai_next
        }
        return candidate
    }

    static func isRoutableAddress(_ data: Data) -> Bool {
        let bytes = Array(data)
        switch bytes.count {
        case 4:
            let (a, b, c) = (bytes[0], bytes[1], bytes[2])
            if a == 0 || a == 10 || a == 127 || a >= 224 { return false }
            switch a {
            case 100: return !(64...127).contains(b)
            case 169: return b != 254
            case 172: return !(16...31).contains(b)
            case 192: return !(b == 168 || (b == 0 && (c == 0 || c == 2)) || (b == 88 && c == 99))
            case 198: return !(b == 18 || b == 19 || (b == 51 && c == 100))
            case 203: return !(b == 0 && c == 113)
            default: return true
            }
        case 16:
            guard bytes[0] & 0xE0 == 0x20 else { return false }
            if bytes[0] == 0x20, bytes[1] == 0x02 { return false }
            if bytes[0] == 0x20, bytes[1] == 0x01 {
                // IETF protocol assignments and documentation networks.
                return bytes[2] >= 0x02 && !(bytes[2] == 0x0D && bytes[3] == 0xB8)
            }
            return !(bytes[0] == 0x3F && bytes[1] & 0xF0 == 0xF0)
        default:
            return false
        }
    }
}

private final class LinkTitleConnection: @unchecked Sendable {
    private let queue = DispatchQueue(label: "dev.openclipboard.link-title-request", qos: .utility)
    private let connection: NWConnection
    private let request: LinkTitleRequest
    private var continuation: CheckedContinuation<String?, Never>?
    private var buffer = Data()
    private var finished = false

    init(request: LinkTitleRequest, host: NWEndpoint.Host) {
        self.request = request
        let tls = NWProtocolTLS.Options()
        let options = tls.securityProtocolOptions
        sec_protocol_options_set_min_tls_protocol_version(options, .TLSv12)
        request.host.withCString { sec_protocol_options_set_tls_server_name(options, $0) }
        sec_protocol_options_set_verify_block(options, { _, trust, complete in
            let verification = sec_trust_copy_ref(trust).takeRetainedValue()
            let policy = SecPolicyCreateSSL(true, request.host as CFString)
            guard SecTrustSetPolicies(verification, policy) == errSecSuccess else { complete(false); return }
            SecTrustSetNetworkFetchAllowed(verification, false)
            complete(SecTrustEvaluateWithError(verification, nil))
        }, queue)
        connection = NWConnection(host: host, port: .https, using: NWParameters(tls: tls))
    }

    func start(_ continuation: CheckedContinuation<String?, Never>) {
        queue.async {
            guard !self.finished else { continuation.resume(returning: nil); return }
            self.continuation = continuation
            self.connection.stateUpdateHandler = { [weak self] state in
                switch state {
                case .ready: self?.sendRequest()
                case .failed, .cancelled: self?.finish(nil)
                default: break
                }
            }
            self.connection.start(queue: self.queue)
            self.queue.asyncAfter(deadline: .now() + 4) { [weak self] in self?.finish(nil) }
        }
    }

    func cancel() { queue.async { self.finish(nil) } }

    private func sendRequest() {
        let headers = [
            "GET \(request.path) HTTP/1.0",
            "Host: \(request.host)",
            "Accept: text/html, application/xhtml+xml",
            "Accept-Encoding: identity",
            "Connection: close",
        ].joined(separator: "\r\n")
        connection.send(content: Data((headers + "\r\n\r\n").utf8), completion: .contentProcessed { [weak self] error in
            if error == nil { self?.receive() } else { self?.finish(nil) }
        })
    }

    private func receive() {
        guard !finished, buffer.count < LinkTitleResponse.limit else { finish(nil); return }
        connection.receive(minimumIncompleteLength: 1, maximumLength: min(4_096, LinkTitleResponse.limit - buffer.count)) {
            [weak self] data, _, complete, error in
            guard let self, !self.finished else { return }
            if let data { self.buffer.append(data) }
            switch LinkTitleResponse.parse(self.buffer) {
            case .found(let title): self.finish(title)
            case .unsupported: self.finish(nil)
            case .needMore:
                if complete || error != nil { self.finish(nil) } else { self.receive() }
            }
        }
    }

    private func finish(_ title: String?) {
        guard !finished else { return }
        finished = true
        connection.stateUpdateHandler = nil
        connection.cancel()
        let result = continuation
        continuation = nil
        result?.resume(returning: title)
    }
}

enum LinkTitleResponse {
    static let limit = 65_536
    private static let headerLimit = 8_192

    enum Result: Equatable { case found(String), needMore, unsupported }

    static func parse(_ data: Data) -> Result {
        guard data.count <= limit else { return .unsupported }
        guard let headerEnd = data.range(of: Data([13, 10, 13, 10])) else {
            return data.count >= headerLimit ? .unsupported : .needMore
        }
        guard data.distance(from: data.startIndex, to: headerEnd.lowerBound) <= headerLimit,
              let header = String(data: data[..<headerEnd.lowerBound], encoding: .isoLatin1) else { return .unsupported }

        let lines = header.components(separatedBy: "\r\n")
        let statusLine = lines.first?.split(separator: " ") ?? []
        guard statusLine.count >= 2, statusLine[0].hasPrefix("HTTP/1."), statusLine[1] == "200" else { return .unsupported }

        var fields: [String: String] = [:]
        for line in lines.dropFirst() {
            let field = line.split(separator: ":", maxSplits: 1)
            if field.count == 2 { fields[field[0].lowercased()] = field[1].trimmingCharacters(in: .whitespaces) }
        }
        let contentType = fields["content-type"]?.lowercased().split(separator: ";") ?? []
        guard let mime = contentType.first?.trimmingCharacters(in: .whitespaces),
              ["text/html", "application/xhtml+xml"].contains(mime),
              (fields["content-encoding"] ?? "identity").lowercased() == "identity" else { return .unsupported }
        let body = Data(data[headerEnd.upperBound...])
        let html: Data
        switch fields["transfer-encoding"]?.lowercased() {
        case nil, "identity": html = body
        case "chunked":
            guard let decoded = chunkedPrefix(body) else { return .unsupported }
            html = decoded
        default: return .unsupported
        }
        let charset = contentType.dropFirst().compactMap { parameter -> String? in
            let pair = parameter.split(separator: "=", maxSplits: 1)
            guard pair.count == 2, pair[0].trimmingCharacters(in: .whitespaces) == "charset" else { return nil }
            return pair[1].trimmingCharacters(in: CharacterSet(charactersIn: " \"'"))
        }.first
        let document: String
        if let charset {
            let encoding = CFStringConvertIANACharSetNameToEncoding(charset as CFString)
            let raw = CFStringConvertEncodingToNSStringEncoding(encoding)
            document = String(data: html, encoding: String.Encoding(rawValue: raw)) ?? String(decoding: html, as: UTF8.self)
        } else {
            document = String(decoding: html, as: UTF8.self)
        }
        if let title = HTMLTitle.parse(document) { return .found(title) }
        return .needMore
    }

    private static func chunkedPrefix(_ bytes: Data) -> Data? {
        let separator = Data([13, 10])
        var output = Data()
        var cursor = bytes.startIndex
        while cursor < bytes.endIndex {
            guard let end = bytes.range(of: separator, in: cursor..<bytes.endIndex) else { return output }
            guard end.lowerBound - cursor <= 256,
                  let line = String(data: bytes[cursor..<end.lowerBound], encoding: .ascii),
                  let size = line.split(separator: ";").first.flatMap({ Int($0, radix: 16) }), size >= 0 else { return nil }
            if size == 0 { return output }
            cursor = end.upperBound
            let available = min(size, bytes.endIndex - cursor)
            output.append(bytes[cursor..<(cursor + available)])
            if available < size { return output }
            cursor += size
            if bytes.endIndex - cursor < 2 { return output }
            guard bytes[cursor] == 13, bytes[cursor + 1] == 10 else { return nil }
            cursor += 2
        }
        return output
    }
}

private enum HTMLTitle {
    static func parse(_ html: String) -> String? {
        var cursor = html.startIndex
        while let opening = html[cursor...].firstIndex(of: "<") {
            if html[opening...].hasPrefix("<!--") {
                guard let close = html.range(of: "-->", range: opening..<html.endIndex) else { return nil }
                cursor = close.upperBound
                continue
            }
            guard let tag = tag(in: html, at: opening) else { return nil }
            cursor = tag.end
            switch tag.name {
            case "body", "/head": return nil
            case "title":
                guard let end = closeTag("title", in: html, after: cursor),
                      html.distance(from: cursor, to: end.start) <= 4_096 else { return nil }
                return LinkTitles.polished(decodeEntities(String(html[cursor..<end.start])))
            case "script", "style", "template", "noscript":
                guard let end = closeTag(tag.name, in: html, after: cursor) else { return nil }
                cursor = end.end
            default: break
            }
        }
        return nil
    }

    private static func tag(in html: String, at start: String.Index) -> (name: String, end: String.Index)? {
        let nameStart = html.index(after: start)
        var cursor = nameStart
        if cursor < html.endIndex, html[cursor] == "/" { cursor = html.index(after: cursor) }
        while cursor < html.endIndex {
            let char = html[cursor]
            if char.isWhitespace || char == "/" || char == ">" { break }
            cursor = html.index(after: cursor)
        }
        let name = html[nameStart..<cursor].lowercased()
        var quote: Character?
        while cursor < html.endIndex {
            let char = html[cursor]
            cursor = html.index(after: cursor)
            if let quoted = quote {
                if char == quoted { quote = nil }
            } else if char == "\"" || char == "'" {
                quote = char
            } else if char == ">" {
                return (name, cursor)
            }
        }
        return nil
    }

    private static func closeTag(_ name: String, in html: String, after start: String.Index) -> (start: String.Index, end: String.Index)? {
        let closing = "/\(name)"
        var cursor = start
        while let match = html.range(of: "<" + closing, options: [.caseInsensitive, .literal], range: cursor..<html.endIndex) {
            if let parsed = tag(in: html, at: match.lowerBound), parsed.name == closing {
                return (match.lowerBound, parsed.end)
            }
            cursor = match.upperBound
        }
        return nil
    }

    private static func decodeEntities(_ input: String) -> String {
        let named: [String: String] = [
            "amp": "&", "lt": "<", "gt": ">", "quot": "\"", "apos": "'", "nbsp": " ",
            "mdash": "—", "ndash": "–", "hellip": "…", "laquo": "«", "raquo": "»",
            "lsquo": "‘", "rsquo": "’", "ldquo": "“", "rdquo": "”", "middot": "·",
            "copy": "©", "reg": "®", "trade": "™",
        ]
        var output = ""
        var cursor = input.startIndex
        while cursor < input.endIndex {
            if input[cursor] == "&" {
                let start = input.index(after: cursor)
                let nearby = input[start...].prefix(14)
                if let end = nearby.firstIndex(of: ";") {
                    let entity = String(input[start..<end])
                    let decoded: String?
                    if entity.lowercased().hasPrefix("#x"), let value = UInt32(entity.dropFirst(2), radix: 16),
                       let scalar = UnicodeScalar(value) {
                        decoded = String(scalar)
                    } else if entity.hasPrefix("#"), let value = UInt32(entity.dropFirst()),
                              let scalar = UnicodeScalar(value) {
                        decoded = String(scalar)
                    } else {
                        decoded = named[entity]
                    }
                    if let decoded {
                        output += decoded
                        cursor = input.index(after: end)
                        continue
                    }
                }
            }
            output.append(input[cursor])
            cursor = input.index(after: cursor)
        }
        return output
    }
}
