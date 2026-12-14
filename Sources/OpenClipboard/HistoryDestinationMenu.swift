import AppKit

/// Preserve the URL independently of the visible (possibly duplicate or
/// abbreviated) title. AppKit handles type-to-select, arrow keys and Escape.
@MainActor
final class HistoryDestinationMenu: NSMenu, NSMenuDelegate {
    private(set) var selectedURL: URL?

    private(set) var preferredItem: NSMenuItem?
    private var files: [FilePreviewGroup.Entry] = []
    private var pages: [ObjectIdentifier: Range<Int>] = [:]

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

    init?(files group: FilePreviewGroup, preferredIndex: Int?) {
        guard group.entries.count > 1 else { return nil }
        super.init(title: uiText("Choose a file"))
        allowsContextMenuPlugIns = false
        files = group.entries
        let current = preferredIndex.flatMap { files.indices.contains($0) ? $0 : nil } ?? group.initialIndex
        let size = FilePreviewGroup.pageSize
        let start = current / size * size
        let end = min(start + size, files.count)
        if start > 0 { addPages(0..<start, title: uiText("Earlier Files")) }
        addFiles(start..<end, in: self, preferred: current)
        if end < files.count { addPages(end..<files.count, title: uiText("More Files")) }
    }

    // Only populate the active page. Even a group with thousands of files
    // opens with a bounded number of NSMenuItems on the main thread.
    private func addPages(_ range: Range<Int>, title: String) {
        let section = addItem(withTitle: title, action: nil, keyEquivalent: "")
        section.submenu = deferredMenu(range)
    }

    private func deferredMenu(_ range: Range<Int>) -> NSMenu {
        let menu = NSMenu()
        menu.allowsContextMenuPlugIns = false
        menu.delegate = self
        pages[ObjectIdentifier(menu)] = range
        return menu
    }

    func menuNeedsUpdate(_ menu: NSMenu) {
        guard let range = pages.removeValue(forKey: ObjectIdentifier(menu)) else { return }
        let size = FilePreviewGroup.pageSize
        if range.count <= size {
            addFiles(range, in: menu, preferred: nil)
            return
        }
        for start in stride(from: range.lowerBound, to: range.upperBound, by: size) {
            let end = min(start + size, range.upperBound)
            let item = menu.addItem(withTitle: "\(start + 1)–\(end)", action: nil, keyEquivalent: "")
            item.submenu = deferredMenu(start..<end)
        }
    }

    private func addFiles(_ range: Range<Int>, in menu: NSMenu, preferred: Int?) {
        for index in range {
            let file = files[index].url
            let name = file.lastPathComponent
            let parent = file.deletingLastPathComponent().path
            let directory = parent.count > 62 ? "…" + String(parent.suffix(61)) : parent
            let title = name.count > 56 ? String(name.prefix(37)) + "…" + String(name.suffix(16)) : name
            let item = menu.addItem(withTitle: title, action: #selector(choose(_:)), keyEquivalent: "")
            if #available(macOS 14.4, *) { item.subtitle = directory }
            else { item.title += " — " + directory }
            item.tag = index
            item.toolTip = file.path
            item.setAccessibilityLabel(file.path)
            item.representedObject = file
            item.target = self
            if index == preferred { preferredItem = item }
        }
    }

    // AppKit can highlight the item under a stationary pointer instead of
    // the previewed file when fitting a long menu to the screen.
    static func adjustedOrigin(_ point: NSPoint, size: NSSize, pointer: NSPoint, screen: NSRect) -> NSPoint {
        let margin: CGFloat = 32
        let bounds = screen.insetBy(dx: 12, dy: 0)
        guard screen.contains(pointer), size.width > 0, size.width < bounds.width,
              abs(pointer.y - point.y) <= size.height + margin else { return point }
        let left = min(max(point.x, bounds.minX), bounds.maxX - size.width)
        guard pointer.x >= left - margin, pointer.x <= left + size.width + margin else { return point }
        let choices = [pointer.x - margin - size.width, pointer.x + margin]
            .filter { $0 >= bounds.minX && $0 + size.width <= bounds.maxX }
        guard let x = choices.min(by: { abs($0 - left) < abs($1 - left) }) else { return point }
        return NSPoint(x: x, y: point.y)
    }

    required init(coder: NSCoder) { fatalError("init(coder:) has not been implemented") }

    @objc private func choose(_ item: NSMenuItem) {
        var owner = item.menu
        while let parent = owner?.supermenu { owner = parent }
        guard owner === self else { return }
        selectedURL = item.representedObject as? URL
    }
}
