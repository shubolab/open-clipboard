import AppKit

/// Keep the add button fixed at the trailing edge. Measure against the space
/// available with only that button, so the overflow control cannot affect its
/// own visibility as the window resizes.
@MainActor
final class HistoryCollectionBar: NSView {
    private let strip: HistoryCollectionStrip
    private let overflow: NSButton
    private let add: NSButton

    init(strip: HistoryCollectionStrip, overflow: NSButton, add: NSButton) {
        self.strip = strip
        self.overflow = overflow
        self.add = add
        super.init(frame: .zero)
        addSubview(strip)
        addSubview(overflow)
        addSubview(add)
    }

    required init?(coder: NSCoder) { nil }

    override func layout() {
        super.layout()
        let spacing: CGFloat = 3
        let available = bounds.width - add.frame.width - spacing
        let fits = strip.tabWidth <= available
        if overflow.isHidden != fits { overflow.isHidden = fits }
        let tabWidth = max(0, available - (fits ? 0 : overflow.frame.width + spacing))
        let center = ceil(bounds.midY)
        add.setFrameOrigin(NSPoint(x: bounds.maxX - add.frame.width, y: center - add.frame.height / 2))
        overflow.setFrameOrigin(NSPoint(x: add.frame.minX - spacing - overflow.frame.width,
                                        y: center - overflow.frame.height / 2))
        strip.frame = NSRect(x: bounds.minX, y: center - 13, width: tabWidth, height: 26)
    }
}

/// Only the visible tabs need native controls, even with a large imported collection library.
@MainActor
final class HistoryCollectionStrip: NSScrollView, NSDraggingSource {
    static let collectionType = NSPasteboard.PasteboardType("dev.openclipboard.app.collection-id")
    weak var sidebar: NSTableView?
    var onBeginMove: (() -> Void)?
    var onMove: ((String, Int) -> Bool)?
    var onChoose: ((HistoryFilter) -> Void)?
    var onMenu: ((HistoryFilter, Bool) -> NSMenu?)?
    var acceptsDrop: ((HistoryFilter) -> Bool)?
    var onDrop: ((NSDraggingInfo, HistoryFilter) -> Bool)?
    private let insertionMark = NSBox()
    private weak var highlightedTab: CollectionTab?
    private var nextScrollTime: TimeInterval = 0
    private var edgeDirection: CGFloat = 0

    private let strip = NSView()
    private var sections: [HistorySection] = []
    private var frames: [NSRect] = []
    private var buttons: [Int: CollectionTab] = [:]
    private var current: HistoryFilter = .all
    private var revealCurrent = true
    private var lastWidth: CGFloat = 0
    fileprivate var tabWidth: CGFloat { frames.last?.maxX ?? 0 }

    override init(frame: NSRect) {
        super.init(frame: frame)
        drawsBackground = false
        borderType = .noBorder
        horizontalScrollElasticity = .none
        verticalScrollElasticity = .none
        documentView = strip
        insertionMark.boxType = .custom
        insertionMark.borderWidth = 0
        insertionMark.fillColor = .controlAccentColor
        insertionMark.isHidden = true
        strip.addSubview(insertionMark)
        contentView.postsBoundsChangedNotifications = true
        NotificationCenter.default.addObserver(self, selector: #selector(updateButtons),
                                               name: NSView.boundsDidChangeNotification, object: contentView)
        setAccessibilityLabel(uiText("Clipboard filters"))
    }

    required init?(coder: NSCoder) { nil }

    func update(sections: [HistorySection], selected: HistoryFilter) {
        if self.sections != sections {
            clearDropFeedback()
            self.sections = sections
            for button in buttons.values { button.removeFromSuperview() }
            buttons.removeAll()
            var x: CGFloat = 0
            frames = sections.map { section in
                let width = ceil((section.tabTitle as NSString).size(withAttributes: [.font: CollectionTab.tabFont]).width)
                let frame = NSRect(x: x, y: 0, width: min(146, width + 16), height: 26)
                x = frame.maxX + 3
                return frame
            }
            strip.setFrameSize(NSSize(width: tabWidth, height: 26))
            superview?.needsLayout = true
            revealCurrent = true
        }
        if current != selected {
            current = selected
            revealCurrent = true
        }
        needsLayout = true
        updateButtons()
    }

    // Explicit navigation can choose the current tab after a horizontal scroll.
    // Ordinary updates leave the user's scroll position alone.
    func revealSelection() {
        revealCurrent = true
        needsLayout = true
    }

    override func layout() {
        super.layout()
        let width = contentView.bounds.width
        guard width > 0 else { return }
        if width != lastWidth || revealCurrent {
            lastWidth = width
            revealCurrent = false
            if tabWidth <= width {
                scrollHorizontally(by: -contentView.bounds.minX)
            } else if let index = sections.firstIndex(where: { $0.filter == current }) {
                strip.scrollToVisible(frames[index])
            }
        }
        updateButtons()
    }

    override func scrollWheel(with event: NSEvent) {
        // Map ordinary mouse wheels to the horizontal list, keeping trackpad deltas intact.
        let delta = abs(event.scrollingDeltaX) > abs(event.scrollingDeltaY)
            ? event.scrollingDeltaX : event.scrollingDeltaY
        let scale: CGFloat = event.hasPreciseScrollingDeltas ? 1 : 24
        scrollHorizontally(by: -delta * scale)
    }

    private func scrollHorizontally(by delta: CGFloat) {
        let maximum = max(0, strip.frame.width - contentView.bounds.width)
        let x = min(maximum, max(0, contentView.bounds.minX + delta))
        guard x != contentView.bounds.minX else { return }
        contentView.scroll(to: NSPoint(x: x, y: 0))
        reflectScrolledClipView(contentView)
    }

    private func firstTab(after x: CGFloat) -> Int {
        var first = 0
        var end = frames.count
        while first < end {
            let middle = (first + end) / 2
            if frames[middle].maxX <= x { first = middle + 1 } else { end = middle }
        }
        return first
    }

    @objc private func updateButtons() {
        let visible = contentView.bounds
        guard !visible.isEmpty else { return }
        let first = firstTab(after: visible.minX)
        var end = first
        while end < frames.count && frames[end].minX < visible.maxX { end += 1 }
        let range = first..<end
        for index in buttons.keys where !range.contains(index) {
            buttons.removeValue(forKey: index)?.removeFromSuperview()
        }
        for index in range {
            // Leave a clean edge when only a sliver of the next label fits.
            guard visible.intersection(frames[index]).width >= min(30, frames[index].width) else {
                buttons.removeValue(forKey: index)?.removeFromSuperview()
                continue
            }
            let section = sections[index]
            if buttons[index] == nil {
                let button = CollectionTab(frame: frames[index], filter: section.filter)
                button.title = section.tabTitle
                button.setAccessibilityLabel(section.title)
                button.toolTip = section.title
                button.tag = index
                button.target = self
                button.action = #selector(choose(_:))
                button.makeMenu = { [weak self] option in self?.onMenu?(section.filter, option) }
                button.beginMove = { [weak self] button, event in self?.beginMove(button, event: event) }
                strip.addSubview(button)
                buttons[index] = button
            }
            buttons[index]?.chosen = section.filter == current
        }
    }

    @objc private func choose(_ sender: CollectionTab) {
        guard buttons[sender.tag] === sender else { return }
        onChoose?(sender.filter)
    }

    // The strip owns the drag session. Its original button can scroll out of view
    // and be discarded before the user reaches the destination.
    private func beginMove(_ button: CollectionTab, event: NSEvent) {
        guard buttons[button.tag] === button,
              let bitmap = button.bitmapImageRepForCachingDisplay(in: button.bounds) else { return }
        button.cacheDisplay(in: button.bounds, to: bitmap)
        let image = NSImage(size: button.bounds.size)
        image.addRepresentation(bitmap)
        let item = NSPasteboardItem()
        item.setString(button.filter.preferenceKey, forType: Self.collectionType)
        let drag = NSDraggingItem(pasteboardWriter: item)
        drag.setDraggingFrame(button.convert(button.bounds, to: self), contents: image)
        onBeginMove?()
        beginDraggingSession(with: [drag], event: event, source: self)
    }

    func draggingSession(_ session: NSDraggingSession,
                         sourceOperationMaskFor context: NSDraggingContext) -> NSDragOperation {
        context == .withinApplication ? .move : []
    }

    func collectionKey(in info: NSDraggingInfo) -> String? {
        guard let source = info.draggingSource as? NSView, source === self || source === sidebar,
              info.draggingSourceOperationMask.contains(.move),
              let key = info.draggingPasteboard.string(forType: Self.collectionType),
              let filter = HistoryFilter(preferenceKey: key), sections.contains(where: { $0.filter == filter })
        else { return nil }
        return key
    }

    private enum Drop {
        case move(String, Int)
        case add(Int)
    }

    private func proposal(_ info: NSDraggingInfo, scroll: Bool) -> Drop? {
        let local = convert(info.draggingLocation, from: nil)
        guard bounds.contains(local), !frames.isEmpty else { return nil }
        let isCollection = info.draggingPasteboard.types?.contains(Self.collectionType) == true
        let key = isCollection ? collectionKey(in: info) : nil
        guard isCollection ? key != nil : info.draggingSourceOperationMask.contains(.copy) else { return nil }
        if scroll { scrollNearEdge(at: local.x) }
        let point = strip.convert(local, from: self)
        let index = firstTab(after: point.x)
        if let key {
            let after = index < frames.count && point.x >= frames[index].midX
            return .move(key, index + (after ? 1 : 0))
        }
        guard frames.indices.contains(index), buttons[index] != nil, frames[index].contains(point),
              acceptsDrop?(sections[index].filter) == true else { return nil }
        return .add(index)
    }

    // AppKit sends periodic updates while a drag is stationary, so there is
    // no timer or mouse monitor when the picker is idle.
    override func wantsPeriodicDraggingUpdates() -> Bool { true }

    private func scrollNearEdge(at x: CGFloat) {
        let direction: CGFloat = x < bounds.minX + 16 ? -1 : (x > bounds.maxX - 16 ? 1 : 0)
        let now = ProcessInfo.processInfo.systemUptime
        if direction != edgeDirection {
            edgeDirection = direction
            nextScrollTime = now + 0.25
        }
        guard direction != 0, now >= nextScrollTime else { return }
        nextScrollTime = now + 0.04
        scrollHorizontally(by: direction * 12)
    }

    override func draggingEntered(_ sender: NSDraggingInfo) -> NSDragOperation {
        draggingUpdated(sender)
    }

    override func draggingUpdated(_ sender: NSDraggingInfo) -> NSDragOperation {
        switch proposal(sender, scroll: true) {
        case .move(_, let before):
            let boundary = before < frames.count ? frames[before].minX - 2 : strip.bounds.maxX - 2
            let x = min(max(boundary, contentView.bounds.minX), contentView.bounds.maxX - 2)
            insertionMark.frame = NSRect(x: x, y: 2, width: 2, height: 22)
            insertionMark.isHidden = false
            return .move
        case .add(let index):
            let target = buttons[index]
            if target !== highlightedTab {
                highlightedTab?.dropTarget = false
                highlightedTab = target
                target?.dropTarget = true
            }
            return .copy
        case nil:
            clearDropFeedback(resetEdge: false)
            return []
        }
    }

    private func clearDropFeedback(resetEdge: Bool = true) {
        if resetEdge { edgeDirection = 0 }
        insertionMark.isHidden = true
        highlightedTab?.dropTarget = false
        highlightedTab = nil
    }

    override func draggingExited(_ sender: NSDraggingInfo?) { clearDropFeedback() }
    override func draggingEnded(_ sender: NSDraggingInfo) { clearDropFeedback() }

    override func performDragOperation(_ sender: NSDraggingInfo) -> Bool {
        defer { clearDropFeedback() }
        switch proposal(sender, scroll: false) {
        case .move(let key, let before): return onMove?(key, before) ?? false
        case .add(let index): return onDrop?(sender, sections[index].filter) ?? false
        case nil: return false
        }
    }
}

private final class CollectionTab: NSButton {
    static let tabFont = NSFont.systemFont(ofSize: 13)
    var makeMenu: ((Bool) -> NSMenu?)?
    let filter: HistoryFilter
    var beginMove: ((CollectionTab, NSEvent) -> Void)?
    private var pressOrigin: NSPoint?
    var chosen = false {
        didSet {
            guard chosen != oldValue else { return }
            setAccessibilitySelected(chosen)
            updateTitleColor()
            needsDisplay = true
        }
    }
    var dropTarget = false {
        didSet { needsDisplay = true }
    }

    init(frame: NSRect, filter: HistoryFilter) {
        self.filter = filter
        super.init(frame: frame)
        isBordered = false
        refusesFirstResponder = true
        font = Self.tabFont
        cell?.lineBreakMode = .byTruncatingTail
        updateTitleColor()
    }

    required init?(coder: NSCoder) { nil }

    private func updateTitleColor() {
        contentTintColor = chosen ? .controlAccentColor : .labelColor
    }

    override func draw(_ dirtyRect: NSRect) {
        if dropTarget || chosen || isHighlighted {
            NSColor.controlAccentColor.withAlphaComponent(dropTarget ? 0.32 : 0.16).setFill()
            NSBezierPath(roundedRect: bounds, xRadius: 6, yRadius: 6).fill()
        }
        super.draw(dirtyRect)
    }

    override func menu(for event: NSEvent) -> NSMenu? { makeMenu?(event.modifierFlags.contains(.option)) }
    override var mouseDownCanMoveWindow: Bool { false }

    override func mouseDown(with event: NSEvent) {
        guard !event.modifierFlags.contains(.control) else {
            super.mouseDown(with: event)
            return
        }
        pressOrigin = event.locationInWindow
        highlight(true)
    }

    override func mouseDragged(with event: NSEvent) {
        guard let origin = pressOrigin else { return }
        let point = event.locationInWindow
        guard hypot(point.x - origin.x, point.y - origin.y) >= 4 else { return }
        pressOrigin = nil
        highlight(false)
        beginMove?(self, event)
    }

    override func mouseUp(with event: NSEvent) {
        guard pressOrigin != nil else { return }
        pressOrigin = nil
        highlight(false)
        if bounds.contains(convert(event.locationInWindow, from: nil)) { sendAction(action, to: target) }
    }
}
