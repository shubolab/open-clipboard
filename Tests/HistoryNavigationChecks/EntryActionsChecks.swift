import AppKit
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkDefaultSections() throws {
        let name = "dev.openclipboard.default-filters.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: name)!
        defer { defaults.removePersistentDomain(forName: name) }
        let preferences = AppPreferences(defaults: defaults)
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        try preferences.installCollections(in: store)
        let sections = preferences.collectionLayout.sections(lists: try store.lists(),
                                                              extras: preferences.showsExtraHistoryFilters, order: [])
        let filters: [HistoryFilter] = [.all, .pinned] + DefaultSmartList.allCases.compactMap {
            preferences.defaultListIDs[$0].map(HistoryFilter.list)
        }
        try expect(filters.count == 6 && sections.dropFirst(2).map(\.title) == DefaultSmartList.allCases.map(\.title),
                   "Four editable sample lists after the special collections")
        try expect(sections.map(\.filter) == filters && sections[1].tabTitle == "📌", "Factory collection order")
        try expect(filters.map(preferences.style(for:)) == [.rich, .rich, .rich, .compact, .grid, .rich],
                   "Factory collection styles")
        let picker = HistoryCollectionMenu(sections: sections)
        try expect(picker.items.map(\.title) == sections.map(\.tabTitle), "Tabs and picker use the same compact titles")
        preferences.setStyle(.rich, for: filters[4])
        preferences.panelStyle = .compact
        try expect(preferences.style(for: filters[4]) == .rich && preferences.style(for: .all) == .compact,
                   "Custom styles take precedence over user and factory defaults")
        preferences.sidebarOrder = ["kind.file", "pinned", "all"]
        try expect(preferences.showsExtraHistoryFilters && preferences.visibleSidebarOrder.first == "kind.file",
                   "Previous ordering restores extra filters")
        preferences.showsExtraHistoryFilters = false
        try expect(HistoryWindow.firstCollection(in: [], preferredOrder: preferences.visibleSidebarOrder) == .pinned,
                   "Quick paste skips hidden filters")
        let history = HistoryWindow()
        history.setExtraFiltersVisible(true)
        history.navigate(.kind(.file), search: "fixture")
        try expect(history.filter == .kind(.file), "Files can be revealed")
        history.setExtraFiltersVisible(false)
        try expect(history.filter == .all, "Hiding the selected extra filter restores All")
    }

    static func checkEntryActions() throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: false)
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        func make(_ kind: ClipKind, _ value: String) throws -> ClipSummary {
            let id = try store.record(.init(kind: kind, title: value, text: value,
                payload: .init(items: [.init(representations: [.init(type: kind == .file ? "public.file-url" : "public.utf8-plain-text", data: Data(value.utf8))])])))
            let entry = try store.entry(for: id)
            return entry!
        }
        let text = try make(.text, "alpha")
        let link = try make(.link, "https://example.org")
        let file1 = try make(.file, "file:///tmp/fixture1")
        let file2 = try make(.file, "file:///tmp/fixture2")
        let history = HistoryWindow()
        history.onTextListStyles = { entry in entry.kind == .text ? [.dash, .star, .numbered] : [] }
        func menu(_ selection: [ClipSummary], target: String? = "Fixture", option: Bool = false) -> NSMenu {
            let menu = NSMenu()
            history.populateEntryMenu(menu, selected: selection, target: target, option: option)
            return menu
        }
        let single = menu([text])
        try expect(single.items[0].title.contains("Fixture") && single.items[0].keyEquivalent == "\r" &&
                   single.items[0].keyEquivalentModifierMask.isEmpty, "Paste target and Return are displayed")
        try expect(single.items[1].title == uiText("Paste As") && single.items[2].title == uiText("Copy") &&
                   single.items[3].title == uiText("Copy As"), "Paste and copy options are grouped in order")
        let paste = single.items[1].submenu?.items ?? []
        try expect(paste.first?.title == uiText("Plain Text") && paste.first?.keyEquivalentModifierMask == .option &&
                   paste.last?.title == uiText("Plain Text with Numbering"), "Format toggle and list styles")
        try expect(single.items.last?.title == uiText("Share…") && single.item(withTitle: uiText("Add Exclusion Rule…")) != nil,
                   "Single clips offer sharing and quick exclusions")
        let alternate = menu([text], option: true)
        try expect(alternate.items.last?.title == uiText("Export Original Data…") &&
                   alternate.item(withTitle: uiText("Exclusions"))?.submenu != nil, "Option exposes original data and exact matches")
        history.defaultTextPasteFormat = .plainText
        let url = menu([link], target: nil)
        let copy = url.item(withTitle: uiText("Copy As"))?.submenu
        try expect(url.items.first?.title == uiText("Copy") && copy?.items.first?.title == uiText("Original Text")
                   && copy?.item(withTitle: "Markdown") != nil, "Copy-only menu with link conversion")
        let multiple = menu([link, text])
        try expect(multiple.item(withTitle: uiText("Copy As")) == nil &&
                   multiple.item(withTitle: uiText("Paste As"))?.submenu?.items.count == 1 &&
                   multiple.item(withTitle: uiText("Add Exclusion Rule…")) == nil, "Mixed selection hides single clip actions")
        let files = menu([file1, file2])
        try expect(files.item(withTitle: uiText("Copy As"))?.submenu?.items.map(\.title) == [uiText("Full Path")],
                   "A file selection can copy all paths")
        let group = try store.createList(name: "Fixture group")
        try store.setMembership(true, entryID: file1.id, listID: group)
        history.setLists(try store.lists())
        history.onMemberships = { ids in (try? store.membershipCounts(for: ids)) ?? [:] }
        let memberMenu = menu([file1, file2]).item(withTitle: uiText("Add to Collection"))?.submenu
        try expect(memberMenu?.items.first?.title == uiText("None") &&
                   memberMenu?.items.last?.state == .mixed, "Partial membership has a mixed checkmark")
        let singleMember = menu([file1]).item(withTitle: uiText("Add to Collection"))?.submenu
        try expect(singleMember?.items.last?.state == .on && singleMember?.items.first?.state == .off,
                   "Single membership is checked")
        history.pastesSelection = false
        try expect(menu([text]).items.first?.title == uiText("Copy"), "Disabling automatic paste hides paste actions")
        if case .editImage? = HistoryItemCommand.editText.action(for: .image) {} else {
            try expect(false, "Command-E edits images")
        }
    }

    static func checkQuickExclusions() throws {
        let name = "dev.openclipboard.quick-rules.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: name)!
        defer { defaults.removePersistentDomain(forName: name) }
        let prefs = AppPreferences(defaults: defaults)
        typealias Candidate = QuickExclusionCandidate
        let keyword = Candidate(kind: .text, value: "ExcludeMe", isSelected: true)
        let source = Candidate(kind: .sourceApp, value: "org.example.editor", isSelected: true)
        let pattern = Candidate(kind: .filename, value: "*.temp", isSelected: true)
        let unchecked = Candidate(kind: .images, value: "public.image", isSelected: false)
        let invalid = Candidate(kind: .text, value: " ", isSelected: true)
        var changes = 0
        prefs.onChange = { changes += 1 }
        do {
            _ = try prefs.addExclusions([source, keyword, invalid])
            try expect(false, "An empty pattern must not be accepted")
        } catch ClipboardExclusionRuleError.emptyPattern {}
        try expect(changes == 0 && prefs.contentExclusionRules.isEmpty && prefs.blockedBundleIDs.isEmpty,
                   "Invalid input leaves both sets unchanged")
        let result = try prefs.addExclusions([keyword, source, unchecked, pattern])
        try expect(result.added == 3 && result.duplicates == 0 && changes == 1 &&
                   prefs.blockedBundleIDs == [source.value] && prefs.contentExclusionRules.count == 2,
                   "One save applies all checked choices exactly once")
        let replay = try prefs.addExclusions([keyword, source, pattern])
        try expect(replay.added == 0 && replay.duplicates == 3 && changes == 1, "Duplicates are skipped without rewriting")
        try expect(prefs.availableExclusions([keyword, source]) == [keyword], "Already ignored source applications are hidden")
        let matcher = ClipboardExclusionMatcher(prefs.contentExclusionRules)
        let text = "prefix excludeme suffix"
        try expect(matcher.excludes(.init(kind: .text, title: "test", text: text, payload: .init(items: [
            .init(representations: [.init(type: "public.utf8-plain-text", data: Data(text.utf8))])
        ]))) && !matcher.excludesPasteboardTypes(["public.png"]), "Checked text rules apply without enabling the image rule")
        let disabled = ClipboardExclusionRule(isEnabled: false, field: .sourceApp, operation: .isExactly,
                                               pattern: source.value, caseSensitive: true)
        try prefs.setExclusions(rules: [disabled], apps: [])
        _ = try prefs.addExclusions([source])
        try expect(prefs.contentExclusionRules.first?.id == disabled.id && prefs.contentExclusionRules.first?.isEnabled == true &&
                   prefs.blockedBundleIDs.isEmpty, "Previously disabled source rules are re-enabled in place")
        let many = (0..<ClipboardExclusionRule.maximumRules).map {
            ClipboardExclusionRule(field: .text, operation: .contains, pattern: "word-\($0)")
        }
        try prefs.setExclusions(rules: many, apps: [])
        do {
            _ = try prefs.addExclusions([source, keyword])
            try expect(false, "Limit must be enforced")
        } catch ClipboardExclusionRuleError.tooManyRules {}
        try expect(prefs.contentExclusionRules == many && prefs.blockedBundleIDs.isEmpty, "Capacity failures do not partially save")
        try checkQuickDialog([keyword, unchecked, pattern, source, keyword, pattern, keyword])
    }

    private static func checkQuickDialog(_ candidates: [QuickExclusionCandidate]) throws {
        var submitted: [QuickExclusionCandidate] = []
        let dialog = QuickExclusionForm().makeDialog(candidates: candidates, appName: "Example", manage: {}) { submitted = $0 }
        let window = dialog.window!
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        let root = window.contentView!
        root.layoutSubtreeIfNeeded()
        let children = descendants(root)
        let scroll = children.compactMap { $0 as? NSScrollView }.first!
        let boxes = children.compactMap { $0 as? NSButton }.filter { $0.title.hasPrefix("Exclude") }
        try expect(!window.isVisible && window.contentMinSize == NSSize(width: 480, height: 340) &&
                   root.frame.size == NSSize(width: 560, height: 420), "New rule window has the expected size")
        window.setContentSize(window.contentMinSize)
        root.layoutSubtreeIfNeeded()
        try expect(scroll.documentView!.bounds.height > scroll.contentSize.height && scroll.contentSize.height > 90,
                   "Long lists scroll within the minimum window")
        try expect(boxes.count == candidates.count && dialog.primaryButton.isEnabled, "One checkbox per suggestion")
        for box in boxes where box.state == .on { box.performClick(nil) }
        try expect(!dialog.primaryButton.isEnabled && submitted.isEmpty, "No selection disables Add")
        boxes[1].performClick(nil)
        dialog.primaryButton.performClick(nil)
        try expect(submitted.count == 1 && submitted.first?.kind == .images, "Only checked values are submitted")
    }
}
