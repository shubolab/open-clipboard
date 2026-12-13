extension HistoryStore {
    static let searchBodyPrefixBytes = 131_072
    static let searchOverflowPartBytes = 262_144
    private static let searchOverflowOverlapBytes = 48 * 1_024
    private static let searchOverflowFoldBytes = 131_072

    static let searchOverflowSchema = """
        CREATE TABLE IF NOT EXISTS clip_search_overflow (
            clip_id INTEGER NOT NULL REFERENCES clips(id) ON DELETE CASCADE,
            part INTEGER NOT NULL CHECK (part >= 0),
            text TEXT NOT NULL,
            PRIMARY KEY (clip_id, part)
        ) WITHOUT ROWID;
        """

    static func searchOverflowMatch(_ parameter: String) -> String {
        """
        EXISTS (SELECT 1 FROM clip_search_overflow s WHERE s.clip_id = c.id AND instr(s.text, \(parameter)) > 0)
        """
    }

    func clearSearchOverflow(id: Int64) throws {
        try connection.run("DELETE FROM clip_search_overflow WHERE clip_id = ?", [.integer(id)])
        try connection.run("DELETE FROM clip_search_overflow_pending WHERE clip_id = ?", [.integer(id)])
    }

    /// Rebuilds the folded searchable tail inside the caller's transaction.
    func replaceSearchOverflow(_ text: String?, id: Int64, clearingExisting: Bool = true) throws {
        if clearingExisting { try clearSearchOverflow(id: id) }
        guard let text else { return }
        let raw = text.utf8
        guard let prefixEnd = raw.index(raw.startIndex, offsetBy: Self.searchBodyPrefixBytes, limitedBy: raw.endIndex),
              prefixEnd < raw.endIndex else { return }

        var start = Self.searchOverflowFoldBoundary(prefixEnd, after: raw.startIndex, in: text)
        let prefix = Self.fold(String(decoding: raw[..<start], as: UTF8.self))
        var overlap = Self.searchOverflowTail(of: prefix)
        var part = 0
        while start < raw.endIndex {
            let end = raw.index(start, offsetBy: Self.searchOverflowFoldBytes, limitedBy: raw.endIndex) ?? raw.endIndex
            let boundary = Self.searchOverflowFoldBoundary(end, after: start, in: text)
            let folded = Self.fold(String(decoding: raw[start..<boundary], as: UTF8.self)).utf8
            var piece = folded.startIndex
            while piece < folded.endIndex {
                let available = Self.searchOverflowPartBytes - overlap.utf8.count
                let limit = folded.index(piece, offsetBy: available, limitedBy: folded.endIndex) ?? folded.endIndex
                let endOfPart = Self.scalarBoundary(beforeOrAt: limit, in: folded)
                let stored = overlap + String(decoding: folded[piece..<endOfPart], as: UTF8.self)
                try connection.run("""
                    INSERT INTO clip_search_overflow(clip_id, part, text) VALUES (?, ?, ?)
                    """, [.integer(id), .integer(Int64(part)), .text(stored)])
                part += 1
                overlap = Self.searchOverflowTail(of: stored)
                piece = endOfPart
            }
            start = boundary
        }
    }

    private static func searchOverflowTail(of text: String) -> String {
        let bytes = text.utf8
        guard var start = bytes.index(bytes.endIndex, offsetBy: -searchOverflowOverlapBytes, limitedBy: bytes.startIndex) else {
            return text
        }
        // The overlap covers needles from the 4 KiB query input even when folding expands them.
        while bytes[start] & 0xC0 == 0x80 { bytes.formIndex(after: &start) }
        return String(decoding: bytes[start...], as: UTF8.self)
    }

    private static func scalarBoundary(beforeOrAt index: String.Index, in bytes: String.UTF8View) -> String.Index {
        var boundary = index
        while boundary < bytes.endIndex, bytes[boundary] & 0xC0 == 0x80 { bytes.formIndex(before: &boundary) }
        return boundary
    }

    private static func searchOverflowFoldBoundary(_ index: String.Index, after start: String.Index,
                                                    in text: String) -> String.Index {
        let bytes = text.utf8
        let boundary = scalarBoundary(beforeOrAt: index, in: bytes)
        let scalars = text.unicodeScalars
        guard boundary < bytes.endIndex, continuesFold(scalars[boundary]) else { return boundary }

        // Keep an accent or halfwidth voicing mark with its base without decoding an unbounded run.
        let floor = bytes.index(boundary, offsetBy: -4_096, limitedBy: start) ?? start
        var cursor = boundary
        while cursor > floor {
            scalars.formIndex(before: &cursor)
            if !continuesFold(scalars[cursor]) {
                return cursor > floor ? cursor : boundary
            }
        }
        return boundary
    }

    private static func continuesFold(_ scalar: Unicode.Scalar) -> Bool {
        if scalar.value == 0xFF9E || scalar.value == 0xFF9F { return true }
        switch scalar.properties.generalCategory {
        case .nonspacingMark, .spacingMark, .enclosingMark: return true
        default: return false
        }
    }
}
