import ClipboardCore

extension ClipboardExclusionRule {
    static func pasteNowExport(rules: [Self], blockedApps: Set<String>, legacyTextPatterns: [String]) -> PasteNowExclusions {
        var appStates = Dictionary(uniqueKeysWithValues: blockedApps.map { ($0, true) })
        var content: [PasteNowExclusions.Content] = []
        var contentIndices: [PasteNowContentIdentity: Int] = [:]
        var skippedCount = legacyTextPatterns.count

        for rule in rules {
            if let identity = rule.pasteNowIdentity, (try? rule.validate()) != nil {
                guard !identity.pattern.isEmpty else {
                    skippedCount += 1
                    continue
                }
                let exported = PasteNowExclusions.Content(id: rule.id, kind: identity.kind, pattern: rule.pattern,
                                                          name: rule.name, enabled: rule.isEnabled,
                                                          isCaseSensitive: rule.caseSensitive, presetID: rule.presetID)
                if let existing = contentIndices[identity] {
                    skippedCount += 1
                    if rule.isEnabled, !content[existing].enabled { content[existing] = exported }
                } else {
                    contentIndices[identity] = content.count
                    content.append(exported)
                }
            } else if rule.pasteNowKind == nil, rule.field == .sourceApp, rule.operation == .isExactly,
                      rule.caseSensitive, (try? rule.validate()) != nil {
                // One enabled rule still excludes an app when another rule for it is disabled.
                appStates[rule.pattern] = rule.isEnabled || appStates[rule.pattern] == true
            } else {
                // Local text, path, filename and type rules inspect different clipboard representations.
                skippedCount += 1
            }
        }

        let applications = appStates.sorted { lhs, rhs in
            if lhs.value != rhs.value { return lhs.value }
            return lhs.key < rhs.key
        }.map { PasteNowExclusions.Application(appBundleID: $0.key, enabled: $0.value) }
        return .init(applications: applications, content: content, skippedCount: skippedCount)
    }
}
