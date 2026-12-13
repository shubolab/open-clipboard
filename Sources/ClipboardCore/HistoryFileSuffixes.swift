import Foundation

extension HistoryStore {
    static let fileSuffixSchema = """
        CREATE TABLE clip_file_suffixes (
            clip_id INTEGER NOT NULL REFERENCES clips(id) ON DELETE CASCADE,
            suffix TEXT NOT NULL,
            PRIMARY KEY (clip_id, suffix)
        ) WITHOUT ROWID;
        CREATE INDEX clip_file_suffixes_by_suffix ON clip_file_suffixes(suffix, clip_id);
        """

    func migrateFileSuffixes() throws {
        try connection.execute(Self.fileSuffixSchema)
        let clips = try connection.statement("""
            SELECT c.id, p.data FROM clips c
            JOIN clip_payloads p ON p.clip_id = c.id
            WHERE c.kind = 'file'
            """)
        while try clips.next() {
            guard let blob = clips.blob(1), let payload = try? Self.decodePayload(blob) else { continue }
            try indexFileSuffixes(payload, id: clips.integer(0))
        }
    }

    func indexFileSuffixes(_ payload: ClipboardPayload, id: Int64) throws {
        var suffixes: Set<String> = []
        for item in payload.items {
            for name in Self.fileNames(in: item) {
                let tail = name.utf8.suffix(SmartListRule.maximumFileExtensionBytes + 1)
                let searchable = tail.startIndex == name.utf8.startIndex && tail.first == 46 ? tail.dropFirst() : tail
                for dot in searchable.indices where searchable[dot] == 46 {
                    let part = searchable[searchable.index(after: dot)...]
                    guard part.first != 46, part.first != 42 else { continue }
                    if let suffix = SmartListRule.normalizedFileExtension(String(decoding: part, as: UTF8.self)) {
                        suffixes.insert(suffix)
                    }
                }
            }
        }
        for suffix in suffixes {
            try connection.run("""
                INSERT INTO clip_file_suffixes(clip_id, suffix) VALUES (?, ?)
                ON CONFLICT(clip_id, suffix) DO NOTHING
                """, [.integer(id), .text(suffix)])
        }
    }

    private static func fileNames(in item: ClipboardItem) -> [String] {
        let modern = item.representations.compactMap { representation -> String? in
            guard representation.type == "public.file-url",
                  let text = String(data: representation.data, encoding: .utf8)
                    ?? String(data: representation.data, encoding: .utf16),
                  let url = URL(string: text), url.isFileURL else { return nil }
            return url.lastPathComponent
        }
        if !modern.isEmpty { return modern }
        guard let legacy = item.representations.first(where: { $0.type == "NSFilenamesPboardType" }),
              let paths = try? PropertyListSerialization.propertyList(from: legacy.data, format: nil) as? [String] else {
            return []
        }
        return paths.map { ($0 as NSString).lastPathComponent }
    }
}
