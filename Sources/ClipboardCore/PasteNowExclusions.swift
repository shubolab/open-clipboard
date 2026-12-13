import Foundation

public struct PasteNowExclusions: Equatable, Sendable {
    public struct Application: Codable, Equatable, Sendable {
        public let appBundleID: String
        public let enabled: Bool

        fileprivate enum CodingKeys: String, CodingKey { case appBundleID, enabled }

        public init(appBundleID: String, enabled: Bool) {
            self.appBundleID = appBundleID
            self.enabled = enabled
        }

        public init(from decoder: Decoder) throws {
            let fields = try decoder.container(keyedBy: CodingKeys.self)
            appBundleID = try fields.decode(String.self, forKey: .appBundleID)
            enabled = try fields.decode(Bool.self, forKey: .enabled)
            guard !appBundleID.isEmpty, appBundleID.utf8.count <= 512 else {
                throw DecodingError.dataCorruptedError(forKey: .appBundleID, in: fields,
                                                       debugDescription: "Invalid exclusion bundle identifier")
            }
        }
    }

    public struct Content: Codable, Equatable, Sendable {
        public enum Kind: String, CaseIterable, Codable, Sendable {
            case filePathPrefix, filePathContains, fileNamePattern, pasteboardType, textContains, textPrefix, textRegex
        }

        public let id: UUID?
        public let kind: Kind
        public let pattern: String
        public let name: String?
        public let enabled: Bool
        public let isCaseSensitive: Bool
        public let presetID: String?

        fileprivate enum CodingKeys: String, CodingKey {
            case id, kind, pattern, name, enabled, isCaseSensitive, presetID
        }

        public init(id: UUID? = nil, kind: Kind, pattern: String, name: String? = nil,
                    enabled: Bool, isCaseSensitive: Bool, presetID: String? = nil) {
            self.id = id
            self.kind = kind
            self.pattern = pattern
            self.name = name
            self.enabled = enabled
            self.isCaseSensitive = isCaseSensitive
            self.presetID = presetID
        }

        public init(from decoder: Decoder) throws {
            let fields = try decoder.container(keyedBy: CodingKeys.self)
            id = try fields.decodeIfPresent(UUID.self, forKey: .id)
            kind = try fields.decode(Kind.self, forKey: .kind)
            pattern = try fields.decode(String.self, forKey: .pattern)
            name = try fields.decodeIfPresent(String.self, forKey: .name)
            enabled = try fields.decode(Bool.self, forKey: .enabled)
            isCaseSensitive = try fields.decode(Bool.self, forKey: .isCaseSensitive)
            presetID = try fields.decodeIfPresent(String.self, forKey: .presetID)
            guard !pattern.isEmpty, pattern.utf8.count <= 1_024 else {
                throw DecodingError.dataCorruptedError(forKey: .pattern, in: fields,
                                                       debugDescription: "Invalid exclusion pattern length")
            }
            guard name?.utf8.count ?? 0 <= 1_024 else {
                throw DecodingError.dataCorruptedError(forKey: .name, in: fields,
                                                       debugDescription: "Exclusion name is too long")
            }
            guard presetID?.utf8.count ?? 0 <= 1_024 else {
                throw DecodingError.dataCorruptedError(forKey: .presetID, in: fields,
                                                       debugDescription: "Exclusion preset identifier is too long")
            }
        }
    }

    public let applications: [Application]
    public let content: [Content]
    public let skippedCount: Int

    private static let maximumEntriesPerFamily = 512

    public init(applications: [Application] = [], content: [Content] = [], skippedCount: Int = 0) {
        self.applications = applications
        self.content = content
        self.skippedCount = max(0, skippedCount)
    }

    func validForExport() -> Self {
        let apps = applications.lazy.filter { !$0.appBundleID.isEmpty && $0.appBundleID.utf8.count <= 512 }
        let rules = content.lazy.filter {
            !$0.pattern.isEmpty && $0.pattern.utf8.count <= 1_024
                && ($0.name?.utf8.count ?? 0) <= 1_024 && ($0.presetID?.utf8.count ?? 0) <= 1_024
        }
        let exportedApps = Array(apps.prefix(Self.maximumEntriesPerFamily))
        let exportedRules = Array(rules.prefix(Self.maximumEntriesPerFamily))
        let omitted = (applications.count - exportedApps.count) + (content.count - exportedRules.count)
        let (total, overflow) = skippedCount.addingReportingOverflow(omitted)
        return .init(applications: exportedApps, content: exportedRules, skippedCount: overflow ? Int.max : total)
    }

    init(applications: UnkeyedDecodingContainer, content: UnkeyedDecodingContainer?, malformedContent: Bool) throws {
        var applicationRules = applications
        var skipped = malformedContent ? 1 : 0
        self.applications = try Self.decodeFamily(&applicationRules, as: Application.init(from:), skipped: &skipped)
        if var contentRules = content {
            self.content = try Self.decodeFamily(&contentRules, as: Content.init(from:), skipped: &skipped)
        } else {
            self.content = []
        }
        skippedCount = skipped
    }

    private static func decodeFamily<Value>(_ entries: inout UnkeyedDecodingContainer,
                                            as decode: (Decoder) throws -> Value, skipped: inout Int) throws -> [Value] {
        var values: [Value] = []
        while !entries.isAtEnd, entries.currentIndex < maximumEntriesPerFamily {
            // A decoder advances past one entry even when that entry does not decode as a rule.
            let decoder = try entries.superDecoder()
            if let value = try? decode(decoder) { values.append(value) }
            else { skipped += 1 }
        }
        if let count = entries.count {
            skipped += count - entries.currentIndex
        } else {
            while !entries.isAtEnd {
                _ = try entries.superDecoder()
                skipped += 1
            }
        }
        return values
    }
}
