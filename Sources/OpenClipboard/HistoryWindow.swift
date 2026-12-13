import AppKit
import Carbon
import ClipboardCore

private final class HistoryGridLayout: NSCollectionViewFlowLayout {
    // The system can switch scroller styles without resizing the outer window.
    override func shouldInvalidateLayout(forBoundsChange newBounds: NSRect) -> Bool {
        newBounds.width != collectionView?.bounds.width || super.shouldInvalidateLayout(forBoundsChange: newBounds)
    }

    override func invalidationContext(forBoundsChange newBounds: NSRect) -> NSCollectionViewLayoutInvalidationContext {
        let context = super.invalidationContext(forBoundsChange: newBounds)
        if newBounds.width != collectionView?.bounds.width {
            (context as? NSCollectionViewFlowLayoutInvalidationContext)?.invalidateFlowLayoutDelegateMetrics = true
        }
        return context
    }
}

enum HistoryFilter: Equatable, Sendable {
    case all, today, pinned, kind(ClipKind), list(Int64)

    static let extraFilters: [Self] = [.kind(.richText), .kind(.file), .kind(.color)]

    init?(preferenceKey: String) {
        switch preferenceKey {
        case "all": self = .all
        case "today": self = .today
        case "pinned": self = .pinned
        default:
            if preferenceKey.hasPrefix("kind."), let kind = ClipKind(rawValue: String(preferenceKey.dropFirst(5))) {
                self = .kind(kind)
            } else if preferenceKey.hasPrefix("list."), let id = Int64(preferenceKey.dropFirst(5)), id > 0 {
                self = .list(id)
            } else {
                return nil
            }
        }
    }

    var preferenceKey: String {
        switch self {
        case .all: return "all"
        case .today: return "today"
        case .pinned: return "pinned"
        case .kind(let kind): return "kind.\(kind.rawValue)"
        case .list(let id): return "list.\(id)"
        }
    }
}

extension ClipKind {
    var canEditText: Bool { self == .text || self == .richText || self == .link || self == .color }

    var label: String {
        switch self {
        case .text: return uiText("Text")
        case .richText: return uiText("Rich Text")
        case .link: return uiText("Links")
        case .image: return uiText("Images")
        case .file: return uiText("Files")
        case .color: return uiText("Colors")
        case .other: return uiText("Other")
        }
    }

    var symbol: String {
        switch self {
        case .text: return "text.alignleft"
        case .richText: return "paragraph"
        case .link: return "link"
        case .image: return "photo"
        case .file: return "doc"
        case .color: return "paintpalette"
        case .other: return "square.on.square"
        }
    }
}

enum ClipAction {
    case paste, pasteUsingTextFormat(TextPasteFormat), quickPastePlainText, pastePath, pasteMarkdown
    case copy, copyUsingTextFormat(TextPasteFormat), copyPath, copyMarkdown
    case copyTextList(PlainTextListStyle), pasteTextList(PlainTextListStyle)
    case preview, pinnedPreview, newText, importTextFile(HistoryFilter), edit, editImage, rename, pin, delete, undoDelete, saveFile, copyLink, shareLink
    case exportOriginalData, addExclusions, share, clearMemberships
    case addToList(Int64), removeFromList(Int64), showInHistory, suggestExclusion(ClipboardExclusionRule.Suggestion), excludeSourceApp
    case open, revealInFinder
    case newList, newSmartList, editList(HistorySection), deleteList(HistorySection), sortListByTime(HistoryFilter)
    case restoreCollections, collectionDatabase(HistorySection?)
    case preferences, clipboardPermissions, clear, clearClipboard
    case export, exportPasteNow, importArchive, importPasteNow
}

struct HistorySection: Equatable {
    let filter: HistoryFilter
    let title: String
    let symbol: String

    var compactTitle: String?
    var tabTitle: String { compactTitle ?? title }
}

private final class HistoryPanel: NSPanel {
    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { true }
}

private final class ActionMenuItem: NSMenuItem {
    var clipAction: ClipAction?
}

struct HistoryPanelSnapshot: Equatable {
    let filter: HistoryFilter
    let query: String
    let selection: [Int64]?
    let firstVisibleID: Int64?
    let visibleOffset: CGFloat
    let scrollY: CGFloat
    let requiredRows: Int
    let loadedFromEnd: Bool
    let keepsUnloadedSelection: Bool
    let style: HistoryPanelStyle
    let focusesResults: Bool
}

@MainActor
final class HistoryWindow: NSWindowController, NSWindowDelegate, NSTableViewDataSource, NSTableViewDelegate,
    NSCollectionViewDataSource, NSCollectionViewDelegateFlowLayout, NSSearchFieldDelegate, NSSharingServicePickerDelegate,
    NSPopoverDelegate {
    enum Mode: Equatable { case panel, standalone }

    struct Query: Equatable, Sendable {
        let filter: HistoryFilter
        let text: String
    }

    private struct PendingDeletion {
        let query: Query
        let ids: [Int64]
        let previousFocus: NSResponder?
        let confirm: ([ClipSummary]) -> Void
    }

    private struct TitleEdit {
        let entry: ClipSummary
        let field: NSTextField
        let save: (String) -> Void
    }

    private struct KeyboardSelectionRange {
        let anchorID: Int64
        var leadID: Int64
        let originalIDs: Set<Int64>
    }

    private struct OpeningCapture {
        let resume: HistoryPanelSnapshot?
        let capturedWhileClosed: Int
        var changedQuery = false
        var requestsPreview = false
        var navigation: [HistoryResultNavigation] = []
        var paste: (action: ClipAction, index: Int?)?
    }

    var onFilter: ((HistoryFilter, String, Int, Int) -> [ClipSummary])?
    var onEndingPage: ((HistoryFilter, String, Int, Int) -> [ClipSummary])?
    var onResolveEntry: ((Int64) -> ClipSummary?)?
    var onSearch: ((HistoryFilter, String, HistorySearchCancellation, @escaping ([ClipSummary]) -> Void) -> Void)?
    var onMatchCount: ((HistoryFilter, String, HistorySearchCancellation, @escaping (Int?) -> Void) -> Void)?
    var onQueryAll: ((HistoryFilter, String) -> [ClipSummary])?
    var onAction: ((ClipAction, [ClipSummary]) -> Void)?
    var makeActionsMenu: ((NSMenu) -> NSMenu)?
    var onStatusBarChange: ((Bool) -> Void)?
    var hidesStatusBar = false {
        didSet { if hidesStatusBar != oldValue { updateFooter() } }
    }
    var onPreviewSelectionChange: ((ClipSummary?) -> Void)?
    var onDismiss: ((HistoryPanelSnapshot?) -> Void)?
    var onSwitchMode: (() -> Void)?
    var onModeChange: ((Mode) -> Void)?
    var onFilterChanged: ((HistoryFilter) -> Void)?
    var onDrag: ((ClipSummary) -> NSPasteboardWriting?)?
    var onDrop: ((NSPasteboard, HistoryFilter, Int) -> Bool)?
    var onAddEntriesToList: (([Int64], HistoryFilter) -> Bool)?
    var onSaveCollectionOrder: ((_ keys: [String], _ changedListIDs: [Int64]?) -> Bool)?
    var onShowExtraFilters: ((Bool) -> Void)?
    var onReorderEntries: ((HistoryFilter, [Int64]) -> Bool)?
    var pinnedSortMode: ClipListSortMode = .byTime
    var savedSize: ((String) -> NSSize?)?
    var onSaveSize: ((String, NSSize) -> Void)?
    var onSaveLocation: ((HistoryPanelLocation) -> Void)?
    var savedStandaloneFrame: (() -> NSRect?)?
    var onSaveStandaloneFrame: ((NSRect) -> Void)?
    var resolveStyle: ((HistoryFilter) -> HistoryPanelStyle)?
    var vimNavigation = false
    var panelShortcuts = Dictionary(uniqueKeysWithValues: PanelShortcutAction.allCases.compactMap { action in
        action.defaultShortcut.map { (action, $0) }
    }) {
        didSet { updateCollectionPicker() }
    }
    var candidatePasteModifier: CandidatePasteModifier = .command {
        didSet {
            guard oldValue != candidatePasteModifier else { return }
            updateCandidateModifiers(window?.isKeyWindow == true ? NSEvent.modifierFlags : [], force: true)
            updateFooter()
        }
    }
    var temporaryPlainTextModifier: TemporaryPlainTextModifier = .defaultValue {
        didSet {
            if oldValue != temporaryPlainTextModifier, window?.isKeyWindow == true {
                updateCandidateModifiers(NSEvent.modifierFlags)
            }
        }
    }
    var defaultTextPasteFormat: TextPasteFormat = .original
    var pastesSelection = true {
        didSet { if oldValue != pastesSelection { updateFooter() } }
    }
    var automaticPasteAvailable = true {
        didSet { if oldValue != automaticPasteAvailable { updateFooter() } }
    }
    var onThumbnail: ((ClipSummary) -> NSImage?)?
    var onRichTextExcerpt: ((ClipSummary) -> NSAttributedString?)?
    var onMemberships: (([Int64]) -> [Int64: Int])?
    var onTextListStyles: ((ClipSummary) -> [PlainTextListStyle])?
    var adaptsRichTextInDarkMode = true {
        didSet {
            if oldValue != adaptsRichTextInDarkMode { reloadVisiblePreviews() }
        }
    }
    var shortcutLabel: String? {
        didSet {
            if oldValue != shortcutLabel { updateFooter() }
        }
    }
    var invocationTarget: NSRunningApplication?
    var currentPasteTarget: (() -> NSRunningApplication?)?
    var pasteTarget: NSRunningApplication? {
        guard mode == .panel, pastesSelection,
              let target = isPinnedPanel ? currentPasteTarget?() : invocationTarget,
              !target.isTerminated, target.processIdentifier != ProcessInfo.processInfo.processIdentifier else { return nil }
        return target
    }
    var isPinnedPanel: Bool { mode == .panel && staysVisible }

    private let sidebar = NSTableView()
    private let timeline = NSTableView()
    private let grid = NSCollectionView()
    private let search = NSSearchField()
    private let empty = NSTextField(wrappingLabelWithString: "")
    private let footer = NSTextField(labelWithString: "")
    private let statusBar = NSView()
    private var statusBarBottom: NSLayoutConstraint?
    private static let statusBarHeight: CGFloat = 30
    private let undoButton = NSButton()
    private let clipboardPermissionButton = NSButton()
    private let cancelDeletionButton = NSButton()
    private let confirmDeletionButton = NSButton()
    private var pendingDeletion: PendingDeletion?
    private var consumedKey: UInt16?
    private var deletedCount = 0
    private var undoIncludesHiddenClips = false
    private var titleEdit: TitleEdit?
    private var titleEditNeedsRefresh = false
    private let collectionStrip = HistoryCollectionStrip(frame: .zero)
    private var totalMatches: Int?
    private var countRequest: HistorySearchCancellation?
    private var sidebarContainer: NSView?
    private var contentLeadingExpanded: NSLayoutConstraint?
    private var contentLeadingCollapsed: NSLayoutConstraint?
    private var showsFloatingSidebar = false
    private var toolbarTop: NSLayoutConstraint?
    var showsPinButton = false {
        didSet { if oldValue != showsPinButton { updateWindowPin() } }
    }
    private let styleButton = NSButton()
    private let modeButton = NSButton()
    private let collectionPickerButton = NSButton()
    private var collectionPopover: NSPopover?
    private var activeCollectionMenu: NSMenu?
    private var choosingCollection: Bool { activeCollectionMenu != nil || collectionPopover != nil }
    private let contentArea = NSView()
    private let listScroll = NSScrollView()
    private var listTopInset: NSLayoutConstraint?
    private var listBottomInset: NSLayoutConstraint?
    private let gridScroll = NSScrollView()
    private var lists: [ClipList] = []
    private var sidebarOrder: [String] = []
    private var collectionLayout = HistoryCollectionLayout()
    private(set) var sections: [HistorySection] = []
    private var entries: [ClipSummary] = []
    private var localEventMonitor: Any?
    private var scrollObservers: [NSObjectProtocol] = []
    private var searchTask: DispatchWorkItem?
    private var searchRequest: HistorySearchCancellation?
    private var searchGeneration = 0
    private var committedSearchText = ""
    private var renderedQuery: Query?
    private var candidateRows: [Int] = []
    private var showsCandidateShortcuts = false
    private var candidateUpdatePending = false
    private var transientLinkQuery: String?
    private var openingCapture: OpeningCapture?
    var isWaitingForOpeningCapture: Bool { openingCapture != nil }
    private(set) var keyboardFocusVersion: UInt64 = 0
    private var needsMore = false
    private var loadedFromEnd = false
    private var refreshing = false
    private var selectionRange: IndexSet = []
    private var selectionOrder: [Int] = []
    private var unloadedSelection: [Int64]?
    private var keyboardSelectionRange: KeyboardSelectionRange?
    private var changingSelection = false
    private var previewSelectionUpdatePending = false
    private var staysVisible = false
    private var standaloneFloats = false
    private var standaloneHidden = false
    private var switchingWindow = false
    private var applyingDisplayFrame = false
    private var sharingPicker: NSSharingServicePicker?
    private var monitoring = true
    private var showAccessHint = false
    private let pageSize = 80
    static let maximumBatchSelection = 10_000
    private var style: HistoryPanelStyle = .rich
    private(set) var filter = HistoryFilter.all
    private(set) var mode: Mode

    var isPresented: Bool {
        guard let window else { return false }
        return window.isVisible || window.isMiniaturized || (mode == .standalone && standaloneHidden)
    }

    var quickPasteQuery: Query? {
        guard isPresented, window?.attachedSheet == nil, titleEdit == nil, pendingDeletion == nil,
              !choosingCollection, sharingPicker == nil, !searchHasMarkedText else { return nil }
        return currentQuery
    }

    var hasDateDependentFilter: Bool {
        switch filter {
        case .today: return true
        case .list(let id):
            return lists.first { $0.id == id }?.rule?.conditions.contains {
                switch $0 {
                case .calendarPeriod, .pastDays, .date, .pasteNowCreationDate: return true
                default: return false
                }
            } == true
        default: return false
        }
    }

    init(mode: Mode = .panel) {
        self.mode = mode
        let window = Self.makeWindow(for: mode)
        super.init(window: window)
        window.delegate = self
        buildUI()
        updateModeControls()
        rebuildSections()
    }

    private static func makeWindow(for mode: Mode) -> NSWindow {
        let size = mode == .panel ? HistoryPanelPlacement.panelDefaultSize(visibleHeight: NSScreen.main?.visibleFrame.height)
            : HistoryPanelPlacement.standaloneDefaultSize
        let frame = NSRect(origin: .zero, size: size)
        let window: NSWindow
        switch mode {
        case .panel:
            window = HistoryPanel(contentRect: frame,
                                  styleMask: [.closable, .resizable, .nonactivatingPanel],
                                  backing: .buffered, defer: true)
            window.titleVisibility = .hidden
            window.isOpaque = false
            window.backgroundColor = .clear
            window.hasShadow = true
            window.isMovableByWindowBackground = true
            window.collectionBehavior = [.moveToActiveSpace, .fullScreenAuxiliary]
            window.level = .floating
        case .standalone:
            window = NSWindow(contentRect: frame, styleMask: [.titled, .closable, .miniaturizable, .resizable],
                              backing: .buffered, defer: true)
        }
        window.title = "Open Clipboard"
        window.isReleasedWhenClosed = false
        window.hidesOnDeactivate = false
        window.minSize = mode == .panel ? NSSize(width: 320, height: 240) : NSSize(width: 480, height: 350)
        return window
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) { fatalError("init(coder:) has not been implemented") }

    deinit {
        searchTask?.cancel()
        searchRequest?.cancel()
        countRequest?.cancel()
        for observer in scrollObservers { NotificationCenter.default.removeObserver(observer) }
        if let localEventMonitor { NSEvent.removeMonitor(localEventMonitor) }
    }

    func present(anchor: HistoryPanelAnchor, lists: [ClipList], startIn requestedFilter: HistoryFilter? = nil,
                 targetClipID: Int64? = nil, resume candidate: HistoryPanelSnapshot? = nil,
                 capturedWhileClosed: Int = 0, waitsForOpeningCapture: Bool = false) {
        guard let window else { return }
        let preservesMarkedSearch = targetClipID == nil && requestedFilter == nil && searchHasMarkedText
        openingCapture = nil
        setLists(lists)
        let resume = candidate.flatMap { state in sections.contains { $0.filter == state.filter } ? state : nil }
        if let id = targetClipID {
            changeFilter(.all, query: ClipLink.idQuery(for: id), isClipLink: true)
        } else if let resume, !preservesMarkedSearch {
            changeFilter(resume.filter, query: resume.query)
        } else if let requestedFilter {
            changeFilter(requestedFilter, query: "")
        }
        if waitsForOpeningCapture {
            openingCapture = OpeningCapture(resume: resume, capturedWhileClosed: capturedWhileClosed)
            cancelSearch()
            render([], for: currentQuery)
        } else if let resume, targetClipID == nil {
            let rows = resume.requiredRows + (resume.loadedFromEnd ? 0 : capturedWhileClosed)
            refresh(maximumVisible: min(Self.maximumBatchSelection, max(pageSize, rows)), fromEnd: resume.loadedFromEnd)
        } else if requestedFilter != nil || targetClipID != nil {
            refresh(maximumVisible: pageSize, fromEnd: false)
        } else {
            refresh()
        }
        if mode == .panel { placePanel(at: anchor, window: window) }
        else if !isPresented { placeStandalone(window) }
        reveal()
        if !preservesMarkedSearch {
            let firstResponder: NSResponder
            if targetClipID != nil || resume?.focusesResults == true { firstResponder = style == .grid ? grid : timeline }
            else { firstResponder = search }
            window.makeFirstResponder(firstResponder)
        }
        if !waitsForOpeningCapture, let resume, targetClipID == nil { restoreViewport(resume) }
    }

    func reveal() {
        guard let window else { return }
        if mode == .standalone {
            standaloneHidden = false
            if window.isMiniaturized { window.deminiaturize(nil) }
            NSApp.activate()
        }
        window.makeKeyAndOrderFront(nil)
        installKeyMonitor()
        scheduleCandidateShortcutsUpdate()
    }

    func hideStandaloneIfVisible() -> Bool {
        guard mode == .standalone, let window, window.isVisible, !window.isMiniaturized,
              window.attachedSheet == nil, sharingPicker == nil, !window.styleMask.contains(.fullScreen) else { return false }
        closeCollectionPicker()
        savePanelLocation()
        discardQueuedOpeningInput()
        standaloneHidden = true
        window.orderOut(nil)
        removeKeyMonitor()
        return true
    }

    func switchMode(to targetMode: Mode, anchor: HistoryPanelAnchor) -> Bool {
        guard let outgoing = window, outgoing.attachedSheet == nil, sharingPicker == nil,
              !outgoing.styleMask.contains(.fullScreen), let content = outgoing.contentView else { return false }
        guard mode != targetMode else {
            if !isPresented {
                if mode == .panel { placePanel(at: anchor, window: outgoing) }
                else { placeStandalone(outgoing) }
            }
            reveal()
            return true
        }

        closeCollectionPicker()
        discardQueuedOpeningInput()
        let viewport = openingCapture == nil ? snapshot(forModeSwitch: true) : nil
        let focus: NSView
        let editorRange: NSRange?
        if let editor = outgoing.firstResponder as? NSTextView, editor.isFieldEditor {
            if let field = titleEdit?.field, field.currentEditor() === editor { focus = field }
            else { focus = search }
            editorRange = editor.selectedRange()
        } else if let view = outgoing.firstResponder as? NSView, view.isDescendant(of: content) {
            focus = view
            editorRange = nil
        } else {
            focus = search
            editorRange = nil
        }

        savePanelLocation()
        switchingWindow = true
        defer {
            switchingWindow = false
            updateTitleEditorPosition()
        }
        outgoing.makeFirstResponder(nil)
        outgoing.delegate = nil
        outgoing.orderOut(nil)
        outgoing.contentView = nil
        outgoing.close()

        let incoming = Self.makeWindow(for: targetMode)
        onModeChange?(targetMode)
        mode = targetMode
        standaloneHidden = false
        window = incoming
        incoming.delegate = self
        incoming.contentView = content
        updateModeControls()
        if mode == .panel { placePanel(at: anchor, window: incoming) }
        else { placeStandalone(incoming) }
        reveal()

        if let viewport {
            restoreViewport(viewport)
        }
        if !incoming.makeFirstResponder(focus) { incoming.makeFirstResponder(search) }
        if let editorRange, let field = focus as? NSTextField, let editor = field.currentEditor() as? NSTextView {
            let length = editor.string.utf16.count
            let location = min(editorRange.location, length)
            editor.setSelectedRange(NSRange(location: location, length: min(editorRange.length, length - location)))
        }
        return true
    }

    func windowDidEndLiveResize(_ notification: Notification) {
        guard !applyingDisplayFrame, let window else { return }
        if mode == .standalone {
            savePanelLocation()
            return
        }
        guard let screen = window.screen,
              let key = HistoryPanelPlacement.displayKey(screen) else { return }
        onSaveSize?(key, window.frame.size)
    }

    func windowDidResize(_ notification: Notification) {
        guard !switchingWindow else { return }
        if style == .grid { grid.collectionViewLayout?.invalidateLayout() }
        scheduleCandidateShortcutsUpdate()
        schedulePreviewSelectionUpdate()
        guard titleEdit != nil else { return }
        window?.contentView?.layoutSubtreeIfNeeded()
        updateTitleEditorPosition()
    }

    func repositionAfterDisplayChange() {
        guard let window, window.isVisible, !window.styleMask.contains(.fullScreen),
              let screen = window.screen ?? NSScreen.main else { return }
        let bounds = screen.visibleFrame.insetBy(dx: 8, dy: 8)
        let size = HistoryPanelPlacement.fittedSize(in: bounds, desired: window.frame.size, minimum: window.minSize)
        guard size.width > 0, size.height > 0 else { return }
        setDisplayFrame(HistoryPanelPlacement.clampedFrame(origin: window.frame.origin, size: size, in: bounds))
    }

    private func placePanel(at anchor: HistoryPanelAnchor, window: NSWindow) {
        if case .last = anchor, window.isVisible { return }
        let screens = NSScreen.screens
        let pointer = NSEvent.mouseLocation
        let fallback = screens.first { $0.frame.contains(pointer) } ?? NSScreen.main
        let anchoredScreen: NSScreen?
        let missingAnchor: HistoryPanelAnchor
        switch anchor {
        case .centered:
            anchoredScreen = nil
            missingAnchor = .centered
        case .pointer(let point):
            anchoredScreen = screens.first { $0.frame.contains(point) }
            missingAnchor = .centered
        case .menuBar(let button):
            let menuBarHeight = NSStatusBar.system.thickness
            anchoredScreen = button.flatMap { frame in
                screens.first { HistoryPanelPlacement.containsMenuBarButton(frame, screen: $0.frame,
                                                                              menuBarHeight: menuBarHeight) }
            }
            missingAnchor = .menuBar(nil)
        case .last(let location):
            anchoredScreen = screens.first { HistoryPanelPlacement.displayKey($0) == location.displayKey }
            missingAnchor = .centered
        }
        guard let screen = anchoredScreen ?? fallback else { return }
        let bounds = screen.visibleFrame.insetBy(dx: 8, dy: 8)
        let size = HistoryPanelPlacement.displayKey(screen).flatMap { savedSize?($0) } ?? HistoryPanelPlacement.panelDefaultSize(visibleHeight: screen.visibleFrame.height)
        setDisplayFrame(HistoryPanelPlacement.frame(in: bounds, desired: size, minimum: window.minSize,
                                                  anchor: anchoredScreen == nil ? missingAnchor : anchor))
    }

    private func placeStandalone(_ window: NSWindow) {
        let saved = savedStandaloneFrame?().flatMap { frame in
            frame.origin.x.isFinite && frame.origin.y.isFinite && frame.width.isFinite && frame.height.isFinite
                && frame.width > 0 && frame.height > 0 ? frame : nil
        }
        let savedScreen = saved.flatMap { frame in NSScreen.screens.first { $0.visibleFrame.intersects(frame) } }
        let pointer = NSEvent.mouseLocation
        let fallback = NSScreen.screens.first { $0.frame.contains(pointer) } ?? NSScreen.main
        guard let screen = savedScreen ?? fallback else { return }
        let bounds = screen.visibleFrame.insetBy(dx: 8, dy: 8)
        let size = HistoryPanelPlacement.fittedSize(in: bounds, desired: saved?.size ?? window.frame.size,
                                                    minimum: window.minSize)
        if let saved, savedScreen != nil {
            setDisplayFrame(HistoryPanelPlacement.clampedFrame(origin: saved.origin, size: size, in: bounds))
        } else {
            setDisplayFrame(HistoryPanelPlacement.frame(in: bounds, desired: size, minimum: window.minSize, anchor: .centered))
        }
    }

    func savePanelLocation() {
        guard let window, isPresented else { return }
        if mode == .standalone {
            guard !window.styleMask.contains(.fullScreen) else { return }
            onSaveStandaloneFrame?(window.frame)
            return
        }
        guard let screen = window.screen,
              let key = HistoryPanelPlacement.displayKey(screen) else { return }
        let bounds = screen.visibleFrame.insetBy(dx: 8, dy: 8)
        onSaveLocation?(HistoryPanelPlacement.location(of: window.frame, in: bounds, displayKey: key))
    }

    private func setDisplayFrame(_ frame: NSRect) {
        guard let window, frame != window.frame else { return }
        applyingDisplayFrame = true
        window.setFrame(frame, display: window.isVisible)
        applyingDisplayFrame = false
    }

    func dismissAfterPaste() {
        if mode == .panel, !staysVisible { dismiss() }
    }

    func relinquishKeyboardForManualPaste() {
        guard mode == .panel, staysVisible, let window, window.isKeyWindow, window.attachedSheet == nil else { return }
        // Ordering out releases the nonactivating panel's keyboard focus. Showing it
        // again without making it key keeps the pinned candidates available.
        window.orderOut(nil)
        window.orderFrontRegardless()
    }

    func shareLink(_ link: URL) {
        guard sharingPicker == nil, let content = window?.contentView else { return }
        let picker = NSSharingServicePicker(items: [link])
        picker.delegate = self
        sharingPicker = picker
        let anchor = NSRect(x: content.bounds.maxX - 56, y: content.bounds.maxY - 44, width: 18, height: 18)
        picker.show(relativeTo: anchor, of: content, preferredEdge: .minY)
    }

    func shareAnchor(for entryID: Int64) -> NSView? {
        guard window?.isVisible == true, window?.attachedSheet == nil, sharingPicker == nil,
              singleSelectedEntry?.id == entryID, let row = entries.firstIndex(where: { $0.id == entryID }) else { return nil }
        let anchor = style == .grid ? grid.item(at: IndexPath(item: row, section: 0))?.view
            : timeline.view(atColumn: 0, row: row, makeIfNecessary: false)
        guard let anchor, !anchor.visibleRect.isEmpty else { return nil }
        return anchor
    }

    func presentShare(_ share: PreviewShare, from anchor: NSView) {
        share.show(relativeTo: anchor) { [weak self] picker in
            self?.sharingPicker = picker
            if picker == nil { self?.dismissIfFocusLeft() }
        }
    }

    nonisolated func sharingServicePicker(_ sharingServicePicker: NSSharingServicePicker, didChoose service: NSSharingService?) {
        let chosenPicker = ObjectIdentifier(sharingServicePicker)
        DispatchQueue.main.async { [weak self] in
            guard let self, let active = self.sharingPicker, ObjectIdentifier(active) == chosenPicker else { return }
            self.sharingPicker = nil
            self.dismissIfFocusLeft()
        }
    }

    func dismiss() {
        guard isPresented, let window else { return }
        sharingPicker?.close()
        closeCollectionPicker()
        cancelDeletion()
        finishTitleEditing(save: true)
        let state = panelSnapshot()
        openingCapture = nil
        cancelSearch()
        savePanelLocation()
        standaloneHidden = false
        if window.isMiniaturized { window.close() }
        else { window.orderOut(nil) }
        removeKeyMonitor()
        keyboardSelectionRange = nil
        updateSelection([])
        schedulePreviewSelectionUpdate()
        onDismiss?(state)
    }

    func windowShouldClose(_ sender: NSWindow) -> Bool {
        guard sender === window else { return true }
        dismiss()
        return false
    }

    func windowDidBecomeKey(_ notification: Notification) {
        guard notification.object as? NSWindow === window else { return }
        keyboardFocusVersion &+= 1
        updateCandidateModifiers(NSEvent.modifierFlags)
    }

    func windowDidResignKey(_ notification: Notification) {
        guard notification.object as? NSWindow === window else { return }
        updateCandidateModifiers([])
        discardQueuedOpeningInput()
        dismissIfFocusLeft()
    }

    func applicationDidDeactivate() {
        dismissIfFocusLeft()
    }

    private func dismissIfFocusLeft() {
        guard mode == .panel, let window else { return }
        // Give another Open Clipboard window or sheet time to become key.
        DispatchQueue.main.async { [weak self, weak window] in
            guard let self, let window, self.window === window, self.mode == .panel,
                  !self.choosingCollection, self.sharingPicker == nil, !self.staysVisible,
                  !NSApp.isActive, NSApp.keyWindow == nil else { return }
            self.dismiss()
        }
    }

    func setUndoCount(_ count: Int, includesHiddenClips: Bool = false) {
        deletedCount = count
        undoIncludesHiddenClips = includesHiddenClips
        updateFooter()
        if count > 0, pendingDeletion == nil, window?.isKeyWindow == true { announceFooter() }
    }

    func requestDeletionConfirmation(for selection: [ClipSummary], confirm: @escaping ([ClipSummary]) -> Void) {
        guard let window, window.isVisible, selection.count > 1, pendingDeletion == nil,
              let renderedQuery, renderedQuery == currentQuery else { return }
        let focus = search.currentEditor() != nil ? search : window.firstResponder
        let request = PendingDeletion(query: renderedQuery, ids: selection.map(\.id), previousFocus: focus, confirm: confirm)
        guard matchesDeletionSelection(request) else { return }
        pendingDeletion = request
        updateCandidateModifiers([])
        updateFooter()
        window.makeFirstResponder(cancelDeletionButton)
        announceFooter()
    }

    func setMonitoring(_ enabled: Bool, needsAccess: Bool) {
        monitoring = enabled
        showAccessHint = needsAccess
        updateFooter()
    }

    func setLists(_ updated: [ClipList], layout: HistoryCollectionLayout? = nil, order: [String]? = nil) {
        let nextLayout = layout ?? collectionLayout
        let nextOrder = order ?? sidebarOrder
        guard lists != updated || collectionLayout != nextLayout || sidebarOrder != nextOrder || sections.isEmpty else { return }
        collectionLayout = nextLayout
        sidebarOrder = nextOrder
        lists = updated
        sections = collectionLayout.sections(lists: updated, extras: showsExtraFilters, order: sidebarOrder)
        if !sections.contains(where: { $0.filter == filter }) {
            openingQueryDidChange()
            finishTitleEditing(save: true)
            filter = sections.first?.filter ?? .all
            transientLinkQuery = nil
            resetViewport()
            onFilterChanged?(filter)
        }
        updateCollectionSelection()
    }

    func navigate(_ target: HistoryFilter, search query: String = "") {
        changeFilter(target, query: query)
        refresh(maximumVisible: pageSize, fromEnd: false)
    }

    private func changeFilter(_ target: HistoryFilter, query: String, isClipLink: Bool = false) {
        openingQueryDidChange()
        finishTitleEditing(save: true)
        let updated: HistoryFilter = sections.contains(where: { $0.filter == target }) ? target : sections.first?.filter ?? .all
        let wasClipLink = transientLinkQuery != nil
        transientLinkQuery = isClipLink ? query : nil
        if !isClipLink, wasClipLink || filter != updated { onFilterChanged?(updated) }
        if filter != updated {
            filter = updated
            updateCollectionSelection()
        }
        searchText = query
        resetViewport()
    }

    func refresh() {
        refresh(maximumVisible: nil)
    }

    private func refresh(maximumVisible: Int?, fromEnd requestedEnd: Bool? = nil, preservingUnloadedSelection: Bool = false) {
        guard openingCapture == nil else { return }
        if titleEdit != nil {
            let query = currentQuery
            if query == renderedQuery, (resolveStyle?(query.filter) ?? style) == style {
                titleEditNeedsRefresh = true
                return
            }
            finishTitleEditing(save: true)
        }
        cancelSearch()
        let query = currentQuery
        let sameQuery = renderedQuery == query
        let fromEnd = requestedEnd ?? (sameQuery && loadedFromEnd)
        let viewport = fromEnd && loadedFromEnd && sameQuery ? panelSnapshot() : nil
        let loadedCount = sameQuery ? min(entries.count, Self.maximumBatchSelection) : 0
        let rows = maximumVisible ?? max(pageSize, loadedCount)
        let fetch = fromEnd ? onEndingPage : onFilter
        render(fetch?(query.filter, query.text, 0, rows + 1) ?? [], for: query, maximumVisible: rows,
               fromEnd: fromEnd, preservingUnloadedSelection: preservingUnloadedSelection)
        if let viewport { restoreViewport(viewport, restoresSelection: false) }
    }

    private var searchHasMarkedText: Bool {
        (search.currentEditor() as? NSTextView)?.hasMarkedText() == true
    }

    private var searchText: String {
        get { searchHasMarkedText ? committedSearchText : search.stringValue }
        set {
            committedSearchText = newValue
            search.stringValue = newValue
        }
    }

    private var currentQuery: Query { Query(filter: filter, text: searchText) }
    private var hasReadyResults: Bool { openingCapture == nil && renderedQuery == currentQuery }

    private func render(_ page: [ClipSummary], for query: Query, maximumVisible: Int? = nil, fromEnd: Bool = false,
                        preservingUnloadedSelection: Bool = false) {
        guard titleEdit == nil else {
            titleEditNeedsRefresh = true
            return
        }
        let sameQuery = renderedQuery == query
        let priorIDs = sameQuery ? selectedEntryIDs : []
        let keepsSelection = sameQuery && (preservingUnloadedSelection || unloadedSelection != nil)
        let nextStyle = resolveStyle?(query.filter) ?? style
        let capacity = maximumVisible ?? pageSize
        let visiblePage = page.prefix(capacity)
        let nextEntries = fromEnd ? Array(visiblePage.reversed()) : Array(visiblePage)
        let hasMore = page.count > capacity
        let sameEdge = loadedFromEnd == fromEnd
        let mustReload = !sameQuery || !sameEdge || nextStyle != style || nextEntries != entries
        let wasGrid = style == .grid
        refreshing = true
        if !sameQuery || !sameEdge { resetViewport() }
        if renderedQuery == nil || nextStyle != style { applyStyle(nextStyle) }
        renderedQuery = query
        loadedFromEnd = fromEnd
        needsMore = hasMore
        if mustReload {
            entries = nextEntries
            changingSelection = true
            timeline.reloadData()
            if style == .grid || wasGrid { grid.reloadData() }
            changingSelection = false
            restoreSelection(priorIDs, keepsUnloaded: keepsSelection)
        }
        if !keepsSelection, selectionRange.isEmpty, !entries.isEmpty {
            select(IndexSet(integer: fromEnd ? entries.count - 1 : 0))
        }
        refreshing = false
        refreshMatchCount(for: query)
        updateFooter()
        scheduleCandidateShortcutsUpdate()
        schedulePreviewSelectionUpdate()
    }

    func reloadVisiblePreviews() {
        guard window?.isVisible == true else { return }
        if style == .grid {
            grid.reloadItems(at: grid.indexPathsForVisibleItems())
        } else if style == .rich {
            let rows = NSIntersectionRange(timeline.rows(in: listScroll.contentView.bounds),
                                           NSRange(location: 0, length: entries.count))
            guard rows.length > 0 else { return }
            timeline.reloadData(forRowIndexes: IndexSet(integersIn: rows.location..<NSMaxRange(rows)),
                                columnIndexes: IndexSet(integer: 0))
        }
    }

    var visibleEntries: [ClipSummary] { entries }

    func selectedEntries() -> [ClipSummary] {
        let visible = selectionOrder.compactMap { index in
            entries.indices.contains(index) ? entries[index] : nil
        }
        guard let unloadedSelection else { return visible }
        let summaries = Dictionary(uniqueKeysWithValues: visible.map { ($0.id, $0) })
        return unloadedSelection.compactMap { summaries[$0] ?? onResolveEntry?($0) }
    }

    func orderedForDocumentPaste(_ clips: [ClipSummary]) -> [ClipSummary] {
        guard clips.count > 1, let renderedQuery, openingCapture == nil else { return clips }
        var remaining = Dictionary(clips.map { ($0.id, $0) }, uniquingKeysWith: { first, _ in first })
        var loaded: [ClipSummary] = []
        for entry in entries {
            if let clip = remaining.removeValue(forKey: entry.id) { loaded.append(clip) }
            if remaining.isEmpty { return loaded }
        }

        // Carried selections can lie outside a contiguous page. Its direction determines their side.
        let precedingPage = loadedFromEnd && needsMore
        var offPage: [ClipSummary] = []
        if needsMore, remaining.count > 1 {
            let fetch = precedingPage ? onEndingPage : onFilter
            let page = fetch?(renderedQuery.filter, renderedQuery.text, entries.count, Self.maximumBatchSelection) ?? []
            offPage = page.compactMap { remaining.removeValue(forKey: $0.id) }
            if precedingPage { offPage.reverse() }
        }
        offPage.append(contentsOf: clips.compactMap { remaining.removeValue(forKey: $0.id) })
        return precedingPage ? offPage + loaded : loaded + offPage
    }

    private var selectedEntryIDs: [Int64] {
        unloadedSelection ?? selectionOrder.compactMap { entries.indices.contains($0) ? entries[$0].id : nil }
    }

    // Use the stable window content view as the anchor. Lists and grids recycle
    // their cells while scrolling and can replace them during a search.
    func previewRect(for entryID: Int64) -> NSRect? {
        guard let root = window?.contentView, let row = entries.firstIndex(where: { $0.id == entryID }) else { return nil }
        let scroll = style == .grid ? gridScroll : listScroll
        let viewport = scroll.contentView.convert(scroll.contentView.bounds, to: root)
        let frame: NSRect
        if style == .grid {
            let path = IndexPath(item: row, section: 0)
            guard let attributes = grid.collectionViewLayout?.layoutAttributesForItem(at: path) else { return nil }
            frame = grid.convert(attributes.frame, to: root)
        } else {
            frame = timeline.convert(timeline.rect(ofRow: row).insetBy(
                dx: HistoryDetailRowView.horizontalInset, dy: HistoryDetailRowView.verticalInset), to: root)
        }
        let visible = viewport.intersection(frame)
        if !visible.isEmpty { return visible }
        // Paging can move the selected item out of view without changing it.
        return NSRect(x: viewport.minX, y: frame.midY < viewport.midY ? viewport.minY : viewport.maxY - 1,
                      width: viewport.width, height: 1)
    }

    private func schedulePreviewSelectionUpdate() {
        guard onPreviewSelectionChange != nil, !previewSelectionUpdatePending else { return }
        previewSelectionUpdatePending = true
        // AppKit can report intermediate selections while a list or grid is changing.
        DispatchQueue.main.async { [weak self] in
            guard let self else { return }
            previewSelectionUpdatePending = false
            guard let onPreviewSelectionChange, openingCapture == nil,
                  renderedQuery == currentQuery || window?.isVisible != true else { return }
            let entry = window?.isVisible == true ? firstSelectedEntry : nil
            onPreviewSelectionChange(entry)
        }
    }

    private var firstSelectedEntry: ClipSummary? {
        let visible = selectionOrder.first.flatMap { entries.indices.contains($0) ? entries[$0] : nil }
        if let unloadedSelection {
            for id in unloadedSelection {
                if let visible, visible.id == id { return visible }
                if let entry = onResolveEntry?(id) { return entry }
            }
            return nil
        }
        return visible
    }

    private func applyStyle(_ value: HistoryPanelStyle) {
        let useGrid = value == .grid
        listScroll.isHidden = useGrid
        gridScroll.isHidden = !useGrid
        listTopInset?.constant = HistoryDetailRowView.verticalInset
        listBottomInset?.constant = -HistoryDetailRowView.verticalInset
        // Resolve the sidebar and scroller widths before exposing the first
        // nonempty grid to flow layout. A new window can still have a zero frame.
        if useGrid { window?.contentView?.layoutSubtreeIfNeeded() }
        style = value
        styleButton.image = glyph(value.symbol, uiText("Switch History View"))
            .withSymbolConfiguration(.init(pointSize: 16, weight: .regular))
        styleButton.toolTip = uiText("%@ View · Switch this collection’s layout", value.title)
    }

    private func buildUI() {
        guard let window else { return }
        let root = NSVisualEffectView()
        root.material = .popover
        root.blendingMode = .behindWindow
        root.state = .active
        window.contentView = root

        configureButton(styleButton, symbol: style.symbol, label: uiText("Switch History View"), action: #selector(showLayouts(_:)))
        configureButton(modeButton, symbol: "square.on.square", label: uiText("Open as Separate Window"), action: #selector(requestModeChange))
        let more = NSButton()
        configureButton(more, symbol: "gearshape", label: uiText("Clipboard Actions"), action: #selector(showActions(_:)))
        configureButton(collectionPickerButton, symbol: "chevron.down", label: uiText("Quick Select Collection…"),
                        action: #selector(showCollectionMenu))
        let add = NSButton()
        configureButton(add, symbol: "plus", label: uiText("Add Collection"), action: #selector(showAddList(_:)))
        let toolbar = NSStackView(views: [modeButton, search, more])
        toolbar.orientation = .horizontal
        toolbar.spacing = 15
        toolbar.alignment = .centerY

        collectionStrip.onChoose = { [weak self] target in self?.chooseCollection(target) }
        collectionStrip.onMenu = { [weak self] target, option in
            let menu = NSMenu()
            self?.populateCollectionMenu(menu, for: target, option: option)
            return menu
        }
        collectionStrip.sidebar = sidebar
        collectionStrip.registerForDraggedTypes(dragTypes + [Self.listDragType])
        collectionStrip.onMove = { [weak self] key, row in self?.moveCollection(key, before: row) ?? false }
        collectionStrip.acceptsDrop = { [weak self] target in self?.acceptsCollectionEntries(target) ?? false }
        collectionStrip.onDrop = { [weak self] info, target in self?.acceptCollectionDrop(info, into: target) ?? false }
        let tabs = NSStackView(views: [collectionStrip, collectionPickerButton, add])
        tabs.orientation = .horizontal
        tabs.spacing = 3
        tabs.alignment = .centerY

        let separator = NSBox()
        separator.boxType = .separator
        let sideContainer = makeSidebar()
        sidebarContainer = sideContainer
        configureTimeline()
        configureGrid()

        search.placeholderString = uiText("Type to Search…")
        search.font = .systemFont(ofSize: 13)
        search.focusRingType = .none
        search.setContentHuggingPriority(.defaultLow, for: .horizontal)
        search.sendsSearchStringImmediately = true
        search.delegate = self
        search.setAccessibilityLabel(uiText("Search clipboard history"))
        empty.font = .systemFont(ofSize: 14, weight: .medium)
        empty.textColor = .secondaryLabelColor
        empty.alignment = .center
        footer.font = .systemFont(ofSize: NSFont.smallSystemFontSize)
        footer.alignment = .center
        footer.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
        footer.textColor = .secondaryLabelColor
        footer.lineBreakMode = .byTruncatingTail
        undoButton.title = uiText("Undo")
        undoButton.target = self
        undoButton.action = #selector(undoDelete)
        undoButton.isHidden = true
        undoButton.toolTip = uiText("Restore deleted clips")
        clipboardPermissionButton.title = uiText("Clipboard Settings…")
        clipboardPermissionButton.target = self
        clipboardPermissionButton.action = #selector(openClipboardPermissions)
        clipboardPermissionButton.isHidden = true
        cancelDeletionButton.title = uiText("Cancel")
        cancelDeletionButton.target = self
        cancelDeletionButton.action = #selector(cancelDeletion)
        confirmDeletionButton.title = uiText("Delete")
        confirmDeletionButton.target = self
        confirmDeletionButton.action = #selector(confirmDeletion)
        confirmDeletionButton.hasDestructiveAction = true
        let actionButtons = [undoButton, clipboardPermissionButton, cancelDeletionButton, confirmDeletionButton]
        for button in actionButtons {
            button.bezelStyle = .inline
            button.setContentCompressionResistancePriority(.required, for: .horizontal)
        }
        let footerActions = NSStackView(views: actionButtons)
        footerActions.orientation = .horizontal
        footerActions.alignment = .centerY
        footerActions.spacing = 6

        let bottomDivider = NSBox()
        bottomDivider.boxType = .separator
        for view in [toolbar, tabs, separator, sideContainer, contentArea, statusBar] {
            root.addSubview(view)
            view.translatesAutoresizingMaskIntoConstraints = false
        }
        for view in [bottomDivider, styleButton, footer, footerActions] {
            statusBar.addSubview(view)
            view.translatesAutoresizingMaskIntoConstraints = false
        }
        for view in [listScroll, gridScroll, empty] {
            contentArea.addSubview(view)
            view.translatesAutoresizingMaskIntoConstraints = false
        }
        let top = toolbar.topAnchor.constraint(equalTo: root.topAnchor)
        toolbarTop = top
        let bottom = statusBar.bottomAnchor.constraint(equalTo: root.bottomAnchor)
        statusBarBottom = bottom
        let centeredCount = footer.centerXAnchor.constraint(equalTo: statusBar.centerXAnchor)
        centeredCount.priority = .init(240)
        contentLeadingExpanded = contentArea.leadingAnchor.constraint(equalTo: sideContainer.trailingAnchor)
        contentLeadingCollapsed = contentArea.leadingAnchor.constraint(equalTo: root.leadingAnchor)
        NSLayoutConstraint.activate([
            search.heightAnchor.constraint(equalToConstant: 26),
            toolbar.leadingAnchor.constraint(equalTo: root.leadingAnchor, constant: 15),
            toolbar.trailingAnchor.constraint(equalTo: root.trailingAnchor, constant: -15),
            top,
            toolbar.heightAnchor.constraint(equalToConstant: 28),
            tabs.leadingAnchor.constraint(equalTo: root.leadingAnchor, constant: 15),
            tabs.trailingAnchor.constraint(equalTo: root.trailingAnchor, constant: -14),
            tabs.topAnchor.constraint(equalTo: toolbar.bottomAnchor),
            tabs.heightAnchor.constraint(equalToConstant: 49),
            collectionStrip.heightAnchor.constraint(equalToConstant: 26),
            separator.leadingAnchor.constraint(equalTo: root.leadingAnchor),
            separator.trailingAnchor.constraint(equalTo: root.trailingAnchor),
            separator.topAnchor.constraint(equalTo: tabs.bottomAnchor),
            sideContainer.leadingAnchor.constraint(equalTo: root.leadingAnchor),
            sideContainer.topAnchor.constraint(equalTo: separator.bottomAnchor),
            sideContainer.bottomAnchor.constraint(equalTo: statusBar.topAnchor),
            sideContainer.widthAnchor.constraint(equalToConstant: 143),
            contentArea.trailingAnchor.constraint(equalTo: root.trailingAnchor),
            contentArea.topAnchor.constraint(equalTo: separator.bottomAnchor),
            contentArea.bottomAnchor.constraint(equalTo: statusBar.topAnchor),
            statusBar.heightAnchor.constraint(equalToConstant: Self.statusBarHeight),
            statusBar.leadingAnchor.constraint(equalTo: root.leadingAnchor),
            statusBar.trailingAnchor.constraint(equalTo: root.trailingAnchor),
            bottom,
            styleButton.leadingAnchor.constraint(equalTo: statusBar.leadingAnchor, constant: 17),
            styleButton.centerYAnchor.constraint(equalTo: footer.centerYAnchor),
            footer.leadingAnchor.constraint(greaterThanOrEqualTo: styleButton.trailingAnchor, constant: 5),
            centeredCount,
            footer.trailingAnchor.constraint(lessThanOrEqualTo: footerActions.leadingAnchor, constant: -5),
            footerActions.trailingAnchor.constraint(equalTo: statusBar.trailingAnchor, constant: -12),
            footerActions.centerYAnchor.constraint(equalTo: footer.centerYAnchor),
            footer.centerYAnchor.constraint(equalTo: statusBar.centerYAnchor),
            bottomDivider.leadingAnchor.constraint(equalTo: statusBar.leadingAnchor),
            bottomDivider.trailingAnchor.constraint(equalTo: statusBar.trailingAnchor),
            bottomDivider.topAnchor.constraint(equalTo: statusBar.topAnchor),
            empty.leadingAnchor.constraint(equalTo: contentArea.leadingAnchor, constant: 24),
            empty.trailingAnchor.constraint(equalTo: contentArea.trailingAnchor, constant: -24),
            empty.centerYAnchor.constraint(equalTo: contentArea.centerYAnchor),
        ])
        for scroll in [listScroll, gridScroll] {
            let top = scroll.topAnchor.constraint(equalTo: contentArea.topAnchor)
            let bottom = scroll.bottomAnchor.constraint(equalTo: contentArea.bottomAnchor)
            if scroll === listScroll {
                listTopInset = top
                listBottomInset = bottom
            }
            NSLayoutConstraint.activate([
                scroll.leadingAnchor.constraint(equalTo: contentArea.leadingAnchor),
                scroll.trailingAnchor.constraint(equalTo: contentArea.trailingAnchor),
                top, bottom,
            ])
            scroll.contentView.postsBoundsChangedNotifications = true
            let observer = NotificationCenter.default.addObserver(forName: NSView.boundsDidChangeNotification,
                object: scroll.contentView, queue: .main) { [weak self] _ in
                MainActor.assumeIsolated {
                    self?.updateTitleEditorPosition()
                    self?.loadMoreIfNeeded()
                    self?.scheduleCandidateShortcutsUpdate()
                    self?.schedulePreviewSelectionUpdate()
                }
            }
            scrollObservers.append(observer)
        }
        gridScroll.isHidden = true
        updateFooter()
    }

    private func configureButton(_ button: NSButton, symbol: String, label: String, action: Selector) {
        button.refusesFirstResponder = true
        button.image = glyph(symbol, label)
        button.bezelStyle = .accessoryBarAction
        button.isBordered = false
        button.target = self
        button.action = action
        button.toolTip = label
        button.setAccessibilityLabel(label)
        button.widthAnchor.constraint(equalToConstant: 24).isActive = true
        button.heightAnchor.constraint(equalToConstant: 24).isActive = true
    }

    private func makeSidebar() -> NSView {
        let background = NSVisualEffectView()
        background.material = .sidebar
        background.blendingMode = .withinWindow
        background.state = .followsWindowActiveState
        let scroll = NSScrollView()
        scroll.drawsBackground = false
        scroll.hasVerticalScroller = true
        let add = NSButton()
        configureButton(add, symbol: "plus.circle", label: uiText("Add Collection"), action: #selector(showAddList(_:)))
        for view in [scroll, add] {
            background.addSubview(view)
            view.translatesAutoresizingMaskIntoConstraints = false
        }
        NSLayoutConstraint.activate([
            scroll.leadingAnchor.constraint(equalTo: background.leadingAnchor),
            scroll.trailingAnchor.constraint(equalTo: background.trailingAnchor),
            scroll.topAnchor.constraint(equalTo: background.topAnchor, constant: 8),
            scroll.bottomAnchor.constraint(equalTo: add.topAnchor, constant: -4),
            add.leadingAnchor.constraint(equalTo: background.leadingAnchor, constant: 9),
            add.bottomAnchor.constraint(equalTo: background.bottomAnchor, constant: -4),
        ])
        // The flat list already has its own icons. A source list also reserves
        // space for an outline disclosure triangle, clipping short names.
        sidebar.style = .inset
        sidebar.rowHeight = 28
        sidebar.intercellSpacing = .zero
        sidebar.columnAutoresizingStyle = .uniformColumnAutoresizingStyle
        sidebar.backgroundColor = .clear
        sidebar.addTableColumn(NSTableColumn(identifier: NSUserInterfaceItemIdentifier("Filter")))
        sidebar.headerView = nil
        sidebar.dataSource = self
        sidebar.delegate = self
        sidebar.target = self
        sidebar.menu = NSMenu()
        sidebar.menu?.delegate = self
        sidebar.setAccessibilityLabel(uiText("Clipboard filters"))
        sidebar.registerForDraggedTypes(dragTypes + [Self.listDragType])
        sidebar.setDraggingSourceOperationMask(.move, forLocal: true)
        sidebar.setDraggingSourceOperationMask([], forLocal: false)
        scroll.documentView = sidebar
        return background
    }

    private func configureTimeline() {
        timeline.addTableColumn(NSTableColumn(identifier: NSUserInterfaceItemIdentifier("Clips")))
        timeline.headerView = nil
        timeline.style = .plain
        timeline.columnAutoresizingStyle = .uniformColumnAutoresizingStyle
        timeline.intercellSpacing = .zero
        timeline.rowHeight = 90
        timeline.backgroundColor = .clear
        listScroll.drawsBackground = false
        timeline.allowsMultipleSelection = true
        timeline.usesAlternatingRowBackgroundColors = false
        timeline.dataSource = self
        timeline.delegate = self
        timeline.target = self
        timeline.doubleAction = #selector(activateSelection)
        timeline.menu = NSMenu()
        timeline.menu?.delegate = self
        timeline.setAccessibilityLabel(uiText("Clipboard entries"))
        timeline.setDraggingSourceOperationMask(.copy, forLocal: false)
        timeline.setDraggingSourceOperationMask([.copy, .move], forLocal: true)
        timeline.registerForDraggedTypes(dragTypes)
        listScroll.documentView = timeline
        listScroll.hasVerticalScroller = true
        listScroll.autohidesScrollers = true
        listScroll.scrollerStyle = .overlay
    }

    private func configureGrid() {
        let layout = HistoryGridLayout()
        layout.minimumInteritemSpacing = 10
        layout.minimumLineSpacing = 10
        layout.sectionInset = NSEdgeInsets(top: 10, left: 15, bottom: 10, right: 15)
        grid.collectionViewLayout = layout
        grid.backgroundColors = [.clear]
        gridScroll.drawsBackground = false
        grid.isSelectable = true
        grid.allowsMultipleSelection = true
        grid.dataSource = self
        grid.delegate = self
        grid.setAccessibilityLabel(uiText("Clipboard grid"))
        grid.setDraggingSourceOperationMask(.copy, forLocal: false)
        grid.setDraggingSourceOperationMask([.copy, .move], forLocal: true)
        grid.registerForDraggedTypes(dragTypes)
        grid.register(HistoryCard.self, forItemWithIdentifier: HistoryCard.identifier)
        let doubleClick = NSClickGestureRecognizer(target: self, action: #selector(activateCard(_:)))
        doubleClick.numberOfClicksRequired = 2
        grid.addGestureRecognizer(doubleClick)
        gridScroll.documentView = grid
        gridScroll.hasVerticalScroller = true
        // A legacy scroller must reserve its width before flow layout measures
        // the first item. Otherwise its appearance pushes the second column out.
        gridScroll.autohidesScrollers = false
        gridScroll.scrollerStyle = NSScroller.preferredScrollerStyle
    }

    func setSidebarOrder(_ order: [String]) {
        guard sidebarOrder != order else { return }
        sidebarOrder = order
        rebuildSections()
    }

    private(set) var showsExtraFilters = false

    func setExtraFiltersVisible(_ visible: Bool) {
        guard visible != showsExtraFilters else { return }
        showsExtraFilters = visible
        rebuildSections()
        if !visible, HistoryFilter.extraFilters.contains(filter) {
            navigate(.all, search: searchText)
        }
    }

    @objc private func toggleExtraFilters() {
        guard !searchHasMarkedText else { return }
        setExtraFiltersVisible(!showsExtraFilters)
        onShowExtraFilters?(showsExtraFilters)
    }

    // Resolve a saved order even when there is no history window. Most users
    // start with a built-in filter and need no database lookup for quick paste.
    static func firstCollection(in lists: @autoclosure () -> [ClipList], preferredOrder: [String]) -> HistoryFilter {
        var listIDs: Set<Int64>?
        for key in preferredOrder {
            guard let filter = HistoryFilter(preferenceKey: key), filter.preferenceKey == key else { continue }
            switch filter {
            case .list(let id):
                if listIDs == nil { listIDs = Set(lists().map(\.id)) }
                if listIDs?.contains(id) == true { return filter }
            case .kind(let kind):
                if kind != .other { return filter }
            case .all, .today, .pinned: return filter
            }
        }
        return .all
    }

    static func reorderedSidebar(_ filters: [HistoryFilter], preferredOrder: [String]) -> [HistoryFilter] {
        var available = Dictionary(uniqueKeysWithValues: filters.map { ($0.preferenceKey, $0) })
        let reordered = preferredOrder.compactMap { available.removeValue(forKey: $0) }
        return reordered + filters.filter { available[$0.preferenceKey] != nil }
    }

    static func movingSidebarEntry(_ key: String, before row: Int, in filters: [HistoryFilter]) -> [HistoryFilter]? {
        guard let moving = filters.first(where: { $0.preferenceKey == key }) else { return nil }
        let destination = filters.prefix(max(0, min(row, filters.count))).filter { $0 != moving }.count
        var remaining = filters.filter { $0 != moving }
        remaining.insert(moving, at: destination)
        return remaining
    }

    private func moveCollection(_ key: String, before row: Int) -> Bool {
        let current = sections.map(\.filter)
        guard let order = Self.movingSidebarEntry(key, before: row, in: current) else { return false }
        if order == current { return true }

        // Moving a built-in filter never needs a database read or a new candidate query.
        let byID = Dictionary(uniqueKeysWithValues: lists.map { ($0.id, $0) })
        let reordered = order.compactMap { filter -> ClipList? in
            guard case .list(let id) = filter else { return nil }
            return byID[id]
        }
        let keys = order.map(\.preferenceKey)
        let changedListIDs = reordered == lists ? nil : reordered.map(\.id)
        guard onSaveCollectionOrder?(keys, changedListIDs) == true else { return false }
        lists = reordered
        setSidebarOrder(keys)
        return true
    }

    private func rebuildSections() {
        sections = collectionLayout.sections(lists: lists, extras: showsExtraFilters, order: sidebarOrder)
        updateCollectionSelection()
    }

    private func updateCollectionSelection() {
        changingSelection = true
        sidebar.reloadData()
        if let index = sections.firstIndex(where: { $0.filter == filter }) {
            sidebar.selectRowIndexes(IndexSet(integer: index), byExtendingSelection: false)
        }
        changingSelection = false
        updateCollectionPicker()
    }

    private func updateCollectionPicker() {
        let title = sections.first { $0.filter == filter }?.title ?? uiText("All")
        let hint = uiText("Quick Select Collection…")
        collectionStrip.update(sections: sections, selected: filter)
        collectionPickerButton.setAccessibilityLabel(uiText("Change Collection · %@", title))
        collectionPickerButton.toolTip = panelShortcuts[.jumpToCollection].map { "\(hint) (\($0.displayLabel))" } ?? hint
    }

    private func resetViewport() {
        keyboardSelectionRange = nil
        listScroll.contentView.scroll(to: .zero)
        gridScroll.contentView.scroll(to: .zero)
        updateSelection([])
    }

    func panelSnapshot() -> HistoryPanelSnapshot? {
        snapshot(forModeSwitch: false)
    }

    private func snapshot(forModeSwitch: Bool) -> HistoryPanelSnapshot? {
        if let openingCapture, !openingCapture.changedQuery, let resume = openingCapture.resume { return resume }
        let query = currentQuery
        guard forModeSwitch || query.text != transientLinkQuery else { return nil }
        let boundedText = String(decoding: query.text.utf8.prefix(4_096), as: UTF8.self)
        let hasCurrentRows = openingCapture == nil && (query == renderedQuery || (forModeSwitch && renderedQuery != nil))
        let scroll = style == .grid ? gridScroll : listScroll
        let origin = hasCurrentRows ? max(0, scroll.contentView.bounds.minY) : 0
        let firstVisibleRow: Int?
        if !hasCurrentRows {
            firstVisibleRow = nil
        } else {
            firstVisibleRow = visibleRows?.lowerBound
        }
        let firstVisibleID = firstVisibleRow.flatMap { entries.indices.contains($0) ? entries[$0].id : nil }
        let visibleOffset = firstVisibleRow.flatMap(rowFrame).map { origin - $0.minY } ?? 0
        let selection = hasCurrentRows ? Array(selectedEntryIDs.prefix(Self.maximumBatchSelection)) : nil
        let lastSelectedRow = hasCurrentRows ? selectionOrder.prefix(Self.maximumBatchSelection).max() ?? -1 : -1
        // A tail snapshot must include the gap between its anchor and the last row.
        let requiredRows = loadedFromEnd && hasCurrentRows ? entries.count
            : min(Self.maximumBatchSelection, max((firstVisibleRow ?? 0) + pageSize, lastSelectedRow + 1))
        return HistoryPanelSnapshot(
            filter: query.filter, query: boundedText, selection: selection,
            firstVisibleID: firstVisibleID, visibleOffset: visibleOffset, scrollY: origin,
            requiredRows: requiredRows, loadedFromEnd: hasCurrentRows && loadedFromEnd,
            keepsUnloadedSelection: hasCurrentRows && unloadedSelection != nil, style: style,
            focusesResults: window?.firstResponder === timeline || window?.firstResponder === grid
        )
    }

    private func restoreViewport(_ state: HistoryPanelSnapshot, restoresSelection: Bool = true) {
        refreshing = true
        defer { refreshing = false }
        if restoresSelection, let previous = state.selection {
            restoreSelection(previous, keepsUnloaded: state.keepsUnloadedSelection, leavesCurrentIfMissing: true)
        }
        window?.contentView?.layoutSubtreeIfNeeded()
        let scroll = style == .grid ? gridScroll : listScroll
        let clip = scroll.contentView
        let anchor = state.firstVisibleID.flatMap { id in entries.firstIndex { $0.id == id } }.flatMap(rowFrame)
        let position = anchor.map { $0.minY + (style == state.style ? state.visibleOffset : 0) } ?? state.scrollY
        let desired = NSRect(x: 0, y: position, width: clip.bounds.width, height: clip.bounds.height)
        clip.scroll(to: clip.constrainBoundsRect(desired).origin)
        scroll.reflectScrolledClipView(clip)
    }

    private func rowFrame(_ row: Int) -> NSRect? {
        guard entries.indices.contains(row) else { return nil }
        if style == .grid {
            return grid.layoutAttributesForItem(at: IndexPath(item: row, section: 0))?.frame
        }
        return timeline.rect(ofRow: row)
    }

    private var visibleRows: Range<Int>? {
        if style == .grid {
            let indexes = grid.indexPathsForVisibleItems().map(\.item).filter { entries.indices.contains($0) }
            guard let first = indexes.min(), let last = indexes.max() else { return nil }
            return first..<(last + 1)
        }
        let rows = NSIntersectionRange(timeline.rows(in: listScroll.documentVisibleRect), NSRange(0..<entries.count))
        return rows.length > 0 ? rows.location..<NSMaxRange(rows) : nil
    }

    func finishOpeningCapture(newCaptures: Int, resetsHistory: Bool, canPaste: Bool,
                              requiresLatestSelection: Int64? = nil,
                              onSuppressedPaste: (() -> Void)? = nil)
        -> (action: ClipAction, entries: [ClipSummary])? {
        guard let openingCapture else { return nil }
        self.openingCapture = nil
        guard let window, isPresented else { return nil }
        let isComposing = searchHasMarkedText
        if !openingCapture.changedQuery, !isComposing, resetsHistory, newCaptures > 0 {
            changeFilter(sections.first?.filter ?? .all, query: "")
            refresh(maximumVisible: pageSize, fromEnd: false)
            if !choosingCollection { window.makeFirstResponder(search) }
        } else if !openingCapture.changedQuery, let resume = openingCapture.resume {
            let newRows = resume.loadedFromEnd ? 0 : openingCapture.capturedWhileClosed + newCaptures
            let rows = min(Self.maximumBatchSelection, resume.requiredRows + newRows)
            refresh(maximumVisible: max(pageSize, rows), fromEnd: resume.loadedFromEnd)
            restoreViewport(resume)
        } else {
            refresh(maximumVisible: pageSize, fromEnd: false)
        }
        guard !choosingCollection, !isComposing, !searchHasMarkedText, window.isKeyWindow, window.attachedSheet == nil else { return nil }
        for step in openingCapture.navigation { performResultNavigation(step) }
        if openingCapture.requestsPreview, window.isKeyWindow, window.attachedSheet == nil,
           !selectedEntries().isEmpty {
            perform(.preview)
            return nil
        }
        guard let paste = openingCapture.paste, window.isKeyWindow, window.attachedSheet == nil else { return nil }
        guard canPaste else {
            onSuppressedPaste?()
            return nil
        }
        if let index = paste.index {
            return candidateEntry(at: index).map { (paste.action, [$0]) }
        }
        let selection = selectedEntries()
        if let requiresLatestSelection, openingCapture.navigation.isEmpty,
           selection.count != 1 || selection.first?.id != requiresLatestSelection {
            onSuppressedPaste?()
            return nil
        }
        return selection.isEmpty ? nil : (paste.action, selection)
    }

    private func openingQueryDidChange() {
        openingCapture?.changedQuery = true
        discardQueuedOpeningInput()
    }

    func discardQueuedOpeningInput() {
        openingCapture?.requestsPreview = false
        openingCapture?.navigation.removeAll()
        openingCapture?.paste = nil
    }

    private func loadMoreIfNeeded(atPageBoundary: Bool = false) {
        let query = currentQuery
        guard !switchingWindow, titleEdit == nil, needsMore, !refreshing, !entries.isEmpty, renderedQuery == query else { return }
        if loadedFromEnd {
            let nearStart = style == .grid ? gridScroll.contentView.bounds.minY < 360
                : timeline.rows(in: listScroll.contentView.bounds).location < 10
            guard atPageBoundary || nearStart else { return }
            refresh(maximumVisible: entries.count + pageSize)
            return
        } else if !atPageBoundary, style == .grid {
            let scrollEnd = gridScroll.contentView.bounds.maxY
            guard scrollEnd > grid.frame.height - 360 else { return }
        } else if !atPageBoundary {
            let visible = timeline.rows(in: listScroll.contentView.bounds)
            guard NSMaxRange(visible) >= entries.count - 10 else { return }
        }
        refreshing = true
        let page = onFilter?(query.filter, query.text, entries.count, pageSize + 1) ?? []
        let start = entries.count
        entries.append(contentsOf: page.prefix(pageSize))
        needsMore = page.count > pageSize
        if entries.count > start {
            let indexes = start..<entries.count
            if style == .grid {
                grid.insertItems(at: Set(indexes.map { IndexPath(item: $0, section: 0) }))
            } else {
                timeline.insertRows(at: IndexSet(integersIn: indexes), withAnimation: [])
            }
        }
        refreshing = false
        if !needsMore { refreshMatchCount(for: query) }
        updateFooter()
        scheduleCandidateShortcutsUpdate()
    }

    private func select(_ selected: IndexSet, scrollTo row: Int? = nil, unloadedIDs: [Int64]? = nil) {
        changingSelection = true
        updateSelection(selected)
        unloadedSelection = unloadedIDs
        if style == .grid {
            grid.selectionIndexPaths = Set(selected.map { IndexPath(item: $0, section: 0) })
        } else {
            timeline.selectRowIndexes(selected, byExtendingSelection: false)
        }
        changingSelection = false
        if let row { scrollSelectionLeadToVisible(row) }
        updateFooter()
        schedulePreviewSelectionUpdate()
    }

    private func scrollSelectionLeadToVisible(_ row: Int) {
        guard style == .grid else {
            timeline.scrollRowToVisible(row)
            return
        }
        guard let frame = rowFrame(row) else { return }
        let clip = gridScroll.contentView
        var bounds = clip.bounds
        if frame.minY < bounds.minY {
            bounds.origin.y = frame.minY
        } else if frame.maxY > bounds.maxY {
            bounds.origin.y = frame.maxY - bounds.height
        } else {
            return
        }
        clip.scroll(to: clip.constrainBoundsRect(bounds).origin)
        gridScroll.reflectScrolledClipView(clip)
    }

    private func updateSelection(_ selected: IndexSet) {
        unloadedSelection = nil
        selectionOrder.removeAll(where: { !selected.contains($0) })
        let existing = Set(selectionOrder)
        selectionOrder.append(contentsOf: selected.filter { !existing.contains($0) })
        selectionRange = selected
    }

    private func restoreSelection(_ ids: [Int64], keepsUnloaded: Bool, leavesCurrentIfMissing: Bool = false) {
        let indices = Dictionary(uniqueKeysWithValues: entries.enumerated().map { ($0.element.id, $0.offset) })
        let restored = ids.compactMap { indices[$0] }
        if leavesCurrentIfMissing, !keepsUnloaded, !ids.isEmpty, restored.isEmpty { return }
        selectionOrder = restored
        let carriedIDs = keepsUnloaded && restored.count != ids.count ? ids : nil
        select(IndexSet(restored), unloadedIDs: carriedIDs)
    }

    private func matchesDeletionSelection(_ request: PendingDeletion) -> Bool {
        request.query == currentQuery && request.ids == selectedEntryIDs
    }

    private var focusesDeletionButton: Bool {
        window?.firstResponder === cancelDeletionButton || window?.firstResponder === confirmDeletionButton
    }

    private func clearDeletionConfirmation() {
        let previousFocus = pendingDeletion?.previousFocus
        pendingDeletion = nil
        if window?.isKeyWindow == true { updateCandidateModifiers(NSEvent.modifierFlags) }
        if focusesDeletionButton {
            window?.makeFirstResponder(previousFocus ?? (style == .grid ? grid : timeline))
        }
    }

    private func refreshMatchCount(for query: Query) {
        countRequest?.cancel()
        countRequest = nil
        totalMatches = needsMore ? nil : entries.count
        guard needsMore, let onMatchCount else { return }
        let request = HistorySearchCancellation()
        countRequest = request
        onMatchCount(query.filter, query.text, request) { [weak self] count in
            guard let self, countRequest === request, !request.isCancelled,
                  renderedQuery == query, currentQuery == query else { return }
            countRequest = nil
            totalMatches = count
            updateFooter()
        }
    }

    private func announceFooter() {
        NSAccessibility.post(element: footer, notification: .announcementRequested,
                             userInfo: [.announcement: footer.stringValue,
                                        .priority: NSAccessibilityPriorityLevel.medium.rawValue])
    }

    private func updateFooter() {
        let searching = renderedQuery != nil && renderedQuery != currentQuery
        let accessBlocked = monitoring && showAccessHint
        if let request = pendingDeletion, !matchesDeletionSelection(request) {
            clearDeletionConfirmation()
        }
        let isConfirming = pendingDeletion != nil
        cancelDeletionButton.isHidden = !isConfirming
        confirmDeletionButton.isHidden = !isConfirming
        undoButton.isHidden = isConfirming || deletedCount == 0
        clipboardPermissionButton.isHidden = isConfirming || deletedCount > 0 || !accessBlocked
        let selectionCount = unloadedSelection?.count ?? selectionRange.count
        let wantsAutoPaste = mode == .panel && pastesSelection
        let copiesSelection = !wantsAutoPaste || !automaticPasteAvailable
        // Confirmation, undo and blocked-access controls must always remain reachable.
        let collapsed = hidesStatusBar && !isConfirming && deletedCount == 0 && !accessBlocked
        if statusBar.isHidden != collapsed {
            statusBar.isHidden = collapsed
            statusBarBottom?.constant = collapsed ? Self.statusBarHeight : 0
        }
        footer.textColor = isConfirming || deletedCount > 0 ? .labelColor : .secondaryLabelColor
        if let request = pendingDeletion {
            confirmDeletionButton.title = removesFromUnsearchedHistory ? uiText("Remove") : uiText("Delete")
            footer.stringValue = removesFromUnsearchedHistory
                ? uiText("Remove %lld clips from History?", Int64(request.ids.count))
                : uiText("Delete %lld clips?", Int64(request.ids.count))
        } else if deletedCount > 0 {
            if undoIncludesHiddenClips {
                footer.stringValue = deletedCount == 1 ? uiText("Clip removed from History")
                    : uiText("%lld clips removed from History", Int64(deletedCount))
            } else {
                footer.stringValue = deletedCount == 1 ? uiText("Clip deleted") : uiText("%lld clips deleted", Int64(deletedCount))
            }
        } else if !monitoring {
            footer.stringValue = uiText("Capture paused")
        } else if accessBlocked {
            footer.stringValue = uiText("Clipboard access blocked")
        } else if searching {
            footer.stringValue = uiText("Searching…")
        } else if selectionCount > 1 {
            footer.stringValue = copiesSelection
                ? uiText("%lld selected   ·   Return to copy", Int64(selectionCount))
                : uiText("%lld selected   ·   Return to paste", Int64(selectionCount))
        } else if openingCapture != nil {
            footer.stringValue = ""
        } else if let totalMatches {
            footer.stringValue = totalMatches == 1 ? uiText("1 item") : uiText("%lld items", Int64(totalMatches))
        } else {
            footer.stringValue = uiText("%lld+ items", Int64(entries.count))
        }
        footer.toolTip = uiText("↑ ↓ Choose   Space Preview")
        if openingCapture != nil {
            empty.stringValue = uiText("Reading the latest copy…")
            empty.isHidden = false
            return
        }
        empty.isHidden = searching || !entries.isEmpty
        guard !empty.isHidden else { return }
        if !searchText.isEmpty {
            empty.stringValue = uiText("No matching clips")
        } else if filter == .all, monitoring, !showAccessHint {
            if let shortcutLabel {
                empty.stringValue = uiText("Copy something in another app.\nPress %@, choose a clip, then press Return.", shortcutLabel)
            } else {
                empty.stringValue = uiText("Copy something in another app to start recording.")
            }
        } else if case .list(let id) = filter, let list = lists.first(where: { $0.id == id }) {
            showEmptyCollection(smart: list.rule != nil)
        } else if filter == .pinned {
            showEmptyCollection(smart: false)
        } else {
            empty.stringValue = uiText("No clips here yet")
        }
    }

    private func showEmptyCollection(smart: Bool) {
        let title = smart ? uiText("No matching items") : uiText("This list is empty")
        let detail = smart ? uiText("Items matching the rules will appear here.") : uiText("Items saved to this list will appear here.")
        let paragraph = NSMutableParagraphStyle()
        paragraph.alignment = .center
        paragraph.paragraphSpacing = 5
        let label = NSMutableAttributedString(string: title + "\n" + detail, attributes: [
            .font: NSFont.systemFont(ofSize: 13), .foregroundColor: NSColor.secondaryLabelColor, .paragraphStyle: paragraph
        ])
        label.addAttributes([.font: NSFont.systemFont(ofSize: 16, weight: .semibold), .foregroundColor: NSColor.labelColor],
                            range: NSRange(location: 0, length: title.utf16.count))
        empty.attributedStringValue = label
    }

    func numberOfRows(in tableView: NSTableView) -> Int {
        if tableView === sidebar { return sections.count }
        return style == .grid ? 0 : entries.count
    }

    func tableView(_ tableView: NSTableView, rowViewForRow row: Int) -> NSTableRowView? {
        guard tableView === timeline, style != .grid else { return nil }
        let id = NSUserInterfaceItemIdentifier("DetailRow")
        let card = tableView.makeView(withIdentifier: id, owner: self) as? HistoryDetailRowView ?? HistoryDetailRowView()
        card.identifier = id
        return card
    }

    func tableView(_ tableView: NSTableView, viewFor tableColumn: NSTableColumn?, row: Int) -> NSView? {
        if tableView === sidebar {
            guard sections.indices.contains(row) else { return nil }
            let section = sections[row]
            let identifier = NSUserInterfaceItemIdentifier("Section")
            let cell = (tableView.makeView(withIdentifier: identifier, owner: self) as? SectionCell) ?? SectionCell()
            cell.identifier = identifier
            cell.update(title: section.title, symbol: section.symbol)
            return cell
        }
        guard entries.indices.contains(row) else { return nil }
        let identifier = NSUserInterfaceItemIdentifier("Clip")
        let cell = (tableView.makeView(withIdentifier: identifier, owner: self) as? HistoryCell) ?? HistoryCell()
        cell.identifier = identifier
        let entry = entries[row]
        let thumbnail = style == .rich && entry.kind == .image ? onThumbnail?(entry) : nil
        let excerpt = style == .rich ? richTextExcerpt(for: entry) : nil
        cell.update(entry, rich: style == .rich, thumbnail: thumbnail, excerpt: excerpt,
                    adaptsRichTextInDarkMode: adaptsRichTextInDarkMode)
        cell.setCandidateShortcut(candidateShortcut(at: row))
        return cell
    }

    func tableViewSelectionDidChange(_ notification: Notification) {
        guard !changingSelection else { return }
        if notification.object as? NSTableView === sidebar {
            guard sections.indices.contains(sidebar.selectedRow) else { return }
            let next = sections[sidebar.selectedRow].filter
            guard next != filter else { return }
            openingQueryDidChange()
            finishTitleEditing(save: true)
            filter = next
            transientLinkQuery = nil
            onFilterChanged?(filter)
            updateCollectionPicker()
            resetViewport()
            refresh()
        } else if style != .grid {
            keyboardSelectionRange = nil
            updateSelection(timeline.selectedRowIndexes)
            updateFooter()
            schedulePreviewSelectionUpdate()
        }
    }

    func controlTextDidChange(_ notification: Notification) {
        guard notification.object as? NSSearchField === search else { return }
        if searchHasMarkedText {
            discardQueuedOpeningInput()
            return
        }
        let previouslyReady = openingCapture == nil && renderedQuery == Query(filter: filter, text: committedSearchText)
        committedSearchText = search.stringValue
        cancelSearch()
        openingQueryDidChange()
        let query = currentQuery
        if let transientLinkQuery, transientLinkQuery != query.text {
            self.transientLinkQuery = nil
            onFilterChanged?(query.filter)
        }
        updateFooter()
        if previouslyReady != hasReadyResults { updateCandidateShortcuts() }
        if renderedQuery == query, needsMore, totalMatches == nil { refreshMatchCount(for: query) }
        guard openingCapture == nil, renderedQuery != query else { return }
        let generation = searchGeneration
        let task = DispatchWorkItem { [weak self] in
            guard let self, searchGeneration == generation else { return }
            searchTask = nil
            if let onSearch {
                let request = HistorySearchCancellation()
                searchRequest = request
                onSearch(query.filter, query.text, request) { [weak self] results in
                    guard let self, searchGeneration == generation, currentQuery == query else { return }
                    searchRequest = nil
                    render(results, for: query)
                }
            } else {
                refresh()
            }
        }
        searchTask = task
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.11, execute: task)
    }

    func controlTextDidEndEditing(_ notification: Notification) {
        guard !switchingWindow else { return }
        if notification.object as? NSSearchField === search {
            committedSearchText = searchText
            return
        }
        guard let edit = titleEdit, notification.object as? NSTextField === edit.field else { return }
        finishTitleEditing(save: true, restoreFocus: false)
    }

    private var gridColumns: Int { gridScroll.contentSize.width < 260 ? 1 : 2 }

    func collectionView(_ collectionView: NSCollectionView, layout collectionViewLayout: NSCollectionViewLayout,
                        sizeForItemAt indexPath: IndexPath) -> NSSize {
        // During a resize the document and clip view can change width in
        // different passes. A single column must fit inside both sets of bounds.
        let width = min(gridScroll.contentSize.width, collectionView.bounds.width)
        let columns = gridColumns
        let available = width - 30 - (columns == 1 ? 1 : 10)
        let side = max(1, floor(available / CGFloat(columns)))
        return NSSize(width: side, height: max(1, floor((width - 30) / CGFloat(columns))))
    }

    func collectionView(_ collectionView: NSCollectionView, numberOfItemsInSection section: Int) -> Int {
        // AppKit may lay out a hidden scroll view when the window changes size.
        // It must not cache indices from an earlier list search.
        style == .grid ? entries.count : 0
    }

    func collectionView(_ collectionView: NSCollectionView, itemForRepresentedObjectAt indexPath: IndexPath) -> NSCollectionViewItem {
        guard style == .grid, entries.indices.contains(indexPath.item) else { return HistoryCard() }
        let card = collectionView.makeItem(withIdentifier: HistoryCard.identifier, for: indexPath) as! HistoryCard
        let entry = entries[indexPath.item]
        let image = entry.kind == .image ? onThumbnail?(entry) : nil
        let excerpt = richTextExcerpt(for: entry)
        card.update(entry, image: image, excerpt: excerpt, adaptsRichTextInDarkMode: adaptsRichTextInDarkMode)
        card.setCandidateShortcut(candidateShortcut(at: indexPath.item))
        card.onMenu = { [weak self, weak card] in
            guard let self, let card, let row = self.grid.indexPath(for: card)?.item,
                  self.selectContextTarget(at: row) else { return nil }
            return self.entryMenu()
        }
        return card
    }

    private func matchesCandidateModifiers(_ flags: NSEvent.ModifierFlags) -> Bool {
        let modifiers = flags.intersection([.command, .option, .shift, .control])
        let base = candidatePasteModifier.flags
        return modifiers == base || modifiers == base.union(temporaryPlainTextModifier.flags)
    }

    func updateCandidateModifiers(_ flags: NSEvent.ModifierFlags, force: Bool = false) {
        let shouldShow = matchesCandidateModifiers(flags) && titleEdit == nil && pendingDeletion == nil
        guard force || shouldShow != showsCandidateShortcuts else { return }
        showsCandidateShortcuts = shouldShow
        updateCandidateShortcuts(force: true, animated: !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion)
    }

    func candidateShortcut(at row: Int) -> String? {
        guard showsCandidateShortcuts, hasReadyResults, let slot = candidateRows.firstIndex(of: row) else { return nil }
        return "\(candidatePasteModifier.symbol) \((slot + 1) % 10)"
    }

    private func visibleCandidateRows() -> [Int] {
        guard hasReadyResults, !entries.isEmpty else { return [] }
        if style == .grid {
            let rect = gridScroll.documentVisibleRect
            let attributes = grid.collectionViewLayout?.layoutAttributesForElements(in: rect) ?? []
            let rows = attributes.compactMap { item -> Int? in
                guard item.representedElementCategory == .item, item.frame.intersects(rect),
                      let row = item.indexPath?.item, entries.indices.contains(row) else { return nil }
                return row
            }
            return Array(rows.sorted().prefix(10))
        }
        let rect = listScroll.documentVisibleRect
        let rows = NSIntersectionRange(timeline.rows(in: rect), NSRange(0..<entries.count))
        return Array((rows.location..<NSMaxRange(rows)).lazy.filter { [timeline] row in
            let frame = timeline.rect(ofRow: row)
            return frame.insetBy(dx: 0, dy: HistoryDetailRowView.verticalInset).intersects(rect)
        }.prefix(10))
    }

    private func candidateEntry(at slot: Int) -> ClipSummary? {
        window?.contentView?.layoutSubtreeIfNeeded()
        // An opening capture may settle after the modifier has been released.
        let rows = visibleCandidateRows()
        guard rows.indices.contains(slot) else { return nil }
        return entries[rows[slot]]
    }

    private func scheduleCandidateShortcutsUpdate() {
        guard showsCandidateShortcuts, window?.isVisible == true, !candidateUpdatePending else { return }
        candidateUpdatePending = true
        DispatchQueue.main.async { [weak self] in
            guard let self else { return }
            defer { candidateUpdatePending = false }
            guard showsCandidateShortcuts, window?.isVisible == true else { return }
            window?.contentView?.layoutSubtreeIfNeeded()
            updateCandidateShortcuts()
        }
    }

    private func updateCandidateShortcuts(force: Bool = false, animated: Bool = false) {
        let rows = showsCandidateShortcuts ? visibleCandidateRows() : []
        guard force || candidateRows != rows else { return }
        let changedRows = Set(candidateRows).union(rows)
        candidateRows = rows
        for row in changedRows where entries.indices.contains(row) {
            let hint = candidateShortcut(at: row)
            if style == .grid {
                let path = IndexPath(item: row, section: 0)
                (grid.item(at: path) as? HistoryCard)?.setCandidateShortcut(hint, animated: animated)
            } else {
                (timeline.view(atColumn: 0, row: row, makeIfNecessary: false) as? HistoryCell)?.setCandidateShortcut(hint, animated: animated)
            }
        }
    }

    private func richTextExcerpt(for entry: ClipSummary) -> NSAttributedString? {
        guard entry.kind == .richText || entry.kind == .link else { return nil }
        return onRichTextExcerpt?(entry)
    }

    func collectionView(_ collectionView: NSCollectionView, didSelectItemsAt indexPaths: Set<IndexPath>) {
        syncGridSelection()
    }

    func collectionView(_ collectionView: NSCollectionView, didDeselectItemsAt indexPaths: Set<IndexPath>) {
        syncGridSelection()
    }

    private func syncGridSelection() {
        guard style == .grid, !changingSelection else { return }
        keyboardSelectionRange = nil
        updateSelection(IndexSet(grid.selectionIndexPaths.map(\.item)))
        updateFooter()
        schedulePreviewSelectionUpdate()
    }

    private func installKeyMonitor() {
        guard localEventMonitor == nil else { return }
        localEventMonitor = NSEvent.addLocalMonitorForEvents(matching: [.keyDown, .flagsChanged]) { [weak self] event in
            var result: NSEvent? = event
            MainActor.assumeIsolated {
                guard let self, let window = self.window else { return }
                if event.type == .flagsChanged {
                    if window.isKeyWindow { self.updateCandidateModifiers(event.modifierFlags) }
                } else if event.window === window {
                    result = self.handleKey(event)
                }
            }
            return result
        }
    }

    private func removeKeyMonitor() {
        updateCandidateModifiers([])
        if let localEventMonitor { NSEvent.removeMonitor(localEventMonitor) }
        localEventMonitor = nil
    }

    func beginTitleEditing(_ entry: ClipSummary, save: @escaping (String) -> Void) {
        guard titleEdit == nil, let window, window.isVisible,
              let index = entries.firstIndex(where: { $0.id == entry.id }) else { return }
        cancelDeletion()
        if style == .grid {
            grid.scrollToItems(at: [IndexPath(item: index, section: 0)], scrollPosition: .nearestVerticalEdge)
        } else {
            timeline.scrollRowToVisible(index)
        }
        contentArea.layoutSubtreeIfNeeded()
        guard let frame = titleEditorFrame(for: index) else { return }
        let field = NSTextField(string: entry.title)
        field.setAccessibilityLabel(settingsText("Clip title"))
        field.placeholderString = settingsText("Clip title")
        field.font = .boldSystemFont(ofSize: NSFont.systemFontSize)
        field.cell?.usesSingleLineMode = true
        field.frame = frame
        field.delegate = self
        contentArea.addSubview(field, positioned: .above, relativeTo: nil)
        titleEdit = TitleEdit(entry: entry, field: field, save: save)
        updateCandidateModifiers([])
        if window.makeFirstResponder(field), let editor = field.currentEditor() as? NSTextView {
            editor.selectAll(nil)
        } else {
            finishTitleEditing(save: false, restoreFocus: false)
        }
    }

    private func titleEditorFrame(for index: Int) -> NSRect? {
        let scroll = style == .grid ? gridScroll : listScroll
        let frame: NSRect?
        if style == .grid {
            frame = (grid.item(at: IndexPath(item: index, section: 0)) as? HistoryCard)?.titleEditorFrame(in: contentArea)
        } else {
            frame = (timeline.view(atColumn: 0, row: index, makeIfNecessary: false) as? HistoryCell)?
                .titleEditorFrame(in: contentArea)
        }
        let viewport = scroll.contentView.convert(scroll.contentView.bounds, to: contentArea)
        guard let frame, frame.width > 0, viewport.contains(frame) else { return nil }
        return frame
    }

    private func updateTitleEditorPosition() {
        guard !switchingWindow, let edit = titleEdit else { return }
        guard let index = entries.firstIndex(where: { $0.id == edit.entry.id }),
              let frame = titleEditorFrame(for: index) else {
            finishTitleEditing(save: true)
            return
        }
        edit.field.frame = frame
    }

    private func finishTitleEditing(save: Bool, restoreFocus: Bool = true) {
        guard let edit = titleEdit else { return }
        let title = proposedTitle(edit)
        let refreshNeeded = titleEditNeedsRefresh
        titleEdit = nil
        if window?.isKeyWindow == true { updateCandidateModifiers(NSEvent.modifierFlags) }
        titleEditNeedsRefresh = false
        edit.field.delegate = nil
        if restoreFocus, edit.field.currentEditor() != nil {
            window?.makeFirstResponder(style == .grid ? grid : timeline)
        }
        edit.field.removeFromSuperview()
        if save, !title.isEmpty, title != edit.entry.title.trimmingCharacters(in: .whitespacesAndNewlines) {
            edit.save(title)
        } else if refreshNeeded {
            refresh()
        }
    }

    private func proposedTitle(_ edit: TitleEdit) -> String {
        (edit.field.currentEditor()?.string ?? edit.field.stringValue).trimmingCharacters(in: .whitespacesAndNewlines)
    }

    private func candidateDigit(for event: NSEvent) -> Int? {
        let text = event.characters(byApplyingModifiers: []) ?? event.charactersIgnoringModifiers
        if let digit = text.flatMap(Int.init), (0...9).contains(digit) { return digit }
        return ClipboardShortcut.candidateDigits[event.keyCode]
    }

    private func panelShortcutAction(keyCode: UInt16, modifiers: NSEvent.ModifierFlags) -> PanelShortcutAction? {
        guard keyCode != UInt16(kVK_Return), keyCode != UInt16(kVK_ANSI_KeypadEnter),
              keyCode != UInt16(kVK_Escape) else { return nil }
        let chord = ClipboardShortcut(keyCode: keyCode, modifiers: modifiers.rawValue)
        if let action = PanelShortcutAction.allCases.first(where: { panelShortcuts[$0] == chord }) { return action }
        return PanelShortcutAction.allCases.first {
            panelShortcuts[$0] == $0.defaultShortcut && $0.legacyShortcut == chord
        }
    }

    func handleKey(_ event: NSEvent) -> NSEvent? {
        guard !choosingCollection, sharingPicker == nil else { return event }
        if event.isARepeat, event.keyCode == consumedKey { return nil }
        if !event.isARepeat { consumedKey = nil }
        let modifiers = event.modifierFlags.intersection([.command, .option, .shift, .control])
        let commandKey: String? = modifiers.contains(.command)
            ? (modifiers == .command ? event.characters : event.characters(byApplyingModifiers: .command))?.lowercased()
            : nil
        if mode == .standalone, modifiers == .command, commandKey == "w" {
            window?.performClose(nil)
            return nil
        }
        let editing = window?.firstResponder as? NSTextView
        if editing?.hasMarkedText() == true { return event }
        let formatModifier = temporaryPlainTextModifier.flags
        let candidate = matchesCandidateModifiers(modifiers) ? candidateDigit(for: event) : nil
        let panelAction = candidate == nil ? panelShortcutAction(keyCode: event.keyCode, modifiers: modifiers) : nil
        if let edit = titleEdit {
            switch event.keyCode {
            case 53:
                consumedKey = event.keyCode
                finishTitleEditing(save: false)
                return nil
            case 36, 76:
                consumedKey = event.keyCode
                if proposedTitle(edit).isEmpty { NSSound.beep() }
                else { finishTitleEditing(save: true) }
                return nil
            default:
                guard panelAction != nil else { return event }
                finishTitleEditing(save: true)
            }
        }
        if pendingDeletion != nil {
            if candidate != nil { return nil }
            switch event.keyCode {
            case 53:
                consumedKey = event.keyCode
                cancelDeletion()
                return nil
            case 36, 76:
                consumedKey = event.keyCode
                if modifiers.isEmpty, window?.firstResponder === confirmDeletionButton {
                    confirmDeletion()
                } else {
                    cancelDeletion()
                }
                return nil
            case 48 where modifiers.isEmpty && window?.firstResponder === cancelDeletionButton:
                window?.makeFirstResponder(confirmDeletionButton)
                return nil
            case 48 where modifiers == .shift && window?.firstResponder === confirmDeletionButton:
                window?.makeFirstResponder(cancelDeletionButton)
                return nil
            case 49 where focusesDeletionButton && modifiers.isEmpty:
                consumedKey = event.keyCode
                return event
            default:
                break
            }
        }
        let switchesTextFormat = temporaryPlainTextModifier.isHeld(in: modifiers)
        let format = switchesTextFormat ? defaultTextPasteFormat.toggled : defaultTextPasteFormat
        let pasteAction = ClipAction.pasteUsingTextFormat(format)
        if let number = candidate {
            let index = number == 0 ? 9 : number - 1
            pasteFromKeyboard(pasteAction, index: index, keyCode: event.keyCode)
            return nil
        }
        let copyModifiers = modifiers == .command || modifiers == NSEvent.ModifierFlags.command.union(formatModifier)
        if copyModifiers, editing == nil, commandKey == "c" {
            flushSearch()
            perform(.copyUsingTextFormat(format))
            return nil
        }
        if let panelAction {
            if panelAction == .jumpToCollection || panelAction == .resetHistory { consumedKey = event.keyCode }
            performNavigation(.panel(panelAction))
            return nil
        }
        if modifiers == .command {
            if switchesTextFormat, event.keyCode == 36 || event.keyCode == 76 {
                pasteFromKeyboard(pasteAction, keyCode: event.keyCode)
                return nil
            }
            if let command = HistoryNavigation.arrow(event.keyCode) {
                if openingCapture != nil, event.keyCode == UInt16(kVK_UpArrow) || event.keyCode == UInt16(kVK_DownArrow) {
                    consumedKey = event.keyCode
                }
                performNavigation(command)
                return nil
            }
            if let command = commandKey.flatMap(HistoryItemCommand.init(rawValue:)) {
                consumedKey = event.keyCode
                performNavigation(.item(command))
                return nil
            }
            switch commandKey {
            case "/":
                consumedKey = event.keyCode
                toggleStatusBar()
            case "f": window?.makeFirstResponder(search)
            case "a" where editing == nil: selectAllClips()
            case "v" where canPasteSelectedClip:
                consumedKey = event.keyCode
                confirmSelection(returnPasteAction(modifiers: []))
            case "n": perform(.newText)
            case "s":
                flushSearch()
                if selectedEntries().count == 1, selectedEntries().first?.kind != .file { perform(.saveFile) }
            case "z" where editing == nil && deletedCount > 0: undoDelete()
            case ",": perform(.preferences)
            default: return event
            }
            return nil
        }

        let editingSearch = editing != nil || window?.firstResponder === search
        if let scroll = HistoryResultNavigation.scrollKey(event.keyCode) {
            guard modifiers.isEmpty, !editingSearch || searchText.isEmpty else { return event }
            performResultNavigation(scroll)
            return nil
        }
        let key = event.characters?.lowercased()
        let vim = vimNavigation && !editingSearch && modifiers.isEmpty
        if vim, key == "h" || key == "l" {
            stepCollection(by: key == "h" ? -1 : 1)
            return nil
        }
        if vim, key == "/" {
            window?.makeFirstResponder(search)
            (search.currentEditor() as? NSTextView)?.moveToEndOfDocument(nil)
            return nil
        }
        let gridFocus = style == .grid && !editingSearch && window?.firstResponder !== sidebar
        let navigation: Int
        if vim, key == "j" || key == "k" {
            navigation = key == "j" ? 1 : -1
        } else if modifiers.contains(.control), let character = event.charactersIgnoringModifiers {
            navigation = character == "n" ? 1 : character == "p" ? -1 : 0
        } else {
            switch Int(event.keyCode) {
            case kVK_DownArrow: navigation = gridFocus ? gridColumns : 1
            case kVK_UpArrow: navigation = gridFocus ? -gridColumns : -1
            case kVK_LeftArrow, kVK_RightArrow:
                guard gridFocus, modifiers.isEmpty || modifiers == .shift else { return event }
                navigation = Int(event.keyCode) == kVK_LeftArrow ? -1 : 1
            default: navigation = 0
            }
        }
        if navigation != 0 {
            performResultNavigation(.step(offset: navigation, extending: modifiers.contains(.shift)))
            return nil
        }

        switch event.keyCode {
        case 36, 76:
            pasteFromKeyboard(returnPasteAction(modifiers: modifiers), keyCode: event.keyCode)
        case 53:
            if !searchText.isEmpty && editing != nil {
                openingQueryDidChange()
                searchText = ""
                resetViewport()
                refresh()
            } else if mode == .panel {
                dismiss()
            } else {
                return event
            }
        case 49 where editing == nil,
             49 where modifiers.isEmpty && searchText.isEmpty && editing === search.currentEditor():
            consumedKey = event.keyCode
            if openingCapture != nil, onPreviewSelectionChange == nil {
                openingCapture?.paste = nil
                openingCapture?.requestsPreview.toggle()
            } else {
                flushSearch()
                perform(.preview)
            }
        case 51 where editing == nil, 117 where editing == nil:
            flushSearch()
            perform(.delete)
        default:
            if editing == nil, window?.firstResponder !== sidebar,
               !modifiers.contains(.control), !modifiers.contains(.command),
               let characters = event.characters, !characters.isEmpty,
               characters.unicodeScalars.allSatisfy({ !CharacterSet.controlCharacters.contains($0)
                   && !(0xf700...0xf747).contains($0.value) }) {
                window?.makeFirstResponder(search)
                if let editor = search.currentEditor() as? NSTextView { editor.keyDown(with: event); return nil }
            }
            return event
        }
        return nil
    }

    @objc func navigateFromMenu(_ sender: HistoryNavigationItem) {
        guard validateMenuItem(sender) else { return }
        performNavigation(sender.command)
    }

    // The Edit menu's Paste command belongs to the field editor while typing.
    // Use the selection count here so menu validation never fetches off-page entries.
    private var canPasteSelectedClip: Bool {
        guard let window, window.attachedSheet == nil, !choosingCollection, sharingPicker == nil,
              titleEdit == nil, pendingDeletion == nil, hasReadyResults,
              (unloadedSelection?.count ?? selectionRange.count) == 1 else { return false }
        return style == .grid ? window.firstResponder === grid : window.firstResponder === timeline
    }

    @objc(paste:) func pasteSelectedClip(_ sender: Any?) {
        guard window?.isKeyWindow == true, canPasteSelectedClip else { return }
        confirmSelection(returnPasteAction(modifiers: []))
    }

    private var singleSelectedEntry: ClipSummary? {
        guard hasReadyResults, (unloadedSelection?.count ?? selectionRange.count) == 1 else { return nil }
        return firstSelectedEntry
    }

    private func performNavigation(_ command: HistoryNavigation) {
        if case .item = command, pendingDeletion != nil { return }
        cancelDeletion()
        switch command {
        case .statusBar: toggleStatusBar()
        case .item(let item):
            flushSearch()
            guard let entry = singleSelectedEntry, let action = item.action(for: entry.kind) else { return }
            onAction?(action, [entry])
        case .panel(.nextCollection): stepCollection(by: 1)
        case .panel(.previousCollection): stepCollection(by: -1)
        case .panel(.jumpToCollection): showCollectionMenu()
        case .panel(.resetHistory):
            navigate(sections.first?.filter ?? .all)
            sidebar.scrollRowToVisible(0)
            window?.makeFirstResponder(search)
        case .first, .last:
            let index = command == .first ? 0 : sections.count - 1
            if sections.indices.contains(index) { chooseCollection(sections[index].filter, focusSearch: false) }
        case .top, .bottom:
            performResultNavigation(.boundary(fromEnd: command == .bottom))
        }
    }

    private func performResultNavigation(_ command: HistoryResultNavigation) {
        if let count = openingCapture?.navigation.count {
            openingCapture?.paste = nil
            if count < pageSize { openingCapture?.navigation.append(command) }
            return
        }
        switch command {
        case .step(let offset, let extending): navigateResults(by: offset, extending: extending)
        case .boundary(let fromEnd): jumpToResultBoundary(fromEnd: fromEnd)
        case .page(let forward):
            flushSearch()
            let scroll = style == .grid ? gridScroll : listScroll
            window?.contentView?.layoutSubtreeIfNeeded()
            // Load before scrolling if a page would cross the current data boundary.
            let viewport = scroll.documentVisibleRect
            if needsMore, loadedFromEnd != forward, let bounds = scroll.documentView?.bounds,
               forward ? bounds.maxY - viewport.maxY <= viewport.height : viewport.minY - bounds.minY <= viewport.height {
                loadMoreIfNeeded(atPageBoundary: true)
                window?.contentView?.layoutSubtreeIfNeeded()
            }
            if forward { scroll.pageDown(nil) } else { scroll.pageUp(nil) }
        }
    }

    private func stepCollection(by offset: Int) {
        guard let index = sections.firstIndex(where: { $0.filter == filter }) else { return }
        let next = (index + offset + sections.count) % sections.count
        chooseCollection(sections[next].filter, focusSearch: false)
    }

    private func jumpToResultBoundary(fromEnd: Bool) {
        // Finish any pending search first so its selection follows ordinary search behavior.
        flushSearch()
        if fromEnd != loadedFromEnd, loadedFromEnd || needsMore {
            refresh(maximumVisible: pageSize, fromEnd: fromEnd, preservingUnloadedSelection: true)
        }
        let scroll = style == .grid ? gridScroll : listScroll
        let clip = scroll.contentView
        refreshing = true
        defer { refreshing = false }
        window?.contentView?.layoutSubtreeIfNeeded()
        guard let bounds = scroll.documentView?.bounds else { return }
        let y = fromEnd ? bounds.maxY - clip.bounds.height : bounds.minY
        let destination = NSRect(origin: NSPoint(x: clip.bounds.minX, y: y), size: clip.bounds.size)
        clip.scroll(to: clip.constrainBoundsRect(destination).origin)
        scroll.reflectScrolledClipView(clip)
    }

    func moveQuickPreviewSelection(by offset: Int) -> Bool {
        guard offset == -1 || offset == 1, window?.isVisible == true, window?.attachedSheet == nil,
              openingCapture == nil, titleEdit == nil, pendingDeletion == nil else { return false }
        return navigateResults(by: offset, extending: false, fromQuickPreview: true)
    }

    func confirmQuickPreviewSelection(modifiers: NSEvent.ModifierFlags) -> Bool {
        guard let window, window.isVisible, window.attachedSheet == nil, let onAction,
              openingCapture == nil, titleEdit == nil, pendingDeletion == nil,
              modifiers != .command || temporaryPlainTextModifier.isHeld(in: modifiers) else { return false }
        flushSearch()
        let selected = selectedEntries()
        guard !selected.isEmpty else { return false }
        // Restore the picker focus before using its ordinary paste and manual-handoff paths.
        window.makeKey()
        onAction(returnPasteAction(modifiers: modifiers), orderedForDocumentPaste(selected))
        return true
    }

    private func returnPasteAction(modifiers: NSEvent.ModifierFlags) -> ClipAction {
        if modifiers.contains(.shift), temporaryPlainTextModifier != .shift { return .pasteUsingTextFormat(.plainText) }
        let format = temporaryPlainTextModifier.isHeld(in: modifiers) ? defaultTextPasteFormat.toggled : defaultTextPasteFormat
        return .pasteUsingTextFormat(format)
    }

    @discardableResult
    private func navigateResults(by offset: Int, extending: Bool, fromQuickPreview: Bool = false) -> Bool {
        flushSearch()
        let previewID = fromQuickPreview ? firstSelectedEntry?.id : nil
        func currentRow() -> Int? {
            if let id = previewID ?? keyboardSelectionRange?.leadID {
                if let row = entries.firstIndex(where: { $0.id == id }) { return row }
                if previewID != nil { return nil }
            }
            return selectionOrder.last
        }
        if let selected = currentRow(), loadedFromEnd == (offset < 0), !entries.indices.contains(selected + offset) {
            loadMoreIfNeeded(atPageBoundary: true)
        }
        let current = currentRow()
        let row: Int
        if let current {
            // An arrow in the first or last grid row must not jump to another column.
            row = entries.indices.contains(current + offset) ? current + offset : current
        } else if unloadedSelection != nil, let visibleRows {
            row = offset > 0 ? visibleRows.lowerBound : visibleRows.upperBound - 1
        } else {
            row = 0
        }
        guard entries.indices.contains(row) else { return false }
        if !fromQuickPreview { window?.makeFirstResponder(style == .grid ? grid : timeline) }
        if extending {
            extendKeyboardSelection(from: current ?? row, to: row)
        } else {
            keyboardSelectionRange = nil
            select(IndexSet(integer: row), scrollTo: row)
        }
        if loadedFromEnd ? row < 4 : row >= entries.count - 4 { loadMoreIfNeeded() }
        return true
    }

    private func extendKeyboardSelection(from current: Int, to row: Int) {
        let startingRow = entries.indices.contains(current) ? current : row
        let currentID = entries[startingRow].id
        let newID = entries[row].id
        let savedRange = keyboardSelectionRange.flatMap { range in
            range.leadID == currentID ? range : nil
        }
        let anchor = savedRange.flatMap { range in entries.firstIndex { $0.id == range.anchorID } }
        var range = (anchor == nil ? nil : savedRange) ?? KeyboardSelectionRange(
            anchorID: currentID, leadID: currentID, originalIDs: Set(selectedEntryIDs))
        let anchorRow = anchor ?? startingRow
        var extended = selectionRange
        var carried = unloadedSelection
        // A vertical grid step can add or remove several items, or cross the anchor.
        let span = min(anchorRow, row)...max(anchorRow, row)
        for index in min(startingRow, row)...max(startingRow, row) {
            let id = entries[index].id
            if span.contains(index) {
                extended.insert(index)
                if let ids = carried, !ids.contains(id) { carried?.append(id) }
            } else if !range.originalIDs.contains(id) {
                extended.remove(index)
                carried?.removeAll { $0 == id }
            }
        }
        range.leadID = newID
        keyboardSelectionRange = range
        select(extended, scrollTo: row, unloadedIDs: carried)
    }

    private func pasteFromKeyboard(_ action: ClipAction, index: Int? = nil, keyCode: UInt16) {
        if openingCapture != nil {
            openingCapture?.requestsPreview = false
            openingCapture?.paste = (action, index)
            consumedKey = keyCode
            return
        }
        flushSearch()
        if let index {
            if let entry = candidateEntry(at: index) { onAction?(action, [entry]) }
        } else {
            confirmSelection(action)
        }
    }

    private func selectAllClips() {
        flushSearch()
        let matches = needsMore ? (onQueryAll?(filter, searchText) ?? entries) : entries
        if matches.count > Self.maximumBatchSelection {
            guard let window else { return }
            let alert = NSAlert()
            alert.messageText = uiText("More than 10,000 clips match")
            alert.informativeText = uiText("Narrow your search or choose a smaller collection to select the entire result.")
            alert.beginSheetModal(for: window)
            return
        }
        if matches != entries || loadedFromEnd {
            render(matches, for: currentQuery, maximumVisible: matches.count)
        }
        keyboardSelectionRange = nil
        select(IndexSet(integersIn: entries.indices))
    }

    private func flushSearch() {
        guard currentQuery != renderedQuery else { return }
        refresh()
    }

    private func cancelSearch() {
        searchGeneration &+= 1
        searchTask?.cancel()
        searchRequest?.cancel()
        countRequest?.cancel()
        countRequest = nil
        searchTask = nil
        searchRequest = nil
    }

    private func perform(_ action: ClipAction) {
        if case .rename = action {
            flushSearch()
        } else {
            finishTitleEditing(save: true)
        }
        onAction?(action, selectedEntries())
    }

    private func confirmSelection(_ action: ClipAction) {
        guard hasReadyResults else { return }
        finishTitleEditing(save: true)
        let selected = orderedForDocumentPaste(selectedEntries())
        if !selected.isEmpty { onAction?(action, selected) }
    }

    @objc private func activateSelection() {
        activateCandidate(at: timeline.clickedRow)
    }

    func activateCandidate(at row: Int) {
        guard hasReadyResults, entries.indices.contains(row) else { return }
        if !selectionRange.contains(row) {
            keyboardSelectionRange = nil
            select(IndexSet(integer: row))
        }
        confirmSelection(returnPasteAction(modifiers: NSApp.currentEvent?.modifierFlags ?? NSEvent.modifierFlags))
    }
    @objc private func openClipboardPermissions() { perform(.clipboardPermissions) }
    @objc private func undoDelete() {
        cancelDeletion()
        perform(.undoDelete)
    }

    @objc private func cancelDeletion() {
        guard pendingDeletion != nil else { return }
        clearDeletionConfirmation()
        updateFooter()
    }

    @objc private func confirmDeletion() {
        guard let request = pendingDeletion, matchesDeletionSelection(request), window?.isVisible == true else {
            cancelDeletion()
            return
        }
        let selection = selectedEntries()
        cancelDeletion()
        request.confirm(selection)
    }

    @objc private func activateCard(_ gesture: NSClickGestureRecognizer) {
        guard let index = grid.indexPathForItem(at: gesture.location(in: grid)) else { return }
        activateCandidate(at: index.item)
    }

    private func updateModeControls() {
        let isStandalone = mode == .standalone
        if let root = window?.contentView as? NSVisualEffectView {
            root.material = isStandalone ? .windowBackground : .popover
            root.wantsLayer = true
            let radius: CGFloat
            if #available(macOS 26, *) { radius = 16 } else { radius = 10 }
            root.layer?.cornerCurve = .continuous
            root.layer?.cornerRadius = isStandalone ? 0 : radius
            root.layer?.masksToBounds = !isStandalone
        }
        updateSidebarLayout()
        toolbarTop?.constant = isStandalone ? 33 : 13
        updateWindowPin()
        updateFooter()
    }

    private func updateSidebarLayout() {
        let isStandalone = mode == .standalone
        let showsSidebar = isStandalone || showsFloatingSidebar
        sidebarContainer?.isHidden = !showsSidebar
        if showsSidebar {
            contentLeadingCollapsed?.isActive = false
            contentLeadingExpanded?.isActive = true
        } else {
            contentLeadingExpanded?.isActive = false
            contentLeadingCollapsed?.isActive = true
        }
    }

    @objc private func toggleCollectionsSidebar() {
        guard mode == .panel else { return }
        let viewport = panelSnapshot()
        showsFloatingSidebar.toggle()
        if !showsFloatingSidebar, let focused = window?.firstResponder as? NSView,
           let sidebarContainer, focused.isDescendant(of: sidebarContainer) {
            window?.makeFirstResponder(search)
        }
        updateSidebarLayout()
        if style == .grid { grid.collectionViewLayout?.invalidateLayout() }
        if let viewport { restoreViewport(viewport, restoresSelection: false) }
        updateTitleEditorPosition()
        scheduleCandidateShortcutsUpdate()
    }

    private func updateWindowPin() {
        let isStandalone = mode == .standalone
        let pinned = isStandalone ? standaloneFloats : staysVisible
        let showPin = isStandalone || showsPinButton || pinned
        let label = showPin ? (isStandalone ? uiText("Keep Above Other Windows") : uiText("Keep Window Open"))
            : uiText("Open as Separate Window")
        let symbol = showPin ? (pinned ? "pin.fill" : "pin") : "square.on.square"
        modeButton.image = glyph(symbol, label).withSymbolConfiguration(.init(pointSize: 16, weight: .regular))
        modeButton.toolTip = label
        modeButton.setAccessibilityLabel(label)
        modeButton.contentTintColor = pinned ? .controlAccentColor : nil
        modeButton.action = showPin ? #selector(togglePin) : #selector(requestModeChange)
        if isStandalone { window?.level = pinned ? .floating : .normal }
    }

    @objc private func togglePin() {
        if mode == .standalone { standaloneFloats.toggle() }
        else { staysVisible.toggle() }
        updateWindowPin()
    }

    @objc private func requestModeChange() {
        onSwitchMode?()
    }

    @objc private func toggleStatusBar() {
        hidesStatusBar.toggle()
        onStatusBarChange?(hidesStatusBar)
        window?.contentView?.layoutSubtreeIfNeeded()
        scheduleCandidateShortcutsUpdate()
    }

    func layoutMenu() -> NSMenu {
        let menu = NSMenu()
        for choice in HistoryPanelStyle.allCases {
            let option = menu.addItem(withTitle: choice.title, action: #selector(chooseLayout(_:)), keyEquivalent: "")
            option.target = self
            option.representedObject = choice.rawValue
        }
        return menu
    }

    @objc private func chooseLayout(_ sender: NSMenuItem) {
        guard let key = sender.representedObject as? String, let layout = HistoryPanelStyle(rawValue: key) else { return }
        finishTitleEditing(save: true)
        onStyleChange?(layout)
        guard openingCapture == nil else { return }
        // A layout change returns to the first page. Do not keep a paste target
        // from a page that is no longer visible.
        resetViewport()
        refresh(maximumVisible: pageSize, fromEnd: false)
        jumpToResultBoundary(fromEnd: false)
    }

    @objc private func showLayouts(_ sender: NSButton) {
        popUpToolbarMenu(layoutMenu(), from: sender)
    }

    var onStyleChange: ((HistoryPanelStyle) -> Void)?

    private func glyph(_ name: String, _ description: String) -> NSImage {
        NSImage(systemSymbolName: name, accessibilityDescription: description)
            ?? NSImage(size: NSSize(width: 14, height: 14))
    }

    func historyToolsMenu() -> NSMenu {
        let menu = NSMenu(title: uiText("More Actions"))
        func add(_ title: String, _ action: Selector, checked: Bool = false) {
            let command = menu.addItem(withTitle: title, action: action, keyEquivalent: "")
            command.target = self
            command.state = checked ? .on : .off
        }
        if mode == .panel {
            add(uiText("Open as Separate Window"), #selector(requestModeChange))
            add(uiText("Keep Window Open"), #selector(togglePin), checked: staysVisible)
            add(showsFloatingSidebar ? uiText("Hide Collections Sidebar") : uiText("Show Collections Sidebar"),
                #selector(toggleCollectionsSidebar))
        } else {
            add(uiText("Show Floating History"), #selector(requestModeChange))
        }
        add(uiText("Show Status Bar"), #selector(toggleStatusBar), checked: !hidesStatusBar)
        if hidesStatusBar { menu.addItem(submenu(uiText("Switch History View"), layoutMenu())) }
        menu.addItem(.separator())
        add(uiText("Find a Collection…"), #selector(showCollectionPicker))
        add(uiText("Show Rich Text, Files and Colors"), #selector(toggleExtraFilters), checked: showsExtraFilters)
        if let sort = timeSortItem(for: filter) { menu.addItem(sort) }
        menu.addItem(.separator())
        menu.addItem(importTextItem(for: filter))
        menu.addItem(item(uiText("Import Archive…"), .importArchive))
        menu.addItem(item(uiText("Import from PasteNow…"), .importPasteNow))
        menu.addItem(item(uiText("Export Archive…"), .export))
        menu.addItem(item(uiText("Export for PasteNow…"), .exportPasteNow))
        menu.addItem(.separator())
        menu.addItem(item(uiText("Clear Current Clipboard…"), .clearClipboard))
        menu.addItem(item(uiText("Clear Unpinned History…"), .clear))
        return menu
    }

    @objc private func showActions(_ sender: NSButton) {
        let tools = historyToolsMenu()
        popUpToolbarMenu(makeActionsMenu?(tools) ?? tools, from: sender)
    }

    @objc private func showAddList(_ sender: NSButton) {
        popUpToolbarMenu(addMenu(), from: sender)
    }

    private func popUpToolbarMenu(_ menu: NSMenu, from sender: NSButton) {
        guard prepareCollectionPicker() else { return }
        activeCollectionMenu = menu
        if let event = NSApp.currentEvent, event.window === sender.window,
           event.type == .leftMouseUp || event.type == .leftMouseDown {
            NSMenu.popUpContextMenu(menu, with: event, for: sender)
        } else {
            menu.popUp(positioning: nil, at: NSPoint(x: 0, y: sender.bounds.maxY + 3), in: sender)
        }
        if activeCollectionMenu === menu { activeCollectionMenu = nil }
        dismissIfFocusLeft()
    }

    private func chooseCollection(_ target: HistoryFilter, focusSearch: Bool = true) {
        guard !searchHasMarkedText, let index = sections.firstIndex(where: { $0.filter == target }) else { return }
        if target != filter { navigate(target, search: transientLinkQuery == nil ? searchText : "") }
        sidebar.scrollRowToVisible(index)
        if focusSearch { window?.makeFirstResponder(search) }
    }

    private func closeCollectionPicker() {
        activeCollectionMenu?.cancelTrackingWithoutAnimation()
        activeCollectionMenu = nil
        collectionPopover?.close()
    }

    private func prepareCollectionPicker() -> Bool {
        guard let window, window.isVisible, window.attachedSheet == nil, !choosingCollection, sharingPicker == nil,
              (window.firstResponder as? NSTextView)?.hasMarkedText() != true, !searchHasMarkedText else { return false }
        cancelDeletion()
        finishTitleEditing(save: true)
        // Tracking a menu can leave the panel key. Invalidate an older quick
        // paste even if it completes after the menu closes.
        keyboardFocusVersion &+= 1
        discardQueuedOpeningInput()
        return true
    }

    @objc private func showCollectionMenu() {
        guard prepareCollectionPicker(), let window else { return }
        let menu = HistoryCollectionMenu(sections: sections)
        activeCollectionMenu = menu
        let point = NSPoint(x: collectionStrip.bounds.minX, y: collectionStrip.bounds.midY)
        menu.popUp(positioning: nil, at: point, in: collectionStrip)
        guard activeCollectionMenu === menu else { return }
        activeCollectionMenu = nil
        if let target = menu.selectedFilter, self.window === window, window.isVisible {
            chooseCollection(target)
        }
        dismissIfFocusLeft()
    }

    @objc private func showCollectionPicker() {
        // A toolbar menu sends its action before popUpContextMenu returns.
        activeCollectionMenu = nil
        guard prepareCollectionPicker() else { return }
        let popover = NSPopover()
        let picker = HistoryCollectionPicker(sections: sections, current: filter)
        picker.onChoose = { [weak self, weak popover] target in
            popover?.close()
            self?.chooseCollection(target)
        }
        picker.onCancel = { [weak popover] in popover?.close() }
        popover.contentViewController = picker
        popover.behavior = .transient
        popover.animates = false
        popover.delegate = self
        collectionPopover = popover
        popover.show(relativeTo: collectionPickerButton.bounds, of: collectionPickerButton, preferredEdge: .minY)
    }

    func popoverDidClose(_ notification: Notification) {
        guard let popover = notification.object as? NSPopover, popover === collectionPopover else { return }
        collectionPopover = nil
        dismissIfFocusLeft()
    }

    var newTextListID: Int64? {
        guard case .list(let id) = filter, acceptsCollectionEntries(filter) else { return nil }
        return id
    }

    func addMenu() -> NSMenu {
        let menu = NSMenu()
        menu.addItem(item(uiText("New Text Clip…"), .newText))
        menu.addItem(.separator())
        populateAddMenu(menu)
        return menu
    }

    private func populateAddMenu(_ menu: NSMenu) {
        menu.addItem(item(uiText("New Collection…"), .newList))
        menu.addItem(item(uiText("New Smart Collection…"), .newSmartList))
        if collectionLayout.defaults.count != DefaultSmartList.allCases.count ||
            collectionLayout.pinnedName == nil || !collectionLayout.showsAll {
            menu.addItem(.separator())
            menu.addItem(item(uiText("Restore Missing Collections"), .restoreCollections))
        }
    }

    private func timeSortItem(for filter: HistoryFilter) -> NSMenuItem? {
        switch filter {
        case .pinned:
            guard pinnedSortMode == .manual else { return nil }
        case .list(let id):
            guard lists.contains(where: { $0.id == id && $0.rule == nil && $0.sortMode == .manual }) else { return nil }
        default:
            return nil
        }
        return item(uiText("Sort by Time"), .sortListByTime(filter))
    }

    private func importTextItem(for filter: HistoryFilter, title: String = uiText("Import Text Lines…")) -> NSMenuItem {
        item(title, .importTextFile(acceptsCollectionEntries(filter) ? filter : .all))
    }

    private func item(_ title: String, _ action: ClipAction, key: String = "") -> NSMenuItem {
        let menuItem = ActionMenuItem(title: title, action: #selector(handleMenuItem(_:)), keyEquivalent: key)
        menuItem.target = self
        menuItem.clipAction = action
        return menuItem
    }

    @objc private func handleMenuItem(_ sender: ActionMenuItem) {
        if let action = sender.clipAction { perform(action) }
    }

    private func entryMenu() -> NSMenu {
        let menu = NSMenu()
        populateEntryMenu(menu)
        return menu
    }

    @discardableResult
    func selectContextTarget(at row: Int) -> Bool {
        guard hasReadyResults, entries.indices.contains(row) else { return false }
        if (unloadedSelection?.count ?? selectionRange.count) <= 1 && !selectionRange.contains(row) {
            keyboardSelectionRange = nil
            select(IndexSet(integer: row))
        }
        return true
    }

    private func submenu(_ title: String, _ menu: NSMenu) -> NSMenuItem {
        let parent = NSMenuItem(title: title, action: nil, keyEquivalent: "")
        parent.submenu = menu
        return parent
    }

    private func formatMenu(pasting: Bool, single: Bool, paths: Bool, link: Bool,
                            styles: [PlainTextListStyle]) -> NSMenuItem {
        let menu = NSMenu()
        if single || pasting {
            let alternate = defaultTextPasteFormat.toggled
            let title = alternate == .plainText ? uiText("Plain Text") : uiText("Original Text")
            let action: ClipAction = pasting ? .pasteUsingTextFormat(alternate) : .copyUsingTextFormat(alternate)
            let choice = item(title, action)
            if pasting && temporaryPlainTextModifier != .off {
                choice.keyEquivalent = "\r"
                choice.keyEquivalentModifierMask = temporaryPlainTextModifier.flags
            }
            menu.addItem(choice)
        }
        if paths { menu.addItem(item(uiText("Full Path"), pasting ? .pastePath : .copyPath)) }
        if single {
            if link { menu.addItem(item("Markdown", pasting ? .pasteMarkdown : .copyMarkdown)) }
            if !styles.isEmpty { menu.addItem(.separator()) }
            for style in styles {
                let label: String
                switch style {
                case .withoutBullet: label = uiText("Remove List Markers")
                case .dash: label = uiText("Plain Text with – Bullets")
                case .star: label = uiText("Plain Text with * Bullets")
                case .numbered: label = uiText("Plain Text with Numbering")
                }
                menu.addItem(item(label, pasting ? .pasteTextList(style) : .copyTextList(style)))
            }
            if !pasting {
                menu.addItem(.separator())
                menu.addItem(item(uiText("Copy Link to Clip"), .copyLink))
                menu.addItem(item(uiText("Share Clip Link…"), .shareLink))
            }
        }
        return submenu(pasting ? uiText("Paste As") : uiText("Copy As"), menu)
    }

    private func populateEntryMenu(_ menu: NSMenu) {
        guard hasReadyResults else { return }
        populateEntryMenu(menu, selected: selectedEntries(), target: pasteTarget?.localizedName,
                          option: NSEvent.modifierFlags.contains(.option))
    }

    func populateEntryMenu(_ menu: NSMenu, selected: [ClipSummary], target: String?, option: Bool) {
        guard let first = selected.first else { return }
        let single = selected.count == 1
        let paths = selected.allSatisfy { $0.kind == .file }
        let styles = single ? onTextListStyles?(first) ?? [] : []
        let count = Int64(selected.count)
        if mode == .panel, pastesSelection, let target, !target.isEmpty {
            let title = single ? uiText("Paste to “%@”", target) : uiText("Paste %lld Items to “%@”", count, target)
            let paste = item(title, .paste, key: "\r")
            paste.keyEquivalentModifierMask = []
            menu.addItem(paste)
            menu.addItem(formatMenu(pasting: true, single: single, paths: paths, link: first.kind == .link, styles: styles))
        }
        menu.addItem(item(single ? uiText("Copy") : uiText("Copy %lld Items", count), .copy, key: "c"))
        if single || paths {
            menu.addItem(formatMenu(pasting: false, single: single, paths: paths, link: first.kind == .link, styles: styles))
        }
        menu.addItem(.separator())
        if single {
            if first.kind == .image {
                menu.addItem(item(uiText("Save Image…"), .saveFile, key: "s"))
                menu.addItem(item(uiText("Edit Image…"), .editImage, key: "e"))
                menu.addItem(.separator())
            }
            if HistoryItemCommand.open.action(for: first.kind) != nil {
                if first.kind == .file { menu.addItem(item(uiText("Show in Finder"), .revealInFinder)) }
                let open = HistoryNavigationItem(.item(.open))
                open.target = self
                menu.addItem(open)
                menu.addItem(.separator())
            }
            menu.addItem(item(first.hasCustomTitle ? uiText("Edit Title") : uiText("Add Title"), .rename, key: "t"))
            if first.kind.canEditText {
                menu.addItem(item(uiText("Save Text…"), .saveFile, key: "s"))
                menu.addItem(item(uiText("Edit Text…"), .edit, key: "e"))
            } else if first.kind == .other {
                menu.addItem(item(uiText("Save to File…"), .saveFile, key: "s"))
            }
        }
        let addTo = NSMenu()
        let memberships = lists.contains { $0.rule == nil } ? onMemberships?(selected.map(\.id)) ?? [:] : [:]
        let pins = selected.filter(\.isPinned).count
        let none = item(uiText("None"), .clearMemberships)
        none.state = memberships.isEmpty && pins == 0 ? .on : .off
        none.toolTip = uiText("Unpin and remove from all regular collections. Keep the clips in history.")
        addTo.addItem(none)
        addTo.addItem(.separator())
        let regular = Set(lists.lazy.filter { $0.rule == nil }.map(\.id))
        for section in sections {
            let entry: NSMenuItem
            let included: Int
            switch section.filter {
            case .pinned:
                included = pins
                entry = item(section.tabTitle, .pin)
                entry.setAccessibilityLabel(section.title)
                entry.toolTip = section.title
            case .list(let id) where regular.contains(id):
                included = memberships[id] ?? 0
                entry = item(section.title, included == selected.count ? .removeFromList(id) : .addToList(id))
            default: continue
            }
            entry.state = included == 0 ? .off : included == selected.count ? .on : .mixed
            addTo.addItem(entry)
        }
        menu.addItem(submenu(uiText("Add to Collection"), addTo))
        if case .list(let id) = filter, lists.contains(where: { $0.id == id && $0.rule == nil }) {
            menu.addItem(item(uiText("Remove from Collection"), .removeFromList(id)))
        }
        if selected.contains(where: \.isHiddenFromHistory) {
            menu.addItem(item(uiText("Show in History"), .showInHistory))
        }
        if single {
            menu.addItem(item(uiText("Add Exclusion Rule…"), .addExclusions))
            if option { menu.addItem(exclusionOptions(for: first)) }
        }
        menu.addItem(.separator())
        let deleteTitle: String
        if removesFromUnsearchedHistory {
            deleteTitle = single ? uiText("Remove from History…") : uiText("Remove %lld Items from History…", count)
        } else {
            deleteTitle = single ? uiText("Delete…") : uiText("Delete %lld Items…", count)
        }
        let delete = item(deleteTitle, .delete, key: "\u{8}")
        delete.keyEquivalentModifierMask = []
        menu.addItem(delete)
        if single {
            menu.addItem(.separator())
            let preview = item(uiText("Preview"), .preview, key: " ")
            preview.keyEquivalentModifierMask = []
            menu.addItem(preview)
            menu.addItem(item(uiText("Open in Pinned Window"), .pinnedPreview))
            menu.addItem(option ? item(uiText("Export Original Data…"), .exportOriginalData)
                                : item(uiText("Share…"), .share))
        }
    }

    private func exclusionOptions(for first: ClipSummary) -> NSMenuItem {
        let exclusions = NSMenu()
        exclusions.addItem(item(uiText("Exclude Matching Content…"), .suggestExclusion(.exactMatch)))
        if first.kind == .file {
            exclusions.addItem(item(uiText("Exclude This File Extension…"), .suggestExclusion(.fileExtension)))
            exclusions.addItem(item(uiText("Exclude Files in This Folder…"), .suggestExclusion(.parentFolder)))
        } else if first.kind == .image {
            exclusions.addItem(item(uiText("Exclude All Images…"), .suggestExclusion(.allImages)))
        }
        if let bundleID = first.sourceBundleID, !bundleID.isEmpty {
            exclusions.addItem(item(uiText("Exclude Source App (%@)", first.sourceApp ?? bundleID), .excludeSourceApp))
        }
        return submenu(uiText("Exclusions"), exclusions)
    }

    static let historyEntryDragType = NSPasteboard.PasteboardType("dev.openclipboard.app.clip-id")
    private static let listDragType = HistoryCollectionStrip.collectionType

    private var dragTypes: [NSPasteboard.PasteboardType] {
        [Self.historyEntryDragType, .string, .fileURL, .URL, .tiff, .png, .rtf, .html]
    }

    private var hasSearchFilter: Bool {
        !searchText.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
    }

    var removesFromUnsearchedHistory: Bool { filter == .all && !hasSearchFilter }

    private func acceptsCollectionEntries(_ destination: HistoryFilter) -> Bool {
        switch destination {
        case .pinned: return true
        case .list(let id): return lists.contains { $0.id == id && $0.rule == nil }
        default: return false
        }
    }

    private func acceptCollectionDrop(_ info: NSDraggingInfo, into destination: HistoryFilter) -> Bool {
        guard acceptsCollectionEntries(destination) else { return false }
        if isEntryDrag(info) {
            guard let items = info.draggingPasteboard.pasteboardItems else { return false }
            let ids = items.compactMap { $0.string(forType: Self.historyEntryDragType).flatMap(Int64.init) }
            guard !ids.isEmpty, ids.count == items.count, ids.allSatisfy({ $0 > 0 }) else { return false }
            return onAddEntriesToList?(ids, destination) ?? false
        }
        return onDrop?(info.draggingPasteboard, destination, -1) ?? false
    }

    private var canReorderEntries: Bool {
        hasReadyResults && !hasSearchFilter && acceptsCollectionEntries(filter)
    }

    private func isEntryDrag(_ info: NSDraggingInfo) -> Bool {
        guard let source = info.draggingSource as? NSView else { return false }
        return source === timeline || source === grid
    }

    static func movingEntries(_ dragged: Set<Int64>, before row: Int, in entries: [Int64]) -> [Int64]? {
        guard !dragged.isEmpty, (0...entries.count).contains(row) else { return nil }
        let moving = entries.filter { dragged.contains($0) }
        guard moving.count == dragged.count else { return nil }
        let preceding = entries.prefix(row).filter { !dragged.contains($0) }.count
        var ordered = entries.filter { !dragged.contains($0) }
        ordered.insert(contentsOf: moving, at: preceding)
        return ordered
    }

    private func acceptEntryMove(_ info: NSDraggingInfo, before row: Int) -> Bool {
        guard canReorderEntries, let items = info.draggingPasteboard.pasteboardItems else { return false }
        let dragged = Set(items.compactMap { $0.string(forType: Self.historyEntryDragType).flatMap(Int64.init) })
        let current = entries.map(\.id)
        guard dragged.count == items.count,
              let ordered = Self.movingEntries(dragged, before: row, in: current) else { return false }
        return ordered == current || onReorderEntries?(filter, ordered) == true
    }

    func collectionView(_ collectionView: NSCollectionView, pasteboardWriterForItemAt indexPath: IndexPath) -> NSPasteboardWriting? {
        guard entries.indices.contains(indexPath.item) else { return nil }
        return onDrag?(entries[indexPath.item])
    }

    func collectionView(_ collectionView: NSCollectionView, validateDrop info: NSDraggingInfo,
                        proposedIndexPath indexPath: AutoreleasingUnsafeMutablePointer<NSIndexPath>,
                        dropOperation operation: UnsafeMutablePointer<NSCollectionView.DropOperation>) -> NSDragOperation {
        let internalDrag = isEntryDrag(info)
        guard !internalDrag || canReorderEntries else { return [] }
        let row = indexPath.pointee.length >= 2 ? (indexPath.pointee as IndexPath).item : entries.count
        indexPath.pointee = IndexPath(item: max(0, min(row, entries.count)), section: 0) as NSIndexPath
        operation.pointee = .before
        return internalDrag ? .move : .copy
    }

    func collectionView(_ collectionView: NSCollectionView, acceptDrop info: NSDraggingInfo,
                        indexPath: IndexPath, dropOperation: NSCollectionView.DropOperation) -> Bool {
        if isEntryDrag(info) { return acceptEntryMove(info, before: indexPath.item) }
        let row = hasReadyResults && !hasSearchFilter ? indexPath.item : -1
        return onDrop?(info.draggingPasteboard, filter, row) ?? false
    }

    func tableView(_ tableView: NSTableView, pasteboardWriterForRow row: Int) -> NSPasteboardWriting? {
        if tableView === sidebar {
            guard sections.indices.contains(row) else { return nil }
            let item = NSPasteboardItem()
            item.setString(sections[row].filter.preferenceKey, forType: Self.listDragType)
            return item
        }
        guard entries.indices.contains(row) else { return nil }
        return onDrag?(entries[row])
    }

    func tableView(_ tableView: NSTableView, validateDrop info: NSDraggingInfo, proposedRow row: Int,
                   proposedDropOperation operation: NSTableView.DropOperation) -> NSDragOperation {
        if tableView === sidebar {
            if info.draggingPasteboard.types?.contains(Self.listDragType) == true {
                guard collectionStrip.collectionKey(in: info) != nil else { return [] }
                sidebar.setDropRow(max(0, min(row, sections.count)), dropOperation: .above)
                return .move
            }
            guard sections.indices.contains(row), acceptsCollectionEntries(sections[row].filter) else { return [] }
            sidebar.setDropRow(row, dropOperation: .on)
        } else {
            let internalDrag = isEntryDrag(info)
            guard !internalDrag || canReorderEntries else { return [] }
            timeline.setDropRow(max(0, min(row, entries.count)), dropOperation: .above)
            return internalDrag ? .move : .copy
        }
        return .copy
    }

    func tableView(_ tableView: NSTableView, acceptDrop info: NSDraggingInfo, row: Int,
                   dropOperation: NSTableView.DropOperation) -> Bool {
        if tableView === sidebar {
            if info.draggingPasteboard.types?.contains(Self.listDragType) == true {
                guard let key = collectionStrip.collectionKey(in: info) else { return false }
                return moveCollection(key, before: row)
            }
            guard sections.indices.contains(row) else { return false }
            return acceptCollectionDrop(info, into: sections[row].filter)
        }
        if tableView === timeline, isEntryDrag(info) { return acceptEntryMove(info, before: row) }
        let destinationRow = hasReadyResults && !hasSearchFilter ? row : -1
        return onDrop?(info.draggingPasteboard, filter, destinationRow) ?? false
    }
}

extension HistoryWindow: NSMenuDelegate, NSMenuItemValidation {
    func validateMenuItem(_ menuItem: NSMenuItem) -> Bool {
        if menuItem.action == #selector(pasteSelectedClip(_:)) {
            return window?.isKeyWindow == true && canPasteSelectedClip
        }
        guard let item = menuItem as? HistoryNavigationItem else { return true }
        if item.command == .statusBar { item.state = hidesStatusBar ? .off : .on }
        guard let window, window.isVisible, window.isKeyWindow, window.attachedSheet == nil,
              !choosingCollection, sharingPicker == nil, titleEdit == nil, pendingDeletion == nil,
              (window.firstResponder as? NSTextView)?.hasMarkedText() != true else { return false }
        if case .item(let command) = item.command {
            let selected = singleSelectedEntry
            switch command {
            case .editTitle: item.title = selected?.hasCustomTitle == false ? uiText("Add Title") : command.title
            case .editText: item.title = selected?.kind == .image ? uiText("Edit Image") : command.title
            case .open: break
            }
            guard let entry = selected else { return false }
            return command.action(for: entry.kind) != nil
        }
        return true
    }

    func menuNeedsUpdate(_ menu: NSMenu) {
        menu.removeAllItems()
        if menu === timeline.menu {
            selectContextTarget(at: timeline.clickedRow)
            populateEntryMenu(menu)
        } else if menu === sidebar.menu {
            let row = sidebar.clickedRow
            let option = (NSApp.currentEvent?.modifierFlags ?? NSEvent.modifierFlags).contains(.option)
            populateCollectionMenu(menu, for: sections.indices.contains(row) ? sections[row].filter : nil, option: option)
        }
    }

    func populateCollectionMenu(_ menu: NSMenu, for destination: HistoryFilter?, option: Bool) {
        guard let destination, let section = sections.first(where: { $0.filter == destination }) else {
            populateAddMenu(menu)
            return
        }
        if destination == .all {
            menu.addItem(item(uiText("Empty Items"), .clear))
            if option { menu.addItem(item(uiText("Delete List"), .deleteList(section))) }
        } else if case .kind = destination {
            menu.addItem(importTextItem(for: destination))
        } else {
            menu.addItem(item(uiText("Edit List"), .editList(section)))
            menu.addItem(item(uiText("Delete List"), .deleteList(section)))
            if let sort = timeSortItem(for: destination) {
                menu.addItem(.separator())
                menu.addItem(sort)
            }
            if option {
                menu.addItem(.separator())
                menu.addItem(importTextItem(for: destination, title: uiText("Import Content")))
            }
        }
        menu.addItem(.separator())
        let scope = acceptsCollectionEntries(destination) ? section : nil
        menu.addItem(item(uiText("Database View"), .collectionDatabase(scope)))
        if destination == .all, sections.count > 1 {
            menu.addItem(.separator())
            for target in sections where target.filter != .all {
                let link = menu.addItem(withTitle: target.tabTitle, action: #selector(jumpToCollection(_:)), keyEquivalent: "")
                link.target = self
                link.representedObject = target.filter.preferenceKey
                if target.title != target.tabTitle { link.setAccessibilityLabel(target.title) }
            }
        }
    }

    @objc private func jumpToCollection(_ sender: NSMenuItem) {
        guard let key = sender.representedObject as? String, let target = HistoryFilter(preferenceKey: key) else { return }
        chooseCollection(target)
    }
}
