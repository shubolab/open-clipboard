import AppKit

/// Preserve the URL independently of the visible (possibly duplicate or
/// abbreviated) title. AppKit handles type-to-select, arrow keys and Escape.
@MainActor
final class HistoryLinkMenu: NSMenu {
    private(set) var selectedURL: URL?

    private(set) var preferredItem: NSMenuItem?

    convenience init?(group: LinkTitles.LinkGroup) {
        self.init(group: group, preferredIndex: nil)
    }

    init?(group: LinkTitles.LinkGroup, preferredIndex: Int?) {
        guard let pages = group.destinations, pages.count > 1 else { return nil }
        super.init(title: uiText("Choose a link"))
        allowsContextMenuPlugIns = false
        for (index, page) in pages.enumerated() {
            let url = page.url.absoluteString
            let address = url.count > 62 ? String(url.prefix(41)) + "…" + String(url.suffix(18)) : url
            let name = page.title.count > 45 ? String(page.title.prefix(44)) + "…" : page.title
            let item = addItem(withTitle: name, action: #selector(choose(_:)), keyEquivalent: "")
            if #available(macOS 14.4, *) { item.subtitle = address }
            else { item.title = name + " — " + address }
            item.toolTip = url
            item.setAccessibilityLabel(page.title + ", " + url)
            item.tag = index
            item.representedObject = page.url
            item.target = self
            if preferredIndex == index { preferredItem = item }
        }
    }

    required init(coder: NSCoder) { fatalError("init(coder:) has not been implemented") }

    @objc private func choose(_ item: NSMenuItem) {
        guard item.menu === self else { return }
        selectedURL = item.representedObject as? URL
    }
}
