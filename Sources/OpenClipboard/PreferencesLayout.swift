import AppKit

/// The toolbar stays in place as the selected pane changes height.
enum PreferencesPage: String, CaseIterable {
    case general, shortcuts, exclusions, advanced, labs, about

    var title: String {
        switch self {
        case .general: return settingsText("General")
        case .shortcuts: return settingsText("Shortcuts")
        case .exclusions: return settingsText("Exclusion Rules")
        case .advanced: return settingsText("Advanced")
        case .labs: return settingsText("Labs")
        case .about: return settingsText("About")
        }
    }

    var symbol: String {
        switch self {
        case .general: return "gearshape"
        case .shortcuts: return "command.circle"
        case .exclusions: return "hand.raised.slash"
        case .advanced: return "slider.horizontal.3"
        case .labs: return "flask"
        case .about: return "info.circle"
        }
    }

    var height: CGFloat {
        switch self {
        case .general: return 310
        case .shortcuts: return 490
        case .exclusions: return 390
        case .advanced: return 456
        case .labs: return 324
        case .about: return 320
        }
    }
}

@MainActor
enum PreferencesLayout {
    private final class Document: NSView {
        override var isFlipped: Bool { true }
    }

    static func line(_ views: NSView..., spacing: CGFloat = 10) -> NSStackView {
        let line = NSStackView(views: views)
        line.alignment = .centerY
        line.spacing = spacing
        return line
    }

    static func column(_ views: [NSView], spacing: CGFloat = 4) -> NSStackView {
        let column = NSStackView(views: views)
        column.orientation = .vertical
        column.alignment = .leading
        column.spacing = spacing
        return column
    }

    /// Align labels to a common edge, keeping native controls at their fitting sizes.
    static func form(_ rows: [(String, NSView)], gaps: Set<Int> = [], spacing: CGFloat = 9) -> NSGridView {
        let grid = NSGridView()
        grid.rowSpacing = spacing
        grid.columnSpacing = 12
        for (index, pair) in rows.enumerated() {
            let (title, control) = pair
            let label = NSTextField(labelWithString: title)
            label.textColor = .secondaryLabelColor
            label.alignment = .right
            let row = grid.addRow(with: [label, control])
            row.yPlacement = .center
            if gaps.contains(index) { row.topPadding = 8 }
        }
        grid.column(at: 0).xPlacement = .trailing
        grid.column(at: 1).xPlacement = .leading
        return grid
    }

    /// Short pages sit in the middle. Longer translations, status messages and
    /// smaller displays can still scroll to every control.
    static func scroll(_ body: NSView, inset: CGFloat = 16) -> NSScrollView {
        let scroll = NSScrollView()
        scroll.drawsBackground = false
        scroll.hasVerticalScroller = true
        scroll.autohidesScrollers = true
        let document = Document()
        document.translatesAutoresizingMaskIntoConstraints = false
        scroll.documentView = document
        body.translatesAutoresizingMaskIntoConstraints = false
        document.addSubview(body)
        let clip = scroll.contentView
        let fit = document.heightAnchor.constraint(equalTo: clip.heightAnchor)
        fit.priority = .defaultLow
        NSLayoutConstraint.activate([
            document.leadingAnchor.constraint(equalTo: clip.leadingAnchor),
            document.topAnchor.constraint(equalTo: clip.topAnchor),
            document.widthAnchor.constraint(equalTo: clip.widthAnchor),
            document.heightAnchor.constraint(greaterThanOrEqualTo: clip.heightAnchor),
            fit,
            body.centerXAnchor.constraint(equalTo: document.centerXAnchor),
            body.centerYAnchor.constraint(equalTo: document.centerYAnchor),
            body.leadingAnchor.constraint(greaterThanOrEqualTo: document.leadingAnchor, constant: inset),
            body.topAnchor.constraint(greaterThanOrEqualTo: document.topAnchor, constant: inset)
        ])
        return scroll
    }

    static func section(_ body: NSView, note: NSTextField) -> NSView {
        let box = NSBox()
        box.titlePosition = .noTitle
        box.contentViewMargins = .zero
        if let content = box.contentView {
            body.translatesAutoresizingMaskIntoConstraints = false
            content.addSubview(body)
            NSLayoutConstraint.activate([
                body.leadingAnchor.constraint(equalTo: content.leadingAnchor),
                body.trailingAnchor.constraint(equalTo: content.trailingAnchor),
                body.topAnchor.constraint(equalTo: content.topAnchor),
                body.bottomAnchor.constraint(equalTo: content.bottomAnchor)
            ])
        }
        note.preferredMaxLayoutWidth = 708
        note.setContentCompressionResistancePriority(.required, for: .vertical)
        let container = column([note, box], spacing: 10)
        container.edgeInsets = NSEdgeInsets(top: 16, left: 20, bottom: 20, right: 20)
        box.widthAnchor.constraint(equalTo: container.widthAnchor, constant: -40).isActive = true
        return container
    }
}

@MainActor
final class ExclusionPreferencesView: NSView, NSTabViewDelegate {
    enum Page: Int { case apps, content, other }
    private let tabs = NSTabView()
    private let preferences: AppPreferences
    private var apps: ExcludedApplicationsView?
    private var rules: ContentRulesViewController?
    var onTestClipboard: (() -> ClipboardExclusionTestReport)? {
        didSet { rules?.onTestClipboard = onTestClipboard }
    }

    init(preferences: AppPreferences, other: NSView) {
        self.preferences = preferences
        super.init(frame: .zero)
        tabs.translatesAutoresizingMaskIntoConstraints = false
        addSubview(tabs)
        for (page, title) in [(Page.apps, "By App"), (.content, "By Content"), (.other, "Other Rules")] {
            let item = NSTabViewItem(identifier: page.rawValue)
            item.label = settingsText(title)
            item.view = page == .other ? other : NSView()
            tabs.addTabViewItem(item)
        }
        tabs.delegate = self
        NSLayoutConstraint.activate([
            tabs.topAnchor.constraint(equalTo: topAnchor, constant: 12),
            tabs.bottomAnchor.constraint(equalTo: bottomAnchor, constant: -14),
            tabs.leadingAnchor.constraint(equalTo: leadingAnchor, constant: 18),
            tabs.trailingAnchor.constraint(equalTo: trailingAnchor, constant: -18)
        ])
    }

    required init?(coder: NSCoder) { nil }

    var page: Page {
        get {
            guard let item = tabs.selectedTabViewItem else { return .apps }
            return Page(rawValue: tabs.indexOfTabViewItem(item)) ?? .apps
        }
        set { if page != newValue { tabs.selectTabViewItem(at: newValue.rawValue) } }
    }

    private var isPresented: Bool { window?.isVisible == true && !isHiddenOrHasHiddenAncestor }

    func refresh() {
        guard let item = tabs.selectedTabViewItem else { return }
        switch page {
        case .apps:
            if apps == nil {
                let view = ExcludedApplicationsView(preferences: preferences)
                apps = view
                item.view = view
            }
            apps?.refresh()
        case .content:
            if rules == nil {
                let controller = ContentRulesViewController(preferences: preferences)
                controller.onTestClipboard = onTestClipboard
                rules = controller
                item.view = controller.view
            }
            rules?.refreshRules()
        case .other:
            break
        }
    }

    func refreshIfVisible() {
        if isPresented { refresh() }
    }

    func refreshStatistics(for ids: Set<UUID>) {
        if isPresented && page == .content { rules?.refreshStatistics(for: ids) }
    }

    func tabView(_ tabView: NSTabView, didSelect tabViewItem: NSTabViewItem?) { refresh() }
}
