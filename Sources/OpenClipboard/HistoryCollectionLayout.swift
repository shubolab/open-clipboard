import ClipboardCore
import Foundation

extension DefaultSmartList {
    var title: String {
        switch self {
        case .today: return uiText("Today")
        case .text: return uiText("Text")
        case .image: return uiText("Image")
        case .link: return uiText("Links")
        }
    }

    var legacyFilter: HistoryFilter {
        switch self {
        case .today: return .today
        case .text: return .kind(.text)
        case .image: return .kind(.image)
        case .link: return .kind(.link)
        }
    }

    var symbol: String {
        if case .kind(let kind) = legacyFilter { return kind.symbol }
        return "calendar"
    }
}

/// The four sample collections are regular SQLite lists. Only the two special
/// collections and optional type shortcuts have no list row of their own.
struct HistoryCollectionLayout: Equatable {
    var defaults: [DefaultSmartList: Int64] = [:]
    var showsAll = true
    var pinnedName: String? = "📌"

    @MainActor
    func sections(lists: [ClipList], extras: Bool, order: [String]) -> [HistorySection] {
        var result: [HistorySection] = []
        let all = HistorySection(filter: .all, title: uiText("All"), symbol: "clock")
        if showsAll { result.append(all) }
        if let pinnedName {
            result.append(HistorySection(filter: .pinned, title: pinnedName == "📌" ? uiText("Pinned") : pinnedName,
                                         symbol: "pin", compactTitle: pinnedName))
        }
        let indexed = Dictionary(uniqueKeysWithValues: lists.map { ($0.id, $0) })
        let smartSymbol = "line.3.horizontal.decrease.circle"
        for role in DefaultSmartList.allCases {
            guard let id = defaults[role], let list = indexed[id] else { continue }
            let symbol = list.rule?.conditions == role.rule.conditions ? role.symbol : smartSymbol
            result.append(HistorySection(filter: .list(id), title: list.name, symbol: symbol))
        }
        if extras {
            for case .kind(let kind) in HistoryFilter.extraFilters {
                result.append(HistorySection(filter: .kind(kind), title: kind.label, symbol: kind.symbol))
            }
        }
        for list in lists where !defaults.values.contains(list.id) {
            result.append(HistorySection(filter: .list(list.id), title: list.name,
                                         symbol: list.rule == nil ? "folder" : smartSymbol))
        }
        if result.isEmpty { return [all] }
        guard !order.isEmpty else { return result }
        let byKey = Dictionary(uniqueKeysWithValues: result.map { ($0.filter.preferenceKey, $0) })
        let ordered = HistoryWindow.reorderedSidebar(result.map(\.filter), preferredOrder: order)
        return ordered.compactMap { byKey[$0.preferenceKey] }
    }
}

extension AppPreferences {
    var collectionLayout: HistoryCollectionLayout {
        HistoryCollectionLayout(defaults: defaultListIDs, showsAll: showsAllCollection, pinnedName: pinnedCollectionName)
    }

    func firstCollection(in lists: @autoclosure () -> [ClipList]) -> HistoryFilter {
        if showsAllCollection {
            return HistoryWindow.firstCollection(in: lists(), preferredOrder: visibleSidebarOrder)
        }
        return collectionLayout.sections(lists: lists(), extras: showsExtraHistoryFilters, order: sidebarOrder).first?.filter ?? .all
    }

    /// Use the same cold-start destination for the history shortcut and direct quick paste.
    func initialCollection(in lists: @autoclosure () -> [ClipList], hasNewCopies: Bool) -> HistoryFilter {
        let mode = historyReopenMode
        if mode == .restore || (mode == .unlessCopied && !hasNewCopies),
           let saved = lastHistoryFilterKey.flatMap(HistoryFilter.init(preferenceKey:)) {
            switch saved {
            case .all where showsAllCollection, .pinned where pinnedCollectionName != nil: return saved
            case .kind where showsExtraHistoryFilters && HistoryFilter.extraFilters.contains(saved): return saved
            case .list(let id):
                let available = lists()
                return available.contains { $0.id == id } ? saved : firstCollection(in: available)
            default: break
            }
        }
        return firstCollection(in: lists())
    }

    /// Recheck at save time because an import may have finished while the editor was open.
    func saveCollection(in store: HistoryStore, editing existing: HistorySection?,
                        name: String, rule: SmartListRule?) throws -> HistoryFilter {
        let title = String(name.trimmingCharacters(in: .whitespacesAndNewlines).prefix(128))
        guard !title.isEmpty else { throw HistoryStoreError.invalidListName }
        let lists = try store.lists()
        let sections = collectionLayout.sections(lists: lists, extras: showsExtraHistoryFilters, order: [])
        let reserved = title == uiText("All") || (title == "📌" && existing?.filter != .pinned)
        if title != existing?.tabTitle, reserved || sections.contains(where: { $0.tabTitle == title || $0.title == title }) {
            throw CollectionNameConflict(name: title)
        }
        guard let existing else { return .list(try store.createList(name: title, rule: rule)) }
        switch existing.filter {
        case .pinned:
            guard pinnedCollectionName != nil, rule == nil else { throw HistoryStoreError.invalidManualList }
            pinnedCollectionName = title
        case .list(let id):
            guard let list = lists.first(where: { $0.id == id }), (list.rule == nil) == (rule == nil)
            else { throw HistoryStoreError.invalidManualList }
            if list.name != title || list.rule != rule { try store.updateList(id, name: title, rule: rule) }
        default: throw HistoryStoreError.invalidManualList
        }
        return existing.filter
    }

    func deleteCollection(_ filter: HistoryFilter, in store: HistoryStore) throws {
        switch filter {
        case .all: showsAllCollection = false
        case .pinned:
            try store.removePinnedCollection()
            pinnedCollectionName = nil
        case .list(let id): try store.deleteList(id)
        default: return
        }
        forgetCollection(filter)
    }
}

struct CollectionNameConflict: LocalizedError {
    let name: String
    var errorDescription: String? { uiText("A list named “%@” already exists.", name) }
}
