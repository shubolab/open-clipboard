import Foundation

public enum PasteNowExportScope: Equatable, Sendable {
    case all
    case list(Int64)
    case pinned
}

public struct PasteNowExportSummary: Equatable, Sendable {
    public fileprivate(set) var recordCount = 0
    public fileprivate(set) var splitClipCount = 0
    public fileprivate(set) var additionalMembershipCount = 0
    public fileprivate(set) var smartListCount = 0
    public fileprivate(set) var skippedSmartListCount = 0
    public fileprivate(set) var skippedClipCount = 0
    public fileprivate(set) var pinnedClipCount = 0
    public fileprivate(set) var applicationRuleCount = 0
    public fileprivate(set) var contentRuleCount = 0
    public fileprivate(set) var skippedExclusionRuleCount = 0
}

extension HistoryStore {
    static let pasteNowPinnedCollectionName = "📌"

    public func exportPasteNow(to destination: URL, exclusions: PasteNowExclusions = .init(),
                               scope: PasteNowExportScope = .all) throws -> PasteNowExportSummary {
        try ensureSeparateFromDatabase(destination)
        let (snapshot, pending, pendingHistoryHides) = try synchronized {
            let query = try connection.statement(Self.pendingDeletionIDs)
            var pending: Set<Int64> = []
            while try query.next() { pending.insert(query.integer(0)) }
            let pendingHistoryHides = Set(try pendingHistoryHidesForExport())
            let snapshot = try SQLiteConnection(url: url, writable: false)
            try snapshot.execute("PRAGMA query_only = ON; PRAGMA trusted_schema = OFF; BEGIN")
            _ = try snapshot.scalar("SELECT count(*) FROM sqlite_master")
            return (snapshot, pending, pendingHistoryHides)
        }
        let staging = destination.deletingLastPathComponent().appendingPathComponent(".clipboard-\(UUID()).json")
        try Self.createPrivateFileIfNeeded(staging)
        defer { try? FileManager.default.removeItem(at: staging) }

        let output = try FileHandle(forWritingTo: staging)
        let summary: PasteNowExportSummary
        do {
            let writer = PasteNowJSONWriter(output: output, scope: scope)
            summary = try writer.export(from: snapshot, skipping: pending, hiding: pendingHistoryHides,
                                        exclusions: scope == .all ? exclusions.validForExport() : .init())
            try output.close()
        } catch {
            try? output.close()
            throw error
        }
        try Self.installExport(stagedAt: staging, destination: destination)
        return summary
    }
}

private struct PasteNowJSONWriter {
    // Real collection IDs are positive. A pin membership is always emitted first for its clip.
    private static let pinnedCollectionID: Int64 = 0

    private struct NativeList: Encodable {
        let name: String
        let listType: Int16
        let sortWeight: Int16
        let sortType: Int16
        let filterRuleData: Data?
        let listStyle: Int16 = 0
    }

    private struct NativeApplication: Encodable {
        let bundleID: String
        let name: String
        let path = ""
        let icon = Data()
    }

    private struct Membership {
        let id: Int64
        let name: String
        let order: Int64?
    }

    private struct NativeItem: Encodable {
        let checksum: String
        let baseUniformType: String
        let secondaryUniformType: String?
        let appBundleID: String?
        let timestamp: Date
        let title: String?
        let text: String?
        let urlData: Data?
        let fileUrlData: Data?
        let rtfData: Data?
        let thumbnailImage: Data?
        let colorHex: Int32
        let removedFromAll: Bool
        let listName: String?
        let sortOrder: Int64?
        let pasteItemDataStructArray: [ClipboardRepresentation]
        let copyCount: Int64 = 1
    }

    let output: FileHandle
    let scope: PasteNowExportScope
    private let encoder: JSONEncoder = {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.sortedKeys, .withoutEscapingSlashes]
        return encoder
    }()

    func export(from database: SQLiteConnection, skipping pending: Set<Int64>,
                hiding pendingHistoryHides: Set<Int64>,
                exclusions: PasteNowExclusions) throws -> PasteNowExportSummary {
        var summary = PasteNowExportSummary()
        let definitions = try lists(in: database, summary: &summary)
        let names = Dictionary(uniqueKeysWithValues: definitions.compactMap { id, list in
            list.listType == 0 ? (id, list.name) : nil
        })
        try write("{\n\"lists\":")
        try output.write(contentsOf: encoder.encode(definitions.map(\.1)))
        try write(",\n\"items\":[")
        let filter: String
        let parameters: [SQLiteValue]
        switch scope {
        case .all: (filter, parameters) = ("", [])
        case .pinned: (filter, parameters) = ("WHERE c.pinned = 1", [])
        case .list(let id):
            // Stream the chronological index. Sorting the joined rows would buffer all image payloads.
            filter = "WHERE EXISTS (SELECT 1 FROM memberships m WHERE m.list_id = ? AND m.entry_id = c.id)"
            parameters = [.integer(id)]
        }
        let rows = try database.statement("""
            SELECT c.id, c.kind, c.title, c.custom_title, c.excerpt, c.source_app, c.source_bundle,
                   c.created_at, c.pinned, c.fingerprint, p.data, t.primary_type, t.secondary_type,
                   f.body_mode, f.body, f.imported, q.clip_id IS NOT NULL,
                   EXISTS (SELECT 1 FROM hidden_from_history h WHERE h.clip_id = c.id),
                   o.clip_id IS NOT NULL, o.position, (SELECT MAX(position) FROM pinned_order),
                   (SELECT sort_mode FROM pinned_collection_state WHERE id = 1)
            FROM clips c LEFT JOIN clip_payloads p ON p.clip_id = c.id
            LEFT JOIN clip_pastenow_types t ON t.clip_id = c.id
            LEFT JOIN clip_pastenow_fields f ON f.clip_id = c.id
            LEFT JOIN quarantined_payloads q ON q.clip_id = c.id
            LEFT JOIN pinned_order o ON o.clip_id = c.id
            \(filter)
            ORDER BY \(HistoryStore.chronologicalOrder())
            """, parameters)
        var applications: [String: NativeApplication] = [:]
        while try rows.next() {
            let id = rows.integer(0)
            guard !pending.contains(id) else { continue }
            let hiddenFromHistory = rows.integer(17) != 0 || pendingHistoryHides.contains(id)
            #if canImport(Darwin)
            try autoreleasepool {
                try writeClip(rows, database: database, names: names, hiddenFromHistory: hiddenFromHistory,
                              applications: &applications, summary: &summary)
            }
            #else
            try writeClip(rows, database: database, names: names, hiddenFromHistory: hiddenFromHistory,
                          applications: &applications, summary: &summary)
            #endif
        }
        try write("\n],\n\"applications\":")
        try output.write(contentsOf: encoder.encode(applications.values.sorted { $0.bundleID < $1.bundleID }))
        try write(",\n\"excludeRules\":")
        try output.write(contentsOf: encoder.encode(exclusions.applications))
        try write(",\n\"contentExcludeRules\":")
        try output.write(contentsOf: encoder.encode(exclusions.content))
        try write("\n}\n")
        summary.applicationRuleCount = exclusions.applications.count
        summary.contentRuleCount = exclusions.content.count
        summary.skippedExclusionRuleCount = exclusions.skippedCount
        return summary
    }

    private func lists(in database: SQLiteConnection, summary: inout PasteNowExportSummary) throws -> [(Int64, NativeList)] {
        let hasMigrationLists = try database.scalar("SELECT 1 FROM sqlite_master WHERE name = 'pastenow_migration_lists' AND type = 'table'") == 1
        let holdingList = hasMigrationLists
            ? try database.scalar("SELECT list_id FROM pastenow_migration_lists WHERE source_name = ''") : nil
        let rows: SQLiteStatement
        switch scope {
        case .all:
            rows = try database.statement("SELECT id, name, rule, sort_mode FROM lists ORDER BY position, id")
        case .list(let id):
            rows = try database.statement("SELECT id, name, rule, sort_mode FROM lists WHERE id = ? AND rule IS NULL",
                                          [.integer(id)])
        case .pinned:
            rows = try database.statement("SELECT id, name, rule, sort_mode FROM lists WHERE 0")
        }
        var names: Set<String> = [HistoryStore.pasteNowPinnedCollectionName]
        var lists: [(Int64, NativeList)] = []
        let pinnedSortMode = try database.scalar("SELECT sort_mode FROM pinned_collection_state WHERE id = 1") ?? 0
        let hasPins = try database.scalar("SELECT 1 FROM clips WHERE pinned = 1 LIMIT 1") == 1
        if scope == .pinned || (scope == .all && (pinnedSortMode == ClipListSortMode.manual.rawValue || hasPins)) {
            let name = HistoryStore.pasteNowPinnedCollectionName
            lists.append((Self.pinnedCollectionID, NativeList(name: name, listType: 0, sortWeight: 0,
                                                            sortType: Int16(clamping: pinnedSortMode), filterRuleData: nil)))
        }
        while try rows.next() {
            let id = rows.integer(0)
            guard (scope != .all || id != holdingList), let originalName = rows.text(1) else { continue }
            var name = originalName
            var number = 2
            while names.contains(name) {
                let suffix = " (\(number))"
                name = String(originalName.prefix(128 - suffix.count)) + suffix
                number += 1
            }
            let rule = try HistoryStore.decodeRule(rows.blob(2))
            let filter = try rule.flatMap { try PasteNowSmartRule.encode($0, name: name) }
            if rule != nil, filter == nil {
                summary.skippedSmartListCount += 1
                continue
            }
            if rule != nil { summary.smartListCount += 1 }
            names.insert(name)
            let list = NativeList(name: name, listType: rule == nil ? 0 : 1,
                                  sortWeight: Int16(clamping: lists.count), sortType: Int16(clamping: rows.integer(3)),
                                  filterRuleData: filter)
            lists.append((id, list))
        }
        // A removed or converted list must never turn a scoped export into a full backup.
        if case .list = scope, lists.isEmpty { throw HistoryStoreError.invalidManualList }
        return lists
    }

    private func writeClip(_ row: SQLiteStatement, database: SQLiteConnection, names: [Int64: String],
                           hiddenFromHistory: Bool,
                           applications: inout [String: NativeApplication], summary: inout PasteNowExportSummary) throws {
        let timestamp = row.real(7)
        guard row.integer(16) == 0, timestamp.isFinite, let encoded = row.blob(10),
              let payload = try? HistoryStore.decodePayload(encoded) else {
            summary.skippedClipCount += 1
            return
        }
        let id = row.integer(0)
        var memberships = try memberships(for: id, in: database, names: names)
        if row.integer(8) != 0, let name = names[Self.pinnedCollectionID] {
            var order: Int64?
            if row.integer(21) == ClipListSortMode.manual.rawValue {
                order = row.integer(18) != 0 ? Self.nativeSortOrder(position: row.integer(19), maximum: row.integer(20)) : .max
            }
            memberships.insert(Membership(id: Self.pinnedCollectionID, name: name, order: order), at: 0)
            summary.pinnedClipCount += 1
        }
        let destinations: [Membership?] = memberships.isEmpty ? [nil] : memberships.map(Optional.some)
        if payload.items.count > 1 { summary.splitClipCount += 1 }
        summary.additionalMembershipCount += max(0, destinations.count - 1)
        if let bundle = row.text(6), applications[bundle] == nil {
            applications[bundle] = NativeApplication(bundleID: bundle, name: row.text(5) ?? bundle)
        }

        for (offset, item) in payload.items.enumerated() {
            for (association, membership) in destinations.enumerated() {
                let record = nativeItem(item, row: row, split: payload.items.count > 1, offset: offset,
                                        membership: membership, extraMembership: association > 0,
                                        hiddenFromHistory: hiddenFromHistory)
                try write(summary.recordCount == 0 ? "\n" : ",\n")
                try output.write(contentsOf: encoder.encode(record))
                summary.recordCount += 1
            }
        }
    }

    private func memberships(for entryID: Int64, in database: SQLiteConnection, names: [Int64: String]) throws -> [Membership] {
        let rows = try database.statement("""
            SELECT m.list_id, m.position, (SELECT MAX(n.position) FROM memberships n WHERE n.list_id = m.list_id)
            FROM memberships m JOIN lists l ON l.id = m.list_id
            WHERE m.entry_id = ? AND l.rule IS NULL ORDER BY l.position, l.id
            """, [.integer(entryID)])
        var result: [Membership] = []
        while try rows.next() {
            let id = rows.integer(0)
            guard let name = names[id] else { continue }
            let order = Self.nativeSortOrder(position: rows.integer(1), maximum: rows.integer(2))
            result.append(Membership(id: id, name: name, order: order))
        }
        return result
    }

    private static func nativeSortOrder(position: Int64, maximum: Int64) -> Int64 {
        let (offset, overflow) = maximum.subtractingReportingOverflow(position)
        return overflow || offset == .max ? .max : offset + 1
    }

    private func nativeItem(_ item: ClipboardItem, row: SQLiteStatement, split: Bool, offset: Int,
                            membership: Membership?, extraMembership: Bool, hiddenFromHistory: Bool) -> NativeItem {
        let payload = ClipboardPayload(items: [item])
        let kind = split ? nil : row.text(1).flatMap(ClipKind.init(rawValue:))
        let derived = HistoryStore.classifyPasteNowTypes(payload, kind: kind)
        let base = (split ? nil : row.text(11)) ?? derived?.primary ?? "public.data"
        let secondary = split || row.text(11) == nil ? derived?.secondary : row.text(12)
        func data(_ type: String) -> Data? { item.representations.first { $0.type == type }?.data }

        let originalURL = data("public.url")
        let body: String?
        if !split, row.integer(15) == 1 {
            switch PasteNowBodyMode(rawValue: row.integer(13)) {
            case .stored: body = row.text(14)
            case .excerpt: body = row.text(4)
            default: body = nil
            }
        } else {
            body = HistoryStore.pasteNowLocalSubject(payload).body
                ?? originalURL.flatMap { String(data: $0, encoding: .utf8) }
                ?? (split ? nil : row.text(4))
        }
        let link = originalURL.flatMap { String(data: $0, encoding: .utf8) } ?? (base == "public.url" ? body : nil)
        let urlData = link.flatMap(URL.init(string:)).flatMap { $0.scheme == nil ? nil : $0.dataRepresentation }
        let file = fileBookmark(data("public.file-url"))
        let thumbnail = base == "public.image" ? (data("public.png") ?? data("public.jpeg")) : nil
        let color = kind == .color ? body.flatMap(ClipboardHexColor.init(text:)) : nil
        let rgb = color.map { Int32($0.red) << 16 | Int32($0.green) << 8 | Int32($0.blue) } ?? 0
        let hash = String(UInt64(bitPattern: row.integer(9)), radix: 16)
        let group = extraMembership ? membership?.id ?? 0 : 0
        let checksum = "open-clipboard-\(hash)-\(row.integer(0))-\(offset)-\(group)"
        return NativeItem(checksum: checksum, baseUniformType: base, secondaryUniformType: secondary,
                          appBundleID: row.text(6), timestamp: Date(timeIntervalSince1970: row.real(7)),
                          title: row.integer(3) != 0 ? row.text(2) : nil, text: body, urlData: urlData,
                          fileUrlData: file, rtfData: data("public.rtf"),
                          thumbnailImage: thumbnail.flatMap { $0.count <= 256 * 1024 ? $0 : nil },
                          colorHex: rgb, removedFromAll: hiddenFromHistory || extraMembership, listName: membership?.name,
                          sortOrder: membership?.order, pasteItemDataStructArray: item.representations)
    }

    private func fileBookmark(_ data: Data?) -> Data? {
        #if canImport(Darwin)
        guard let data, let text = String(data: data, encoding: .utf8), let url = URL(string: text), url.isFileURL else {
            return nil
        }
        return try? url.bookmarkData(options: .minimalBookmark, includingResourceValuesForKeys: nil, relativeTo: nil)
        #else
        return nil
        #endif
    }

    private func write(_ text: String) throws {
        try output.write(contentsOf: Data(text.utf8))
    }
}
