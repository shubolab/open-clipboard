import AppKit
import ClipboardCore

/// Keep a single section in TextKit, even when the preview moves into a pinned window.
@MainActor
final class PagedTextPreview: NSView {
    private let entry: ClipSummary
    private let store: HistoryStore
    private let query: String?
    private(set) var page: TextPreviewPage
    let textView: NSTextView

    private let controls = NSStackView()
    private let first = NSButton()
    private let previous = NSButton()
    private let position = NSTextField(labelWithString: "")
    private let next = NSButton()
    private let last = NSButton()
    private let spinner = NSProgressIndicator()
    private let unavailable = NSTextField(wrappingLabelWithString: uiText("Unable to load this section. Reopen the preview to try again."))
    private var compact = false
    private var request: Task<Void, Never>?
    private var requestedIndex: Int?
    private var matchSteps: [Bool] = []
    private var visibleBeforeResize: NSRange?
    private var closed = false

    init(frame: NSRect, entry: ClipSummary, page: TextPreviewPage, store: HistoryStore, query: String?) {
        self.entry = entry
        self.store = store
        self.query = query
        self.page = page
        let scroll = NSTextView.scrollableTextView()
        textView = scroll.documentView as! NSTextView
        super.init(frame: frame)
        textView.font = .systemFont(ofSize: 14)
        textView.isEditable = false
        textView.isSelectable = true
        textView.textContainerInset = NSSize(width: 14, height: 14)
        textView.layoutManager?.allowsNonContiguousLayout = true

        configure(first, symbol: "chevron.left.to.line", label: uiText("First Section"), action: #selector(goToFirst))
        configure(previous, symbol: "chevron.left", label: uiText("Previous Section"), action: #selector(goBack))
        configure(next, symbol: "chevron.right", label: uiText("Next Section"), action: #selector(goForward))
        configure(last, symbol: "chevron.right.to.line", label: uiText("Last Section"), action: #selector(goToLast))
        position.alignment = .center
        position.font = .monospacedDigitSystemFont(ofSize: 12, weight: .medium)
        position.lineBreakMode = .byTruncatingMiddle
        position.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
        controls.spacing = 5
        controls.alignment = .centerY
        for control in [first, previous, position, next, last] { controls.addArrangedSubview(control) }

        spinner.style = .spinning
        spinner.controlSize = .small
        spinner.isDisplayedWhenStopped = false
        spinner.sizeToFit()
        unavailable.alignment = .center
        unavailable.textColor = .secondaryLabelColor
        unavailable.isHidden = true
        for view in [controls, scroll, spinner, unavailable] {
            view.translatesAutoresizingMaskIntoConstraints = false
            addSubview(view)
        }
        NSLayoutConstraint.activate([
            controls.topAnchor.constraint(equalTo: topAnchor, constant: 6),
            controls.centerXAnchor.constraint(equalTo: centerXAnchor),
            controls.widthAnchor.constraint(lessThanOrEqualTo: widthAnchor, constant: -12),
            scroll.topAnchor.constraint(equalTo: controls.bottomAnchor, constant: 6),
            scroll.leadingAnchor.constraint(equalTo: leadingAnchor),
            scroll.trailingAnchor.constraint(equalTo: trailingAnchor),
            scroll.bottomAnchor.constraint(equalTo: bottomAnchor),
            spinner.centerXAnchor.constraint(equalTo: scroll.centerXAnchor),
            spinner.centerYAnchor.constraint(equalTo: scroll.centerYAnchor),
            unavailable.centerYAnchor.constraint(equalTo: scroll.centerYAnchor),
            unavailable.leadingAnchor.constraint(equalTo: leadingAnchor, constant: 14),
            unavailable.trailingAnchor.constraint(equalTo: trailingAnchor, constant: -14)
        ])
        show(page)
    }

    required init?(coder: NSCoder) { nil }
    deinit { request?.cancel() }

    private func configure(_ button: NSButton, symbol: String, label: String, action: Selector) {
        button.image = NSImage(systemSymbolName: symbol, accessibilityDescription: label)
        button.imagePosition = .imageOnly
        button.bezelStyle = .accessoryBarAction
        button.isBordered = false
        button.widthAnchor.constraint(equalToConstant: 26).isActive = true
        button.heightAnchor.constraint(equalToConstant: 22).isActive = true
        button.controlSize = .small
        button.toolTip = label
        button.setAccessibilityLabel(label)
        button.target = self
        button.action = action
    }

    override func setFrameSize(_ newSize: NSSize) {
        // Keep a visible match in view without undoing a manual scroll away from it.
        if newSize != frame.size, window != nil, visibleBeforeResize == nil {
            visibleBeforeResize = PreviewTextMatches.visibleMatch(in: textView)
        }
        super.setFrameSize(newSize)
    }

    override func layout() {
        let narrow = bounds.width < 280
        if compact != narrow {
            compact = narrow
            updateControls()
        }
        let hideEnds = bounds.width < 190
        if first.isHidden != hideEnds {
            first.isHidden = hideEnds
            last.isHidden = hideEnds
        }
        super.layout()
        if let hit = visibleBeforeResize {
            visibleBeforeResize = nil
            if NSMaxRange(hit) <= (textView.textStorage?.length ?? 0) { textView.scrollRangeToVisible(hit) }
        }
    }

    private func updateControls() {
        let index = requestedIndex ?? page.index
        previous.isEnabled = !closed && index > 0
        first.isEnabled = previous.isEnabled
        next.isEnabled = !closed && index < page.count - 1
        last.isEnabled = next.isEnabled
        let label = uiText("Section %lld of %lld", Int64(index + 1), Int64(page.count))
        position.stringValue = compact ? "\(index + 1) / \(page.count)" : label
        position.setAccessibilityLabel(label)
        position.toolTip = label
    }

    @objc private func goToFirst() { select(0) }
    @objc private func goBack() { move(by: -1) }
    @objc private func goForward() { move(by: 1) }
    @objc private func goToLast() { select(page.count - 1) }

    @discardableResult
    func move(by delta: Int) -> Bool {
        guard !closed, delta == -1 || delta == 1 else { return false }
        // Consecutive arrow presses advance from the requested section even during a read.
        select((requestedIndex ?? page.index) + delta)
        return true
    }

    @discardableResult
    func moveMatch(backwards: Bool) -> Bool {
        guard !closed, let query, !query.isEmpty else { return false }
        // Preserve quick repeated keystrokes while the first highlight or a
        // distant match is loading, without starting concurrent scans.
        if matchSteps.count < 32 { matchSteps.append(backwards) }
        advanceMatches()
        return true
    }

    private func advanceMatches() {
        guard !closed, request == nil, let query else { return }
        while let backwards = matchSteps.first {
            if let pending = PreviewTextMatches.preparation(in: textView) {
                request = Task { [weak self] in
                    await pending.value
                    guard !Task.isCancelled, let self, !closed else { return }
                    request = nil
                    advanceMatches()
                }
                return
            }
            matchSteps.removeFirst()
            if PreviewTextMatches.moveIfCached(in: textView, backwards: backwards) { continue }
            let active = PreviewTextMatches.activeRange(in: textView)
            spinner.startAnimation(nil)
            request = Task { [weak self, entry, store, page] in
                guard !Task.isCancelled else { return }
                let result = try? await ClipPreviewLoader.shared.loadMatch(
                    for: entry, in: store, query: query, from: page, after: active, backwards: backwards
                )
                guard !Task.isCancelled, let self, !closed else { return }
                guard let result else { showUnavailable(); return }
                request = nil
                spinner.stopAnimation(nil)
                if let hit = result.hit {
                    visibleBeforeResize = nil
                    if result.page.start == page.start {
                        // Searching in place must preserve a manual text selection.
                        PreviewTextMatches.apply(query, to: textView, focusedOn: hit)
                    } else {
                        show(result.page, focusedOn: hit)
                        return
                    }
                }
                advanceMatches()
            }
            return
        }
    }

    private func select(_ index: Int) {
        guard !closed, (0..<page.count).contains(index), index != (requestedIndex ?? page.index) else { return }
        request?.cancel()
        matchSteps.removeAll()
        visibleBeforeResize = nil
        PreviewTextMatches.apply(nil, to: textView)
        textView.string = ""
        if index == page.index {
            show(page)
            return
        }
        requestedIndex = index
        updateControls()
        spinner.startAnimation(nil)
        request = Task { [weak self, entry, store, page] in
            guard !Task.isCancelled else { return }
            let loaded = try? await ClipPreviewLoader.shared.loadPage(for: entry, in: store, from: page, index: index)
            guard !Task.isCancelled, let self, !self.closed, self.requestedIndex == index else { return }
            guard let loaded, loaded.index == index, loaded.count == page.count else {
                self.showUnavailable()
                return
            }
            self.show(loaded)
        }
    }

    private func showUnavailable() {
        close()
        controls.isHidden = true
        unavailable.isHidden = false
    }

    private func show(_ page: TextPreviewPage, focusedOn hit: NSRange? = nil) {
        request = nil
        requestedIndex = nil
        spinner.stopAnimation(nil)
        self.page = page
        updateControls()
        PreviewTextMatches.apply(nil, to: textView)
        textView.string = page.text
        textView.setSelectedRange(NSRange(location: 0, length: 0))
        if let scroll = textView.enclosingScrollView {
            scroll.contentView.scroll(to: .zero)
            scroll.reflectScrolledClipView(scroll.contentView)
        }
        PreviewTextMatches.apply(query, to: textView, focusedOn: hit)
        advanceMatches()
    }

    func close() {
        closed = true
        matchSteps.removeAll()
        request?.cancel()
        request = nil
        requestedIndex = nil
        spinner.stopAnimation(nil)
        updateControls()
        PreviewTextMatches.apply(nil, to: textView)
        textView.string = ""
        textView.isSelectable = false
    }
}
