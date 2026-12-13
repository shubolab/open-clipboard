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
struct FilePreviewGroup {
    struct Entry {
        let url: URL
        let retainedImage: ClipboardRepresentation?
    }
    let entries: [Entry]
    let initialIndex: Int

    init?(payload: ClipboardPayload, query: String? = nil) {
        var entries: [Entry] = []
        var index = 0
        var match = query.map(FileSearchMatch.init)
        for item in payload.items {
            guard !Task.isCancelled else { return nil }
            let urls = ClipPresentation.fileURLs(ClipboardPayload(items: [item]))
            let retainedImage = urls.count == 1 ? FinderImageSnapshot.image(in: item) : nil
            for url in urls {
                if match?.include(url.path) == true { index = entries.count }
                if match?.isComplete == true { match = nil }
                entries.append(Entry(url: url, retainedImage: retainedImage))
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
            picker.selectItem(at: files.initialIndex)
        } else {
            content.topAnchor.constraint(equalTo: topAnchor).isActive = true
        }
        showSelectedFile()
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
        picker.cell?.lineBreakMode = .byTruncatingMiddle
        picker.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
        picker.setAccessibilityLabel(uiText("Files in Clip"))
        picker.target = self
        picker.action = #selector(showSelectedFile)

        let groups = Dictionary(grouping: entries, by: { $0.url.lastPathComponent })
        for entry in entries {
            let name = entry.url.lastPathComponent
            let title = name.isEmpty || (groups[name]?.count ?? 0) > 1 ? entry.url.path : name
            let item = NSMenuItem(title: title, action: nil, keyEquivalent: "")
            item.toolTip = entry.url.path
            picker.menu?.addItem(item)
        }
        addSubview(picker)
        NSLayoutConstraint.activate([
            picker.topAnchor.constraint(equalTo: topAnchor, constant: 8),
            picker.leadingAnchor.constraint(equalTo: leadingAnchor, constant: 12),
            picker.trailingAnchor.constraint(equalTo: trailingAnchor, constant: -12),
            content.topAnchor.constraint(equalTo: picker.bottomAnchor, constant: 8),
        ])
    }

    // Keep keyboard navigation and the popup on the same cancellable request.
    func moveSelection(by offset: Int) -> Bool {
        guard !closed, hasMultipleFiles, offset == 1 || offset == -1 else { return false }
        let next = picker.indexOfSelectedItem + offset
        guard entries.indices.contains(next) else { return true }
        picker.selectItem(at: next)
        showSelectedFile()
        return true
    }

    @objc private func showSelectedFile() {
        guard !closed else { return }
        let index = max(0, picker.indexOfSelectedItem)
        guard entries.indices.contains(index) else { return }
        let entry = entries[index]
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
            if let snapshot = entry.retainedImage {
                let image = await ClipPreviewLoader.shared.thumbnail(for: snapshot)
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
