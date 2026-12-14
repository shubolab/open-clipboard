import ClipboardCore
import Foundation
import UniformTypeIdentifiers

struct QuickExclusionCandidate: Equatable, Sendable {
    enum Kind: Equatable, Sendable {
        case parentFolder, filename, pathContains, pasteboardType, images, text, sourceApp
    }

    let kind: Kind
    let value: String
    let isSelected: Bool

    static func candidates(for entry: ClipSummary, in store: HistoryStore) throws -> [Self]? {
        let advertisedTypes = try store.exclusionTypes(for: entry.id)
        let limit = ClipboardExclusionMatcher.maximumPasteNowTextBytes
        guard let sample = try store.exclusionSample(for: entry, maximumTextBytes: limit) else { return nil }
        var results: [Self] = []
        func add(_ kind: Kind, _ value: String) {
            guard !value.isEmpty, value.utf8.count <= ClipboardExclusionRule.maximumPatternBytes else { return }
            // Broad image rules and path fragments always need an explicit choice.
            let selected = kind != .images && kind != .pathContains && !results.contains(where: \.isSelected)
            results.append(Self(kind: kind, value: value, isSelected: selected))
        }

        // Use the same bounded UTF-8 sample as the matcher. Display titles and
        // database excerpts can differ from the data inspected on the next copy.
        let text = sample.firstUTF8.flatMap(ClipboardExclusionMatcher.pasteNowPlainText(utf8:))?
            .trimmingCharacters(in: .whitespacesAndNewlines)
        let path = filePath(in: sample.files, text: text)
        if let path {
            let file = URL(fileURLWithPath: path, isDirectory: false)
            let parent = PasteNowExclusionMatching.normalizedPattern(file.deletingLastPathComponent().path,
                                                                     kind: .filePathPrefix)
            if parent != "/" && parent != "~" { add(.parentFolder, parent) }
            let name = file.lastPathComponent.trimmingCharacters(in: .whitespacesAndNewlines)
            if name != "/" { add(.filename, filenamePattern(name)) }
            let normalized = PasteNowExclusionMatching.normalizedPattern(path, kind: .filePathContains)
            if normalized != parent { add(.pathContains, normalized) }
        }

        let types = advertisedTypes.isEmpty ? sample.itemTypes.flatMap { $0 } : advertisedTypes
        for type in privateTypes(in: types) { add(.pasteboardType, type) }
        if entry.kind == .image, sample.itemTypes.joined().contains(where: { UTType($0)?.conforms(to: .image) == true }) {
            add(.images, UTType.image.identifier)
        }
        if let text, text != path {
            add(.text, String(text.prefix(while: { !$0.isNewline }).prefix(120))
                .trimmingCharacters(in: .whitespacesAndNewlines))
        }
        if let id = entry.sourceBundleID, !id.contains(where: \.isWhitespace), id != "com.apple.is-remote-clipboard",
           id != "dev.openclipboard.app", id != Bundle.main.bundleIdentifier {
            add(.sourceApp, id)
        }
        return results
    }

    private static func filePath(in files: ClipboardPayload?, text: String?) -> String? {
        if let path = files.flatMap(ClipPresentation.firstFileURL)?.path, !path.isEmpty { return path }
        let paths = PasteNowExclusionMatching.pathCandidates([], plainText: text)
        return paths.count == 1 ? paths.first : nil
    }

    private static func filenamePattern(_ name: String) -> String {
        if name.hasPrefix("."), name.count >= 3 {
            let stem = name.dropFirst().prefix(while: \.isLetter)
            return stem.count >= 3 && stem.endIndex < name.endIndex ? ".\(stem)*" : name
        }
        let suffix = (name as NSString).pathExtension
        return suffix.isEmpty ? name : "*." + suffix
    }

    static func privateTypes(in advertisedTypes: [String]) -> [String] {
        var types: [String] = []
        for type in advertisedTypes {
            guard !type.isEmpty, type.utf8.count <= ClipboardExclusionRule.maximumPatternBytes,
                  !type.hasPrefix("dyn."), !type.hasPrefix("org.nspasteboard."),
                  !type.hasPrefix("CorePasteboardFlavorType"), !commonTypes.contains(type),
                  type.rangeOfCharacter(from: .controlCharacters) == nil,
                  type.rangeOfCharacter(from: .whitespacesAndNewlines.inverted) != nil,
                  !types.contains(type) else { continue }
            types.append(type)
            if types.count == 3 { break }
        }
        return types
    }

    // Match exact identifiers. Some app-specific formats also live under public.* and com.apple.*.
    private static let commonTypes: Set<String> = [
        "public.utf8-plain-text", "public.utf16-plain-text", "public.utf16-external-plain-text",
        "public.plain-text", "public.text", "public.rtf", "public.rtfd", "public.html", "public.xml",
        "public.url", "public.url-name", "public.file-url", "public.png", "public.tiff", "public.jpeg",
        "public.heic", "public.webp", "public.image", "public.pdf", "public.data", "public.item", "public.content",
        "com.apple.traditional-mac-plain-text", "com.apple.flat-rtfd", "com.apple.webarchive",
        "com.apple.cocoa.pasteboard.character-formatting", "com.apple.cocoa.pasteboard.paragraph-formatting",
        "com.apple.cocoa.pasteboard.color", "com.apple.pasteboard.promised-file-content-type",
        "com.apple.pasteboard.promised-file-url", "com.apple.finder.noderef", "com.apple.icns", "com.apple.pict",
        "NSStringPboardType", "NSFilenamesPboardType", "NSRTFPboardType", "NSRTFDPboardType",
        "NSTIFFPboardType", "NSHTMLPboardType", "NSURLPboardType", "NSColorPboardType",
        "Apple URL pasteboard type", "Apple Web Archive pasteboard type", "NeXT plain ascii pasteboard type",
        "NeXT Rich Text Format v1.0 pasteboard type", "NeXT TIFF v4.0 pasteboard type",
    ]
}
