import AppKit
import ClipboardCore
import ImageIO
import PDFKit
import QuickLookUI
import UniformTypeIdentifiers
import WebKit

enum ClipPresentation {
    static let legacyFileType = "NSFilenamesPboardType"

    static func thumbnail(_ payload: ClipboardPayload, maxPixelSize: Int = 220, prefersHDR: Bool = false) -> NSImage? {
        guard let representation = imageRepresentation(payload) else { return nil }
        return thumbnail(representation, maxPixelSize: maxPixelSize, prefersHDR: prefersHDR)
    }

    static func thumbnail(_ representation: ClipboardRepresentation, maxPixelSize: Int, prefersHDR: Bool = false) -> NSImage? {
        let bound = min(max(1, maxPixelSize), 2048)
        if representation.type == NSPasteboard.PasteboardType.pdf.rawValue {
            return PDFDocument(data: representation.data)?.page(at: 0)?.thumbnail(
                of: NSSize(width: bound, height: bound),
                for: .cropBox
            )
        }
        guard let source = CGImageSourceCreateWithData(
            representation.data as CFData,
            [kCGImageSourceShouldCache: false] as CFDictionary
        ) else { return nil }
        return thumbnail(source, bound: bound, prefersHDR: prefersHDR)
    }

    static func iconPreview(at url: URL) -> NSImage? {
        guard url.pathExtension.lowercased() == "icns",
              let source = CGImageSourceCreateWithURL(url as CFURL, [kCGImageSourceShouldCache: false] as CFDictionary),
              CGImageSourceGetType(source) as String? == UTType.icns.identifier else { return nil }
        return thumbnail(source, bound: 1600, prefersHDR: false)
    }

    private static func thumbnail(_ source: CGImageSource, bound: Int, prefersHDR: Bool) -> NSImage? {
        let index = thumbnailIndex(source, bound: bound)
        let options = [
            kCGImageSourceCreateThumbnailFromImageAlways: true,
            kCGImageSourceCreateThumbnailWithTransform: true,
            kCGImageSourceThumbnailMaxPixelSize: bound,
            kCGImageSourceShouldCacheImmediately: true,
            kCGImageSourceDecodeRequest: prefersHDR ? kCGImageSourceDecodeToHDR : kCGImageSourceDecodeToSDR,
        ] as CFDictionary
        guard let image = CGImageSourceCreateThumbnailAtIndex(source, index, options) else { return nil }
        return NSImage(cgImage: image, size: NSSize(width: image.width, height: image.height))
    }

    private static func thumbnailIndex(_ source: CGImageSource, bound: Int) -> Int {
        let primary = CGImageSourceGetPrimaryImageIndex(source)
        guard CGImageSourceGetType(source) as String? == UTType.icns.identifier else { return primary }
        let sizes = (0..<CGImageSourceGetCount(source)).compactMap { index -> (index: Int, pixels: Int)? in
            guard let properties = CGImageSourceCopyPropertiesAtIndex(source, index, nil) as? [CFString: Any],
                  let width = properties[kCGImagePropertyPixelWidth] as? Int,
                  let height = properties[kCGImagePropertyPixelHeight] as? Int else { return nil }
            return (index, max(width, height))
        }
        // ICNS stores several sizes of the same icon. Decode only the size needed for this preview.
        let sufficient = sizes.filter { $0.pixels >= bound }.min { $0.pixels < $1.pixels }
        return sufficient?.index ?? sizes.max { $0.pixels < $1.pixels }?.index ?? primary
    }

    static func imageRepresentation(_ payload: ClipboardPayload) -> ClipboardRepresentation? {
        let representations = payload.items.flatMap(\.representations)
        if let png = representations.first(where: { $0.type == NSPasteboard.PasteboardType.png.rawValue }) {
            return png
        }
        return representations.first(where: { isImageType($0.type) })
    }

    static func isImageType(_ type: String) -> Bool {
        type == NSPasteboard.PasteboardType.pdf.rawValue || UTType(type)?.conforms(to: .image) == true
    }

    static func fileURLs(_ payload: ClipboardPayload) -> [URL] {
        payload.items.flatMap { fileURLs(in: $0.representations) }
    }

    static func plainText(_ payload: ClipboardPayload) -> String? {
        let text = payload.items.compactMap { item -> String? in
            let representations = item.representations
            if let plain = representations.first(where: { $0.type == NSPasteboard.PasteboardType.string.rawValue }) {
                return decodeString(plain.data)
            }
            if let url = representations.first(where: { $0.type == NSPasteboard.PasteboardType.URL.rawValue }) {
                return decodeString(url.data)
            }
            let filePaths = fileURLs(in: representations).map(\.path)
            if !filePaths.isEmpty { return filePaths.joined(separator: "\n") }
            if let rich = representations.first(where: { $0.type == NSPasteboard.PasteboardType.rtf.rawValue }),
               rich.data.count <= 1024 * 1024 {
                return NSAttributedString(rtf: rich.data, documentAttributes: nil)?.string
            }
            if let text = representations.first(where: { UTType($0.type)?.conforms(to: .plainText) == true }) {
                return decodeString(text.data)
            }
            return nil
        }
        return text.count <= 1 ? text.first : text.joined(separator: "\n")
    }

    static func linkText(_ payload: ClipboardPayload) -> String? {
        LinkTitles.destination(in: payload) ?? plainText(payload)
    }

    /// Resolve the original target, never the editable title or truncated list excerpt.
    static func openDestination(for kind: ClipKind, in payload: ClipboardPayload) -> URL? {
        switch kind {
        case .file:
            return fileURLs(payload).first
        case .link:
            guard let value = linkText(payload)?.trimmingCharacters(in: .whitespacesAndNewlines),
                  !value.contains(where: \.isWhitespace), let url = URL(string: value),
                  let scheme = url.scheme?.lowercased(), !url.isFileURL else { return nil }
            if scheme == "http" || scheme == "https" {
                guard url.host?.isEmpty == false else { return nil }
            }
            return url
        default: return nil
        }
    }

    private static func fileURLs(in representations: [ClipboardRepresentation]) -> [URL] {
        let urls = representations.compactMap { representation -> URL? in
            guard representation.type == NSPasteboard.PasteboardType.fileURL.rawValue,
                  let text = decodeString(representation.data),
                  let url = URL(string: text), url.isFileURL else { return nil }
            return url
        }
        if !urls.isEmpty { return urls }
        guard let legacy = representations.first(where: { $0.type == legacyFileType }),
              let paths = try? PropertyListSerialization.propertyList(from: legacy.data, format: nil) as? [String] else {
            return []
        }
        return paths.map { URL(fileURLWithPath: $0) }
    }

    private static func decodeString(_ data: Data) -> String? {
        String(data: data, encoding: .utf8) ?? String(data: data, encoding: .utf16)
    }
}

@MainActor
final class ClipPreview: NSObject, NSWindowDelegate, NSPopoverDelegate {
    private(set) var entryID: Int64
    private(set) var title: String
    private(set) var isPinned = false
    private(set) var popover: NSPopover?
    private var panel: ClipPreviewPanel?
    private var surface: QuickPreviewSurface? { popover?.contentViewController?.view as? QuickPreviewSurface }
    var window: NSWindow? { panel ?? surface?.window }

    var onPin: ((ClipPreview) -> Void)?
    var onClose: ((ClipPreview) -> Void)?
    var onCopyClip: ((ClipPreview) -> Void)?
    var onShareClip: ((ClipPreview, NSView) -> Void)?
    var savedPinnedContentSize: NSSize?
    var onSavePinnedContentSize: ((NSSize) -> Void)?
    var savedQuickContentSize: NSSize?
    var onSaveQuickContentSize: ((NSSize?) -> Void)?
    var onNavigate: ((Int) -> Bool)?
    var onConfirmSelection: ((NSEvent.ModifierFlags) -> Bool)?

    private let pinButton = NSButton()
    private weak var reference: NSWindow?
    private var previewContent: NSView?
    private var imageSize: NSSize?
    private var keyMonitor: Any?
    private var adaptsRichTextInDarkMode: Bool
    private var loadsWebPagesAutomatically: Bool
    private var scheduledWebPageLoad: Task<Void, Never>?
    private var closed = false

    init(entry: ClipSummary, payload: ClipboardPayload, adaptsRichTextInDarkMode: Bool = true,
         loadsWebPagesAutomatically: Bool = true) {
        entryID = entry.id
        title = entry.title
        self.adaptsRichTextInDarkMode = adaptsRichTextInDarkMode
        self.loadsWebPagesAutomatically = loadsWebPagesAutomatically
        super.init()
        previewContent = content(for: entry, payload: payload, frame: NSRect(x: 0, y: 0, width: 600, height: 400))
    }

    deinit {
        scheduledWebPageLoad?.cancel()
        if let keyMonitor { NSEvent.removeMonitor(keyMonitor) }
    }

    func update(entry: ClipSummary, payload: ClipboardPayload) {
        guard (!isPinned || entryID == entry.id), let outgoing = previewContent else { return }
        title = entry.title
        panel?.title = title
        if entryID == entry.id, entry.kind == .link, let linkPreview = outgoing as? LinkClipPreview,
           ClipPresentation.linkText(payload).flatMap(LinkClipPreview.pageURL) == linkPreview.url { return }
        if let responder = window?.firstResponder as? NSView, responder.isDescendant(of: outgoing) {
            window?.makeFirstResponder(nil)
        }
        closeEmbeddedContent(outgoing)
        entryID = entry.id
        imageSize = nil
        let replacement = content(for: entry, payload: payload, frame: NSRect(origin: .zero, size: outgoing.bounds.size))
        previewContent = replacement
        if let surface {
            surface.installContent(replacement)
            applyQuickSize(savedQuickContentSize)
        } else {
            panel?.contentView = replacement
        }
        loadWebPageIfNeeded(after: .milliseconds(120))
    }

    func setRichTextAdaptationEnabled(_ enabled: Bool) {
        adaptsRichTextInDarkMode = enabled
        let preview = previewContent as? NSScrollView
        (preview?.documentView as? AdaptiveRichTextView)?.adaptsToDarkAppearance = enabled
    }

    func setWebPageLoadingAutomatically(_ enabled: Bool) {
        loadsWebPagesAutomatically = enabled
        if !enabled { cancelScheduledWebPageLoad() }
    }

    func present(relativeTo reference: NSWindow?, rect: NSRect? = nil, cascade: Int = 0) {
        guard !closed else { return }
        self.reference = reference
        if isPinned {
            showPinned(cascade: cascade)
        } else if let reference, reference.isVisible, let root = reference.contentView, let previewContent {
            let anchor = rect ?? root.bounds
            if popover != nil { reposition(at: anchor); return }
            let size = quickSize(savedQuickContentSize)
            let actions = [
                actionButton("square.and.arrow.up", uiText("Share Clip…"), #selector(shareClip(_:))),
                actionButton("doc.on.doc", uiText("Copy Clip"), #selector(copyClip)),
                actionButton("pin", uiText("Pin Preview"), #selector(pin))
            ]
            let body = QuickPreviewSurface(content: previewContent, size: size, actions: actions)
            body.onResize = { [weak self] size, finished in self?.resizeQuick(to: size, finished: finished) }
            body.onReset = { [weak self] in self?.resetQuickSize() }
            let controller = NSViewController()
            controller.view = body
            let pop = NSPopover()
            pop.behavior = .applicationDefined
            pop.animates = !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion
            pop.delegate = self
            pop.contentViewController = controller
            pop.contentSize = size
            popover = pop
            let restoreFocus = reference.isKeyWindow
            pop.show(relativeTo: anchor, of: root, preferredEdge: .minX)
            guard pop.isShown else { close(); return }
            if restoreFocus && !reference.isKeyWindow { reference.makeKey() }
            monitorQuickKeys()
        } else {
            close()
            return
        }
        loadWebPageIfNeeded()
    }

    func reposition(at rect: NSRect?) {
        guard let popover, popover.isShown, let rect, rect != popover.positioningRect else { return }
        popover.positioningRect = rect
    }

    private func quickSize(_ saved: NSSize?) -> NSSize {
        let screen = reference?.screen ?? NSScreen.main
        let visible = screen?.visibleFrame ?? NSRect(x: 0, y: 0, width: 1280, height: 800)
        // Don't let a saved size put the preview over the selected row on a smaller display.
        let side = reference.map { max($0.frame.minX - visible.minX, visible.maxX - $0.frame.maxX) - 32 }
        return QuickPreviewSize.fitted(to: visible.size, saved: saved, image: imageSize,
                                       availableWidth: side.flatMap { $0 >= 280 ? $0 : nil })
    }

    private func applyQuickSize(_ saved: NSSize?) {
        guard let popover else { return }
        let size = quickSize(saved)
        guard size != popover.contentSize else { return }
        let previous = popover.animates
        popover.animates = false
        popover.contentSize = size
        popover.animates = previous
    }

    func resizeQuick(to size: NSSize, finished: Bool) {
        guard let popover else { return }
        applyQuickSize(size)
        if finished, savedQuickContentSize != popover.contentSize {
            savedQuickContentSize = popover.contentSize
            onSaveQuickContentSize?(savedQuickContentSize)
        }
    }

    func resetQuickSize() {
        guard popover != nil else { return }
        savedQuickContentSize = nil
        onSaveQuickContentSize?(nil)
        applyQuickSize(nil)
    }

    func popoverShouldDetach(_ popover: NSPopover) -> Bool { popover === self.popover && !closed }

    func popoverDidDetach(_ popover: NSPopover) {
        // Let AppKit finish detaching before transferring the live view. This keeps
        // the page, text selection and preview resources without loading a second copy.
        DispatchQueue.main.async { [weak self, weak popover] in
            guard let self, let popover, popover === self.popover, popover.isDetached else { return }
            self.pin()
        }
    }

    func popoverDidClose(_ notification: Notification) {
        guard let sender = notification.object as? NSPopover, sender === popover else { return }
        finishClosing()
    }

    private func removePopover() {
        if let keyMonitor { NSEvent.removeMonitor(keyMonitor); self.keyMonitor = nil }
        guard let pop = popover else { return }
        popover = nil
        pop.delegate = nil
        pop.animates = false
        if pop.isShown { pop.close() }
        previewContent?.removeFromSuperview()
        pop.contentViewController = nil
    }

    @objc func pin() {
        guard !isPinned, !closed else { return }
        let detachedFrame = surface?.window?.frame
        isPinned = true
        onNavigate = nil
        onConfirmSelection = nil
        removePopover()
        let didPin = onPin
        onPin = nil
        didPin?(self)
        if let detachedFrame, !closed { showPinned(from: detachedFrame) }
    }

    private func showPinned(from detachedFrame: NSRect? = nil, cascade: Int = 0) {
        if let panel { panel.makeKeyAndOrderFront(nil); return }
        guard let previewContent else { return }
        let screen = detachedFrame.flatMap { frame in
            NSScreen.screens.first { $0.frame.contains(NSPoint(x: frame.midX, y: frame.midY)) }
        } ?? reference?.screen ?? NSScreen.main
        let available = screen?.visibleFrame.insetBy(dx: 12, dy: 12) ?? NSRect(x: 0, y: 0, width: 1280, height: 800)
        let minimum = NSSize(width: 320, height: 200)
        let initial = savedPinnedContentSize ?? detachedFrame?.size ?? QuickPreviewSize.fitted(to: available.size, image: imageSize)
        let size = HistoryPanelPlacement.fittedSize(in: available, desired: initial, minimum: minimum)
        let panel = ClipPreviewPanel(contentRect: NSRect(origin: .zero, size: size),
                                     styleMask: [.titled, .closable, .resizable, .utilityWindow, .nonactivatingPanel],
                                     backing: .buffered, defer: true)
        self.panel = panel
        panel.title = title
        panel.contentMinSize = minimum
        panel.isReleasedWhenClosed = false
        panel.hidesOnDeactivate = false
        panel.collectionBehavior = [.fullScreenAuxiliary]
        panel.delegate = self
        panel.contentView = previewContent
        panel.level = .floating
        installPreviewActions(on: panel)
        updatePreviewLevelButton()
        let anchor = detachedFrame ?? reference?.frame ?? available
        let offset = CGFloat(max(0, cascade) % 8) * 22
        let fitted = HistoryPanelPlacement.fittedSize(in: available, desired: panel.frame.size, minimum: panel.minSize)
        let origin = NSPoint(x: anchor.midX - fitted.width / 2 + offset, y: anchor.midY - fitted.height / 2 - offset)
        panel.setFrame(HistoryPanelPlacement.clampedFrame(origin: origin, size: fitted, in: available), display: false)
        panel.makeKeyAndOrderFront(nil)
    }

    @objc private func togglePreviewLevel() {
        guard let panel else { return }
        panel.level = panel.level == .floating ? .normal : .floating
        updatePreviewLevelButton()
    }

    private func updatePreviewLevelButton() {
        let floats = panel?.level == .floating
        pinButton.state = floats ? .on : .off
        pinButton.image = NSImage(systemSymbolName: floats ? "pin.fill" : "pin", accessibilityDescription: nil)
    }

    func windowDidEndLiveResize(_ notification: Notification) {
        guard let panel, notification.object as? NSWindow === panel else { return }
        onSavePinnedContentSize?(panel.contentRect(forFrameRect: panel.frame).size)
    }

    func windowWillClose(_ notification: Notification) {
        if notification.object as? NSWindow === panel { finishClosing() }
    }

    func close() {
        if let panel { panel.close() }
        finishClosing()
    }

    private func finishClosing() {
        guard !closed else { return }
        closed = true
        cancelScheduledWebPageLoad()
        closeEmbeddedContent(previewContent)
        removePopover()
        previewContent = nil
        panel?.delegate = nil
        panel?.contentView = nil
        panel = nil
        let didClose = onClose
        onClose = nil
        onPin = nil
        onNavigate = nil
        onConfirmSelection = nil
        onCopyClip = nil
        onShareClip = nil
        didClose?(self)
    }

    private func loadWebPageIfNeeded(after delay: Duration = .zero) {
        cancelScheduledWebPageLoad()
        guard loadsWebPagesAutomatically, window?.isVisible == true,
              let link = previewContent as? LinkClipPreview else { return }
        if delay == .zero {
            link.loadPageAutomaticallyIfNeeded()
            return
        }
        scheduledWebPageLoad = Task { @MainActor [weak self, weak link] in
            do { try await Task.sleep(for: delay) }
            catch { return }
            guard !Task.isCancelled, let self, let link, previewContent === link,
                  window?.isVisible == true else { return }
            scheduledWebPageLoad = nil
            link.loadPageAutomaticallyIfNeeded()
        }
    }

    private func cancelScheduledWebPageLoad() {
        scheduledWebPageLoad?.cancel()
        scheduledWebPageLoad = nil
    }

    private func closeEmbeddedContent(_ content: NSView?) {
        (content as? FileClipPreview)?.close()
        (content as? LinkClipPreview)?.close()
    }

    @objc private func copyClip() { onCopyClip?(self) }

    @objc private func shareClip(_ sender: NSButton) { onShareClip?(self, sender) }

    private func monitorQuickKeys() {
        keyMonitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] event in
            let handled = MainActor.assumeIsolated { self?.handlePreviewKey(event) == true }
            return handled ? nil : event
        }
    }

    func handlePreviewKey(_ event: NSEvent) -> Bool {
        guard let window, popover != nil, event.window === window else { return false }
        let modifiers = event.modifierFlags.intersection([.command, .shift, .option, .control])
        if modifiers == .command, event.characters?.lowercased() == "w" {
            close()
            return true
        }
        let firstResponder = window.firstResponder
        if (firstResponder as? NSTextView)?.isFieldEditor == true { return false }
        var view = firstResponder as? NSView
        while let candidate = view {
            if candidate is PDFView || candidate is QLPreviewView || candidate is WKWebView { return false }
            if candidate is NSControl && event.keyCode != 53 { return false }
            view = candidate.superview
        }
        if event.keyCode == 36 || event.keyCode == 76 { return onConfirmSelection?(modifiers) == true }
        guard modifiers.isEmpty else { return false }
        switch event.keyCode {
        case 49, 53:
            close()
            reference?.makeKey()
            return true
        case 125, 126: return onNavigate?(event.keyCode == 125 ? 1 : -1) == true
        default: return false
        }
    }

    private func actionButton(_ symbol: String, _ label: String, _ action: Selector) -> NSButton {
        let button = NSButton(image: NSImage(systemSymbolName: symbol, accessibilityDescription: label)!,
                              target: self, action: action)
        button.isBordered = false
        button.toolTip = label
        button.setAccessibilityLabel(label)
        return button
    }

    private func installPreviewActions(on panel: NSWindow) {
        let label = uiText("Keep Above Other Windows")
        pinButton.isBordered = false
        pinButton.target = self
        pinButton.action = #selector(togglePreviewLevel)
        pinButton.toolTip = label
        pinButton.setAccessibilityLabel(label)
        pinButton.setButtonType(.onOff)
        let copy = actionButton("doc.on.doc", uiText("Copy Clip"), #selector(copyClip))
        let share = actionButton("square.and.arrow.up", uiText("Share Clip…"), #selector(shareClip(_:)))
        let controls = NSView(frame: NSRect(x: 0, y: 0, width: 84, height: 22))
        for (index, button) in [copy, share, pinButton].enumerated() {
            button.frame = NSRect(x: index * 28, y: 0, width: 28, height: 22)
            controls.addSubview(button)
        }
        let accessory = NSTitlebarAccessoryViewController()
        accessory.view = controls
        accessory.layoutAttribute = .right
        panel.addTitlebarAccessoryViewController(accessory)
    }

    private func content(for entry: ClipSummary, payload: ClipboardPayload, frame: NSRect) -> NSView {
        switch entry.kind {
        case .image:
            if let representation = ClipPresentation.imageRepresentation(payload),
               representation.type == NSPasteboard.PasteboardType.pdf.rawValue,
               let document = PDFDocument(data: representation.data) {
                let preview = PDFView(frame: frame)
                preview.document = document
                preview.autoScales = true
                return preview
            }
            if let image = ClipPresentation.thumbnail(payload, maxPixelSize: 1600, prefersHDR: true) {
                let imageView = NSImageView(frame: frame.insetBy(dx: 12, dy: 12))
                imageView.imageScaling = .scaleProportionallyUpOrDown
                imageView.preferredImageDynamicRange = .high
                imageSize = image.size
                imageView.image = image
                imageView.setAccessibilityLabel(entry.title)
                let container = NSView(frame: frame)
                imageView.autoresizingMask = [.width, .height]
                container.addSubview(imageView)
                return container
            }
        case .file:
            if let preview = FileClipPreview(frame: frame, payload: payload) { return preview }
        case .color:
            let text = ClipPresentation.plainText(payload) ?? entry.text
            if let value = ColorClipPresentation.nativeColor(in: payload)
                ?? text.flatMap(ClipboardHexColor.init(text:)) ?? ColorClipPresentation.swatch(for: entry) {
                let caption = textView(text ?? value.hexString, monospaced: true)
                return ColorClipPreview(color: value, caption: caption, frame: frame)
            }
        case .link:
            if let link = ClipPresentation.linkText(payload) {
                if let target = LinkClipPreview.pageURL(from: link) {
                    return LinkClipPreview(url: target, addressView: textView(link, monospaced: true, link: target),
                                           frame: frame)
                }
                return textView(link, monospaced: true)
            }
        case .richText:
            if let formatted = RichTextPreview.decode(payload) {
                let preview = AdaptiveRichTextView.scrollableTextView()
                if let editor = preview.documentView as? AdaptiveRichTextView {
                    configureTextView(editor, monospaced: false)
                    editor.isRichText = true
                    editor.importsGraphics = true
                    editor.usesAdaptiveColorMappingForDarkAppearance = false
                    editor.adaptsToDarkAppearance = adaptsRichTextInDarkMode
                    editor.setPreview(formatted)
                    return preview
                }
            }
        case .text, .other:
            break
        }
        let text = ClipPresentation.plainText(payload) ?? entry.text ?? NSLocalizedString(
            "Preview unavailable for this format.", comment: "No clipboard preview"
        )
        return textView(text, monospaced: false)
    }

    private func textView(_ string: String, monospaced: Bool, link: URL? = nil) -> NSScrollView {
        let scrollView = NSTextView.scrollableTextView()
        guard let text = scrollView.documentView as? NSTextView else { return scrollView }
        let previewLimit = 1_048_576
        if string.utf8.count > previewLimit {
            text.string = String(decoding: string.utf8.prefix(previewLimit), as: UTF8.self)
                + "\n\n" + NSLocalizedString("Preview truncated.", comment: "Clipboard preview size limit")
        } else {
            text.string = string
        }
        configureTextView(text, monospaced: monospaced)
        if let link {
            text.textStorage?.addAttribute(.link, value: link, range: NSRange(location: 0, length: (text.string as NSString).length))
        }
        return scrollView
    }

    private func configureTextView(_ text: NSTextView, monospaced: Bool) {
        text.font = monospaced ? .monospacedSystemFont(ofSize: 13, weight: .regular) : .systemFont(ofSize: 14)
        text.isEditable = false
        text.isSelectable = true
        text.textContainerInset = NSSize(width: 14, height: 14)
    }
}

private final class ClipPreviewPanel: NSPanel {
    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { true }

    override func performKeyEquivalent(with event: NSEvent) -> Bool {
        if event.type == .keyDown, isKeyWindow || event.windowNumber == windowNumber,
           event.characters?.lowercased() == "w",
           event.modifierFlags.intersection([.command, .shift, .option, .control]) == .command {
            performClose(nil)
            return true
        }
        return super.performKeyEquivalent(with: event)
    }

}
