import AppKit
import ClipboardCore
import QuickLookUI

// A slow filesystem must not block the history panel or the image loader.
private actor FilePreviewReader {
    static let shared = FilePreviewReader()

    func resolve(_ url: URL) -> (exists: Bool, icon: NSImage?) {
        guard !Task.isCancelled, FileManager.default.fileExists(atPath: url.path),
              !Task.isCancelled else { return (false, nil) }
        return (true, autoreleasepool { ClipPresentation.iconPreview(at: url) })
    }
}

/// Decode paths and rank matches on the preview worker, before creating
/// any Quick Look views. Navigation keeps the original clipboard order.
struct FilePreviewGroup: Sendable {
    static let pageSize = 50
    struct Entry: Sendable {
        let url: URL
        let retainedImage: ClipboardRepresentation?
        fileprivate let deferred: (HistoryStore, FilePreviewImage)?

        var hasSnapshot: Bool { retainedImage != nil || deferred != nil }

        func readSnapshot() throws -> ClipboardRepresentation? {
            try Task.checkCancellation()
            if let (store, image) = deferred { return try store.filePreviewImage(image) }
            return retainedImage
        }
    }
    let entries: [Entry]
    let initialIndex: Int

    static func read(_ entry: ClipSummary, in store: HistoryStore, query: String?) throws -> Self? {
        guard entry.kind == .file else { return nil }
        if entry.byteCount <= 4_096, let payload = try store.payload(for: entry.id, maximumEncodedBytes: 4_096) {
            return Self(payload: payload, query: query)
        }
        guard let source = try store.filePreviewSource(for: entry, acceptsImage: FinderImageSnapshot.acceptsImage)
        else { return nil }
        return Self(source: source, store: store, query: query)
    }

    init?(payload: ClipboardPayload, query: String? = nil) {
        self.init(references: payload, query: query, deferred: nil)
    }

    init?(source: FilePreviewSource, store: HistoryStore, query: String?) {
        self.init(references: source.references, query: query, deferred: (store, source.images))
    }

    private init?(references: ClipboardPayload, query: String?, deferred: (HistoryStore, [FilePreviewImage?])?) {
        var entries: [Entry] = []
        var index = 0
        var match = query.map(FileSearchMatch.init)
        // A legacy binary plist can expand one path into thousands of repeated
        // strings. Charge the decoded length before retaining each URL.
        var remaining = 4 * 1_048_576
        for (itemIndex, item) in references.items.enumerated() {
            guard !Task.isCancelled else { return nil }
            guard item.representations.contains(where: {
                $0.type == NSPasteboard.PasteboardType.fileURL.rawValue || $0.type == ClipPresentation.legacyFileType
            }) else { continue }
            var urls: [URL] = []
            let complete = ClipPresentation.visitFileURLs(in: item.representations, requiringComplete: true) { url in
                guard !Task.isCancelled, entries.count + urls.count < 10_000 else { return false }
                let cost = url.path.utf8.count
                guard cost <= remaining else { return false }
                remaining -= cost
                urls.append(url)
                return true
            }
            guard complete else { return nil }
            var lazyImage: (HistoryStore, FilePreviewImage)?
            if urls.count == 1, let (store, images) = deferred, images.indices.contains(itemIndex),
               let image = images[itemIndex] {
                lazyImage = (store, image)
            }
            let retainedImage = deferred == nil && urls.count == 1 ? FinderImageSnapshot.image(in: item) : nil
            for url in urls {
                if match?.include(url.path) == true { index = entries.count }
                if match?.isComplete == true { match = nil }
                entries.append(Entry(url: url, retainedImage: retainedImage, deferred: lazyImage))
            }
        }
        guard !entries.isEmpty else { return nil }
        self.entries = entries
        initialIndex = index
    }
}

@MainActor
final class FileClipPreview: NSView {
    private typealias Entry = FilePreviewGroup.Entry

    private let entries: [Entry]
    private let content = NSView()
    private let picker = NSPopUpButton(frame: .zero, pullsDown: false)
    private let position = NSTextField(labelWithString: "")
    private let first = NSButton(), previous = NSButton(), next = NSButton(), last = NSButton()
    private static let pageSize = FilePreviewGroup.pageSize
    private var menuRange = 0..<0
    private(set) var selectedIndex = 0
    private var closed = false
    var hasMultipleFiles: Bool { entries.count > 1 }
    private var preview: QLPreviewView?
    private var displayedView: NSView?
    private var request: Task<Void, Never>?
    private let spinner = NSProgressIndicator()

    init(frame: NSRect, files: FilePreviewGroup) {
        entries = files.entries
        super.init(frame: frame)

        content.translatesAutoresizingMaskIntoConstraints = false
        addSubview(content)
        spinner.style = .spinning
        spinner.controlSize = .small
        spinner.isDisplayedWhenStopped = false
        spinner.sizeToFit()
        spinner.translatesAutoresizingMaskIntoConstraints = false
        content.addSubview(spinner)
        NSLayoutConstraint.activate([
            spinner.centerXAnchor.constraint(equalTo: content.centerXAnchor),
            spinner.centerYAnchor.constraint(equalTo: content.centerYAnchor),
            content.leadingAnchor.constraint(equalTo: leadingAnchor),
            content.trailingAnchor.constraint(equalTo: trailingAnchor),
            content.bottomAnchor.constraint(equalTo: bottomAnchor),
        ])
        if hasMultipleFiles {
            installPicker()
        } else {
            content.topAnchor.constraint(equalTo: topAnchor).isActive = true
        }
        select(files.initialIndex)
    }

    required init?(coder: NSCoder) { nil }
    deinit { request?.cancel() }

    func close() {
        closed = true
        request?.cancel()
        request = nil
        spinner.stopAnimation(nil)
        preview?.close()
        preview = nil
        displayedView?.removeFromSuperview()
        displayedView = nil
    }

    private func installPicker() {
        picker.translatesAutoresizingMaskIntoConstraints = false
        picker.controlSize = .small
        picker.focusRingType = .exterior
        picker.cell?.lineBreakMode = .byTruncatingMiddle
        picker.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
        picker.setAccessibilityLabel(uiText("Files in Clip"))
        picker.target = self
        picker.action = #selector(chooseFile)
        addSubview(picker)

        let controls = NSStackView()
        controls.spacing = 4
        controls.alignment = .centerY
        controls.detachesHiddenViews = false
        controls.translatesAutoresizingMaskIntoConstraints = false
        addSubview(controls)
        position.alignment = .center
        position.font = .monospacedDigitSystemFont(ofSize: 11, weight: .medium)
        position.setContentHuggingPriority(.required, for: .horizontal)
        position.setContentCompressionResistancePriority(.required, for: .horizontal)
        if entries.count > Self.pageSize {
            configure(first, symbol: "chevron.left.to.line", label: uiText("First File"), action: #selector(goToFirst))
            configure(previous, symbol: "chevron.left", label: uiText("Previous Page"), action: #selector(previousPage))
            configure(next, symbol: "chevron.right", label: uiText("Next Page"), action: #selector(nextPage))
            configure(last, symbol: "chevron.right.to.line", label: uiText("Last File"), action: #selector(goToLast))
            for view in [first, previous, position, next, last] { controls.addArrangedSubview(view) }
        } else {
            controls.addArrangedSubview(position)
        }
        NSLayoutConstraint.activate([
            picker.topAnchor.constraint(equalTo: topAnchor, constant: 8),
            picker.leadingAnchor.constraint(equalTo: leadingAnchor, constant: 12),
            picker.trailingAnchor.constraint(equalTo: controls.leadingAnchor, constant: -8),
            controls.trailingAnchor.constraint(equalTo: trailingAnchor, constant: -12),
            controls.centerYAnchor.constraint(equalTo: picker.centerYAnchor),
            content.topAnchor.constraint(equalTo: picker.bottomAnchor, constant: 8),
        ])
    }

    private func configure(_ button: NSButton, symbol: String, label: String, action: Selector) {
        button.image = NSImage(systemSymbolName: symbol, accessibilityDescription: label)
        button.imagePosition = .imageOnly
        button.bezelStyle = .accessoryBarAction
        button.controlSize = .small
        button.focusRingType = .exterior
        button.widthAnchor.constraint(equalToConstant: 24).isActive = true
        button.heightAnchor.constraint(equalToConstant: 22).isActive = true
        button.toolTip = label
        button.setAccessibilityLabel(label)
        button.target = self
        button.action = action
    }

    private func loadPage(containing index: Int) {
        let start = index / Self.pageSize * Self.pageSize
        menuRange = start..<min(entries.count, start + Self.pageSize)
        picker.removeAllItems()
        // Never enumerate the other pages on the UI thread to detect name
        // collisions. Large groups show each parent directory and ordinal.
        let paged = entries.count > Self.pageSize
        let names: [String: [Int]] = paged ? [:] : Dictionary(grouping: menuRange, by: { entries[$0].url.lastPathComponent })
        for i in menuRange {
            let url = entries[i].url
            let name = url.lastPathComponent
            let title: String
            if paged {
                let directory = (url.path as NSString).deletingLastPathComponent
                title = "\(i + 1)  \(name) — \(directory)"
            } else {
                title = name.isEmpty || (names[name]?.count ?? 0) > 1 ? url.path : name
            }
            let item = NSMenuItem(title: title, action: nil, keyEquivalent: "")
            item.tag = i
            item.toolTip = url.path
            picker.menu?.addItem(item)
        }
    }

    @objc private func chooseFile() {
        if let item = picker.selectedItem { select(item.tag) }
    }

    @objc private func goToFirst() { select(0) }
    @objc private func previousPage() { select(menuRange.lowerBound - Self.pageSize) }
    @objc private func nextPage() { select(menuRange.upperBound) }
    @objc private func goToLast() { select(entries.count - 1) }

    // Keep keyboard navigation and the popup on the same cancellable request.
    func moveSelection(by offset: Int) -> Bool {
        guard !closed, hasMultipleFiles, offset == 1 || offset == -1 else { return false }
        select(selectedIndex + offset)
        return true
    }

    private func select(_ index: Int) {
        guard !closed, entries.indices.contains(index) else { return }
        selectedIndex = index
        if hasMultipleFiles {
            if !menuRange.contains(index) { loadPage(containing: index) }
            picker.selectItem(at: index - menuRange.lowerBound)
            position.stringValue = "\(index + 1) / \(entries.count)"
            let label = uiText("File %lld of %lld", Int64(index + 1), Int64(entries.count))
            position.setAccessibilityLabel(label)
            position.toolTip = label
            first.isEnabled = index > 0
            previous.isEnabled = menuRange.lowerBound > 0
            next.isEnabled = menuRange.upperBound < entries.count
            last.isEnabled = index < entries.count - 1
        }
        showSelectedFile()
    }

    private func showSelectedFile() {
        let entry = entries[selectedIndex]
        picker.toolTip = entry.url.path
        request?.cancel()
        preview?.previewItem = nil
        displayedView?.removeFromSuperview()
        displayedView = nil
        spinner.startAnimation(nil)
        request = Task { [weak self] in
            let result = await FilePreviewReader.shared.resolve(entry.url)
            guard !Task.isCancelled, let self else { return }
            defer {
                if !Task.isCancelled {
                    self.spinner.stopAnimation(nil)
                    self.request = nil
                }
            }
            if let icon = result.icon {
                self.showImage(icon, title: entry.url.lastPathComponent)
                return
            }
            if result.exists, let preview = self.quickLookView() {
                self.show(preview)
                preview.previewItem = LocalPreviewItem(url: entry.url)
                return
            }
            if entry.hasSnapshot {
                let image = await ClipPreviewLoader.shared.fileThumbnail(for: entry)
                guard !Task.isCancelled else { return }
                if let image {
                    self.showImage(image, title: entry.url.lastPathComponent)
                    return
                }
            }
            self.showUnavailable(entry, exists: result.exists)
        }
    }

    private func showUnavailable(_ entry: Entry, exists: Bool) {
        let fallback = NSTextView.scrollableTextView()
        if let text = fallback.documentView as? NSTextView {
            let message = exists ? uiText("Preview unavailable for this format.") : uiText("File is unavailable.")
            text.string = message + "\n\n" + entry.url.path
            text.font = .monospacedSystemFont(ofSize: 13, weight: .regular)
            text.isEditable = false
            text.isSelectable = true
            text.textContainerInset = NSSize(width: 14, height: 14)
        }
        show(fallback)
    }

    private func showImage(_ image: NSImage, title: String) {
        preview?.previewItem = nil
        let view = NSImageView(image: image)
        view.imageScaling = .scaleProportionallyUpOrDown
        view.preferredImageDynamicRange = .high
        view.setAccessibilityLabel(title)
        show(view)
    }

    private func quickLookView() -> QLPreviewView? {
        if let preview { return preview }
        guard let view = QLPreviewView(frame: content.bounds, style: .normal) else { return nil }
        view.autostarts = false
        view.shouldCloseWithWindow = false
        preview = view
        return view
    }

    private func show(_ view: NSView) {
        guard view !== displayedView else { return }
        displayedView?.removeFromSuperview()
        view.frame = content.bounds
        view.autoresizingMask = [.width, .height]
        content.addSubview(view)
        displayedView = view
    }
}

private final class LocalPreviewItem: NSObject, QLPreviewItem {
    let previewItemURL: URL?

    init(url: URL) {
        previewItemURL = url
    }
}
