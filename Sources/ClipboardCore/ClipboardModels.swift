import Foundation

public enum ClipKind: String, CaseIterable, Codable, Sendable {
    case text, richText, link, image, file, color, other
}

public struct ClipboardRepresentation: Codable, Equatable, Sendable {
    public let type: String
    public let data: Data

    public init(type: String, data: Data) {
        self.type = type
        self.data = data
    }
}

public struct ClipboardItem: Codable, Equatable, Sendable {
    public let representations: [ClipboardRepresentation]

    public init(representations: [ClipboardRepresentation]) {
        self.representations = representations
    }
}

public struct ClipboardPayload: Codable, Equatable, Sendable {
    public let items: [ClipboardItem]

    public var byteCount: Int {
        var total = 0
        for item in items {
            for representation in item.representations { total += representation.data.count }
        }
        return total
    }

    public init(items: [ClipboardItem]) {
        self.items = items
    }
}

public struct ClipDraft: Sendable {
    public let kind: ClipKind
    public let title: String
    public let text: String?
    public let sourceApp: String?
    public let sourceBundleID: String?
    public let payload: ClipboardPayload
    public let createdAt: Date
    public let nativeTypeOrder: [String]?
    /// The capture's verified preview result for its first file, when available.
    public let hasImageFileThumbnail: Bool?

    /// New and imported clips use the first nonempty line, including any
    /// indentation. Stop at the title limit even on very long single lines.
    public static func suggestedTitle(for text: String) -> String? {
        let line = text.drop(while: \.isNewline).prefix(140).prefix(while: { !$0.isNewline })
        return line.isEmpty ? nil : String(line)
    }

    public init(
        kind: ClipKind,
        title: String,
        text: String? = nil,
        sourceApp: String? = nil,
        sourceBundleID: String? = nil,
        payload: ClipboardPayload,
        createdAt: Date = .now,
        nativeTypeOrder: [String]? = nil,
        hasImageFileThumbnail: Bool? = nil
    ) {
        self.kind = kind
        self.title = title
        self.text = text
        self.sourceApp = sourceApp
        self.sourceBundleID = sourceBundleID
        self.payload = payload
        self.createdAt = createdAt
        self.nativeTypeOrder = nativeTypeOrder
        self.hasImageFileThumbnail = hasImageFileThumbnail
    }
}

public struct ClipSummary: Equatable, Sendable {
    public let id: Int64
    public let kind: ClipKind
    public let title: String
    public let hasCustomTitle: Bool
    /// A bounded excerpt for the list and text-only previews. The payload contains the original data.
    public let text: String?
    public let sourceApp: String?
    public let sourceBundleID: String?
    public let createdAt: Date
    public let isPinned: Bool
    public let byteCount: Int
    public let isHiddenFromHistory: Bool
}

public struct SmartListRule: Codable, Equatable, Sendable {
    public enum MatchMode: String, Codable, Sendable {
        case all, any
    }

    public enum CalendarPeriod: String, CaseIterable, Codable, Sendable {
        case today, yesterday, thisWeek, thisMonth, thisYear
    }

    public enum PasteNowCreationDate: Codable, Equatable, Sendable {
        case dynamicDate(CalendarPeriod)
        case staticDate(Date)
    }

    public enum Condition: Codable, Equatable, Sendable {
        case historySearch(String)
        case containsText(String)
        case kinds([ClipKind])
        case sourceApps([String])
        case pastDays(Int)
        case calendarPeriod(CalendarPeriod)
        case date(Date)
        case pasteNowCreationDate(PasteNowCreationDate)
        case pasteNowContainsText(String)
        case pasteNowFileExtension(String)
        case pasteNowUniformType(String)
        case fileExtensions([String])
    }

    public let matchMode: MatchMode
    public let conditions: [Condition]

    public static let maximumConditions = 32
    public static let maximumFileExtensions = 64
    static let maximumFileExtensionBytes = 1_024
    private static let invalidFileExtensionCharacters = CharacterSet(charactersIn: "/\\*?,;，；")
        .union(.whitespacesAndNewlines)
        .union(.controlCharacters)
    private static let invalidUniformTypeCharacters = CharacterSet.whitespacesAndNewlines.union(.controlCharacters)

    public var search: String {
        for case .historySearch(let value) in conditions { return value }
        return ""
    }

    public var kinds: [ClipKind] {
        for case .kinds(let value) in conditions { return value }
        return []
    }

    public var sourceBundleIDs: [String] {
        for case .sourceApps(let value) in conditions { return value }
        return []
    }

    public var maxAgeDays: Int? {
        for case .pastDays(let value) in conditions { return value }
        return nil
    }

    public var fileExtensions: [String] {
        for case .fileExtensions(let value) in conditions { return value }
        return []
    }

    public init(matchMode: MatchMode, conditions: [Condition]) {
        self.matchMode = matchMode
        self.conditions = conditions.prefix(Self.maximumConditions).compactMap(Self.normalizedCondition)
    }

    public init(
        search: String = "", kinds: [ClipKind] = [], sourceBundleIDs: [String] = [], maxAgeDays: Int? = nil,
        fileExtensions: [String] = []
    ) {
        var legacy: [Condition] = [.historySearch(search), .kinds(kinds), .sourceApps(sourceBundleIDs)]
        if let maxAgeDays { legacy.append(.pastDays(max(0, maxAgeDays))) }
        legacy.append(.fileExtensions(fileExtensions))
        self.init(matchMode: .all, conditions: legacy)
    }

    private enum CodingKeys: String, CodingKey {
        case matchMode, conditions, search, kinds, sourceBundleIDs, maxAgeDays, fileExtensions
    }

    public init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: CodingKeys.self)
        if values.contains(.conditions) || values.contains(.matchMode) {
            let mode = try values.decode(MatchMode.self, forKey: .matchMode)
            let conditions = try values.decode([Condition].self, forKey: .conditions)
            guard conditions.count <= Self.maximumConditions,
                  conditions.allSatisfy({ Self.normalizedCondition($0) != nil }) else {
                throw DecodingError.dataCorruptedError(forKey: .conditions, in: values,
                                                       debugDescription: "Invalid smart list conditions")
            }
            self.init(matchMode: mode, conditions: conditions)
            return
        }
        let extensions = try values.decodeIfPresent([String].self, forKey: .fileExtensions) ?? []
        guard extensions.count <= Self.maximumFileExtensions,
              extensions.allSatisfy({ Self.normalizedFileExtension($0) != nil }) else {
            throw DecodingError.dataCorruptedError(forKey: .fileExtensions, in: values,
                                                   debugDescription: "Invalid smart list file extensions")
        }
        self.init(search: try values.decode(String.self, forKey: .search),
                  kinds: try values.decode([ClipKind].self, forKey: .kinds),
                  sourceBundleIDs: try values.decode([String].self, forKey: .sourceBundleIDs),
                  maxAgeDays: try values.decodeIfPresent(Int.self, forKey: .maxAgeDays),
                  fileExtensions: extensions)
    }

    public func encode(to encoder: Encoder) throws {
        var values = encoder.container(keyedBy: CodingKeys.self)
        // Keep simple lists readable by older app versions when the rule is unchanged.
        let legacy = Self(search: search, kinds: kinds, sourceBundleIDs: sourceBundleIDs,
                          maxAgeDays: maxAgeDays, fileExtensions: fileExtensions)
        if legacy == self {
            try values.encode(search, forKey: .search)
            try values.encode(kinds, forKey: .kinds)
            try values.encode(sourceBundleIDs, forKey: .sourceBundleIDs)
            try values.encodeIfPresent(maxAgeDays, forKey: .maxAgeDays)
            try values.encode(fileExtensions, forKey: .fileExtensions)
        } else {
            try values.encode(matchMode, forKey: .matchMode)
            try values.encode(conditions, forKey: .conditions)
        }
    }

    private static func normalizedCondition(_ condition: Condition) -> Condition? {
        switch condition {
        case .historySearch(let value):
            return value.isEmpty ? nil : condition
        case .containsText(let value):
            let text = String(decoding: value.utf8.prefix(4_096), as: UTF8.self)
                .trimmingCharacters(in: .whitespacesAndNewlines)
            return text.isEmpty ? nil : .containsText(text)
        case .kinds(let value):
            let normalized = ClipKind.allCases.filter(value.contains)
            return normalized.isEmpty ? nil : .kinds(normalized)
        case .sourceApps(let value):
            let normalized = Array(Set(value)).sorted()
            return normalized.isEmpty ? nil : .sourceApps(normalized)
        case .pastDays(let value):
            return value < 0 ? nil : condition
        case .calendarPeriod, .pasteNowCreationDate(.dynamicDate):
            return condition
        case .date(let value), .pasteNowCreationDate(.staticDate(let value)):
            return value.timeIntervalSinceReferenceDate.isFinite ? condition : nil
        case .pasteNowContainsText(let value):
            return !value.isEmpty && value.utf8.count <= 4_096 ? condition : nil
        case .pasteNowFileExtension(let value):
            return Self.normalizedPasteNowFileExtension(value).map(Condition.pasteNowFileExtension)
        case .pasteNowUniformType(let value):
            return Self.isValidPasteNowUniformType(value) ? condition : nil
        case .fileExtensions(let value):
            let normalized = Array(Set(value.prefix(Self.maximumFileExtensions).compactMap(Self.normalizedFileExtension))).sorted()
            return normalized.isEmpty ? nil : .fileExtensions(normalized)
        }
    }

    public static func normalizedFileExtension(_ value: String) -> String? {
        let trimmed = value.trimmingCharacters(in: .whitespacesAndNewlines)
        let suffix = trimmed.hasPrefix("*.") ? trimmed.dropFirst(2) : trimmed.hasPrefix(".") ? trimmed.dropFirst() : trimmed[...]
        guard !suffix.isEmpty, suffix.utf8.count <= maximumFileExtensionBytes,
              !suffix.split(separator: ".", omittingEmptySubsequences: false).contains(where: \.isEmpty),
              !suffix.unicodeScalars.contains(where: invalidFileExtensionCharacters.contains) else { return nil }
        let normalized = suffix.lowercased().precomposedStringWithCanonicalMapping
        return normalized.utf8.count <= maximumFileExtensionBytes ? normalized : nil
    }

    public static func normalizedPasteNowFileExtension(_ value: String) -> String? {
        let trimmed = value.trimmingCharacters(in: .whitespacesAndNewlines)
        let suffix = trimmed.drop(while: { $0 == "*" || $0 == "." || $0.isWhitespace }).lowercased()
        return !suffix.isEmpty && suffix.utf8.count <= maximumFileExtensionBytes ? suffix : nil
    }

    public static func isValidPasteNowUniformType(_ value: String) -> Bool {
        !value.isEmpty && value.utf8.count <= 512
            && !value.unicodeScalars.contains(where: invalidUniformTypeCharacters.contains)
    }

    var requiresPasteNowText: Bool {
        conditions.contains { condition in
            switch condition {
            case .pasteNowContainsText, .pasteNowFileExtension: return true
            default: return false
            }
        }
    }

    var requiresPasteNowTypes: Bool {
        conditions.contains { condition in
            if case .pasteNowUniformType = condition { return true }
            return false
        }
    }
}

public enum ClipListSortMode: Int64, Sendable {
    case byTime = 0
    case manual = 1
}

public struct ClipList: Equatable, Sendable {
    public let id: Int64
    public let name: String
    public let rule: SmartListRule?
    public let sortMode: ClipListSortMode
}

public enum HistoryStoreError: LocalizedError {
    case sqlite(code: Int32, message: String)
    case invalidArchive
    case unreadablePayload
    case invalidListName
    case invalidClipTitle
    case invalidManualList
    case emptyPayload
    case selectionTooLarge
    case deletionBatchTooLarge
    case archiveIsActiveDatabase

    public var errorDescription: String? {
        switch self {
        case .sqlite(let code, let message): return "Clipboard database error (\(code)): \(message)"
        case .invalidArchive: return "The file is not a supported Open Clipboard archive."
        case .unreadablePayload: return "An unreadable clip was hidden. Its original data remains in the database."
        case .invalidListName: return "Enter a name for the list."
        case .invalidClipTitle: return "Enter a name for the clipping."
        case .invalidManualList: return "Select a manual list to change its contents."
        case .emptyPayload: return "The clipboard item has no representations."
        case .selectionTooLarge: return "The selected clips are too large to copy together."
        case .deletionBatchTooLarge: return "Select 10,000 or fewer clippings to delete at once."
        case .archiveIsActiveDatabase: return "Choose a location other than the active clipboard database."
        }
    }
}
