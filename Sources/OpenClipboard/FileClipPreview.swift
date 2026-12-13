import AppKit
import ClipboardCore
import QuickLookUI

@MainActor
final class FileClipPreview: NSView {
    private struct Entry {
        let url: URL
        let retainedImage: ClipboardRepresentation?
    }

    private let entries: [Entry]
    private let content = NSView()
    private let picker = NSPopUpButton(frame: .zero, pullsDown: false)
    private var preview: QLPreviewView?
    private var displayedView: NSView?

    init?(frame: NSRect, payload: ClipboardPayload) {
        entries = payload.items.flatMap { item -> [Entry] in
            let urls = ClipPresentation.fileURLs(ClipboardPayload(items: [item]))
            let retainedImage = urls.count == 1 ? FinderImageSnapshot.image(in: item) : nil
            return urls.map { Entry(url: $0, retainedImage: retainedImage) }
        }
        guard !entries.isEmpty else { return nil }
        super.init(frame: frame)

        content.translatesAutoresizingMaskIntoConstraints = false
        addSubview(content)
        NSLayoutConstraint.activate([
            content.leadingAnchor.constraint(equalTo: leadingAnchor),
            content.trailingAnchor.constraint(equalTo: trailingAnchor),
            content.bottomAnchor.constraint(equalTo: bottomAnchor),
        ])
        if entries.count > 1 {
            installPicker()
        } else {
            content.topAnchor.constraint(equalTo: topAnchor).isActive = true
        }
        showSelectedFile()
    }

    required init?(coder: NSCoder) { nil }

    func close() {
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
        picker.selectItem(at: 0)
        addSubview(picker)
        NSLayoutConstraint.activate([
            picker.topAnchor.constraint(equalTo: topAnchor, constant: 8),
            picker.leadingAnchor.constraint(equalTo: leadingAnchor, constant: 12),
            picker.trailingAnchor.constraint(equalTo: trailingAnchor, constant: -12),
            content.topAnchor.constraint(equalTo: picker.bottomAnchor, constant: 8),
        ])
    }

    @objc private func showSelectedFile() {
        let index = max(0, picker.indexOfSelectedItem)
        guard entries.indices.contains(index) else { return }
        let entry = entries[index]
        picker.toolTip = entry.url.path
        let exists = FileManager.default.fileExists(atPath: entry.url.path)
        if exists {
            if let icon = ClipPresentation.iconPreview(at: entry.url) {
                showImage(icon, title: entry.url.lastPathComponent)
                return
            }
            if let preview = quickLookView() {
                show(preview)
                preview.previewItem = LocalPreviewItem(url: entry.url)
                return
            }
        }

        if let image = entry.retainedImage.flatMap({ ClipPresentation.thumbnail($0, maxPixelSize: 1600, prefersHDR: true) }) {
            showImage(image, title: entry.url.lastPathComponent)
            return
        }

        preview?.previewItem = nil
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
