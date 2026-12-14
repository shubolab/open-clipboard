import ClipboardCore

/// Offsets are measured from the end used by the SQL query. Rows in the
/// view are always in display order, including after End or a reverse scroll.
struct HistoryPageWindow: Equatable {
    static let pageSize = 80
    static let capacity = 5 * pageSize

    let offset: Int
    let count: Int
    let fromEnd: Bool
    let more: Bool

    init(offset: Int = 0, count: Int = 0, fromEnd: Bool = false, more: Bool = false) {
        self.offset = offset
        self.count = count
        self.fromEnd = fromEnd
        self.more = more
    }

    var incomplete: Bool { more || offset > 0 }
    var minimumCount: Int { offset + count }

    func readRange(adding captures: Int) -> Range<Int> {
        let limit = HistoryPageWindow.capacity
        let rows = min(limit, max(HistoryPageWindow.pageSize, count))
        let extra = fromEnd ? 0 : max(0, captures)
        // At the top a pinned panel follows newly arriving clips. Deeper
        // down the old rows may have been shifted by the new copies.
        let shift = offset > 0 ? max(0, rows + extra - limit) : 0
        let start = offset + shift
        return start..<(start + min(limit, rows + extra))
    }

    func canLoad(towardEnd: Bool) -> Bool {
        towardEnd == fromEnd ? offset > 0 : more
    }

    // Extending away from the origin needs a lookahead. Returning to the
    // origin already has an exact distance. Both reads overlap by one ID.
    func request(returning: Bool) -> Range<Int> {
        if returning { return max(0, offset - Self.pageSize)..<(offset + 1) }
        let start = offset + count - 1
        return start..<(start + Self.pageSize + 2)
    }

    func reload(returning: Bool) -> Range<Int> {
        let size = min(Self.capacity, count + Self.pageSize)
        let start = returning ? max(0, offset - Self.pageSize) : offset + count + Self.pageSize - size
        return start..<(start + size + 1)
    }

    struct Step {
        let window: HistoryPageWindow
        let added: [ClipSummary]
        let prepend: Bool
        let removed: Range<Int>
    }

    func move(_ page: [ClipSummary], returning: Bool, over entries: [ClipSummary]) -> Step? {
        let prepend = fromEnd != returning
        let edge = prepend ? entries.first : entries.last
        let overlap = returning ? page.last : page.first
        guard let edge, overlap?.id == edge.id, count == entries.count else { return nil }
        let newRows = returning ? page.dropLast() : page.dropFirst().prefix(Self.pageSize)
        if returning, newRows.count != min(Self.pageSize, offset) { return nil }
        let ids = Set(newRows.map(\.id))
        guard ids.count == newRows.count, !entries.contains(where: { ids.contains($0.id) }) else { return nil }
        // Drop entire pages, even on a short final read. This keeps both
        // columns of a grid aligned when crossing the same seam repeatedly.
        let excess = max(0, count + newRows.count - Self.capacity)
        let trim = min(count, (excess + Self.pageSize - 1) / Self.pageSize * Self.pageSize)
        let next = HistoryPageWindow(offset: returning ? offset - newRows.count : offset + trim,
                                     count: count + newRows.count - trim, fromEnd: fromEnd,
                                     more: returning ? more || trim > 0 : page.count > Self.pageSize + 1)
        return Step(window: next, added: fromEnd ? Array(newRows.reversed()) : Array(newRows),
                    prepend: prepend, removed: prepend ? (count - trim)..<count : 0..<trim)
    }
}

/// Select All keeps IDs in display order, plus the rows surrounding the
/// viewport. The first summary supplies menu labels even when it is off-page.
struct HistorySelectionPage {
    let ids: [Int64]
    let offset: Int
    let rows: [ClipSummary]
    let first: ClipSummary?

    init?(ids: [Int64], anchor: Int64?, maximum: Int, fetch: (Int, Int) -> [ClipSummary]?) {
        self.ids = ids
        if ids.count > maximum || ids.isEmpty {
            // A count over the limit only triggers the "narrow your search" alert.
            offset = 0
            rows = []
            first = nil
            return
        }
        let size = HistoryPageWindow.pageSize
        let capacity = HistoryPageWindow.capacity
        let index = anchor.flatMap { ids.firstIndex(of: $0) } ?? 0
        offset = ids.count <= capacity ? 0 : max(0, index / size - capacity / size / 2) * size
        // A capture or deletion may have moved a boundary between the reads.
        // Refuse a mismatched result so queued Return cannot paste the wrong batch.
        let limit = min(capacity + 1, ids.count - offset + 1)
        guard let page = fetch(offset, limit),
              page.lazy.map(\.id).elementsEqual(ids.dropFirst(offset).prefix(limit)) else { return nil }
        rows = page
        first = offset == 0 ? page.first : fetch(0, 1)?.first
        guard first?.id == ids.first else { return nil }
    }
}
