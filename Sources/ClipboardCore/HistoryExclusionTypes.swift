import Foundation

extension HistoryStore {
    // Keep only the names of private formats suggested by the capture adapter.
    // These are not clipboard representations and must never participate in paste or search.
    private static let maximumExclusionTypeCount = 3
    private static let maximumExclusionTypeBytes = 1_024
    static let maximumExclusionDataBytes = maximumExclusionTypeCount * (maximumExclusionTypeBytes + 1) - 1
    static let exclusionTypesSchema = """
        CREATE TABLE IF NOT EXISTS clip_exclusion_types (
            clip_id INTEGER PRIMARY KEY REFERENCES clips(id) ON DELETE CASCADE,
            identifiers BLOB NOT NULL CHECK (length(identifiers) BETWEEN 1 AND \(maximumExclusionDataBytes))
        );
        """

    public func exclusionTypes(for id: Int64) throws -> [String] {
        try synchronized {
            let row = try connection.statement("""
                SELECT x.identifiers FROM clip_exclusion_types x JOIN clips c ON c.id = x.clip_id
                WHERE x.clip_id = ? AND \(Self.visible)
                """, [.integer(id)])
            guard try row.next(), let data = row.blob(0) else { return [] }
            return try Self.decodeExclusionTypes(data)
        }
    }

    private static func isValidExclusionType(_ name: String) -> Bool {
        !name.isEmpty && name.utf8.count <= maximumExclusionTypeBytes
            && name.rangeOfCharacter(from: .controlCharacters) == nil
            && name.rangeOfCharacter(from: .whitespacesAndNewlines.inverted) != nil
    }

    // Newlines cannot occur in an identifier. UTF-8 storage keeps the same byte
    // bound even when the database itself was created with UTF-16 text encoding.
    static func encodeExclusionTypes(_ candidates: [String]) -> Data? {
        guard !candidates.isEmpty else { return nil }
        var names: [String] = []
        for name in candidates where isValidExclusionType(name) && !names.contains(name) {
            names.append(name)
            if names.count == maximumExclusionTypeCount { break }
        }
        return names.isEmpty ? nil : Data(names.joined(separator: "\n").utf8)
    }

    static func decodeExclusionTypes(_ data: Data) throws -> [String] {
        guard data.count <= maximumExclusionDataBytes, let value = String(data: data, encoding: .utf8) else {
            throw HistoryStoreError.invalidArchive
        }
        let names = value.components(separatedBy: "\n")
        guard names.count <= maximumExclusionTypeCount, names.allSatisfy(isValidExclusionType),
              Set(names).count == names.count else { throw HistoryStoreError.invalidArchive }
        return names
    }

    func saveExclusionTypes(_ data: Data?, id: Int64) throws {
        if let data {
            try connection.run("""
                INSERT INTO clip_exclusion_types (clip_id, identifiers) VALUES (?, ?)
                ON CONFLICT(clip_id) DO UPDATE SET identifiers = excluded.identifiers
                """, [.integer(id), .blob(data)])
        } else {
            try connection.run("DELETE FROM clip_exclusion_types WHERE clip_id = ?", [.integer(id)])
        }
    }
}
