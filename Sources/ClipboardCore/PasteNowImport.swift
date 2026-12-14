import Foundation

public enum PasteNowImportError: LocalizedError {
    case invalidFormat
    case limitExceeded
    case missingPayload

    public var errorDescription: String? {
        switch self {
        case .invalidFormat: return "Select a JSON file exported from PasteNow’s Database window."
        case .limitExceeded: return "The PasteNow export exceeds the import limits. Try exporting a smaller selection."
        case .missingPayload: return "A clip in the PasteNow export is missing its clipboard data."
        }
    }
}

public struct PasteNowImportSummary: Equatable, Sendable {
    public let clipCount: Int
    public let smartListCount: Int
    public let skippedSmartListCount: Int
    public let exclusions: PasteNowExclusions
}

extension HistoryStore {
    /// Imports an explicit PasteNow database export. The holding collection protects migrated dates from pruning.
    @discardableResult
    public func importPasteNowExport(from source: URL, collectionName: String = "Imported from PasteNow") throws -> Int {
        try importPasteNowExportSummary(from: source, collectionName: collectionName).clipCount
    }

    public func importPasteNowExportSummary(from source: URL,
                                           collectionName: String = "Imported from PasteNow") throws -> PasteNowImportSummary {
        try ensureSeparateFromDatabase(source)
        let export = try PasteNowExport.read(from: source)
        let smartLists = export.lists.filter { $0.listType == 1 }
        let supportedSmartLists = smartLists.compactMap { list -> (name: String, rule: SmartListRule)? in
            guard list.hasName, let rule = PasteNowSmartRule.decode(list.filterRuleData) else { return nil }
            return (list.name, rule)
        }
        let skipped = smartLists.count - supportedSmartLists.count
        guard !export.items.isEmpty || !supportedSmartLists.isEmpty || export.lists.contains(where: { $0.listType == 0 }) else {
            return PasteNowImportSummary(clipCount: 0, smartListCount: 0,
                                         skippedSmartListCount: skipped, exclusions: export.exclusions)
        }
        return try transaction {
            let currentLists = try lists()
            var migrationLists = try pasteNowListMappings(for: .ordinary)
            var smartMappings = supportedSmartLists.isEmpty ? [:] : try pasteNowListMappings(for: .smart)
            var assignedIDs = Set(migrationLists.values).union(smartMappings.values)
            var usedNames = Set(currentLists.map(\.name))
            func migrationList(key: String, name: String, sortMode: ClipListSortMode,
                               rule: SmartListRule? = nil) throws -> Int64 {
                let role: PasteNowListRole = rule == nil ? .ordinary : .smart
                if let id = (role == .ordinary ? migrationLists[key] : smartMappings[key]) { return id }
                let preferredName = String(name.trimmingCharacters(in: .whitespacesAndNewlines).prefix(128))
                let existing = currentLists.first { $0.rule == rule && $0.name == preferredName && !assignedIDs.contains($0.id) }
                let id: Int64
                if !key.isEmpty, let existing {
                    id = existing.id
                } else {
                    var availableName = preferredName
                    var number = 2
                    while usedNames.contains(availableName) {
                        let suffix = " (\(number))"
                        availableName = String(preferredName.prefix(128 - suffix.count)) + suffix
                        number += 1
                    }
                    id = try createList(name: availableName, rule: rule, sortMode: sortMode)
                    usedNames.insert(availableName)
                }
                try connection.run("INSERT INTO \(role.rawValue) (source_name, list_id) VALUES (?, ?)",
                                   [.text(key), .integer(id)])
                if role == .ordinary { migrationLists[key] = id }
                else { smartMappings[key] = id }
                assignedIDs.insert(id)
                return id
            }

            let nativePins = export.lists.first { $0.listType == 0 && $0.name == Self.pasteNowPinnedCollectionName }
            var originalLists: [String: Int64] = [:]
            for list in export.lists where list.listType == 0 {
                guard list.hasName, list.name != nativePins?.name else { continue }
                let mode: ClipListSortMode = list.sortType == 1 ? .manual : .byTime
                originalLists[list.name] = try migrationList(key: list.name, name: list.name, sortMode: mode)
            }
            let smartListIDs = Set(try supportedSmartLists.map { name, rule in
                try migrationList(key: name, name: name, sortMode: .byTime, rule: rule)
            })
            if supportedSmartLists.contains(where: { $0.rule.requiresPasteNowText }) {
                try backfillPasteNowFields()
            }
            guard !export.items.isEmpty else {
                if nativePins?.sortType == 1 { try applyImportedPinnedOrder([]) }
                return PasteNowImportSummary(clipCount: 0, smartListCount: smartListIDs.count,
                                             skippedSmartListCount: skipped, exclusions: export.exclusions)
            }
            // An empty source key belongs to the holding collection regardless of its display name.
            let holdingList = try migrationList(key: "", name: collectionName, sortMode: .byTime)
            let names = Dictionary(export.applications.map { ($0.bundleID, $0.name) }, uniquingKeysWith: { first, _ in first })
            var imported: Set<Int64> = []
            var newHiddenIDs: Set<Int64> = []
            var memberships: [Int64: [PasteNowMembership]] = [:]
            var pins: [PasteNowMembership] = []
            for (index, item) in export.items.enumerated() {
                let draft = try item.draft(sourceApp: item.appBundleID.flatMap { names[$0] })
                let (id, adoptsNativeFields, isNew) = try importPasteNowClip(draft, customTitle: item.customTitle)
                if adoptsNativeFields {
                    try savePasteNowFields(body: item.text, isFileURL: item.baseUniformType == "public.file-url", id: id)
                    if let types = item.nativeTypes { try savePasteNowTypes(types, id: id, imported: true) }
                }
                // Keep native matching fields intact, but make the full set of
                // bookmarks searchable even after the migration cursor has finished.
                if draft.kind == .link, let text = groupedLinkTextProvider?(draft.payload) {
                    try refreshGroupedLinkIndexes(text, id: id)
                }
                imported.insert(id)
                // A collection copy can be hidden even when another copy of the clip belongs in main history.
                if item.removedFromAll != true { newHiddenIDs.remove(id) }
                else if isNew { newHiddenIDs.insert(id) }
                if let listName = item.listName {
                    let member = PasteNowMembership(id: id, order: item.sortOrder ?? 0, date: item.timestamp, offset: index)
                    if listName == nativePins?.name {
                        pins.append(member)
                    } else if let listID = originalLists[listName], listID != holdingList {
                        memberships[listID, default: []].append(member)
                    }
                }
            }
            try updateMemberships(true, entryIDs: imported.sorted(), listID: holdingList)
            for (listID, rows) in memberships {
                let order = rows.sorted {
                    if $0.order != $1.order { return $0.order > $1.order }
                    if $0.date != $1.date { return $0.date < $1.date }
                    return $0.offset > $1.offset
                }
                try updateMemberships(true, entryIDs: order.map(\.id), listID: listID)
            }
            if let nativePins {
                let usesManualOrder = nativePins.sortType == 1
                let ordered = pins.sorted {
                    if usesManualOrder, $0.order != $1.order { return $0.order < $1.order }
                    if $0.date != $1.date { return $0.date > $1.date }
                    return $0.offset < $1.offset
                }.map(\.id)
                try updatePinned(true, entryIDs: Array(ordered.reversed()))
                if usesManualOrder { try applyImportedPinnedOrder(ordered) }
            }
            try updateHiddenFromHistory(true, entryIDs: newHiddenIDs.sorted())
            return PasteNowImportSummary(clipCount: imported.count, smartListCount: smartListIDs.count,
                                         skippedSmartListCount: skipped, exclusions: export.exclusions)
        }
    }

    private func pasteNowListMappings(for role: PasteNowListRole) throws -> [String: Int64] {
        let staleRule = role == .ordinary ? "rule IS NOT NULL" : "rule IS NULL"
        try connection.execute("""
            CREATE TABLE IF NOT EXISTS \(role.rawValue) (
                source_name TEXT PRIMARY KEY NOT NULL,
                list_id INTEGER NOT NULL UNIQUE REFERENCES lists(id) ON DELETE CASCADE
            );
            DELETE FROM \(role.rawValue) WHERE list_id IN (SELECT id FROM lists WHERE \(staleRule));
            """)
        let query = try connection.statement("SELECT source_name, list_id FROM \(role.rawValue)")
        var mappings: [String: Int64] = [:]
        while try query.next() {
            if let key = query.text(0) { mappings[key] = query.integer(1) }
        }
        return mappings
    }

    private func importPasteNowClip(_ draft: ClipDraft, customTitle: String?) throws
        -> (id: Int64, adoptsNativeFields: Bool, isNew: Bool) {
        let fingerprint = Self.fingerprint(draft.payload)
        if let match = try matchingClip(payload: draft.payload, fingerprint: fingerprint) {
            let id = match.integer(0)
            let hasCustomTitle = match.integer(2) != 0
            let timestamp = draft.createdAt.timeIntervalSince1970
            let recordedAt = match.real(3)
            if timestamp > recordedAt {
                _ = try writeClip(draft, knownMatch: match)
            } else {
                try restoreStagedClip(id)
            }
            if let customTitle, !hasCustomTitle { try updateCustomTitle(customTitle, id: id) }
            return (id, timestamp >= recordedAt, false)
        }
        let id = try insertClip(draft, fingerprint: fingerprint)
        if customTitle != nil {
            try connection.run("UPDATE clips SET custom_title = 1 WHERE id = ?", [.integer(id)])
        }
        return (id, true, true)
    }
}

private enum PasteNowListRole: String {
    case ordinary = "pastenow_migration_lists"
    case smart = "pastenow_migration_smart_lists"
}

private struct PasteNowMembership {
    let id: Int64
    let order: Int64
    let date: Date
    let offset: Int
}

private struct PasteNowExport: Decodable {
    private static let maximumFileBytes = 32 * 1_024 * 1_024
    private static let maximumItems = 10_000
    private static let maximumLists = 512

    struct List: Decodable {
        let name: String
        let listType: Int16
        let sortType: Int16?
        let filterRuleData: Data?

        var hasName: Bool { !name.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }

        private enum CodingKeys: String, CodingKey { case name, listType, sortType, filterRuleData }

        init(from decoder: Decoder) throws {
            let fields = try decoder.container(keyedBy: CodingKeys.self)
            name = try fields.decode(String.self, forKey: .name)
            listType = try fields.decode(Int16.self, forKey: .listType)
            sortType = try fields.decodeIfPresent(Int16.self, forKey: .sortType)
            filterRuleData = try? fields.decodeIfPresent(Data.self, forKey: .filterRuleData)
        }
    }

    struct Application: Decodable {
        let name: String
        let bundleID: String
    }

    let items: [PasteNowItem]
    let lists: [List]
    let applications: [Application]
    let exclusions: PasteNowExclusions

    private enum CodingKeys: String, CodingKey { case items, lists, applications, excludeRules, contentExcludeRules }

    init(from decoder: Decoder) throws {
        let fields = try decoder.container(keyedBy: CodingKeys.self)
        let applicationRules = try fields.nestedUnkeyedContainer(forKey: .excludeRules)
        let contentRules = try? fields.nestedUnkeyedContainer(forKey: .contentExcludeRules)
        let hasContentRules = try fields.contains(.contentExcludeRules) && !fields.decodeNil(forKey: .contentExcludeRules)
        exclusions = try PasteNowExclusions(applications: applicationRules, content: contentRules,
                                            malformedContent: hasContentRules && contentRules == nil)
        items = try fields.decode([PasteNowItem].self, forKey: .items)
        lists = try fields.decode([List].self, forKey: .lists)
        applications = try fields.decode([Application].self, forKey: .applications)
    }

    static func read(from url: URL) throws -> Self {
        guard url.isFileURL, try url.resourceValues(forKeys: [.isRegularFileKey]).isRegularFile == true else {
            throw PasteNowImportError.invalidFormat
        }
        let file = try FileHandle(forReadingFrom: url)
        defer { try? file.close() }
        let data = try file.read(upToCount: maximumFileBytes + 1) ?? Data()
        guard data.count <= maximumFileBytes else { throw PasteNowImportError.limitExceeded }
        let export: Self
        do {
            export = try JSONDecoder().decode(Self.self, from: data)
        } catch is DecodingError {
            throw PasteNowImportError.invalidFormat
        }
        guard export.items.count <= maximumItems, export.lists.count <= maximumLists,
              export.applications.count <= maximumItems else { throw PasteNowImportError.limitExceeded }
        return export
    }
}

private struct PasteNowItem: Decodable {
    private static let textType = "public.utf8-plain-text"
    private static let textTypes: Set<String> = [textType, "public.text", "public.utf16-plain-text", "public.utf16-external-plain-text"]
    private static let fileTypes: Set<String> = ["public.file-url", "NSFilenamesPboardType"]
    private static let imageTypes: Set<String> = [
        "public.image", "public.png", "public.jpeg", "public.tiff", "public.heic", "public.heif",
        "com.compuserve.gif", "com.apple.icns", "public.svg-image", "org.webmproject.webp", "com.adobe.pdf",
    ]
    private static let richTypes: Set<String> = ["public.rtf", "public.html", "com.apple.flat-rtfd", "com.apple.rtfd"]

    let checksum: String
    let baseUniformType: String
    let secondaryUniformType: String?
    let appBundleID: String?
    let timestamp: Date
    let title: String?
    let text: String?
    let urlData: Data?
    let listName: String?
    let sortOrder: Int64?
    let removedFromAll: Bool?
    let pasteItemDataStructArray: [ClipboardRepresentation]

    var nativeTypes: PasteNowTypes? {
        guard SmartListRule.isValidPasteNowUniformType(baseUniformType) else { return nil }
        let secondary = secondaryUniformType.flatMap { SmartListRule.isValidPasteNowUniformType($0) ? $0 : nil }
        return PasteNowTypes(primary: baseUniformType, secondary: secondary)
    }

    var customTitle: String? {
        guard let title, !title.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { return nil }
        return String(decoding: title.utf8.prefix(1_024), as: UTF8.self)
    }

    func draft(sourceApp: String?) throws -> ClipDraft {
        guard !checksum.isEmpty, !baseUniformType.isEmpty, timestamp.timeIntervalSince1970.isFinite else {
            throw PasteNowImportError.invalidFormat
        }
        var representations = pasteItemDataStructArray
        if representations.isEmpty {
            if baseUniformType == "public.url", let urlData, Self.linkText(urlData) != nil {
                representations.append(.init(type: "public.url", data: urlData))
            } else if Self.textTypes.contains(baseUniformType),
                      secondaryUniformType.map(Self.textTypes.contains) ?? true, let text {
                representations.append(.init(type: Self.textType, data: Data(text.utf8)))
            }
        }
        guard !representations.isEmpty else { throw PasteNowImportError.missingPayload }
        guard representations.count <= 128, representations.reduce(0, { $0 + $1.data.count }) <= 16 * 1_024 * 1_024 else {
            throw PasteNowImportError.limitExceeded
        }
        guard representations.allSatisfy({ !$0.type.isEmpty && $0.type.utf8.count <= 512
            && !$0.type.unicodeScalars.contains(where: CharacterSet.controlCharacters.contains) }) else {
            throw PasteNowImportError.invalidFormat
        }
        var types = Set(representations.map(\.type))
        types.insert(baseUniformType)
        if let secondaryUniformType { types.insert(secondaryUniformType) }
        let plainText = text ?? representations.lazy.compactMap(Self.readableText).first
        let kind = Self.kind(types, text: plainText, primary: baseUniformType)
        let title = customTitle ?? plainText.flatMap(ClipDraft.suggestedTitle(for:)) ?? kind.rawValue.capitalized
        return ClipDraft(kind: kind, title: title, text: plainText, sourceApp: sourceApp.map { String($0.prefix(256)) },
                         sourceBundleID: appBundleID.map { String($0.prefix(512)) },
                         payload: .init(items: [.init(representations: representations)]),
                         createdAt: timestamp)
    }

    private static func readableText(_ representation: ClipboardRepresentation) -> String? {
        switch representation.type {
        case textType: return String(data: representation.data, encoding: .utf8)
        case "public.utf16-plain-text":
            let data = representation.data
            let hasBOM = data.starts(with: [0xFF, 0xFE]) || data.starts(with: [0xFE, 0xFF])
            return String(data: data, encoding: hasBOM ? .utf16 : .utf16LittleEndian)
        case "public.utf16-external-plain-text": return String(data: representation.data, encoding: .utf16)
        case "public.url", "public.file-url": return linkText(representation.data)
        default: return nil
        }
    }

    private static func linkText(_ data: Data) -> String? {
        guard let value = String(data: data, encoding: .utf8), let url = URL(string: value), url.scheme != nil else {
            return nil
        }
        return value
    }

    private static func kind(_ types: Set<String>, text: String?, primary: String) -> ClipKind {
        if !types.isDisjoint(with: fileTypes) { return .file }
        if types.contains("com.apple.cocoa.pasteboard.color") { return .color }
        // A browser can attach an icon to an explicitly typed URL.
        if primary == "public.url" { return .link }
        if !types.isDisjoint(with: imageTypes) { return .image }
        if types.contains("public.url") { return .link }
        if !types.isDisjoint(with: richTypes) { return .richText }
        if text != nil || !types.isDisjoint(with: textTypes) { return .text }
        return .other
    }
}
