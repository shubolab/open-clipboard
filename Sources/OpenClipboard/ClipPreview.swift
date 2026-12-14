import AppKit
import Carbon
import ClipboardCore
import ImageIO
import PDFKit
import QuickLookUI
import UniformTypeIdentifiers
import WebKit

enum ClipPresentation {
    static let legacyFileType = "NSFilenamesPboardType"
    static let inlineImageLimit = 512 * 1024

    static func imagePart(_ parts: [ClipboardImagePart]) -> ClipboardImagePart? {
        parts.first { $0.type == NSPasteboard.PasteboardType.png.rawValue } ?? parts.first { isImageType($0.type) }
    }

    /// Let ImageIO seek within this one representation. A large secondary
    /// format (or a sibling in the same clip) never enters the decode buffer.
    static func thumbnail(_ part: ClipboardImagePart, maxPixelSize: Int, prefersHDR: Bool = false) -> NSImage? {
        guard part.byteCount > 0, !Task.isCancelled else { return nil }
        var callbacks = CGDataProviderDirectCallbacks(
            version: 0, getBytePointer: nil, releaseBytePointer: nil,
            getBytesAtPosition: { info, bytes, offset, count in
                guard let info, !Task.isCancelled else { return 0 }
                let part = Unmanaged<ClipboardImagePart>.fromOpaque(info).takeUnretainedValue()
                return (try? part.read(at: Int(offset), into: .init(start: bytes, count: count))) ?? 0
            },
            releaseInfo: { info in
                if let info { Unmanaged<ClipboardImagePart>.fromOpaque(info).release() }
            })
        let retained = Unmanaged.passRetained(part)
        guard let provider = CGDataProvider(directInfo: retained.toOpaque(), size: off_t(part.byteCount),
                                           callbacks: &callbacks) else {
            retained.release()
            return nil
        }
        let bound = min(max(1, maxPixelSize), 2048)
        if part.type == NSPasteboard.PasteboardType.pdf.rawValue {
            guard let document = CGPDFDocument(provider), let page = document.page(at: 1) else { return nil }
            guard let image = pdfImage(page, maxSide: bound) else { return nil }
            return NSImage(cgImage: image, size: NSSize(width: image.width, height: image.height))
        }
        guard let source = CGImageSourceCreateWithDataProvider(provider,
            [kCGImageSourceShouldCache: false] as CFDictionary) else { return nil }
        return thumbnail(source, bound: bound, prefersHDR: prefersHDR)
    }

    static func pdfImage(_ page: CGPDFPage, maxSide: Int) -> CGImage? {
        let box = page.getBoxRect(.cropBox)
        guard box.width.isFinite, box.height.isFinite, box.width > 0, box.height > 0 else { return nil }
        let scale = CGFloat(maxSide) / max(box.width, box.height)
        guard scale.isFinite, !Task.isCancelled else { return nil }
        let rotated = page.rotationAngle % 180 != 0
        let width = max(1, Int(((rotated ? box.height : box.width) * scale).rounded()))
        let height = max(1, Int(((rotated ? box.width : box.height) * scale).rounded()))
        guard let canvas = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: 0,
                                     space: CGColorSpaceCreateDeviceRGB(),
                                     bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return nil }
        let rect = CGRect(x: 0, y: 0, width: width, height: height)
        canvas.setFillColor(CGColor(gray: 1, alpha: 1))
        canvas.fill(rect)
        canvas.concatenate(page.getDrawingTransform(.cropBox, rect: rect, rotate: 0, preserveAspectRatio: true))
        canvas.drawPDFPage(page)
        return Task.isCancelled ? nil : canvas.makeImage()
    }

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

    static func firstFileURL(_ payload: ClipboardPayload) -> URL? {
        // Finder's legacy list may refer to the same long path many times.
        // Stop the visitor before it expands the remaining references.
        for item in payload.items {
            var first: URL?
            _ = visitFileURLs(in: item.representations, requiringComplete: false) { url in
                first = url
                return false
            }
            if let first { return first }
        }
        return nil
    }

    /// A preview may show a subset. Copy and paste must account for every item.
    static func completeFilePaths(_ payload: ClipboardPayload, maximumBytes: Int = 32 * 1_024 * 1_024) -> String? {
        guard maximumBytes > 0 else { return nil }
        var result = ""
        var remaining = maximumBytes
        for item in payload.items {
            let complete = visitFileURLs(in: item.representations, requiringComplete: true) { url in
                let path = url.path
                let bytes = path.utf8.count
                let separator = result.isEmpty ? 0 : 1
                guard bytes <= remaining - separator else { return false }
                remaining -= bytes + separator
                if separator > 0 { result.append("\n") }
                result.append(path)
                return true
            }
            guard complete else { return nil }
        }
        return result.isEmpty ? nil : result
    }

    static func plainText(_ payload: ClipboardPayload) -> String? {
        let text = payload.items.compactMap { item -> String? in
            let representations = item.representations
            if representations.contains(where: { LinkTitles.webURLsWithTitles.contains($0.type) }),
               let group = LinkTitles.webKitGroup(in: ClipboardPayload(items: [item])) {
                return group.text
            }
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
        if let group = LinkTitles.linkGroup(in: payload) { return group.text }
        return LinkTitles.destination(in: payload) ?? plainText(payload)
    }

    /// Resolve the original target, never the editable title or truncated list excerpt.
    static func openDestination(for kind: ClipKind, in payload: ClipboardPayload) -> URL? {
        switch kind {
        case .file:
            return firstFileURL(payload)
        case .link:
            guard payload.items.count == 1, LinkTitles.webKitGroup(in: payload) == nil,
                  let value = linkText(payload)?.trimmingCharacters(in: .whitespacesAndNewlines),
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
        var urls: [URL] = []
        let complete = visitFileURLs(in: representations, requiringComplete: false) { url in
            urls.append(url)
            return true
        }
        return complete ? urls : []
    }

    static func visitFileURLs(in representations: [ClipboardRepresentation], requiringComplete: Bool,
                              _ visit: (URL) -> Bool) -> Bool {
        func validPath(_ path: String) -> Bool { path.hasPrefix("/") && !path.utf8.contains(0) }
        var hasURL = false
        var invalidURL = false
        for representation in representations where representation.type == NSPasteboard.PasteboardType.fileURL.rawValue {
            guard let text = decodeString(representation.data),
                  let url = URL(string: text), url.isFileURL,
                  !requiringComplete || validPath(url.path) else {
                invalidURL = true
                continue
            }
            hasURL = true
            guard visit(url) else { return false }
        }
        if hasURL { return !requiringComplete || !invalidURL }
        // Finder can supply the same files twice, once in each format. Only
        // consult the legacy list if the item has no usable modern file URL.
        guard let legacy = representations.first(where: { $0.type == legacyFileType }),
              let paths = try? PropertyListSerialization.propertyList(from: legacy.data, format: nil) as? NSArray,
              paths.count > 0 else { return false }
        // A binary plist may reuse one long string many times. Bridge paths
        // individually and stop as soon as the expanded output is too large.
        for value in paths {
            let accepted = autoreleasepool {
                guard let path = value as? String, !requiringComplete || validPath(path) else { return false }
                return visit(URL(fileURLWithPath: path, isDirectory: path.hasSuffix("/")))
            }
            guard accepted else { return false }
        }
        return true
    }

    private static func decodeString(_ data: Data) -> String? {
        String(data: data, encoding: .utf8) ?? String(data: data, encoding: .utf16)
    }
}

@MainActor
final class ClipPreview: NSObject, NSWindowDelegate, NSPopoverDelegate {
    private(set) var entry: ClipSummary
    var entryID: Int64 { entry.id }
    var title: String { entry.title }
    private(set) var loadingEntry: ClipSummary?
    private var renamedDuringLoad: ClipSummary?
    private(set) var query: String?
    private var loadTask: Task<Void, Never>? {
        didSet {
            for button in contentActions { button.isEnabled = !isLoading }
        }
    }
    var isLoading: Bool { loadTask != nil }
    private(set) var contentVersion: UInt64 = 0
    var isCurrentSelection: ((Int64) -> Bool)?
    var canUseContent: Bool {
        !closed && !isLoading && previewContent != nil && (isCurrentSelection?(entryID) ?? true)
    }
    private(set) var isPinned = false
    var selectedFileIndex: Int? {
        guard canUseContent else { return nil }
        return (previewContent as? FileClipPreview)?.selectedIndex
    }
    private(set) var popover: NSPopover?
    private var panel: ClipPreviewPanel?
    private var surface: QuickPreviewSurface? { popover?.contentViewController?.view as? QuickPreviewSurface }
    var window: NSWindow? { panel ?? surface?.window }

    var onPin: ((ClipPreview) -> Void)?
    var onClose: ((ClipPreview) -> Void)?
    var onCopyClip: ((ClipPreview) -> Void)?
    var onShareClip: ((ClipPreview, NSView) -> Void)?
    var onEditImage: ((ClipPreview) -> Void)? {
        didSet { if let group = previewContent as? ImageGroupPreview { configureImageEdit(for: group) } }
    }
    var selectedImagePage: ImageEditPage? {
        guard let group = previewContent as? ImageGroupPreview else { return nil }
        return ImageEditPage(group: group.imageGroup, index: group.selectedIndex)
    }
    var savedPinnedContentSize: NSSize?
    var onSavePinnedContentSize: ((NSSize) -> Void)?
    var savedQuickContentSize: NSSize?
    var onSaveQuickContentSize: ((NSSize?) -> Void)?
    var isVimNavigationEnabled: (() -> Bool)?
    var onNavigate: ((Int) -> Bool)?
    var onConfirmSelection: ((NSEvent.ModifierFlags) -> Bool)?

    private let pinButton = NSButton()
    private var contentActions: [NSButton] = []
    private weak var reference: NSWindow?
    private var previewContent: NSView?
    private var imageSize: NSSize?
    private weak var singleImageView: NSImageView?
    private var keyMonitor: Any?
    private var adaptsRichTextInDarkMode: Bool
    private var loadsWebPagesAutomatically: Bool
    private var scheduledWebPageLoad: Task<Void, Never>?
    private var closed = false

    init(entry: ClipSummary, payload: ClipboardPayload? = nil, pinned: Bool = false,
         adaptsRichTextInDarkMode: Bool = true, loadsWebPagesAutomatically: Bool = true) {
        self.entry = entry
        isPinned = pinned
        self.adaptsRichTextInDarkMode = adaptsRichTextInDarkMode
        self.loadsWebPagesAutomatically = loadsWebPagesAutomatically
        super.init()
        if let payload { update(entry: entry, payload: payload) }
    }

    deinit {
        loadTask?.cancel()
        scheduledWebPageLoad?.cancel()
        if let keyMonitor { NSEvent.removeMonitor(keyMonitor) }
    }

    func load(_ requested: ClipSummary, in store: HistoryStore, using loader: ClipPreviewLoader, query: String? = nil,
              completion: @escaping @MainActor (ClipPreview, Result<ClipPreviewLoader.Content?, Error>) -> Void) {
        guard !closed, !isPinned || requested.id == entryID else { return }
        loadTask?.cancel()
        cancelScheduledWebPageLoad()
        contentVersion &+= 1
        loadingEntry = requested
        renamedDuringLoad = nil
        self.query = query
        loadTask = Task { [weak self] in
            let result: Result<ClipPreviewLoader.Content?, Error>
            do { result = .success(try await loader.load(requested.id, in: store, query: query)) }
            catch { result = .failure(error) }
            guard !Task.isCancelled, let self, !closed else { return }
            loadTask = nil
            loadingEntry = nil
            completion(self, result)
        }
    }

    func update(entry: ClipSummary, payload: ClipboardPayload) {
        update(ClipPreviewLoader.Content(entry: entry, payload: payload))
    }

    private static func sameContent(_ lhs: ClipSummary, _ rhs: ClipSummary) -> Bool {
        lhs.id == rhs.id && lhs.kind == rhs.kind && lhs.text == rhs.text && lhs.byteCount == rhs.byteCount
    }

    func matches(_ requested: ClipSummary, query: String?) -> Bool {
        // A refresh can briefly deliver the old row after a successful rename.
        // Title changes are sent directly and don't invalidate a rendered page.
        (isLoading || window != nil) && self.query == query && Self.sameContent(loadingEntry ?? entry, requested)
    }

    // A duplicate in an archive can supply a title for an existing ID.
    // Read only these summaries on the same serial queue as manual renames.
    func refreshTitleAfterImport(in store: HistoryStore, on writer: DispatchQueue) {
        let ids = Set([entry.id, loadingEntry?.id].compactMap { $0 })
        writer.async { [weak self] in
            let updated = ids.compactMap { try? store.entry(for: $0) }
            DispatchQueue.main.async { [weak self] in
                for summary in updated { self?.applyRename(summary) }
            }
        }
    }

    func applyRename(_ renamed: ClipSummary) {
        guard !closed else { return }
        if loadingEntry?.id == renamed.id { renamedDuringLoad = renamed }
        guard Self.sameContent(entry, renamed) else { return }
        entry = renamed
        panel?.title = title
        singleImageView?.setAccessibilityLabel(title)
    }

    func update(_ loaded: ClipPreviewLoader.Content) {
        guard !closed, !isPinned || entryID == loaded.entry.id else { return }
        loadTask?.cancel()
        loadTask = nil
        loadingEntry = nil
        contentVersion &+= 1
        let sameEntry = entryID == loaded.entry.id
        // The reader may have captured the old title before loading a large
        // preview. Keep the committed title for this request only.
        if let renamedDuringLoad, Self.sameContent(loaded.entry, renamedDuringLoad) {
            entry = renamedDuringLoad
        } else {
            entry = loaded.entry
        }
        renamedDuringLoad = nil
        query = loaded.query
        panel?.title = title
        guard let outgoing = previewContent else {
            previewContent = content(for: loaded, frame: NSRect(x: 0, y: 0, width: 600, height: 400))
            return
        }
        if sameEntry, entry.kind == .link, let linkPreview = outgoing as? LinkClipPreview,
           ClipPresentation.linkText(loaded.payload).flatMap(LinkClipPreview.pageURL) == linkPreview.url {
            if let address = linkPreview.addressTextView { PreviewTextMatches.apply(query, to: address) }
            loadWebPageIfNeeded(after: .milliseconds(120))
            return
        }
        if let responder = window?.firstResponder as? NSView, responder.isDescendant(of: outgoing) {
            window?.makeFirstResponder(nil)
        }
        let imageIndex = sameEntry ? selectedImagePage?.index ?? 0 : 0
        closeEmbeddedContent(outgoing)
        imageSize = nil
        singleImageView = nil
        let replacement = content(for: loaded, frame: NSRect(origin: .zero, size: outgoing.bounds.size), imageIndex: imageIndex)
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
            let share = actionButton("square.and.arrow.up", uiText("Share Clip…"), #selector(shareClip(_:)))
            share.toolTip = uiText("Share Clip…") + "  ⌥K"
            let actions = [
                actionButton("pin", uiText("Pin Preview"), #selector(pin)),
                actionButton("doc.on.doc", uiText("Copy Clip"), #selector(copyClip)),
                share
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
            let previous = reference.firstResponder as? NSView
            pop.show(relativeTo: anchor, of: root, preferredEdge: .minX)
            guard pop.isShown else { close(); return }
            if restoreFocus && !reference.isKeyWindow { reference.makeKey() }
            // AppKit can move focus to the search field when returning the
            // keyboard to a nonactivating panel. Keep the original result view.
            if restoreFocus, reference.isKeyWindow, let previous, previous.window === reference,
               previous is NSTableView || previous is NSCollectionView, reference.firstResponder !== previous {
                reference.makeFirstResponder(previous)
            }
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

    func popoverShouldDetach(_ popover: NSPopover) -> Bool { popover === self.popover && canUseContent }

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
        guard !isPinned, canUseContent else { return }
        let detachedFrame = surface?.window?.frame
        isPinned = true
        isCurrentSelection = nil
        contentActions.removeAll()
        isVimNavigationEnabled = nil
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
        panel.previewKey = { [weak self] event in
            guard let self else { return false }
            if self.previewContent is FileClipPreview, (self.panel?.firstResponder as? NSTextView)?.isEditable != true,
               handleGroupArrow(event) { return true }
            return handleImageEditKey(event) || handleMatchKey(event)
        }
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
        loadTask?.cancel()
        loadTask = nil
        loadingEntry = nil
        isCurrentSelection = nil
        cancelScheduledWebPageLoad()
        closeEmbeddedContent(previewContent)
        removePopover()
        previewContent = nil
        contentActions.removeAll()
        panel?.delegate = nil
        panel?.contentView = nil
        panel = nil
        let didClose = onClose
        onClose = nil
        onPin = nil
        isVimNavigationEnabled = nil
        onNavigate = nil
        onConfirmSelection = nil
        onCopyClip = nil
        onShareClip = nil
        onEditImage = nil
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
        (content as? PagedTextPreview)?.close()
        (content as? ImageGroupPreview)?.close()
        (content as? FileClipPreview)?.close()
        (content as? LinkClipPreview)?.close()
    }

    @objc private func copyClip() {
        if canUseContent { onCopyClip?(self) }
    }

    @objc private func shareClip(_ sender: NSButton) {
        if canUseContent, surface?.isSharing != true { onShareClip?(self, sender) }
    }

    func presentShare(_ share: PreviewShare, from anchor: NSView) {
        share.show(relativeTo: anchor) { [weak surface] picker in
            surface?.isSharing = picker != nil
        }
    }

    // Space keeps the results view focused. Clip navigation starts when the
    // request is made, before the first popover or its next page appears.
    func handleResultKey(_ event: NSEvent) -> Bool {
        guard event.type == .keyDown, !closed, !isPinned else { return false }
        if handleShareKey(event) || handleMatchKey(event) { return true }
        guard event.modifierFlags.intersection([.command, .option, .shift, .control]).isEmpty else { return false }
        switch Int(event.keyCode) {
        case kVK_UpArrow: return onNavigate?(-1) == true
        case kVK_DownArrow: return onNavigate?(1) == true
        case kVK_LeftArrow, kVK_RightArrow: return handleGroupArrow(event)
        default:
            guard let key = event.characters?.lowercased() else { return false }
            if key == "h" || key == "l", isVimNavigationEnabled?() == true, blocksStaleGroupKeys { return true }
            return handleVimKey(key)
        }
    }

    // During a selection change a horizontal key must not page the outgoing
    // group or fall through to a different collection in the picker.
    private var blocksStaleGroupKeys: Bool {
        (previewContent is ImageGroupPreview || previewContent is PagedTextPreview
            || (previewContent as? FileClipPreview)?.hasMultipleFiles == true
            || loadingEntry?.kind == .image || loadingEntry?.kind == .file
            || (loadingEntry?.kind.canEditText == true && (loadingEntry?.byteCount ?? 0) > TextPreviewPage.byteLimit))
            && !canUseContent
    }

    private func handleGroupArrow(_ event: NSEvent) -> Bool {
        guard event.type == .keyDown, event.keyCode == kVK_LeftArrow || event.keyCode == kVK_RightArrow,
              event.modifierFlags.intersection([.command, .option, .shift, .control]).isEmpty else { return false }
        if blocksStaleGroupKeys { return true }
        if let group = previewContent as? ImageGroupPreview { return group.handleArrow(event) }
        if let text = previewContent as? PagedTextPreview { return text.move(by: event.keyCode == kVK_LeftArrow ? -1 : 1) }
        return (previewContent as? FileClipPreview)?.moveSelection(by: event.keyCode == kVK_LeftArrow ? -1 : 1) == true
    }

    enum MatchCommand {
        case validate
        case move(backwards: Bool)
    }

    // Validation runs while AppKit tracks the Find menu. Never start a scan
    // or retain the outgoing text view just to decide whether to enable it.
    func handleResultFind(_ command: MatchCommand) -> Bool {
        guard !isPinned, popover?.isShown == true, popover?.isDetached == false,
              surface?.isSharing != true else { return false }
        return handleMatch(command)
    }

    private func handleMatchKey(_ event: NSEvent) -> Bool {
        let modifiers = event.modifierFlags.intersection([.command, .shift, .option, .control])
        guard event.type == .keyDown, modifiers == .command || modifiers == [.command, .shift],
              event.charactersIgnoringModifiers?.lowercased() == "g" else { return false }
        return handleMatch(.move(backwards: modifiers.contains(.shift)))
    }

    private func handleMatch(_ command: MatchCommand) -> Bool {
        guard canUseContent, let query, !query.isEmpty,
              let text = PreviewTextMatches.textView(in: previewContent), text.window != nil,
              !text.isHiddenOrHasHiddenAncestor, text.isSelectable else { return false }
        if let paged = previewContent as? PagedTextPreview {
            // A page with no local hit can still lead to a match in another section.
            guard case .move(let backwards) = command else { return true }
            return paged.moveMatch(backwards: backwards)
        }
        guard case .move(let backwards) = command else { return PreviewTextMatches.activeRange(in: text) != nil }
        return PreviewTextMatches.move(in: text, backwards: backwards)
    }

    // Use the unmodified letter because Option-K can be a dead key.
    private func handleShareKey(_ event: NSEvent) -> Bool {
        guard event.type == .keyDown, popover?.isShown == true,
              event.modifierFlags.intersection([.command, .option, .shift, .control]) == .option,
              event.charactersIgnoringModifiers?.lowercased() == "k",
              let button = contentActions.first(where: { $0.action == #selector(shareClip(_:)) }) else { return false }
        if !event.isARepeat, button.isEnabled { shareClip(button) }
        return true
    }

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
        if handleImageEditKey(event) { return true }
        if previewContent is ImageGroupPreview || previewContent is FileClipPreview, handleGroupArrow(event) { return true }
        if modifiers == .command, event.characters?.lowercased() == "c", !canUseContent { return true }
        var view = firstResponder as? NSView
        while let candidate = view {
            if candidate is PDFView || candidate is QLPreviewView || candidate is WKWebView { return false }
            if candidate is NSControl && event.keyCode != 53 { return false }
            view = candidate.superview
        }
        if (firstResponder as? NSTextView)?.isEditable != true,
           handleShareKey(event) || handleGroupArrow(event) || handleMatchKey(event) { return true }
        if event.keyCode == 36 || event.keyCode == 76 {
            return event.isARepeat || !canUseContent || onConfirmSelection?(modifiers) == true
        }
        guard modifiers.isEmpty else { return false }
        switch event.keyCode {
        case 49, 53:
            close()
            reference?.makeKey()
            return true
        case 125, 126: return onNavigate?(event.keyCode == 125 ? 1 : -1) == true
        default:
            guard (firstResponder as? NSTextView)?.isEditable != true, let key = event.characters else { return false }
            return handleVimKey(key)
        }
    }

    func handleVimKey(_ character: String) -> Bool {
        guard !closed, !isPinned, isVimNavigationEnabled?() == true else { return false }
        let key = character.lowercased()
        switch key {
        case "j", "k": return onNavigate?(key == "j" ? 1 : -1) == true
        case "h", "l":
            guard canUseContent else { return false }
            if let group = previewContent as? ImageGroupPreview { return group.handleVimKey(key) }
            if let text = previewContent as? PagedTextPreview { return text.move(by: key == "h" ? -1 : 1) }
            return (previewContent as? FileClipPreview)?.moveSelection(by: key == "h" ? -1 : 1) == true
        default: return false
        }
    }

    private func actionButton(_ symbol: String, _ label: String, _ action: Selector) -> NSButton {
        let button = NSButton(image: NSImage(systemSymbolName: symbol, accessibilityDescription: label)!,
                              target: self, action: action)
        button.isBordered = false
        button.toolTip = label
        button.setAccessibilityLabel(label)
        contentActions.append(button)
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

    private func handleImageEditKey(_ event: NSEvent) -> Bool {
        guard let onEditImage, entry.kind == .image, event.type == .keyDown,
              event.modifierFlags.intersection([.command, .shift, .option, .control]) == .command,
              event.charactersIgnoringModifiers?.lowercased() == "e" else { return false }
        if !event.isARepeat, canUseContent, (previewContent as? ImageGroupPreview)?.canEditCurrentImage != false {
            onEditImage(self)
        }
        return true
    }

    private func configureImageEdit(for group: ImageGroupPreview) {
        guard onEditImage != nil else { group.onEditImage = nil; return }
        group.onEditImage = { [weak self, weak group] in
            guard let self, let group, previewContent === group, canUseContent, group.canEditCurrentImage else { return }
            onEditImage?(self)
        }
    }

    private func content(for loaded: ClipPreviewLoader.Content, frame: NSRect, imageIndex: Int = 0) -> NSView {
        if let page = loaded.textPage, let store = loaded.pageStore {
            return PagedTextPreview(frame: frame, entry: entry, page: page, store: store, query: loaded.query)
        }
        if let group = loaded.imageGroup {
            let view = ImageGroupPreview(frame: frame, group: group, initialIndex: imageIndex)
            configureImageEdit(for: view)
            return view
        }
        if let text = loaded.combinedText { return textView(text, monospaced: false) }
        let payload = loaded.payload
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
            if let image = loaded.image {
                let imageView = NSImageView(frame: frame.insetBy(dx: 12, dy: 12))
                imageView.imageScaling = .scaleProportionallyUpOrDown
                imageView.preferredImageDynamicRange = .high
                imageSize = image.size
                imageView.image = image
                imageView.setAccessibilityLabel(entry.title)
                singleImageView = imageView
                let container = NSView(frame: frame)
                imageView.autoresizingMask = [.width, .height]
                container.addSubview(imageView)
                return container
            }
        case .file:
            if let files = loaded.files { return FileClipPreview(frame: frame, files: files) }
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
                    PreviewTextMatches.apply(query, to: editor)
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
        let previewLimit = ClipPreviewLoader.Content.textPreviewLimit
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
        PreviewTextMatches.apply(query, to: text)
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
    var previewKey: ((NSEvent) -> Bool)?
    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { true }

    // Plain arrows can bypass key equivalents and go straight to the
    // focused Quick Look view. Dispatch them once before that handoff.
    override func sendEvent(_ event: NSEvent) {
        if event.type == .keyDown, contentView is FileClipPreview,
           event.keyCode == kVK_LeftArrow || event.keyCode == kVK_RightArrow,
           previewKey?(event) == true { return }
        super.sendEvent(event)
    }

    override func keyDown(with event: NSEvent) {
        if let group = contentView as? ImageGroupPreview, group.handleArrow(event) { return }
        super.keyDown(with: event)
    }

    override func performKeyEquivalent(with event: NSEvent) -> Bool {
        if isKeyWindow || event.windowNumber == windowNumber {
            if previewKey?(event) == true { return true }
            if let text = contentView as? PagedTextPreview, event.type == .keyDown,
               event.keyCode == kVK_LeftArrow || event.keyCode == kVK_RightArrow,
               event.modifierFlags.intersection([.command, .shift, .option, .control]).isEmpty {
                return text.move(by: event.keyCode == kVK_LeftArrow ? -1 : 1)
            }
        }
        if event.type == .keyDown, isKeyWindow || event.windowNumber == windowNumber,
           event.characters?.lowercased() == "w",
           event.modifierFlags.intersection([.command, .shift, .option, .control]) == .command {
            performClose(nil)
            return true
        }
        return super.performKeyEquivalent(with: event)
    }

}
