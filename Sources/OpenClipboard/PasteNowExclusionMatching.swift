import ClipboardCore
import Foundation

enum PasteNowExclusionMatching {
    private static let homeDirectory = FileManager.default.homeDirectoryForCurrentUser.path

    static func normalizedPattern(_ pattern: String, kind: PasteNowExclusions.Content.Kind) -> String {
        switch kind {
        case .filePathPrefix:
            return portablePath(pattern)
        case .filePathContains:
            let pattern = pattern.trimmingCharacters(in: .whitespacesAndNewlines)
            return isAbsolutePath(pattern) ? portablePath(pattern) : pattern
        case .fileNamePattern, .pasteboardType:
            return pattern.trimmingCharacters(in: .whitespacesAndNewlines)
        case .textContains, .textPrefix, .textRegex:
            return pattern
        }
    }

    static func directoryMatches(_ path: String, pattern: String, caseSensitive: Bool) -> Bool {
        let value = expandedPath(path)
        let directory = expandedPath(pattern)
        guard !directory.isEmpty else { return false }
        // Directory boundaries matter even when only the final component differs.
        let comparedPath = caseSensitive ? value : value.lowercased()
        let comparedDirectory = caseSensitive ? directory : directory.lowercased()
        let prefix = comparedDirectory == "/" ? "/" : comparedDirectory + "/"
        return comparedPath == comparedDirectory || comparedPath.hasPrefix(prefix)
    }

    static func pathContains(_ path: String, pattern: String, caseSensitive: Bool) -> Bool {
        let needle = isAbsolutePath(pattern) || pattern == "~" ? expandedPath(pattern) : pattern
        guard !needle.isEmpty else { return false }
        return expandedPath(path).range(of: needle, options: caseSensitive ? [] : [.caseInsensitive]) != nil
    }

    static func pathCandidates(_ paths: [String], plainText: String?) -> [String] {
        var candidates = paths.map(expandedPath).filter { !$0.isEmpty }
        plainText?.enumerateLines { line, _ in
            let candidate = line.trimmingCharacters(in: .whitespacesAndNewlines)
            guard isAbsolutePath(candidate) else { return }
            let path = expandedPath(candidate)
            if !path.isEmpty { candidates.append(path) }
        }
        return candidates
    }

    static func filenameExpression(_ pattern: String, caseSensitive: Bool) throws -> NSRegularExpression? {
        let pattern = pattern.trimmingCharacters(in: .whitespacesAndNewlines)
        guard pattern.contains("*") || pattern.contains("?") else { return nil }
        var expression = "^"
        for character in pattern {
            switch character {
            case "*": expression += ".*"
            case "?": expression += "."
            default: expression += NSRegularExpression.escapedPattern(for: String(character))
            }
        }
        expression += "$"
        return try NSRegularExpression(pattern: expression, options: caseSensitive ? [] : [.caseInsensitive])
    }

    static func filenameLiteralMatches(_ filename: String, pattern: String, caseSensitive: Bool) -> Bool {
        let pattern = pattern.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !pattern.isEmpty else { return false }
        let name = caseSensitive ? filename : filename.lowercased()
        let literal = caseSensitive ? pattern : pattern.lowercased()
        return literal.hasPrefix(".") ? name.hasSuffix(literal) : name == literal
    }

    private static func isAbsolutePath(_ value: String) -> Bool {
        value.hasPrefix("/") || value.hasPrefix("~/") || value.hasPrefix("file://")
    }

    private static func portablePath(_ value: String) -> String {
        let path = normalizedPath(value)
        if path == homeDirectory { return "~" }
        if path.hasPrefix(homeDirectory + "/") {
            return "~" + String(path.dropFirst(homeDirectory.count))
        }
        return path
    }

    private static func expandedPath(_ value: String) -> String {
        let path = normalizedPath(value)
        if path == "~" { return homeDirectory }
        if path.hasPrefix("~/") { return homeDirectory + String(path.dropFirst()) }
        return path
    }

    private static func normalizedPath(_ value: String) -> String {
        var path = value.trimmingCharacters(in: .whitespacesAndNewlines)
        if path.hasPrefix("file://"), let url = URL(string: path), url.isFileURL {
            path = standardizedURLPath(url.path)
        }
        if path.hasPrefix("/") || path.hasPrefix("~/") {
            while path != "/" && path.hasSuffix("/") { path.removeLast() }
        }
        return path
    }

    private static func standardizedURLPath(_ path: String) -> String {
        guard path.hasPrefix("/") else { return path }
        var components: [Substring] = []
        for component in path.split(separator: "/") {
            switch component {
            case ".": continue
            case "..": _ = components.popLast()
            default: components.append(component)
            }
        }
        return "/" + components.joined(separator: "/")
    }
}
