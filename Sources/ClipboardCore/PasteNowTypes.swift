import CSQLite
import Foundation
#if canImport(ImageIO)
import ImageIO
#endif
#if canImport(UniformTypeIdentifiers)
import UniformTypeIdentifiers
#endif

struct PasteNowTypes {
    let primary: String
    let secondary: String?
}

extension HistoryStore {
    static let pasteNowTypeSchema = """
        CREATE TABLE IF NOT EXISTS clip_pastenow_types (
            clip_id INTEGER PRIMARY KEY REFERENCES clips(id) ON DELETE CASCADE,
            primary_type TEXT,
            secondary_type TEXT,
            imported INTEGER NOT NULL CHECK (imported IN (0, 1)),
            file_image_checked INTEGER NOT NULL DEFAULT 0,
            CHECK (primary_type IS NOT NULL OR (imported = 0 AND secondary_type IS NULL))
        );
        """

    func installPasteNowTypes() throws {
        try transaction {
            try connection.execute(Self.pasteNowTypeSchema)
            let hasFileImageColumn = try connection.scalar("""
                SELECT 1 FROM pragma_table_info('clip_pastenow_types') WHERE name = 'file_image_checked'
                """) == 1
            if !hasFileImageColumn {
                try connection.execute("""
                    ALTER TABLE clip_pastenow_types ADD COLUMN file_image_checked INTEGER NOT NULL DEFAULT 0
                    """)
            }
        }
    }

    static func appendPasteNowType(_ type: String, to predicates: inout [String], bindings: inout [SQLiteValue]) {
        predicates.append("""
            EXISTS (SELECT 1 FROM clip_pastenow_types t WHERE t.clip_id = c.id
                    AND (t.primary_type = ? COLLATE BINARY OR t.secondary_type = ? COLLATE BINARY))
            """)
        bindings += [.text(type), .text(type)]
    }

    func savePasteNowTypes(_ types: PasteNowTypes?, id: Int64, imported: Bool, fileImageChecked: Bool = false) throws {
        let checked = imported || fileImageChecked || types?.primary != "public.file-url" || types?.secondary == "public.image"
        try connection.run("""
            INSERT INTO clip_pastenow_types (clip_id, primary_type, secondary_type, imported, file_image_checked)
            VALUES (?, ?, ?, ?, ?)
            ON CONFLICT(clip_id) DO UPDATE SET primary_type = excluded.primary_type,
                secondary_type = excluded.secondary_type, imported = excluded.imported,
                file_image_checked = excluded.file_image_checked
            """, [.integer(id), .textOrNull(types?.primary), .textOrNull(types?.secondary),
                   .integer(imported ? 1 : 0), .integer(checked ? 1 : 0)])
        if !checked { preparedPasteNowTypeDataVersion = nil }
    }

    func indexPasteNowTypes(for payload: ClipboardPayload, id: Int64, kind: ClipKind? = nil,
                            nativeTypeOrder: [String]? = nil, hasImageFileThumbnail: Bool? = nil) throws {
        let types = Self.classifyPasteNowTypes(payload, kind: kind, nativeTypeOrder: nativeTypeOrder,
                                              hasImageFileThumbnail: hasImageFileThumbnail)
        try savePasteNowTypes(types, id: id, imported: false, fileImageChecked: true)
    }

    func refreshCapturedPasteNowFileType(_ draft: ClipDraft, id: Int64) throws {
        guard let hasThumbnail = draft.hasImageFileThumbnail,
              let types = Self.classifyPasteNowTypes(draft.payload, kind: draft.kind, nativeTypeOrder: draft.nativeTypeOrder,
                                                    hasImageFileThumbnail: hasThumbnail),
              types.primary == "public.file-url" else { return }
        try connection.run("""
            INSERT INTO clip_pastenow_types(clip_id, primary_type, secondary_type, imported, file_image_checked)
            VALUES (?, 'public.file-url', ?, 0, 1)
            ON CONFLICT(clip_id) DO UPDATE SET primary_type = excluded.primary_type,
                secondary_type = excluded.secondary_type, file_image_checked = 1
            WHERE clip_pastenow_types.imported = 0
                AND (clip_pastenow_types.primary_type IS NULL OR clip_pastenow_types.primary_type = 'public.file-url')
            """, [.integer(id), .textOrNull(types.secondary)])
    }

    // Read durable legacy payloads only when an exact type query needs the index.
    func preparePasteNowTypes(cancellation: HistorySearchCancellation?) throws {
        let dataVersion = try connection.scalar("PRAGMA data_version")
        if let dataVersion, dataVersion == preparedPasteNowTypeDataVersion { return }
        try backfillPasteNowTypes(cancellation: cancellation)
        try cancellation?.checkCancellation()
        preparedPasteNowTypeDataVersion = try connection.scalar("PRAGMA data_version") == dataVersion ? dataVersion : nil
    }

    func backfillPasteNowTypes(cancellation: HistorySearchCancellation? = nil) throws {
        let ownsTransactions = sqlite3_get_autocommit(connection.handle) != 0
        var afterID: Int64 = 0
        while true {
            try cancellation?.checkCancellation()
            let ids = try connection.withSearchCancellation(cancellation) {
                let rows = try connection.statement("""
                    SELECT p.clip_id FROM clip_payloads p LEFT JOIN clip_pastenow_types t ON t.clip_id = p.clip_id
                    WHERE p.clip_id > ? AND (t.clip_id IS NULL OR (t.imported = 0 AND t.primary_type = 'public.file-url'
                        AND t.file_image_checked = 0))
                        AND p.clip_id NOT IN (SELECT clip_id FROM quarantined_payloads)
                    ORDER BY p.clip_id LIMIT 32
                    """, [.integer(afterID)])
                var ids: [Int64] = []
                while try rows.next() { ids.append(rows.integer(0)) }
                return ids
            }
            guard let last = ids.last else { return }
            let fillBatch = {
                for id in ids {
                    try cancellation?.checkCancellation()
                    #if canImport(Darwin)
                    try autoreleasepool { try self.backfillPasteNowTypes(for: id) }
                    #else
                    try self.backfillPasteNowTypes(for: id)
                    #endif
                }
                try cancellation?.checkCancellation()
            }
            if ownsTransactions { try transaction(fillBatch) }
            else { try fillBatch() }
            afterID = last
        }
    }

    private func backfillPasteNowTypes(for id: Int64) throws {
        let row = try connection.statement("""
            SELECT p.data, c.kind, t.primary_type, t.secondary_type
            FROM clip_payloads p JOIN clips c ON c.id = p.clip_id
            LEFT JOIN clip_pastenow_types t ON t.clip_id = p.clip_id
            WHERE p.clip_id = ? AND (t.clip_id IS NULL OR (t.imported = 0 AND t.primary_type = 'public.file-url'
                AND t.file_image_checked = 0))
            """, [.integer(id)])
        guard try row.next() else { return }
        let payload = row.blob(0).flatMap { try? Self.decodePayload($0) }
        if let primary = row.text(2) {
            let verified = payload?.items.first.map { Self.hasVerifiedFileImage(in: $0.representations) } ?? false
            try savePasteNowTypes(.init(primary: primary, secondary: verified ? "public.image" : row.text(3)),
                                  id: id, imported: false, fileImageChecked: true)
        } else if let payload {
            try indexPasteNowTypes(for: payload, id: id, kind: row.text(1).flatMap(ClipKind.init(rawValue:)))
        } else {
            try savePasteNowTypes(nil, id: id, imported: false, fileImageChecked: true)
        }
    }

    private static let pasteNowPreferredFormats = [
        "public.png", "public.jpeg", "public.heic", "public.heif", "public.tiff", "com.apple.icns",
        "public.rtf", "public.html", "public.url", "public.file-url", "public.utf8-plain-text", "com.adobe.pdf",
    ]
    private static let pasteNowSupportedFormats = Set(pasteNowPreferredFormats)
    private static let pasteNowTextFormats: Set<String> = [
        "public.text", "public.plain-text", "public.utf8-plain-text", "public.utf16-plain-text",
        "public.utf16-external-plain-text", "public.rtf", "public.html", "com.apple.rtfd", "com.apple.flat-rtfd",
    ]
    private static let pasteNowImageFormats: Set<String> = [
        "public.image", "public.png", "public.jpeg", "public.heic", "public.heif", "public.tiff", "com.apple.icns",
    ]

    static func classifyPasteNowTypes(_ payload: ClipboardPayload, kind: ClipKind?,
                                      nativeTypeOrder: [String]? = nil, hasImageFileThumbnail: Bool? = nil) -> PasteNowTypes? {
        guard let formats = payload.items.first?.representations else { return nil }
        let identifiers = Set(formats.map(\.type))
        let order = nativeTypeOrder ?? formats.map(\.type)
        guard let first = order.first(where: { identifiers.contains($0) && pasteNowUsableType($0) }) else {
            return identifiers.contains("NSFilenamesPboardType") ? PasteNowTypes(primary: "public.file-url", secondary: nil) : nil
        }
        let base = pasteNowBaseType(for: first)
        let selected = pasteNowSupportedFormats.contains(first) ? first : pasteNowPreferredFormats.first(where: identifiers.contains)
        guard let selected, let data = formats.first(where: { $0.type == selected })?.data else {
            return PasteNowTypes(primary: base, secondary: nil)
        }
        switch selected {
        case "public.file-url":
            if let text = String(data: data, encoding: .utf8), let url = URL(string: text), url.isFileURL {
                let isImage = hasImageFileThumbnail ?? hasVerifiedFileImage(in: formats, url: url)
                return PasteNowTypes(primary: selected, secondary: isImage ? "public.image" : pasteNowTypeForExtension(url.pathExtension))
            }
        case "public.url":
            if let text = String(data: data, encoding: .utf8), URL(string: text)?.scheme != nil {
                let name = formats.first(where: { $0.type == "public.url-name" }).flatMap { String(data: $0.data, encoding: .utf8) }
                return PasteNowTypes(primary: selected, secondary: name == nil ? nil : "public.text")
            }
        case "public.utf8-plain-text":
            if kind == .color, data.count <= 10, let text = String(data: data, encoding: .utf8),
               ClipboardHexColor.recognized(in: text) != nil {
                return PasteNowTypes(primary: base, secondary: "com.apple.cocoa.pasteboard.color")
            }
            if data.starts(with: "http".utf8), !data.contains(0x0A), let text = String(data: data, encoding: .utf8),
               URL(string: text)?.scheme?.hasPrefix("http") == true {
                return PasteNowTypes(primary: "public.url", secondary: nil)
            }
        case "public.rtf", "public.html":
            return PasteNowTypes(primary: "public.text", secondary: nil)
        default:
            if pasteNowImageFormats.contains(selected), !data.isEmpty {
                return PasteNowTypes(primary: "public.image", secondary: selected)
            }
        }
        return PasteNowTypes(primary: base, secondary: nil)
    }

    /// Inspects only attached legacy bytes. The stored file URL is never opened.
    private static func hasVerifiedFileImage(in formats: [ClipboardRepresentation], url: URL? = nil) -> Bool {
        #if canImport(ImageIO) && canImport(UniformTypeIdentifiers)
        let rasterTypes: Set<String> = [
            "public.png", "public.jpeg", "public.tiff", "com.compuserve.gif", "com.microsoft.bmp", "public.heic",
            "public.heif", "public.avif", "org.webmproject.webp", "public.jpeg-2000", "com.apple.icns", "com.microsoft.ico",
        ]
        guard let image = formats.first(where: { rasterTypes.contains($0.type) && (1...4_194_304).contains($0.data.count) }),
              let file = url ?? formats.first(where: { $0.type == "public.file-url" }).flatMap({ representation in
                  String(data: representation.data, encoding: .utf8).flatMap { URL(string: $0) }
              }),
              file.isFileURL, ["", "localhost"].contains(file.host?.lowercased() ?? ""),
              let extensionType = UTType(filenameExtension: file.pathExtension), extensionType.conforms(to: .image),
              let source = CGImageSourceCreateWithData(image.data as CFData, [kCGImageSourceShouldCache: false] as CFDictionary),
              let identifier = CGImageSourceGetType(source) as String?, identifier == image.type,
              let actual = UTType(identifier), actual.conforms(to: extensionType) || extensionType.conforms(to: actual),
              let properties = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any],
              let width = properties[kCGImagePropertyPixelWidth] as? Int,
              let height = properties[kCGImagePropertyPixelHeight] as? Int,
              (1...16_384).contains(width), (1...16_384).contains(height), width * height <= 40_000_000 else { return false }
        let options = [kCGImageSourceCreateThumbnailFromImageAlways: true, kCGImageSourceShouldCacheImmediately: true,
                       kCGImageSourceThumbnailMaxPixelSize: 32] as CFDictionary
        return CGImageSourceCreateThumbnailAtIndex(source, 0, options) != nil
        #else
        return false
        #endif
    }

    private static func pasteNowUsableType(_ type: String) -> Bool {
        if pasteNowSupportedFormats.contains(type) { return true }
        guard SmartListRule.isValidPasteNowUniformType(type) else { return false }
        #if canImport(UniformTypeIdentifiers)
        if let uniformType = UTType(type) { return uniformType.isPublic || uniformType.isDeclared }
        #endif
        return type.hasPrefix("public.")
    }

    private static func pasteNowBaseType(for type: String) -> String {
        if pasteNowTextFormats.contains(type) { return "public.text" }
        if pasteNowImageFormats.contains(type) { return "public.image" }
        #if canImport(UniformTypeIdentifiers)
        if let uniformType = UTType(type) {
            for base in [UTType.text, .image, .url, .fileURL] where uniformType.conforms(to: base) {
                return base.identifier
            }
        }
        #endif
        return type
    }

    private static func pasteNowTypeForExtension(_ pathExtension: String) -> String? {
        #if canImport(UniformTypeIdentifiers)
        guard !pathExtension.isEmpty else { return nil }
        return UTType(filenameExtension: pathExtension, conformingTo: .data)?.identifier
        #else
        return nil
        #endif
    }
}
