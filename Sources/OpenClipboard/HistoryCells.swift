import AppKit
import ClipboardCore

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

private final class ClipBodyLabel: NSTextField {
    private var original: NSAttributedString?
    private var adaptsToDarkMode = true

    func update(text: String, color: NSColor, excerpt: NSAttributedString?, adaptsToDarkMode: Bool) {
        original = excerpt
        self.adaptsToDarkMode = adaptsToDarkMode
        if excerpt == nil {
            stringValue = text
            font = .systemFont(ofSize: NSFont.systemFontSize)
            textColor = color
        } else {
            updateAppearance()
        }
    }

    override func viewDidChangeEffectiveAppearance() {
        super.viewDidChangeEffectiveAppearance()
        updateAppearance()
    }

    private func updateAppearance() {
        guard let original else { return }
        let appearance = effectiveAppearance
        appearance.performAsCurrentDrawingAppearance {
            if adaptsToDarkMode, appearance.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua {
                attributedStringValue = RichTextDarkAppearance.adapt(original)
            } else {
                attributedStringValue = original
            }
        }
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

final class HistoryDetailRowView: NSTableRowView {
    static let horizontalInset: CGFloat = 15
    static let verticalInset: CGFloat = 5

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
private actor HistorySourceIcons {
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
    private let body = ClipBodyLabel(wrappingLabelWithString: "")
    private let time = NSTextField(labelWithString: "")
    private let pin = NSImageView()
    private let shortcut = CandidateShortcutLabel()
    private var icon: NSImageView?
    private var artwork: NSImageView?
    private var iconTask: Task<Void, Never>?
    private var style = HistoryPanelStyle.rich
    private var swatch: ClipboardHexColor?
    private var editorFrame = NSRect.zero
    var onMenu: (() -> NSMenu?)?
    var showsSelection = false {
        didSet { if oldValue != showsSelection { updateColors() } }
    }

    override var isFlipped: Bool { true }

    init() {
        super.init(frame: .zero)
        wantsLayer = true
        layer?.cornerCurve = .continuous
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
        if let onMenu { return onMenu() }
        return super.menu(for: event)
    }

    override func viewDidChangeEffectiveAppearance() {
        super.viewDidChangeEffectiveAppearance()
        updateColors()
    }

    private func updateColors() {
        effectiveAppearance.performAsCurrentDrawingAppearance {
            let dark = effectiveAppearance.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua
            let background = swatch.map(Self.opaqueSwatch) ?? (dark ? NSColor.black : .white).withAlphaComponent(0.35)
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
        iconTask?.cancel()
        iconTask = nil
        icon?.image = nil
        artwork?.image = nil
        body.update(text: "", color: .labelColor, excerpt: nil, adaptsToDarkMode: false)
        shortcut.setHint(nil, animated: false)
    }

    func setCandidateShortcut(_ hint: String?, animated: Bool) {
        shortcut.setHint(hint, animated: animated)
    }

    func update(_ entry: ClipSummary, style: HistoryPanelStyle, thumbnail: NSImage?,
                excerpt: NSAttributedString?, adaptsRichTextInDarkMode: Bool) {
        self.style = style
        let caption = entry.title.isEmpty ? entry.kind.label : entry.title
        let text = entry.text?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        let hasTitle = entry.hasCustomTitle || (entry.kind == .link && !text.isEmpty && caption != text)
        let colorSample = ColorClipPresentation.swatch(for: entry)
        swatch = style == .compact ? nil : colorSample
        let contrast = swatch.map(Self.readableColor)
        title.stringValue = hasTitle ? caption : ""
        title.textColor = contrast ?? .labelColor
        title.isHidden = !hasTitle
        time.stringValue = Calendar.current.isDateInToday(entry.createdAt)
            ? entry.createdAt.formatted(date: .omitted, time: .shortened)
            : entry.createdAt.formatted(date: .numeric, time: .omitted)
        time.textColor = contrast?.withAlphaComponent(0.85) ?? .tertiaryLabelColor
        pin.isHidden = !entry.isPinned
        pin.contentTintColor = contrast ?? .secondaryLabelColor
        shortcut.textColor = contrast ?? .labelColor
        let preview: String
        if let colorSample {
            preview = colorSample.hexString
        } else if !text.isEmpty, entry.kind != .file || entry.hasCustomTitle {
            preview = String(text.prefix(512))
        } else {
            preview = hasTitle ? entry.kind.label : caption
        }
        body.update(text: preview, color: contrast ?? .labelColor, excerpt: excerpt, adaptsToDarkMode: adaptsRichTextInDarkMode)
        body.isHidden = thumbnail != nil
        if artwork == nil, thumbnail != nil {
            let view = NSImageView()
            view.imageScaling = .scaleProportionallyUpOrDown
            addSubview(view)
            artwork = view
        }
        artwork?.image = thumbnail
        artwork?.isHidden = thumbnail == nil
        configureSourceIcon(entry, contrast: contrast)
        setAccessibilityLabel(caption)
        let date = entry.createdAt.formatted(date: .abbreviated, time: .shortened)
        toolTip = [entry.kind.label, entry.sourceApp, date].compactMap { $0 }.joined(separator: " · ")
        updateColors()
        needsLayout = true
    }

    private func configureSourceIcon(_ entry: ClipSummary, contrast: NSColor?) {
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
        icon?.contentTintColor = contrast ?? .controlAccentColor
        guard let id = entry.sourceBundleID, !id.isEmpty else { return }
        iconTask = Task { [weak self] in
            guard let image = await HistorySourceIcons.shared.icon(for: id), !Task.isCancelled else { return }
            self?.icon?.contentTintColor = nil
            self?.icon?.image = NSImage(cgImage: image, size: NSSize(width: 32, height: 32))
        }
    }

    override func layout() {
        super.layout()
        let grid = style == .grid
        let showIcon = style == .rich && bounds.width >= 210
        icon?.isHidden = !showIcon
        if showIcon { icon?.frame = NSRect(x: 20, y: floor(bounds.midY) - 16, width: 32, height: 32) }
        let left: CGFloat = showIcon ? 20 + 32 + 15 : (grid ? 15 : 20)
        let right = bounds.maxX - 20
        let width = max(0, right - left)
        // NSTextField's intrinsic width excludes the cell's horizontal padding.
        let timeWidth = min(width, ceil(time.cell?.cellSize.width ?? time.fittingSize.width))
        time.frame = NSRect(x: right - timeWidth, y: 10, width: timeWidth, height: 15)

        shortcut.frame = NSRect(x: bounds.maxX - 40, y: bounds.maxY - 25, width: 38, height: 17)
        let pinRight = shortcut.isHidden ? right : shortcut.frame.minX - 5
        pin.frame = NSRect(x: pinRight - 13, y: bounds.maxY - 24, width: 13, height: 14)

        // Only the heading shares a line with the timestamp. Keep body text
        // below it full width even for a long local date or an active shortcut.
        let headingWidth = time.frame.minX - 20 - left
        let stacked = grid && headingWidth < 44 && !title.isHidden
        let titleY: CGFloat = stacked ? 28 : 10
        title.frame = NSRect(x: left, y: titleY, width: stacked ? width : max(0, headingWidth), height: 17)
        editorFrame = title.frame
        if title.isHidden || headingWidth < 44 {
            editorFrame = NSRect(x: left, y: grid ? 28 : floor(bounds.midY) - 9, width: width, height: 18)
        }

        let footer = !pin.isHidden || !shortcut.isHidden
        if let artwork, !artwork.isHidden {
            let top = title.isHidden ? 20 : title.frame.maxY + 5
            let inset = max(left, bounds.maxX - time.frame.minX + 4)
            let centered = bounds.width - 2 * inset >= 40
            let imageTop = centered ? top : max(top, 26)
            let imageBottom = bounds.maxY - (footer && !centered ? 26 : 20)
            artwork.frame = NSRect(x: centered ? inset : left, y: imageTop,
                                   width: centered ? bounds.width - 2 * inset : width,
                                   height: max(0, imageBottom - imageTop))
            return
        }

        let lines = grid ? min(20, max(2, Int((bounds.height / 25).rounded()))) : 2
        if body.maximumNumberOfLines != lines { body.maximumNumberOfLines = lines }
        let top: CGFloat = title.isHidden ? 25 : title.frame.maxY + (grid ? 10 : 5)
        let bottom = bounds.maxY - (grid && footer ? 26 : 8)
        let available = max(0, bottom - top)
        func measuredFrame(width: CGFloat) -> NSRect {
            let area = NSRect(x: 0, y: 0, width: width, height: available)
            let height = min(available, ceil(body.cell?.cellSize(forBounds: area).height ?? available))
            let centered = max(top, min(bottom - height, floor(bounds.midY - height / 2)))
            return NSRect(x: left, y: grid || !title.isHidden ? top : centered, width: width, height: height)
        }
        var frame = measuredFrame(width: width)
        if footer && frame.maxY > shortcut.frame.minY {
            let end = (pin.isHidden ? shortcut.frame.minX : pin.frame.minX) - 4
            frame = measuredFrame(width: max(0, end - left))
        }
        body.frame = frame
    }

    func titleEditorFrame(in ancestor: NSView) -> NSRect {
        layoutSubtreeIfNeeded()
        let rect = convert(editorFrame, to: ancestor)
        return NSRect(x: rect.minX - 2, y: rect.midY - 10, width: rect.width + 4, height: 21)
    }
}

final class HistoryCell: NSTableCellView {
    private let card = ClipCardView()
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
        let rect = bounds.insetBy(dx: HistoryDetailRowView.horizontalInset, dy: HistoryDetailRowView.verticalInset)
        card.frame = rect.isEmpty ? .zero : rect
    }

    override func prepareForReuse() {
        super.prepareForReuse()
        card.prepareForReuse()
    }

    func setCandidateShortcut(_ hint: String?, animated: Bool = false) {
        card.setCandidateShortcut(hint, animated: animated)
    }

    func update(_ entry: ClipSummary, rich: Bool, thumbnail: NSImage?, excerpt: NSAttributedString? = nil,
                adaptsRichTextInDarkMode: Bool = true) {
        card.update(entry, style: rich ? .rich : .compact, thumbnail: thumbnail, excerpt: excerpt,
                    adaptsRichTextInDarkMode: adaptsRichTextInDarkMode)
        setAccessibilityLabel(entry.title.isEmpty ? entry.kind.label : entry.title)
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

    var onMenu: (() -> NSMenu?)? {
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

    func setCandidateShortcut(_ hint: String?, animated: Bool = false) {
        card.setCandidateShortcut(hint, animated: animated)
    }

    func update(_ entry: ClipSummary, image: NSImage?, excerpt: NSAttributedString? = nil,
                adaptsRichTextInDarkMode: Bool = true) {
        card.update(entry, style: .grid, thumbnail: image, excerpt: excerpt,
                    adaptsRichTextInDarkMode: adaptsRichTextInDarkMode)
    }

    func titleEditorFrame(in ancestor: NSView) -> NSRect {
        card.titleEditorFrame(in: ancestor)
    }
}
