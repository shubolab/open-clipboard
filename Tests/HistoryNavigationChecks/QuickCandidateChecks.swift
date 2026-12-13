import ClipboardCore
import Foundation
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkQuickCandidates() throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: false,
                                                attributes: [.posixPermissions: 0o700])
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let plain = "public.utf8-plain-text"
        let app = "org.example.editor"
        func candidates(_ kind: ClipKind, _ formats: [(String, String)],
                        source: String? = nil, advertised: [String] = []) throws -> [QuickExclusionCandidate] {
            let representations = formats.map { ClipboardRepresentation(type: $0.0, data: Data($0.1.utf8)) }
            let draft = ClipDraft(kind: kind, title: "Custom title", text: "Indexed excerpt", sourceBundleID: source,
                                  payload: .init(items: [.init(representations: representations)]))
            let types = QuickExclusionCandidate.privateTypes(in: advertised)
            guard let id = try store.recordCaptured([draft], exclusionTypes: types).first,
                  let entry = try store.entry(for: id), let payload = try store.payload(for: id) else {
                throw CocoaError(.fileReadUnknown)
            }
            let storedTypes = try store.exclusionTypes(for: id)
            return QuickExclusionCandidate.candidates(for: entry, payload: payload, advertisedTypes: storedTypes)
        }

        let ignored = ["public.utf8-plain-text", "public.file-url", "public.png", "com.apple.flat-rtfd",
                       "org.nspasteboard.source", "dyn.example", "CorePasteboardFlavorType 0x12345678",
                       "NSFilenamesPboardType", "Apple URL pasteboard type", "", " ", "invalid\ntype",
                       String(repeating: "x", count: 1_025)]
        let advertised = ignored + ["org.example.marker", "org.example.marker", "public.example",
                                    "com.apple.example", "org.example.extra"]
        let types = QuickExclusionCandidate.privateTypes(in: advertised)
        try expect(types == ["org.example.marker", "public.example", "com.apple.example"],
                   "Private types keep their advertised order, first occurrence and three-item limit")
        let mixed = try candidates(.text, [(plain, "  \n  token  \nsecond line")], source: app, advertised: advertised)
        try expect(mixed.map(\.kind) == [.pasteboardType, .pasteboardType, .pasteboardType, .text, .sourceApp]
                   && mixed.map(\.value) == types + ["token", app] && mixed.filter(\.isSelected).map(\.value) == [types[0]],
                   "The first custom type takes precedence over the first nonempty line and source app")

        let path = FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Fixture/Report 1.tmp").path
        let file = try candidates(.file, [("public.file-url", URL(fileURLWithPath: path).absoluteString),
                                          ("public.png", "retained snapshot")], source: app, advertised: ["org.example.tag"])
        try expect(file.map(\.kind) == [.parentFolder, .filename, .pathContains, .pasteboardType, .sourceApp]
                   && file.map(\.value) == ["~/Fixture", "*.tmp", "~/Fixture/Report 1.tmp", "org.example.tag", app]
                   && file.filter(\.isSelected).map(\.kind) == [.parentFolder],
                   "File candidates use a portable parent folder, extension and path, without an image rule for a preview")
        let hidden = try candidates(.text, [(plain, "/.uuremote123.tmp")])
        try expect(hidden.map(\.kind) == [.filename, .pathContains] && hidden.first?.value == ".uuremote*"
                   && hidden.filter(\.isSelected).map(\.kind) == [.filename],
                   "Root folders are omitted and a generated dotfile suggests its stable prefix")
        let homeFile = try candidates(.text, [(plain, FileManager.default.homeDirectoryForCurrentUser.path + "/.gitignore")])
        try expect(homeFile.first == .init(kind: .filename, value: ".gitignore", isSelected: true),
                   "The home directory itself is never suggested as a folder to block")
        let many = try candidates(.text, [(plain, "/tmp/first\n/tmp/second")])
        try expect(many == [.init(kind: .text, value: "/tmp/first", isSelected: true)],
                   "Several path-like lines are treated as a text sample")

        let image = try candidates(.image, [("public.png", "image")], source: app)
        try expect(image == [.init(kind: .images, value: "public.image", isSelected: false),
                             .init(kind: .sourceApp, value: app, isSelected: true)],
                   "All images is never checked by default, even as the first candidate")
        let imported = try candidates(.image, [("public.png", "image"), ("org.example.tag", "metadata")])
        try expect(imported == [.init(kind: .pasteboardType, value: "org.example.tag", isSelected: true),
                                .init(kind: .images, value: "public.image", isSelected: false)],
                   "Older records without separate advertised types use stored representations")
        for invalid in ["", "  ", "dev.openclipboard.app", "com.apple.is-remote-clipboard"] {
            let blank = try candidates(.text, [(plain, " \n ")], source: invalid)
            try expect(blank.isEmpty, "Blank input, remote clipboard and own app do not create source candidates")
        }
        let long = try candidates(.text, [(plain, String(repeating: "剪", count: 150))])
        try expect(long == [.init(kind: .text, value: String(repeating: "剪", count: 120), isSelected: true)],
                   "A long first line is bounded by characters")
        let boundary = try candidates(.text, [(plain, String(repeating: " ", count: 65_535) + "剪贴板")])
        try expect(boundary.isEmpty, "Never offer a keyword outside the matcher's UTF-8 sample")
    }
}
