import AppKit
import ClipboardCore
import UniformTypeIdentifiers

struct ClipboardExclusionRule: Identifiable, Codable, Equatable, Sendable {
    enum Field: String, CaseIterable, Codable, Sendable {
        case text, filename, path, pasteboardType, sourceApp
    }

    enum Operation: String, CaseIterable, Codable, Sendable {
        case contains, isExactly, startsWith, endsWith, regularExpression, filenameGlob
    }

    enum Suggestion: Sendable {
        case exactMatch, fileExtension, parentFolder, allImages
    }

    static let maximumRules = 128
    static let maximumPatternBytes = 1_024

    let id: UUID
    var isEnabled: Bool
    var field: Field
    var operation: Operation
    var pattern: String
    var caseSensitive: Bool
    var pasteNowKind: PasteNowExclusions.Content.Kind?
    var name: String?
    var presetID: String?

    init(id: UUID = UUID(), isEnabled: Bool = true, field: Field, operation: Operation,
         pattern: String, caseSensitive: Bool = false, pasteNowKind: PasteNowExclusions.Content.Kind? = nil,
         name: String? = nil, presetID: String? = nil) {
        self.id = id
        self.isEnabled = isEnabled
        self.field = field
        self.operation = operation
        self.pattern = pattern
        self.caseSensitive = caseSensitive
        self.pasteNowKind = pasteNowKind
        self.name = name
        self.presetID = presetID
    }

    func validate() throws {
        _ = try preparedRegex()
    }

    func validateEditorInput() throws {
        try validate()
        if let pasteNowIdentity {
            guard !pasteNowIdentity.pattern.isEmpty else { throw ClipboardExclusionRuleError.emptyPattern }
            guard (name?.utf8.count ?? 0) <= 1_024 else { throw ClipboardExclusionRuleError.nameTooLong }
        }
    }

    fileprivate func preparedRegex() throws -> NSRegularExpression? {
        guard !pattern.isEmpty else { throw ClipboardExclusionRuleError.emptyPattern }
        guard pattern.utf8.count <= Self.maximumPatternBytes else { throw ClipboardExclusionRuleError.patternTooLong }
        if let pasteNowKind {
            let pair = Self.condition(for: pasteNowKind)
            guard field == pair.field, operation == pair.operation else { throw ClipboardExclusionRuleError.invalidArchive }
        }
        if operation == .filenameGlob {
            guard field == .filename else { throw ClipboardExclusionRuleError.invalidGlobField }
            return try PasteNowExclusionMatching.filenameExpression(pattern, caseSensitive: caseSensitive)
        }
        guard operation == .regularExpression else { return nil }
        do {
            return try NSRegularExpression(pattern: pattern, options: caseSensitive ? [] : [.caseInsensitive])
        } catch {
            throw ClipboardExclusionRuleError.invalidRegularExpression
        }
    }

    func replacingID(_ id: UUID) -> Self {
        Self(id: id, isEnabled: isEnabled, field: field, operation: operation, pattern: pattern,
             caseSensitive: caseSensitive, pasteNowKind: pasteNowKind, name: name, presetID: presetID)
    }

    func hasSameCondition(as rule: Self) -> Bool {
        field == rule.field && operation == rule.operation && pattern == rule.pattern
            && caseSensitive == rule.caseSensitive && pasteNowKind == rule.pasteNowKind
    }

    struct PasteNowContentIdentity: Hashable {
        let kind: PasteNowExclusions.Content.Kind
        let caseSensitive: Bool
        let pattern: String
    }

    var pasteNowIdentity: PasteNowContentIdentity? {
        guard let pasteNowKind else { return nil }
        let normalized = PasteNowExclusionMatching.normalizedPattern(pattern, kind: pasteNowKind)
        return PasteNowContentIdentity(kind: pasteNowKind, caseSensitive: caseSensitive,
                                       pattern: caseSensitive ? normalized : normalized.lowercased())
    }

    func hasSameEditorCondition(as rule: Self) -> Bool {
        if let pasteNowIdentity { return pasteNowIdentity == rule.pasteNowIdentity }
        return hasSameCondition(as: rule)
    }

    static func pasteNowKind(matching field: Field, operation: Operation) -> PasteNowExclusions.Content.Kind? {
        PasteNowExclusions.Content.Kind.allCases.first { condition(for: $0) == (field, operation) }
    }

    mutating func setPasteNowKind(_ kind: PasteNowExclusions.Content.Kind?) {
        if pasteNowKind != kind { presetID = nil }
        pasteNowKind = kind
        if let kind { (field, operation) = Self.condition(for: kind) }
    }

    mutating func setEditedPattern(_ value: String, caseSensitive: Bool) {
        let normalized = pasteNowKind.map { PasteNowExclusionMatching.normalizedPattern(value, kind: $0) } ?? value
        let previous = pasteNowKind.map { PasteNowExclusionMatching.normalizedPattern(pattern, kind: $0) } ?? pattern
        if normalized != previous || caseSensitive != self.caseSensitive { presetID = nil }
        pattern = normalized
        self.caseSensitive = caseSensitive
    }

    private static func condition(for kind: PasteNowExclusions.Content.Kind) -> (field: Field, operation: Operation) {
        switch kind {
        case .filePathPrefix: return (.path, .startsWith)
        case .filePathContains: return (.path, .contains)
        case .fileNamePattern: return (.filename, .filenameGlob)
        case .pasteboardType: return (.pasteboardType, .isExactly)
        case .textContains: return (.text, .contains)
        case .textPrefix: return (.text, .startsWith)
        case .textRegex: return (.text, .regularExpression)
        }
    }

    static func mergingPasteNow(_ exclusions: PasteNowExclusions, with existing: [Self],
                                blockedApps: Set<String> = []) -> PasteNowExclusionMerge {
        let apps = exclusions.applications.map {
            Self(isEnabled: $0.enabled, field: .sourceApp, operation: .isExactly, pattern: $0.appBundleID, caseSensitive: true)
        }
        let content = exclusions.content.map { rule in
            let pair = Self.condition(for: rule.kind)
            return Self(id: rule.id ?? UUID(), isEnabled: rule.enabled, field: pair.field, operation: pair.operation,
                        pattern: PasteNowExclusionMatching.normalizedPattern(rule.pattern, kind: rule.kind),
                        caseSensitive: rule.isCaseSensitive, pasteNowKind: rule.kind, name: rule.name, presetID: rule.presetID)
        }
        var rules = existing
        var duplicateCount = 0
        var skippedCount = exclusions.skippedCount
        var capacityCount = 0
        for rule in apps + content {
            guard (try? rule.validate()) != nil else {
                skippedCount += 1
                continue
            }
            if (rule.field == .sourceApp && blockedApps.contains(rule.pattern))
                || rules.contains(where: { $0.hasSameCondition(as: rule) }) {
                duplicateCount += 1
            } else if rules.count >= maximumRules {
                capacityCount += 1
            } else {
                let candidate = rules.contains(where: { $0.id == rule.id }) ? rule.replacingID(UUID()) : rule
                rules.append(candidate)
            }
        }
        return PasteNowExclusionMerge(rules: rules, addedCount: rules.count - existing.count,
                                      duplicateCount: duplicateCount, skippedCount: skippedCount, capacityCount: capacityCount)
    }

    static func suggestion(_ suggestion: Suggestion, for entry: ClipSummary, in store: HistoryStore) throws -> Self? {
        if suggestion == .allImages {
            guard try store.entry(for: entry.id) == entry else { return nil }
            return allImagesRule
        }
        let payload: ClipboardPayload?
        switch entry.kind {
        case .image, .other, .file:
            guard let sample = try store.exclusionSample(for: entry, maximumTextBytes: 0) else { return nil }
            if entry.kind != .file {
                guard suggestion == .exactMatch else { return nil }
                // Match the PNG preference in ClipPresentation.imageRepresentation without reading pixels.
                let types = sample.itemTypes.joined()
                let type = types.first { $0 == UTType.png.identifier } ?? types.first(where: ClipPresentation.isImageType)
                return exact(.pasteboardType, type ?? sample.itemTypes.first?.first)
            }
            payload = sample.files
        case .link:
            payload = try ClipReference.readLinkForPreview(entry, in: store, requireCompleteText: true)
        case .text, .richText, .color:
            payload = try store.previewFormats(for: entry, selecting: { types, sizes, single in
                if entry.kind == .color, let color = types.firstIndex(of: NSPasteboard.PasteboardType.color.rawValue) {
                    return single && sizes[color] <= 65_536 ? [color] : nil
                }
                return exactTextIndices(types, sizes)
            }, maximumBytes: 1_048_576, maximumLegacyBytes: 1_048_576)
        }
        guard let payload else { return nil }
        return Self.suggestion(suggestion, for: entry, payload: payload)
    }

    // Pick the same representation used at capture. A large primary string
    // must reject the whole suggestion, even if there is a shorter alternative.
    private static func exactTextIndices(_ types: [String], _ sizes: [Int]) -> [Int]? {
        // decodeString accepts UTF-8 and UTF-16 (including the byte order mark).
        let maximumStringBytes = 2 * (maximumPatternBytes + 1)
        if let index = types.firstIndex(of: "public.utf8-plain-text") ?? types.firstIndex(of: "public.url") {
            return sizes[index] <= maximumStringBytes ? [index] : nil
        }
        if let index = types.firstIndex(of: "public.rtf") { return [index] }
        if let index = types.firstIndex(where: { UTType($0)?.conforms(to: .plainText) == true }) {
            return sizes[index] <= maximumStringBytes ? [index] : nil
        }
        if let index = types.firstIndex(of: "public.html"), sizes[index] <= 256 * 1_024 { return [index] }
        return nil
    }

    private static var allImagesRule: Self {
        Self(field: .pasteboardType, operation: .isExactly, pattern: UTType.image.identifier)
    }

    static func suggestion(_ suggestion: Suggestion, for entry: ClipSummary, payload: ClipboardPayload) -> Self? {
        switch suggestion {
        case .exactMatch:
            return exactSuggestion(for: entry, payload: payload)
        case .fileExtension:
            guard let suffix = ClipPresentation.firstFileURL(payload)?.pathExtension, !suffix.isEmpty,
                  suffix.utf8.count < maximumPatternBytes else { return nil }
            return Self(field: .filename, operation: .endsWith, pattern: "." + suffix)
        case .parentFolder:
            guard let file = ClipPresentation.firstFileURL(payload) else { return nil }
            let path = file.deletingLastPathComponent().path
            let prefix = path.hasSuffix("/") ? path : path + "/"
            guard !path.isEmpty, prefix.utf8.count <= maximumPatternBytes else { return nil }
            return Self(field: .path, operation: .startsWith, pattern: prefix, caseSensitive: true)
        case .allImages:
            return allImagesRule
        }
    }

    private static func exactSuggestion(for entry: ClipSummary, payload: ClipboardPayload) -> Self? {
        switch entry.kind {
        case .file:
            return exact(.filename, ClipPresentation.firstFileURL(payload)?.lastPathComponent)
        case .text, .richText, .color:
            if entry.kind == .color, let color = ColorClipPresentation.nativeColor(in: payload) {
                return exact(.text, color.hexString)
            }
            return exact(.text, exactText(payload))
        case .link:
            if payload.items.count > 1 { return exact(.text, LinkTitles.indexedGroupText(in: payload)) }
            return exact(.text, ClipPresentation.linkText(payload))
        case .image, .other:
            return exact(.pasteboardType, ClipPresentation.imageRepresentation(payload)?.type
                         ?? payload.items.first?.representations.first?.type)
        }
    }

    private static func exactText(_ payload: ClipboardPayload) -> String? {
        // Match the HTML fallback budget in MacClipboard.richTextForSearch.
        // An exact condition must include every part, even an empty last field.
        var htmlAttempts = 16
        var htmlBytes = 256 * 1_024
        var text = ""
        for (index, item) in payload.items.enumerated() {
            let part = autoreleasepool { () -> String? in
                if let plain = ClipPresentation.plainText(.init(items: [item])) { return plain }
                guard htmlAttempts > 0,
                      let html = item.representations.first(where: { $0.type == "public.html" }),
                      html.data.count <= htmlBytes else { return nil }
                htmlAttempts -= 1
                htmlBytes -= html.data.count
                return ClipboardHTMLText.inItem(item)
            }
            guard let part, part.utf8.count + (index == 0 ? 0 : 1) <= maximumPatternBytes - text.utf8.count else { return nil }
            if index > 0 { text.append("\n") }
            text.append(part)
        }
        return text
    }

    private static func exact(_ field: Field, _ pattern: String?) -> Self? {
        guard let pattern, !pattern.isEmpty, pattern.utf8.count <= maximumPatternBytes else { return nil }
        return Self(field: field, operation: .isExactly, pattern: pattern, caseSensitive: true)
    }

    struct Preset: Sendable {
        let nameKey: String
        let field: Field
        let operation: Operation
        let pattern: String

        var rule: ClipboardExclusionRule { .init(field: field, operation: operation, pattern: pattern) }
    }

    static let suggestedPresets: [Preset] = [
        .init(nameKey: "Private Key Blocks", field: .text, operation: .contains, pattern: "PRIVATE KEY-----"),
        .init(nameKey: "Bearer Authorization Headers", field: .text, operation: .regularExpression,
              pattern: #"(?m)^[ \t]*authorization[ \t]*:[ \t]*bearer[ \t]+\S"#),
        .init(nameKey: "One-Time Password Setup Links", field: .text, operation: .contains, pattern: "otpauth://"),
        .init(nameKey: "Environment Files", field: .filename, operation: .regularExpression, pattern: #"^\.env(?:\..+)?$"#),
    ]

    struct PasteNowPreset: Sendable {
        let nameKey: String
        let id: String
        let kind: PasteNowExclusions.Content.Kind
        let pattern: String

        func rule(named name: String) -> ClipboardExclusionRule {
            let (field, operation) = ClipboardExclusionRule.condition(for: kind)
            return ClipboardExclusionRule(field: field, operation: operation, pattern: pattern,
                                          pasteNowKind: kind, name: name, presetID: id)
        }
    }

    static let pasteNowPresets: [PasteNowPreset] = [
        .init(nameKey: "NetEase UU Remote", id: "builtin.netease-uuremote", kind: .filePathPrefix,
              pattern: "~/Library/Application Support/com.netease.uuremote.server/Clipboard"),
        .init(nameKey: "Xiaomi Interconnect", id: "builtin.xiaomi-interconnect", kind: .pasteboardType,
              pattern: "com.xiaomi.dist_clipboard"),
        .init(nameKey: "Temporary Files", id: "builtin.tmp-files", kind: .fileNamePattern, pattern: "*.tmp"),
        .init(nameKey: "Files", id: "builtin.public-file-url", kind: .pasteboardType, pattern: "public.file-url"),
        .init(nameKey: "Images", id: "builtin.public-image", kind: .pasteboardType, pattern: "public.image"),
        .init(nameKey: "PEM Private Keys / Certificates", id: "builtin.pem-private-key", kind: .textPrefix, pattern: "-----BEGIN "),
    ]
}

struct PasteNowExclusionMerge {
    let rules: [ClipboardExclusionRule]
    let addedCount: Int
    let duplicateCount: Int
    let skippedCount: Int
    let capacityCount: Int
}

enum ClipboardExclusionRuleError: LocalizedError {
    case emptyPattern, patternTooLong, nameTooLong, invalidRegularExpression, tooManyRules, duplicateRuleIDs
    case invalidArchive, archiveTooLarge, unsupportedVersion, invalidGlobField

    var errorDescription: String? {
        switch self {
        case .emptyPattern: return uiText("Enter a value to match.")
        case .patternTooLong: return uiText("The exclusion rule value is too long.")
        case .nameTooLong: return uiText("The exclusion rule label is too long.")
        case .invalidRegularExpression: return uiText("Enter a valid regular expression.")
        case .tooManyRules: return uiText("Content exclusions support up to 128 rules.")
        case .duplicateRuleIDs: return uiText("The exclusion rules contain duplicate identifiers.")
        case .invalidArchive: return uiText("This file is not an Open Clipboard exclusion rules file.")
        case .archiveTooLarge: return uiText("The exclusion rules file is too large.")
        case .unsupportedVersion: return uiText("This version of the exclusion rules file is unsupported.")
        case .invalidGlobField: return uiText("Wildcard patterns can only match file names.")
        }
    }
}

enum ClipboardExclusionArchive {
    static let maximumBytes = 1_048_576
    private static let format = "dev.openclipboard.content-exclusions"
    private static let version = 1

    private struct Envelope: Codable {
        let format: String
        let version: Int
        let rules: [ClipboardExclusionRule]
    }

    static func encode(_ rules: [ClipboardExclusionRule]) throws -> Data {
        try validate(rules)
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys, .withoutEscapingSlashes]
        let data = try encoder.encode(Envelope(format: format, version: version, rules: rules))
        guard data.count <= maximumBytes else { throw ClipboardExclusionRuleError.archiveTooLarge }
        return data
    }

    static func decode(_ data: Data) throws -> [ClipboardExclusionRule] {
        guard data.count <= maximumBytes else { throw ClipboardExclusionRuleError.archiveTooLarge }
        guard let envelope = try? JSONDecoder().decode(Envelope.self, from: data), envelope.format == format else {
            throw ClipboardExclusionRuleError.invalidArchive
        }
        guard envelope.version == version else { throw ClipboardExclusionRuleError.unsupportedVersion }
        try validate(envelope.rules)
        return envelope.rules
    }

    private static func validate(_ rules: [ClipboardExclusionRule]) throws {
        guard rules.count <= ClipboardExclusionRule.maximumRules else { throw ClipboardExclusionRuleError.tooManyRules }
        guard Set(rules.map(\.id)).count == rules.count else { throw ClipboardExclusionRuleError.duplicateRuleIDs }
        try rules.forEach { try $0.validate() }
    }
}

enum ClipboardExclusionTestResult {
    case noClipboard, unavailable, clipboardChanged, noMatch
    case matched(ClipboardExclusionRule)
}

struct ClipboardExclusionTestReport {
    let result: ClipboardExclusionTestResult
    let advertisedTypeCount: Int
    let sampleTypes: [String]

    init(_ result: ClipboardExclusionTestResult, advertisedTypeCount: Int = 0, sampleTypes: [String] = []) {
        self.result = result
        self.advertisedTypeCount = advertisedTypeCount
        self.sampleTypes = sampleTypes
    }
}

struct ClipboardExclusionMatcher: Sendable {
    private struct Condition: Sendable {
        let rule: ClipboardExclusionRule
        let regex: NSRegularExpression?

        init(_ rule: ClipboardExclusionRule) throws {
            self.rule = rule
            regex = try rule.preparedRegex()
        }

        func matches(_ value: String) -> Bool {
            let options: String.CompareOptions = rule.caseSensitive ? [] : [.caseInsensitive]
            switch rule.operation {
            case .contains: return value.range(of: rule.pattern, options: options) != nil
            case .isExactly: return value.compare(rule.pattern, options: options) == .orderedSame
            case .startsWith: return value.range(of: rule.pattern, options: options.union(.anchored)) != nil
            case .endsWith: return value.range(of: rule.pattern, options: options.union([.anchored, .backwards])) != nil
            case .regularExpression: return matchesRegex(value)
            case .filenameGlob:
                if regex != nil { return matchesRegex(value) }
                return PasteNowExclusionMatching.filenameLiteralMatches(value, pattern: rule.pattern,
                                                                        caseSensitive: rule.caseSensitive)
            }
        }

        private func matchesRegex(_ value: String) -> Bool {
            guard let regex else { return false }
            let deadline = DispatchTime.now() + .milliseconds(25)
            var exclude = false
            regex.enumerateMatches(in: value, options: [.reportProgress, .reportCompletion],
                                   range: NSRange(location: 0, length: value.utf16.count)) { result, flags, stop in
                // An over-budget match still prevents saving the potentially sensitive entry.
                if result != nil || flags.contains(.internalError) || DispatchTime.now() >= deadline {
                    exclude = true
                    stop.pointee = true
                }
            }
            return exclude
        }

        func matchesPasteNowPath(_ path: String) -> Bool {
            switch rule.pasteNowKind {
            case .filePathPrefix:
                return PasteNowExclusionMatching.directoryMatches(path, pattern: rule.pattern, caseSensitive: rule.caseSensitive)
            case .filePathContains:
                return PasteNowExclusionMatching.pathContains(path, pattern: rule.pattern, caseSensitive: rule.caseSensitive)
            case .fileNamePattern: return matches((path as NSString).lastPathComponent)
            default: return false
            }
        }
    }

    private struct TypeCondition: Sendable {
        let condition: Condition
        let parent: UTType?

        var usesPasteNowSemantics: Bool { condition.rule.pasteNowKind == .pasteboardType }

        init(_ condition: Condition) {
            self.condition = condition
            let rule = condition.rule
            if rule.operation == .isExactly, let type = UTType(rule.pattern) {
                if rule.pasteNowKind == .pasteboardType {
                    parent = type.isDynamic ? nil : type
                } else {
                    parent = type.isDeclared && (!rule.caseSensitive || type.identifier == rule.pattern) ? type : nil
                }
            } else {
                parent = nil
            }
        }

        func matches(_ identifier: String) -> Bool {
            guard usesPasteNowSemantics else { return condition.matches(identifier) }
            let rule = condition.rule
            return rule.caseSensitive ? identifier == rule.pattern
                : identifier.caseInsensitiveCompare(rule.pattern) == .orderedSame
        }
    }

    private static let legacyPasteboardTag = UTTagClass(rawValue: "com.apple.nspboard-type")
    static let maximumPasteNowTextBytes = 64 * 1024

    private let conditions: [ClipboardExclusionRule.Field: [Condition]]
    private let typeConditions: [TypeCondition]
    private let pasteNowTextRules: [Condition]
    private let pasteNowPathRules: [Condition]

    var hasSourceAppRules: Bool { conditions[.sourceApp] != nil }
    func hasSameReadRules(as other: Self) -> Bool {
        typeConditions.elementsEqual(other.typeConditions) { $0.condition.rule == $1.condition.rule }
            && (conditions[.sourceApp] ?? []).elementsEqual(other.conditions[.sourceApp] ?? []) { $0.rule == $1.rule }
    }
    var hasClipboardTypeRules: Bool { !typeConditions.isEmpty }
    var hasEnabledRules: Bool { hasClipboardTypeRules || hasSourceAppRules || needsPayloadForRuleMatching }
    var needsPayloadForRuleMatching: Bool {
        conditions[.text] != nil || conditions[.filename] != nil || conditions[.path] != nil
            || !pasteNowTextRules.isEmpty || !pasteNowPathRules.isEmpty
    }

    init(_ rules: [ClipboardExclusionRule]) {
        let prepared = rules.prefix(ClipboardExclusionRule.maximumRules).compactMap { rule -> Condition? in
            rule.isEnabled ? try? Condition(rule) : nil
        }
        conditions = Dictionary(grouping: prepared.filter { $0.rule.pasteNowKind == nil && $0.rule.field != .pasteboardType },
                                by: { $0.rule.field })
        typeConditions = prepared.filter { $0.rule.field == .pasteboardType }.map(TypeCondition.init)
        pasteNowTextRules = prepared.filter { $0.rule.pasteNowKind != nil && $0.rule.field == .text }
        pasteNowPathRules = prepared.filter {
            $0.rule.pasteNowKind != nil && ($0.rule.field == .path || $0.rule.field == .filename)
        }
    }

    func excludesSourceApp(_ bundleID: String) -> Bool {
        firstMatchingSourceApp(bundleID) != nil
    }

    func firstMatchingSourceApp(_ bundleID: String) -> ClipboardExclusionRule? {
        conditions[.sourceApp]?.first { $0.matches(bundleID) }?.rule
    }

    func excludesPasteboardTypes<S: Sequence>(_ types: S) -> Bool where S.Element == String {
        firstMatchingPasteboardType(types) != nil
    }

    func firstMatchingPasteboardType<S: Sequence>(_ types: S) -> ClipboardExclusionRule? where S.Element == String {
        guard !typeConditions.isEmpty else { return nil }
        let identifiers = Array(types)
        var nativeTypes: [UTType]?
        var appKitTypes: [(type: UTType, canonicalSpelling: Bool)]?
        for typeCondition in typeConditions {
            let rule = typeCondition.condition.rule
            if identifiers.contains(where: typeCondition.matches) { return rule }
            guard let parent = typeCondition.parent else { continue }
            if typeCondition.usesPasteNowSemantics {
                if nativeTypes == nil { nativeTypes = identifiers.compactMap { UTType($0) } }
                if nativeTypes?.contains(where: { $0.conforms(to: parent) }) == true { return rule }
            } else {
                if appKitTypes == nil { appKitTypes = identifiers.compactMap(Self.advertisedType) }
                if appKitTypes?.contains(where: { candidate in
                    (!rule.caseSensitive || candidate.canonicalSpelling) && candidate.type.conforms(to: parent)
                }) == true { return rule }
            }
        }
        return nil
    }

    private static func advertisedType(_ value: String) -> (type: UTType, canonicalSpelling: Bool)? {
        if let type = UTType(value) { return (type, type.identifier == value) }
        // The system declares legacy AppKit aliases for some registered formats.
        guard let alias = UTType(tag: value, tagClass: legacyPasteboardTag, conformingTo: nil),
              alias.isDeclared else { return nil }
        return (alias, alias.tags[legacyPasteboardTag]?.contains(value) == true)
    }

    func excludes(_ draft: ClipDraft) -> Bool {
        firstMatchingRule(draft) != nil
    }

    func firstMatchingRule(_ draft: ClipDraft) -> ClipboardExclusionRule? {
        guard !conditions.isEmpty || !typeConditions.isEmpty || !pasteNowTextRules.isEmpty || !pasteNowPathRules.isEmpty
        else { return nil }
        if let bundleID = draft.sourceBundleID, let match = firstMatchingSourceApp(bundleID) { return match }
        let types = draft.payload.items.lazy.flatMap { $0.representations.lazy.map(\.type) }
        if let match = firstMatchingPasteboardType(types) { return match }
        if let rules = conditions[.text], let match = firstMatchingText(draft, rules: rules) { return match }
        let nameRules = conditions[.filename] ?? []
        let pathRules = conditions[.path] ?? []
        if !nameRules.isEmpty || !pathRules.isEmpty || !pasteNowPathRules.isEmpty {
            let files = ClipPresentation.fileURLs(draft.payload)
            for file in files {
                if let match = nameRules.first(where: { $0.matches(file.lastPathComponent) }) { return match.rule }
                if let match = pathRules.first(where: { $0.matches(file.path) }) { return match.rule }
            }
            if !pasteNowPathRules.isEmpty, !files.isEmpty {
                let paths = PasteNowExclusionMatching.pathCandidates(files.map(\.path), plainText: nil)
                if let match = firstMatchingPasteNowPath(paths) { return match }
            }
        }
        guard !pasteNowTextRules.isEmpty || !pasteNowPathRules.isEmpty,
              let plain = Self.pasteNowPlainText(in: draft.payload) else { return nil }
        if !pasteNowPathRules.isEmpty {
            let paths = PasteNowExclusionMatching.pathCandidates([], plainText: plain)
            if let match = firstMatchingPasteNowPath(paths) { return match }
        }
        return pasteNowTextRules.first { $0.matches(plain) }?.rule
    }

    private func firstMatchingPasteNowPath(_ paths: [String]) -> ClipboardExclusionRule? {
        pasteNowPathRules.first { condition in paths.contains(where: condition.matchesPasteNowPath) }?.rule
    }

    static func pasteNowPlainText(in payload: ClipboardPayload) -> String? {
        let formats = payload.items.lazy.flatMap(\.representations)
        guard let data = formats.first(where: { $0.type == "public.utf8-plain-text" })?.data else { return nil }
        return pasteNowPlainText(utf8: data)
    }

    static func pasteNowPlainText(utf8 data: Data) -> String? {
        guard data.count > maximumPasteNowTextBytes else { return String(data: data, encoding: .utf8) }
        var end = data.index(data.startIndex, offsetBy: maximumPasteNowTextBytes)
        // A continuation byte at the boundary belongs to the scalar outside the text budget.
        while end > data.startIndex, data[end] & 0xC0 == 0x80 { data.formIndex(before: &end) }
        return String(data: data[..<end], encoding: .utf8)
    }

    private func firstMatchingText(_ draft: ClipDraft, rules: [Condition]) -> ClipboardExclusionRule? {
        func match(_ value: String?) -> ClipboardExclusionRule? {
            guard let value else { return nil }
            return rules.first { $0.matches(value) }?.rule
        }

        if draft.kind != .file, let matched = match(draft.text) { return matched }
        if draft.kind == .link {
            // A browser may use a label as the string alternative to each URL.
            for item in draft.payload.items {
                let payload = ClipboardPayload(items: [item])
                let url = LinkTitles.destination(in: payload)
                if let matched = match(url) { return matched }
                if let links = LinkTitles.webKitGroup(in: payload)?.links {
                    for link in links {
                        if let matched = match(link.url) ?? match(link.title) { return matched }
                    }
                } else if let matched = match(LinkTitles.nativeTitle(in: payload, for: url, limit: LinkTitles.maximumURLNameBytes)) {
                    return matched
                }
            }
        }
        if draft.kind != .file && draft.payload.items.count == 1, let item = draft.payload.items.first {
            return draft.text == nil ? match(ClipboardHTMLText.inItem(item)) : nil
        }
        for item in draft.payload.items {
            let payload = ClipboardPayload(items: [item])
            // File references are evaluated by filename and path rules, leaving text rules for textual items.
            guard ClipPresentation.fileURLs(payload).isEmpty else { continue }
            if let matched = match(ClipPresentation.plainText(payload) ?? ClipboardHTMLText.inItem(item)) { return matched }
        }
        return nil
    }
}

enum ClipboardHTMLText {
    static let hiddenElements: Set<String> = ["head", "script", "style", "template"]
    private static let blockElements: Set<String> = [
        "address", "article", "aside", "blockquote", "dd", "div", "dl", "dt", "figcaption", "figure",
        "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6", "header", "hr", "li", "main", "nav", "ol",
        "p", "pre", "section", "table", "tr", "ul"
    ]

    private enum Visit {
        case node(XMLNode, preformatted: Bool)
        case endBlock
    }

    static func inItem(_ item: ClipboardItem) -> String? {
        guard let data = htmlData(in: item) else { return nil }
        // Keep the text used by existing search entries and exclusion rules stable.
        return withBody(of: data) { body in
            var remaining: [XMLNode] = [body]
            var text = ""
            while let node = remaining.popLast() {
                if node.kind == .text, let value = node.stringValue {
                    text.append(value)
                } else if node.kind == .element, !hiddenElements.contains(node.localName?.lowercased() ?? "") {
                    remaining.append(contentsOf: (node.children ?? []).reversed())
                }
            }
            return readable(text)
        }
    }

    static func pasteText(in item: ClipboardItem) -> String? {
        guard let data = htmlData(in: item) else { return nil }
        return withBody(of: data) { body in
            var remaining: [Visit] = [.node(body, preformatted: false)]
            var text = ""
            var pendingSpace = false

            func lineBreak(explicit: Bool = false) {
                pendingSpace = false
                if explicit || (!text.isEmpty && text.unicodeScalars.last != "\n") {
                    text.append("\n")
                }
            }

            func appendText(_ value: String, preformatted: Bool) {
                if preformatted {
                    text.append(value)
                    return
                }
                for scalar in value.unicodeScalars {
                    switch scalar.value {
                    case 0x09, 0x0A, 0x0C, 0x0D, 0x20:
                        pendingSpace = true
                    default:
                        if pendingSpace && !text.isEmpty && text.unicodeScalars.last != "\n" {
                            text.append(" ")
                        }
                        pendingSpace = false
                        text.unicodeScalars.append(scalar)
                    }
                }
            }

            while let visit = remaining.popLast() {
                switch visit {
                case .endBlock:
                    lineBreak()
                case .node(let node, let preformatted):
                    if node.kind == .text, let value = node.stringValue {
                        appendText(value, preformatted: preformatted)
                        continue
                    }
                    guard node.kind == .element, let name = node.localName?.lowercased(),
                          !hiddenElements.contains(name) else { continue }
                    if name == "br" {
                        lineBreak(explicit: true)
                        continue
                    }
                    if blockElements.contains(name) {
                        lineBreak()
                        remaining.append(.endBlock)
                    }
                    let preservesWhitespace = preformatted || name == "pre"
                    for child in (node.children ?? []).reversed() {
                        remaining.append(.node(child, preformatted: preservesWhitespace))
                    }
                }
            }
            return readable(text)
        }
    }

    private static func htmlData(in item: ClipboardItem) -> Data? {
        item.representations.first(where: { $0.type == "public.html" })?.data
    }

    private static func readable(_ text: String) -> String? {
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        return trimmed.isEmpty ? nil : trimmed
    }

    static func withBody<Result>(of data: Data, _ render: (XMLElement) -> Result?) -> Result? {
        // Parse locally without loading document assets or resolving external entities.
        guard data.count <= 256 * 1_024,
              let source = String(data: data, encoding: .utf8) ?? String(data: data, encoding: .utf16),
              let document = try? XMLDocument(xmlString: source, options: [.documentTidyHTML, .nodeLoadExternalEntitiesNever]),
              let root = document.rootElement() else { return nil }
        return withExtendedLifetime(document) { render(root.elements(forName: "body").first ?? root) }
    }
}
