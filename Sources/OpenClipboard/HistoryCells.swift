import AppKit
import ClipboardCore

typealias HistoryExcerptRequest = @MainActor (ClipSummary) async -> NSAttributedString?
typealias HistoryThumbnailRequest = @MainActor (Int64) async -> NSImage?

// Serialize the SQLite reads and ImageIO decodes so scrolling through an image
// collection needs at most one full payload at a time.
actor HistoryThumbnailDecoder {
    func decode(_ id: Int64, in store: HistoryStore) -> NSImage? {
        autoreleasepool {
            guard !Task.isCancelled else { return nil }
            // The preview opens at page zero. Prefer PNG only among alternate
            // representations of that page, never over an earlier sibling.
            if let payload = try? store.payload(for: id, maximumEncodedBytes: ClipPresentation.inlineImageLimit) {
                guard !Task.isCancelled, let first = payload.items.first else { return nil }
                return ClipPresentation.thumbnail(.init(items: [first]))
            }
            guard !Task.isCancelled, let first = try? store.imageParts(for: id)?.first,
                  let part = ClipPresentation.imagePart(first), !Task.isCancelled else { return nil }
            if part.type == "public.tiff", let card = try? TIFFCardThumbnail(part).image(maxPixelSize: 220) {
                return card
            }
            return ClipPresentation.thumbnail(part, maxPixelSize: 220)
        }
    }
}

final class SectionCell: NSTableCellView {
    private let icon = NSImageView()
    private let label = NSTextField(labelWithString: "")

    init() {
        super.init(frame: .zero)
        label.font = .systemFont(ofSize: 12, weight: .medium)
        label.lineBreakMode = .byTruncatingTail
        icon.contentTintColor = .secondaryLabelColor
        icon.imageScaling = .scaleProportionallyDown
        icon.symbolConfiguration = NSImage.SymbolConfiguration(pointSize: 12, weight: .medium)
        for view in [icon, label] {
            addSubview(view)
            view.translatesAutoresizingMaskIntoConstraints = false
        }
        NSLayoutConstraint.activate([
            icon.leadingAnchor.constraint(equalTo: leadingAnchor),
            icon.centerYAnchor.constraint(equalTo: centerYAnchor),
            icon.widthAnchor.constraint(equalToConstant: 18),
            label.leadingAnchor.constraint(equalTo: icon.trailingAnchor, constant: 6),
            label.trailingAnchor.constraint(equalTo: trailingAnchor, constant: -4),
            label.centerYAnchor.constraint(equalTo: centerYAnchor),
        ])
        textField = label
        imageView = icon
    }

    required init?(coder: NSCoder) { nil }

    func update(title: String, symbol: String) {
        icon.image = NSImage(systemSymbolName: symbol, accessibilityDescription: nil)
        label.stringValue = title
        toolTip = title
        setAccessibilityLabel(title)
    }
}

private final class CandidateShortcutLabel: NSTextField {
    private var hint: String?

    init() {
        super.init(frame: .zero)
        isEditable = false
        isSelectable = false
        isBordered = false
        drawsBackground = false
        font = .systemFont(ofSize: NSFont.systemFontSize)
        textColor = .labelColor
        setContentHuggingPriority(.required, for: .horizontal)
        setContentCompressionResistancePriority(.required, for: .horizontal)
        isHidden = true
    }

    required init?(coder: NSCoder) { nil }

    func setHint(_ value: String?, animated: Bool) {
        if value == hint, animated { return }
        let showing = value != nil
        let moves = animated && window?.isVisible == true && (hint == nil) != (value == nil)
        hint = value
        setAccessibilityLabel(value.map { uiText("Quick paste %@", $0) })
        layer?.removeAnimation(forKey: "candidate")
        if let value {
            stringValue = value
            isHidden = false
        }
        superview?.needsLayout = true
        guard moves else {
            isHidden = !showing
            return
        }
        wantsLayer = true
        let slide = CABasicAnimation(keyPath: "transform.translation.x")
        slide.fromValue = showing ? 40 : 0
        slide.toValue = showing ? 0 : 40
        slide.duration = 0.15
        slide.timingFunction = CAMediaTimingFunction(name: .easeIn)
        CATransaction.begin()
        if !showing {
            CATransaction.setCompletionBlock { [weak self] in
                MainActor.assumeIsolated {
                    guard let self, self.hint == nil else { return }
                    self.isHidden = true
                    self.superview?.needsLayout = true
                }
            }
        }
        layer?.add(slide, forKey: "candidate")
        CATransaction.commit()
    }
}

@MainActor
enum HistoryCardLayout {
    static let listCardHeight: CGFloat = 80
    static let spacing: CGFloat = 10
    static let rowInset = spacing / 2
    static let margin: CGFloat = 15

    // Start numbering below the top strip of the results area. A clipped
    // previous row should not take the first shortcut from the next one.
    static func shortcutArea(in viewport: NSRect, grid: Bool) -> NSRect {
        // The list's clip view begins half a row gap below the header.
        // Grid insets are already inside its clip view.
        let top = listCardHeight * 2 / 3 - (grid ? 0 : rowInset)
        return NSRect(x: viewport.minX, y: viewport.minY + top,
                      width: viewport.width, height: max(0, viewport.height - top))
    }

    // Count any space already taken by a non-overlay scroller towards the
    // margin. The clip view also tells us which edge the system placed it on.
    static func insets(in scroll: NSScrollView?) -> NSEdgeInsets {
        let bounds = scroll?.bounds ?? .zero
        let clip = scroll?.contentView.frame ?? bounds
        let left = max(0, clip.minX - bounds.minX)
        let right = max(0, bounds.maxX - clip.maxX)
        return NSEdgeInsets(top: spacing, left: max(0, margin - left),
                            bottom: spacing, right: max(0, margin - right))
    }

    static func rowCard(in row: NSRect, scroll: NSScrollView?) -> NSRect {
        let edges = insets(in: scroll)
        return NSRect(x: row.minX + edges.left, y: row.minY + rowInset,
                      width: max(0, row.width - edges.left - edges.right), height: max(0, row.height - 2 * rowInset))
    }
}

final class HistoryDetailRowView: NSTableRowView {
    override var interiorBackgroundStyle: NSView.BackgroundStyle { .normal }

    // The content layer owns the inset outline in all three layouts.
    override var isSelected: Bool {
        didSet {
            guard numberOfColumns > 0 else { return }
            (view(atColumn: 0) as? HistoryCell)?.showsSelection = isSelected
        }
    }

    override func drawSelection(in dirtyRect: NSRect) {}
}

// Launch Services and Icon Services can be slow on the first request. Serialize
// their work off the main thread and retain only small, rasterized icons.
actor HistorySourceIcons {
    static let shared = HistorySourceIcons()

    private final class Result {
        let image: CGImage?
        init(_ image: CGImage?) { self.image = image }
    }

    private let cache = NSCache<NSString, Result>()

    private init() { cache.countLimit = 32 }

    func icon(for identifier: String) -> CGImage? {
        guard !Task.isCancelled else { return nil }
        let key = identifier as NSString
        if let cached = cache.object(forKey: key) { return cached.image }
        let image = autoreleasepool { rasterize(identifier) }
        cache.setObject(Result(image), forKey: key)
        return image
    }

    private func rasterize(_ identifier: String) -> CGImage? {
        let workspace = NSWorkspace.shared
        guard let url = workspace.urlForApplication(withBundleIdentifier: identifier),
              url.isFileURL, (try? url.resourceValues(forKeys: [.volumeIsLocalKey]).volumeIsLocal) == true,
              let context = CGContext(data: nil, width: 64, height: 64, bitsPerComponent: 8, bytesPerRow: 0,
                                      space: CGColorSpaceCreateDeviceRGB(),
                                      bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return nil }
        var rect = NSRect(x: 0, y: 0, width: 64, height: 64)
        let image = workspace.icon(forFile: url.path)
        guard let representation = image.cgImage(forProposedRect: &rect, context: nil, hints: nil) else { return nil }
        context.interpolationQuality = .high
        context.draw(representation, in: CGRect(x: 0, y: 0, width: 64, height: 64))
        return context.makeImage()
    }
}

// A table row and a grid item share the content, selection, and reuse behavior.
private final class ClipCardView: NSView {
    private let title = NSTextField(labelWithString: "")
    private let body = NSTextField(wrappingLabelWithString: "")
    private let time = NSTextField(labelWithString: "")
    private var timestamp: (date: Date, toolTipPrefix: String)?
    private let pin = NSImageView()
    private let shortcut = CandidateShortcutLabel()
    private var icon: NSImageView?
    private var artwork: NSImageView?
    private var iconTask: Task<Void, Never>?
    private var thumbnailTask: Task<Void, Never>?
    private var excerptTask: Task<Void, Never>?
    private var contextTask: Task<Void, Never>?
    private var search: HistoryCardSearch?
    private var fullHeading: HistoryCardSearch.Alternative?
    private var fullBody: HistoryCardSearch.Alternative?
    private var headingMatch: HistoryCardSearch.Match?
    private var bodyMatch: HistoryCardSearch.Match?
    private var excerpt: NSAttributedString?
    private var adaptsRichTextInDarkMode = true
    private var excerptBackground: NSColor?
    private var filePath: String?
    private var filePathWidth: CGFloat?
    private var shortcutBottomInset: CGFloat = 0
    private var style = HistoryPanelStyle.rich
    private var swatch: ClipboardHexColor?
    private var editorFrame = NSRect.zero
    var onMenu: ((Bool) -> NSMenu?)?
    var showsSelection = false {
        didSet { if oldValue != showsSelection { updateColors() } }
    }

    override var isFlipped: Bool { true }

    init() {
        super.init(frame: .zero)
        wantsLayer = true
        // At 1× a continuous CALayer border grows a third pixel on both
        // sides of each corner. Keep the 2 pt selection stroke uniform.
        layer?.cornerCurve = .circular
        layer?.cornerRadius = 15
        layer?.masksToBounds = true
        title.font = .boldSystemFont(ofSize: NSFont.systemFontSize)
        title.lineBreakMode = .byTruncatingTail
        body.isSelectable = false
        body.lineBreakMode = .byWordWrapping
        body.cell?.truncatesLastVisibleLine = true
        time.font = .systemFont(ofSize: NSFont.smallSystemFontSize)
        time.alignment = .right
        time.lineBreakMode = .byTruncatingTail
        pin.image = NSImage(systemSymbolName: "pin.fill", accessibilityDescription: uiText("Pinned"))
        for child in [title, body, time, pin, shortcut] { addSubview(child) }
    }

    required init?(coder: NSCoder) { nil }

    override func menu(for event: NSEvent) -> NSMenu? {
        if let onMenu { return onMenu(event.modifierFlags.contains(.option)) }
        return super.menu(for: event)
    }

    override func viewDidChangeEffectiveAppearance() {
        super.viewDidChangeEffectiveAppearance()
        refreshCardAppearance()
    }

    private func refreshCardAppearance() {
        var contrast = swatch.map(Self.readableColor)
        excerptBackground = nil
        headingMatch = nil
        bodyMatch = nil
        if let excerpt {
            let appearance = effectiveAppearance
            appearance.performAsCurrentDrawingAppearance {
                let dark = adaptsRichTextInDarkMode && appearance.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua
                let presentation = RichTextCardAppearance(excerpt, adaptForDarkMode: dark)
                bodyMatch = search?.match(presentation.text)
                body.attributedStringValue = bodyMatch?.compact ?? presentation.text
                excerptBackground = presentation.background
                contrast = presentation.foreground
            }
            needsLayout = true
        } else if let search {
            let font = NSFont.systemFont(ofSize: NSFont.systemFontSize)
            let ink = contrast ?? .labelColor
            bodyMatch = fullBody.flatMap { search.match($0, font: font, ink: ink) }
            body.attributedStringValue = bodyMatch?.compact ?? search.label(body.stringValue, font: font, ink: ink)
        } else {
            body.textColor = contrast ?? .labelColor
        }
        if let search, !title.isHidden {
            let font = NSFont.boldSystemFont(ofSize: NSFont.systemFontSize)
            let ink = contrast ?? .labelColor
            headingMatch = fullHeading.flatMap { search.match($0, font: font, ink: ink) }
            title.attributedStringValue = headingMatch?.compact ?? search.label(title.stringValue, font: font, ink: ink)
        } else {
            title.textColor = contrast ?? .labelColor
        }
        time.textColor = contrast?.withAlphaComponent(0.85) ?? .tertiaryLabelColor
        pin.contentTintColor = contrast ?? .secondaryLabelColor
        shortcut.textColor = contrast ?? .labelColor
        if icon?.image?.isTemplate == true { icon?.contentTintColor = contrast ?? .controlAccentColor }
        updateColors()
    }

    private func updateColors() {
        effectiveAppearance.performAsCurrentDrawingAppearance {
            let dark = effectiveAppearance.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua
            let background = swatch.map(Self.opaqueSwatch) ?? excerptBackground
                ?? (dark ? NSColor.black : .white).withAlphaComponent(0.35)
            layer?.backgroundColor = background.cgColor
            layer?.borderColor = (showsSelection ? NSColor.controlAccentColor : .separatorColor).cgColor
            layer?.borderWidth = showsSelection ? 2 : (NSWorkspace.shared.accessibilityDisplayShouldIncreaseContrast ? 1 : 0)
        }
    }

    // Render translucent color samples on white so the text contrast is predictable.
    private static func opaqueSwatch(_ value: ClipboardHexColor) -> NSColor {
        func channel(_ raw: UInt8) -> CGFloat {
            1 - (1 - CGFloat(raw) / 255) * CGFloat(value.alpha) / 255
        }
        return NSColor(srgbRed: channel(value.red), green: channel(value.green), blue: channel(value.blue), alpha: 1)
    }

    private static func readableColor(on swatch: ClipboardHexColor) -> NSColor {
        let color = opaqueSwatch(swatch)
        func linear(_ value: CGFloat) -> CGFloat {
            value <= 0.04045 ? value / 12.92 : pow((value + 0.055) / 1.055, 2.4)
        }
        let luminance = 0.2126 * linear(color.redComponent) + 0.7152 * linear(color.greenComponent)
            + 0.0722 * linear(color.blueComponent)
        return luminance > 0.179 ? .black : .white
    }

    override func prepareForReuse() {
        super.prepareForReuse()
        alphaValue = 1
        iconTask?.cancel()
        iconTask = nil
        thumbnailTask?.cancel()
        thumbnailTask = nil
        icon?.image = nil
        artwork?.image = nil
        excerptTask?.cancel()
        excerptTask = nil
        contextTask?.cancel()
        contextTask = nil
        search = nil
        fullHeading = nil
        fullBody = nil
        headingMatch = nil
        bodyMatch = nil
        excerpt = nil
        excerptBackground = nil
        timestamp = nil
        filePath = nil
        swatch = nil
        body.stringValue = ""
        setCandidateShortcut(nil, animated: false)
        updateColors()
    }

    func setCandidateShortcut(_ hint: String?, animated: Bool, bottomInset: CGFloat = 0) {
        let inset = hint == nil ? 0 : bottomInset
        let canSlide = shortcutBottomInset == 0 && inset == 0
        if shortcutBottomInset != inset {
            shortcutBottomInset = inset
            needsLayout = true
        }
        shortcut.setHint(hint, animated: animated && canSlide)
    }

    deinit {
        thumbnailTask?.cancel()
        iconTask?.cancel()
        excerptTask?.cancel()
        contextTask?.cancel()
    }

    func refreshTimestamp(now: Date) {
        guard let timestamp else { return }
        let date = timestamp.date
        let label = Calendar.current.isDate(date, inSameDayAs: now)
            ? date.formatted(date: .omitted, time: .shortened)
            : date.formatted(date: .numeric, time: .omitted)
        if time.stringValue != label {
            time.stringValue = label
            needsLayout = true
        }
        // A time zone change can affect the tooltip even when the numeric date is unchanged.
        let details = timestamp.toolTipPrefix + date.formatted(date: .abbreviated, time: .shortened)
        if toolTip != details { toolTip = details }
    }

    func update(_ entry: ClipSummary, style: HistoryPanelStyle, thumbnail: NSImage?, loadThumbnail: HistoryThumbnailRequest?,
                excerpt: NSAttributedString?, loadExcerpt: HistoryExcerptRequest? = nil,
                search: HistoryCardSearch? = nil,
                adaptsRichTextInDarkMode: Bool) {
        self.style = style
        self.search = search
        contextTask?.cancel()
        contextTask = nil
        let caption = entry.title.isEmpty ? entry.kind.label : entry.title
        let source = [entry.kind.label, entry.sourceApp].compactMap { $0 }.joined(separator: " · ")
        let text = entry.text?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        let hasTitle = entry.hasCustomTitle || (entry.kind == .link && !text.isEmpty && caption != text)
        let colorSample = ColorClipPresentation.swatch(for: entry)
        swatch = style == .compact ? nil : colorSample
        title.stringValue = hasTitle ? (search?.snippet(caption, heading: true) ?? caption) : ""
        fullHeading = search != nil && hasTitle ? .init(caption, compact: title.stringValue) : nil
        title.isHidden = !hasTitle
        pin.isHidden = !entry.isPinned
        let preview: String
        let hasPaths = entry.kind == .file && text.hasPrefix("/")
        let singleFile = hasPaths && !text.contains("\n/")
        let truncated = (entry.text?.utf8.count ?? 0) >= 4_096
        let matchedFile = hasPaths ? search?.matchingFile(in: text) : nil
        if let colorSample {
            preview = colorSample.hexString
        } else if let search, let matchedFile {
            preview = search.fileCaption(matchedFile, in: text, truncated: truncated)
        } else if hasPaths && entry.hasCustomTitle {
            preview = Self.fileSummary(text, mayBeTruncated: truncated)
        } else if !text.isEmpty, entry.kind != .file || entry.hasCustomTitle || (style == .rich && singleFile) {
            preview = search?.snippet(text) ?? String(text.prefix(512))
        } else {
            preview = hasTitle ? entry.kind.label : caption
        }
        filePath = singleFile && style == .rich && matchedFile == nil ? text : nil
        if matchedFile != nil {
            fullBody = .init(singleFile && style == .rich ? text : nil, compact: preview, file: true)
        } else {
            fullBody = search != nil && !text.isEmpty && entry.kind != .file && colorSample == nil
                ? .init(text, compact: preview) : nil
        }
        filePathWidth = nil
        excerptTask?.cancel()
        excerptTask = nil
        self.adaptsRichTextInDarkMode = adaptsRichTextInDarkMode
        self.excerpt = style == .compact || swatch != nil ? nil : excerpt
        // A styled preview only covers the start of the original text.
        // Don't replace a matching plain excerpt with unrelated opening lines.
        let matchingPlain = search?.matches(preview) == true
        if matchingPlain, let rich = self.excerpt, search?.matches(rich.string) == false {
            self.excerpt = nil
        }
        if self.excerpt == nil {
            body.stringValue = preview
            body.font = .systemFont(ofSize: NSFont.systemFontSize)
            if style != .compact, swatch == nil, excerpt == nil, let loadExcerpt {
                excerptTask = Task(priority: .utility) { [weak self] in
                    guard !Task.isCancelled, let value = await loadExcerpt(entry),
                          !Task.isCancelled, value.length > 0, let self,
                          !matchingPlain || search?.matches(value.string) == true else { return }
                    self.excerpt = value
                    self.refreshCardAppearance()
                }
            }
        }
        if let search, let load = search.load, let term = search.missingTerm(in: entry, heading: hasTitle ? caption : "") {
            contextTask = Task(priority: .utility) { [weak self] in
                guard !Task.isCancelled, let fragment = await load(entry, term),
                      !Task.isCancelled, let self else { return }
                self.excerptTask?.cancel()
                self.excerpt = nil
                self.fullBody = nil
                if hasPaths {
                    self.body.stringValue = search.fileCaption(fragment, in: text, truncated: truncated)
                    self.fullBody = .init(nil, compact: self.body.stringValue, file: true)
                    self.setAccessibilityLabel(caption + "\n" + fragment)
                    self.timestamp?.toolTipPrefix = fragment + "\n" + source + " · "
                    self.refreshTimestamp(now: .now)
                } else {
                    self.body.stringValue = search.snippet(fragment)
                    self.fullBody = .init(fragment, compact: self.body.stringValue)
                }
                self.refreshCardAppearance()
                self.needsLayout = true
            }
        }
        thumbnailTask?.cancel()
        thumbnailTask = nil
        setThumbnail(thumbnail)
        if entry.kind == .image, thumbnail == nil, let loadThumbnail {
            thumbnailTask = Task(priority: .utility) { [weak self, id = entry.id] in
                guard !Task.isCancelled, let image = await loadThumbnail(id), !Task.isCancelled else { return }
                self?.setThumbnail(image)
            }
        }
        configureSourceIcon(entry)
        if let matchedFile { setAccessibilityLabel(caption + "\n" + matchedFile) }
        else { setAccessibilityLabel(hasPaths && entry.hasCustomTitle ? caption + "\n" + (filePath ?? preview) : filePath ?? caption) }
        let hoverPath = matchedFile ?? (singleFile ? text : nil)
        timestamp = (entry.createdAt, (hoverPath.map { $0 + "\n" } ?? "") + source + " · ")
        refreshTimestamp(now: .now)
        refreshCardAppearance()
        needsLayout = true
    }

    // Renaming replaces the stored file caption. Rebuild it from the bounded
    // excerpt without opening the pasteboard payload or touching the files.
    private static func fileSummary(_ text: String, mayBeTruncated: Bool) -> String {
        // File names can contain newlines. Each new absolute path starts with /.
        let paths = text.components(separatedBy: "\n/")
        guard let first = paths.first else { return uiText("Files") }
        let name = (String(first) as NSString).lastPathComponent
        guard paths.count > 1 else { return name }
        let count = mayBeTruncated ? uiText("%lld+ items", Int64(paths.count)) : uiText("%lld items", Int64(paths.count))
        return count + " · " + name
    }

    private func setThumbnail(_ thumbnail: NSImage?) {
        body.isHidden = thumbnail != nil
        if artwork == nil, thumbnail != nil {
            let view = NSImageView()
            view.imageScaling = .scaleProportionallyUpOrDown
            addSubview(view)
            artwork = view
        }
        artwork?.image = thumbnail
        artwork?.isHidden = thumbnail == nil
        needsLayout = true
    }

    private func configureSourceIcon(_ entry: ClipSummary) {
        iconTask?.cancel()
        iconTask = nil
        guard style == .rich else {
            icon?.isHidden = true
            icon?.image = nil
            return
        }
        if icon == nil {
            let view = NSImageView()
            view.imageScaling = .scaleProportionallyUpOrDown
            view.symbolConfiguration = .init(pointSize: 17, weight: .regular)
            addSubview(view)
            icon = view
        }
        icon?.toolTip = entry.sourceApp
        icon?.image = NSImage(systemSymbolName: entry.kind.symbol, accessibilityDescription: entry.kind.label)
        guard let id = entry.sourceBundleID, !id.isEmpty else { return }
        iconTask = Task { [weak self] in
            guard let image = await HistorySourceIcons.shared.icon(for: id), !Task.isCancelled else { return }
            self?.icon?.contentTintColor = nil
            self?.icon?.image = NSImage(cgImage: image, size: NSSize(width: 32, height: 32))
        }
    }

    // Keep the end of a long path readable within the two lines. Never
    // measure an entire untrusted path, nor split a composed character.
    private func fileLabel(_ path: String, width: CGFloat) -> String {
        let attributes: [NSAttributedString.Key: Any] = [.font: body.font ?? NSFont.systemFont(ofSize: 13)]
        func fits(_ string: String) -> Bool {
            (string as NSString).size(withAttributes: attributes).width <= width - 5
        }
        if path.utf16.count <= 512, fits(path) { return path }
        func shortened(_ string: String, keepStart: Bool) -> String {
            if string.utf16.count <= 512, fits(string) { return string }
            var low = 0
            var high = string.prefix(512).count
            func candidate(_ length: Int) -> String {
                let head = keepStart ? length / 2 : 0
                return String(string.prefix(head)) + "…" + string.suffix(length - head)
            }
            while low < high {
                let mid = (low + high + 1) / 2
                if fits(candidate(mid)) { low = mid } else { high = mid - 1 }
            }
            return candidate(low)
        }
        let file = path as NSString
        let name = shortened(file.lastPathComponent, keepStart: true)
        return name + "\n" + shortened(file.deletingLastPathComponent, keepStart: false)
    }

    override func layout() {
        super.layout()
        let grid = style == .grid
        // Grow the margins and the icon together. Moving the entire title
        // past the icon at one breakpoint used to cost 76 pt on a 1 pt resize.
        let expansion = grid ? 1 : min(1, max(0, (bounds.width - 247) / 83))
        let narrow = expansion < 1
        let inset = 12 + (8 * expansion).rounded()
        let iconSize = 22 + 2 * (5 * expansion).rounded()
        let showIcon = style == .rich && bounds.width >= 140
        icon?.isHidden = !showIcon
        if showIcon {
            icon?.frame = NSRect(x: inset, y: floor(bounds.midY) - iconSize / 2, width: iconSize, height: iconSize)
        }
        // Round the combined horizontal cost once so each extra point
        // buys at least as much space for text, including on 1× displays.
        let margins = showIcon ? 54 + (33 * expansion).rounded() : 24 + (16 * expansion).rounded()
        let left: CGFloat = grid ? 15 : margins - inset
        let right = bounds.maxX - inset
        let width = max(0, right - left)
        let headingLeft = showIcon ? 12 + (55 * expansion).rounded() : left
        let headingY: CGFloat = 8 + (2 * expansion).rounded()
        // NSTextField's intrinsic width excludes the cell's horizontal padding.
        let timeWidth = min(max(0, right - headingLeft), ceil(time.cell?.cellSize.width ?? time.fittingSize.width))
        time.frame = NSRect(x: right - timeWidth, y: headingY, width: timeWidth, height: 15)

        // Follow the visible bottom of a partially clipped row while scrolling.
        let badgeY = max(26, bounds.maxY - shortcutBottomInset - (grid ? 25 : 21))
        shortcut.frame = NSRect(x: bounds.maxX - 40, y: badgeY, width: 38, height: 17)
        let pinRight = shortcut.isHidden ? right : shortcut.frame.minX - 5
        pin.frame = NSRect(x: pinRight - 13, y: badgeY + 1, width: 13, height: 14)

        // Only the heading shares a line with the timestamp. Keep body text
        // below it full width even for a long local date or an active shortcut.
        let headingMargins: CGFloat = grid ? 55 : 30 + ((showIcon ? 77 : 30) * expansion).rounded()
        let headingWidth = bounds.width - headingMargins - timeWidth
        let stacked = (grid || narrow) && headingWidth < 44 && !title.isHidden
        let titleY: CGFloat = stacked ? (grid ? 28 : 24) : headingY
        let footer = !pin.isHidden || !shortcut.isHidden
        let badgeLeft = (pin.isHidden ? shortcut.frame.minX : pin.frame.minX) - 4
        let besideBadge = max(0, min(width, badgeLeft - left))
        let titleWidth = footer && badgeY < titleY + 17 ? besideBadge : width
        title.frame = NSRect(x: stacked ? left : headingLeft, y: titleY,
                             width: stacked ? titleWidth : max(0, headingWidth), height: 17)
        if let headingMatch {
            let value = headingMatch.fitting(width: title.frame.width, height: 17, lines: 1)
            if title.stringValue != value.string { title.attributedStringValue = value }
        }
        editorFrame = title.frame
        if title.isHidden || headingWidth < 44 {
            editorFrame = NSRect(x: left, y: grid ? 28 : floor(bounds.midY) - 9, width: width, height: 18)
        }

        if let artwork, !artwork.isHidden {
            let top = title.isHidden ? 20 : title.frame.maxY + 2
            // When the date uses a whole line, center in the remaining
            // space rather than shrinking against the title's lower edge.
            let bottom = narrow && stacked && !pin.isHidden ? bounds.maxY - 22 : bounds.maxY - inset
            let centerY = narrow && stacked ? (top + bottom) / 2 : bounds.midY + (title.isHidden ? 0 : 3)
            let halfWidth = max(0, bounds.midX - max(20, left))
            let halfHeight = max(0, min(centerY - top, bottom - centerY))
            let size = artwork.image?.size ?? .zero
            var scale = min(halfWidth * 2 / max(1, size.width), halfHeight * 2 / max(1, size.height))
            // Avoid shrinking every preview just because a corner contains a date or a badge.
            func frame() -> NSRect {
                NSRect(x: bounds.midX - size.width * scale / 2, y: centerY - size.height * scale / 2,
                       width: size.width * scale, height: size.height * scale)
            }
            // A shortcut can move above the card's center as its row scrolls
            // out of view. Shrinking around that center can leave zero space.
            // As the remaining height approaches 24 pt, move the right edge
            // in over 16 pt of scrolling. Only then let the image share the
            // badge line, so the two placements meet without a jump.
            if !shortcut.isHidden {
                if !grid, frame().maxX <= min(badgeLeft, time.frame.minX) {
                    // Most list thumbnails fit between the source and both
                    // labels. Only adjust them when the viewport cuts into them.
                    let bottom = bounds.maxY - shortcutBottomInset - 1
                    scale = min(scale, max(0, bottom - top) / max(1, size.height))
                    let centered = frame()
                    artwork.frame = centered.offsetBy(dx: 0, dy: min(0, bottom - centered.maxY))
                    return
                }
                let y = max(top, time.frame.maxY + 1)
                let above = badgeY - 1 - y
                let visible = bounds.maxY - shortcutBottomInset - 1 - y
                let progress = min(1, max(0, (above - 24) / 16))
                let rightEdge = badgeLeft + (right - badgeLeft) * progress
                let height = max(0, min(visible, max(24, above)))
                scale = min(scale, max(0, rightEdge - left) / max(1, size.width), height / max(1, size.height))
                var result = frame()
                result.origin.x = max(left, min(result.minX, rightEdge - result.width))
                result.origin.y = max(y, min(result.minY, y + height - result.height))
                artwork.frame = result
                return
            }
            for label in [time, pin, shortcut] where !label.isHidden && frame().intersects(label.frame) {
                let distance = label === time ? centerY - label.frame.maxY : label.frame.minY - centerY
                let side = label.frame.minX - bounds.midX
                let beside = max(0, side - 1) * 2 / max(1, size.width)
                scale = min(scale, max(beside, max(0, distance - 1) * 2 / max(1, size.height)))
            }
            artwork.frame = frame()
            return
        }

        let lines = grid ? min(20, max(2, Int((bounds.height / 25).rounded()))) : 2
        if body.maximumNumberOfLines != lines { body.maximumNumberOfLines = lines }
        let top: CGFloat = title.isHidden ? 25 : title.frame.maxY + (grid ? 10 : narrow ? 2 : 5)
        let reserveBottom = grid && footer && badgeY - top >= 18
        let bottom = reserveBottom ? badgeY - 1 : bounds.maxY - 8
        let available = max(0, bottom - top)
        func measuredFrame(width: CGFloat) -> NSRect {
            let area = NSRect(x: 0, y: 0, width: width, height: available)
            let height = min(available, ceil(body.cell?.cellSize(forBounds: area).height ?? available))
            let centered = max(top, min(bottom - height, floor(bounds.midY - height / 2)))
            return NSRect(x: left, y: grid || !title.isHidden ? top : centered, width: width, height: height)
        }
        var textWidth = width
        if let bodyMatch {
            let value = bodyMatch.fitting(width: footer && !reserveBottom ? besideBadge : width,
                                          height: available, lines: lines)
            if body.stringValue != value.string { body.attributedStringValue = value }
        }
        if let filePath {
            if footer && badgeY < top + 34 { textWidth = besideBadge }
            if filePathWidth != textWidth {
                filePathWidth = textWidth
                let label = fileLabel(filePath, width: textWidth)
                if let search {
                    body.attributedStringValue = search.label(label, font: .systemFont(ofSize: NSFont.systemFontSize), ink: .labelColor)
                } else { body.stringValue = label }
            }
        }
        var frame = measuredFrame(width: textWidth)
        if footer && frame.maxY > shortcut.frame.minY {
            frame = measuredFrame(width: besideBadge)
        }
        body.frame = frame
    }

    func dragComponents(in host: NSView) -> [NSDraggingImageComponent] {
        host.layoutSubtreeIfNeeded()
        guard !bounds.isEmpty else { return [] }
        var frame = convert(bounds, to: host)
        // Both AppKit drag providers use bottom-left coordinates.
        if host.isFlipped { frame.origin.y = host.bounds.height - frame.maxY }
        let heading = title.isHidden ? nil : NSAttributedString(string: title.stringValue, attributes: [
            .font: title.font ?? NSFont.boldSystemFont(ofSize: NSFont.systemFontSize),
            .foregroundColor: title.textColor ?? NSColor.labelColor
        ])
        let text = excerpt != nil ? NSAttributedString(attributedString: body.attributedStringValue)
            : NSAttributedString(string: body.stringValue, attributes: [
                .font: body.font ?? NSFont.systemFont(ofSize: NSFont.systemFontSize),
                .foregroundColor: body.textColor ?? NSColor.labelColor
            ])
        let preview = HistoryDragPreview(
            appearance: effectiveAppearance, background: swatch.map(Self.opaqueSwatch) ?? excerptBackground,
            heading: heading, body: text, icon: icon?.isHidden == false ? icon?.image : nil,
            iconColor: icon?.contentTintColor ?? .controlAccentColor,
            thumbnail: artwork?.isHidden == false ? artwork?.image : nil
        )
        return [preview.component(frame: frame)]
    }

    func titleEditorFrame(in ancestor: NSView) -> NSRect {
        layoutSubtreeIfNeeded()
        let rect = convert(editorFrame, to: ancestor)
        return NSRect(x: rect.minX - 2, y: rect.midY - 10, width: rect.width + 4, height: 21)
    }
}

final class HistoryCell: NSTableCellView {
    private let card = ClipCardView()
    override var draggingImageComponents: [NSDraggingImageComponent] { card.dragComponents(in: self) }
    func setLifted(_ lifted: Bool) { card.alphaValue = lifted ? 0 : 1 }
    fileprivate var showsSelection: Bool {
        get { card.showsSelection }
        set { card.showsSelection = newValue }
    }

    override var isFlipped: Bool { true }

    init() {
        super.init(frame: .zero)
        addSubview(card)
    }

    required init?(coder: NSCoder) { nil }

    override func viewDidMoveToSuperview() {
        super.viewDidMoveToSuperview()
        card.showsSelection = (superview as? NSTableRowView)?.isSelected == true
    }

    override func layout() {
        super.layout()
        let rect = HistoryCardLayout.rowCard(in: bounds, scroll: enclosingScrollView)
        card.frame = rect.isEmpty ? .zero : rect
    }

    override func prepareForReuse() {
        super.prepareForReuse()
        card.prepareForReuse()
    }

    func refreshTimestamp(now: Date) {
        card.refreshTimestamp(now: now)
        if toolTip != card.toolTip { toolTip = card.toolTip }
    }

    func setCandidateShortcut(_ hint: String?, animated: Bool = false, bottomInset: CGFloat = 0) {
        card.setCandidateShortcut(hint, animated: animated, bottomInset: bottomInset)
    }

    func update(_ entry: ClipSummary, rich: Bool, thumbnail: NSImage?, loadThumbnail: HistoryThumbnailRequest? = nil,
                excerpt: NSAttributedString? = nil, loadExcerpt: HistoryExcerptRequest? = nil,
                search: HistoryCardSearch? = nil,
                adaptsRichTextInDarkMode: Bool = true) {
        card.update(entry, style: rich ? .rich : .compact, thumbnail: thumbnail, loadThumbnail: loadThumbnail, excerpt: excerpt,
                    loadExcerpt: loadExcerpt, search: search, adaptsRichTextInDarkMode: adaptsRichTextInDarkMode)
        setAccessibilityLabel(card.accessibilityLabel())
        toolTip = card.toolTip
    }

    func titleEditorFrame(in ancestor: NSView) -> NSRect {
        layoutSubtreeIfNeeded()
        return card.titleEditorFrame(in: ancestor)
    }
}

final class HistoryCard: NSCollectionViewItem {
    static let identifier = NSUserInterfaceItemIdentifier("ClipboardCard")
    private let card = ClipCardView()
    override var draggingImageComponents: [NSDraggingImageComponent] { card.dragComponents(in: view) }
    func setLifted(_ lifted: Bool) { card.alphaValue = lifted ? 0 : 1 }

    var onMenu: ((Bool) -> NSMenu?)? {
        get { card.onMenu }
        set { card.onMenu = newValue }
    }

    override var isSelected: Bool {
        didSet { card.showsSelection = isSelected }
    }

    override func loadView() {
        view = card
        card.showsSelection = isSelected
    }

    override func prepareForReuse() {
        super.prepareForReuse()
        card.prepareForReuse()
        card.onMenu = nil
    }

    func refreshTimestamp(now: Date) {
        card.refreshTimestamp(now: now)
    }

    func setCandidateShortcut(_ hint: String?, animated: Bool = false, bottomInset: CGFloat = 0) {
        card.setCandidateShortcut(hint, animated: animated, bottomInset: bottomInset)
    }

    func update(_ entry: ClipSummary, image: NSImage?, loadThumbnail: HistoryThumbnailRequest? = nil,
                excerpt: NSAttributedString? = nil, loadExcerpt: HistoryExcerptRequest? = nil,
                search: HistoryCardSearch? = nil,
                adaptsRichTextInDarkMode: Bool = true) {
        card.update(entry, style: .grid, thumbnail: image, loadThumbnail: loadThumbnail, excerpt: excerpt,
                    loadExcerpt: loadExcerpt, search: search, adaptsRichTextInDarkMode: adaptsRichTextInDarkMode)
    }

    func titleEditorFrame(in ancestor: NSView) -> NSRect {
        card.titleEditorFrame(in: ancestor)
    }
}
