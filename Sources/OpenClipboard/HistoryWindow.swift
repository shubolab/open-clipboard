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
    case createExamples, undoExamples
    case preferences, clipboardPermissions, clear, clearClipboard
    case export, exportPasteNow, importArchive, importPasteNow

    var isPaste: Bool {
        switch self {
        case .paste, .pasteUsingTextFormat, .quickPastePlainText, .pastePath, .pasteMarkdown, .pasteTextList: return true
        default: return false
        }
    }

    fileprivate var usesDisplayOrder: Bool {
        switch self {
        case .copy, .copyUsingTextFormat, .copyPath, .copyMarkdown, .copyTextList: return true
        default: return isPaste
        }
    }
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

private final class HistorySearchField: NSSearchField {
    override class var cellClass: AnyClass? {
        get { HistorySearchCell.self }
        set {}
    }
}

// Keep AppKit's bezel geometry for the editor, search icon and clear button.
// Removing the bezel lets the field editor cover the icon on recent macOS.
private final class HistorySearchCell: NSSearchFieldCell {
    override func draw(withFrame frame: NSRect, in view: NSView) {
        let bezel = NSBezierPath(roundedRect: frame, xRadius: 6, yRadius: 6)
        NSColor.labelColor.withAlphaComponent(0.065).setFill()
        bezel.fill()
        if NSWorkspace.shared.accessibilityDisplayShouldIncreaseContrast {
            NSColor.secondaryLabelColor.setStroke()
            NSBezierPath(roundedRect: frame.insetBy(dx: 0.5, dy: 0.5), xRadius: 5.5, yRadius: 5.5).stroke()
        }
        drawInterior(withFrame: frame, in: view)
    }
}

private final class HistoryBackground: NSVisualEffectView {
    override func mouseDown(with event: NSEvent) {
        // Drag only from background left uncovered by the controls and clip views.
        if let panel = window as? HistoryPanel {
            panel.performDrag(with: event)
        } else {
            super.mouseDown(with: event)
        }
    }
}

@MainActor
private final class EntryMenuContext {
    let generation: UInt64
    let query: HistoryWindow.Query
    let ids: [Int64]
    let mode: HistoryWindow.Mode
    let destination: pid_t?
    let cancellation = HistorySearchCancellation()
    var validatedSelection: UInt64?
    var selection: [ClipSummary] = []

    init(generation: UInt64, query: HistoryWindow.Query, ids: [Int64], mode: HistoryWindow.Mode, destination: pid_t?) {
        self.generation = generation
        self.query = query
        self.ids = ids
        self.mode = mode
        self.destination = destination
    }
}

private final class EntryDetailMenu: NSMenu {
    var onExpand: (() -> Void)?
    var stylePlaceholder: NSMenuItem?
    var pasting = false
}

private final class ActionMenuItem: NSMenuItem {
    var clipAction: ClipAction?
    var context: EntryMenuContext?
}

struct HistoryPanelSnapshot: Equatable {
    let filter: HistoryFilter
    let query: String
    let selection: [Int64]?
    var firstVisibleID: Int64?
    let visibleOffset: CGFloat
    let scrollY: CGFloat
    let requiredRows: Int
    var pageOffset: Int = 0
    let loadedFromEnd: Bool
    let keepsUnloadedSelection: Bool
    let offPageOrder: [Int64]
    let style: HistoryPanelStyle
    let focusesResults: Bool
    // A bounded summary for menu labels when the selected card is off the
    // loaded page. It must never serve as the source of an edit or paste.
    var offPageEntry: ClipSummary?
    var keyboardSelectionRange: HistoryWindow.KeyboardSelectionRange?

    func readRange(adding captures: Int) -> Range<Int> {
        HistoryPageWindow(offset: pageOffset, count: requiredRows, fromEnd: loadedFromEnd)
            .readRange(adding: captures)
    }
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

    private struct ClickedCandidate: Equatable {
        let id: Int64
        let query: Query
        let style: HistoryPanelStyle
        let windowNumber: Int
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

    struct KeyboardSelectionRange: Equatable {
        let anchorID: Int64
        var leadID: Int64
        let originalIDs: Set<Int64>
    }

    private enum KeyboardPasteTarget {
        case selection, singleSelection, candidate(Int)
    }

    private enum SearchCommand {
        case navigate(HistoryResultNavigation)
        case paste(ClipAction, KeyboardPasteTarget)
        case copy(ClipAction)
        case preview, save
        case item(HistoryItemCommand)
    }

    private struct SearchInput {
        var navigation: [HistoryResultNavigation] = []
        var previewAnchor: Int64?
        var previewSteps: [Int] = []
        var command: SearchCommand?
        var destination: pid_t?
        var clipboardVersion: Int?
        var capture: CaptureConfirmation?
    }

    private struct CaptureConfirmation {
        let canPaste: Bool
        let latestID: Int64?
        let onSuppressedPaste: (() -> Void)?
        var restoredIDs: [Int64]?
    }

    private struct OpeningPage {
        let resume: HistoryPanelSnapshot?
        let capturedWhileClosed: Int
        var pinnedRefresh = false
    }

    private struct PageRead {
        enum Purpose { case extend(returning: Bool), reload, boundary, selectAll, locate(Int64) }
        let purpose: Purpose
        let fromEnd: Bool
        let offset: Int
        let limit: Int
        var waiting: Bool
        let token = HistorySearchCancellation()
    }

    private struct OpeningCapture {
        let resume: HistoryPanelSnapshot?
        let capturedWhileClosed: Int
        var pinnedRefresh = false
        var changedQuery = false
        var navigation: [HistoryResultNavigation] = []
        var command: SearchCommand?
    }

    var onFilter: ((HistoryFilter, String, Int, Int) -> [ClipSummary])?
    var onEndingPage: ((HistoryFilter, String, Int, Int) -> [ClipSummary])?
    var onResolveEntry: ((Int64) -> ClipSummary?)?
    var onResolveOpenApplication: ((ClipSummary, @escaping (String?) -> Void) -> Void)?
    private weak var trackedOpenItem: ActionMenuItem?
    private var entryMenuGeneration: UInt64 = 0
    var onSearch: ((Query, _ offset: Int, _ limit: Int, _ fromEnd: Bool, HistorySearchCancellation,
                    @escaping ([ClipSummary]?) -> Void) -> Void)?
    var onAnchoredPage: ((Query, _ anchor: Int64, _ limit: Int, HistorySearchCancellation,
                         @escaping ((offset: Int, rows: [ClipSummary])?) -> Void) -> Void)?
    var onSelectAll: ((Query, _ anchor: Int64?, _ maximum: Int, HistorySearchCancellation,
                       @escaping (HistorySelectionPage?) -> Void) -> Void)?
    var clipboardVersion: (() -> Int?)?
    var onMatchCount: ((HistoryFilter, String, HistorySearchCancellation, @escaping (Int?) -> Void) -> Void)?
    var onAction: ((ClipAction, [ClipSummary]) -> Void)?
    var makeActionsMenu: ((NSMenu) -> NSMenu)?
    var onStatusBarChange: ((Bool) -> Void)?
    var hidesStatusBar = false {
        didSet { if hidesStatusBar != oldValue { updateFooter() } }
    }
    var onPreviewSelectionChange: ((ClipSummary?) -> Void)? {
        didSet { if isPagingPreview { cancelPageRead() } }
    }
    var onPreviewKey: ((NSEvent) -> Bool)?
    var onPreviewFind: ((ClipPreview.MatchCommand) -> Bool)?
    var isPagingPreview: Bool { searchInput.previewAnchor != nil }
    var onDismiss: ((HistoryPanelSnapshot?) -> Void)?
    var onSuspendHistory: (() -> Void)?
    var onSwitchMode: (() -> Void)?
    var onModeChange: ((Mode) -> Void)?
    var onFilterChanged: ((HistoryFilter) -> Void)?
    var onDrag: ((ClipSummary) -> NSPasteboardWriting?)?
    var onDragSelection: (([Int64]) -> NSPasteboardWriting?)?
    var onDrop: ((NSPasteboard, HistoryFilter, Int) -> Bool)?
    var onAddEntriesToList: (([Int64], HistoryFilter) -> Bool)?
    var onSaveCollectionOrder: ((_ keys: [String], _ changedListIDs: [Int64]?) -> Bool)?
    var onShowExtraFilters: ((Bool) -> Void)?
    var onMoveEntries: ((HistoryFilter, [Int64], Int64?, Int64?) -> Bool)?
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
    var onLoadThumbnail: HistoryThumbnailRequest?
    var onRichTextExcerpt: ((ClipSummary) -> NSAttributedString?)?
    var onLoadRichTextExcerpt: HistoryExcerptRequest?
    var onLoadSearchContext: HistoryContextRequest?
    private var cardSearch: HistoryCardSearch?
    func previewQuery(for entry: ClipSummary) -> String? {
        [.text, .richText, .link, .file].contains(entry.kind) ? cardSearch?.query : nil
    }
    var onLoadSelection: (([Int64], HistorySearchCancellation, @escaping ([ClipSummary]?) -> Void) -> Void)?
    var onMemberships: (([Int64], HistorySearchCancellation, @escaping ([Int64: Int]?) -> Void) -> Void)?
    var onTextListStyles: (([Int64], HistorySearchCancellation, @escaping ([PlainTextListStyle]) -> Void) -> Void)?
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
    var invocationEditor: ClipEditorPaste?
    var currentPasteTarget: (() -> NSRunningApplication?)?
    var onPinnedPanelFocus: (() -> Void)?
    // The destination also determines which formats to put on the pasteboard
    // when the user prefers to press Command-V themselves.
    var pasteDestination: NSRunningApplication? {
        guard mode == .panel,
              let target = isPinnedPanel ? currentPasteTarget?() : invocationTarget,
              !target.isTerminated else { return nil }
        return target
    }
    var pasteTarget: NSRunningApplication? {
        guard let target = pasteDestination, target.processIdentifier != getpid() else { return nil }
        return target
    }
    var pasteEditor: ClipEditorPaste? { isPinnedPanel ? .current : invocationEditor }
    var isPinnedPanel: Bool { mode == .panel && staysVisible }

    private let sidebar = NSTableView()
    private let timeline = HistoryTableView()
    private let grid = HistoryGridView()
    // AppKit can retain offscreen cells in either layout's reuse queue.
    // Weak membership allows a hidden window to shed those images too.
    private let listCells = NSHashTable<HistoryCell>.weakObjects()
    private let gridCards = NSHashTable<HistoryCard>.weakObjects()
    private let search = HistorySearchField()
    private let empty = NSTextField(wrappingLabelWithString: "")
    private let exampleButton = NSButton()
    private var emptyCenter: NSLayoutConstraint?
    private var emptyMessage: (full: NSAttributedString, short: NSAttributedString)?
    var exampleState = ExampleClipState() {
        didSet {
            guard oldValue != exampleState else { return }
            updateFooter()
            if offersExampleUndo && !oldValue.offersUndo { announceFooter() }
        }
    }
    private var offersExampleUndo: Bool {
        exampleState.offersUndo && deletedCount == 0 && !showAccessHint && !exampleState.busy
    }
    private var hasHistoryUndo: Bool { deletedCount > 0 || offersExampleUndo }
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
    private var titleSheet: NSAlert?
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
    private var activePickerMenu: NSMenu?
    private var isChoosing: Bool { activePickerMenu != nil || collectionPopover != nil }
    private let contentArea = NSView()
    private let listScroll = ResultsScrollView()
    private let gridScroll = ResultsScrollView()
    private var lists: [ClipList] = []
    private var sidebarOrder: [String] = []
    private var collectionLayout = HistoryCollectionLayout()
    private(set) var sections: [HistorySection] = []
    private var entries: [ClipSummary] = []
    private var localEventMonitor: Any?
    private var scrollObservers: [NSObjectProtocol] = []
    private var searchTask: DispatchWorkItem?
    private var searchRequest: HistorySearchCancellation?
    private var openingPage: OpeningPage?
    private var pageRead: PageRead?
    private var isWaitingForPage: Bool { pageRead?.waiting == true }
    private var searchInput = SearchInput()
    private var searchFailed = false
    private var showsSearchProgress = false
    private var searchGeneration = 0
    private var committedSearchText = ""
    private var markedSearchCheck: DispatchWorkItem?
    private var renderedQuery: Query?
    private struct CandidateRow: Equatable {
        let row: Int
        let bottomInset: CGFloat
    }
    private var candidateRows: [CandidateRow] = []
    private var candidateModifierFlags: NSEvent.ModifierFlags = []
    private var showsCandidateShortcuts = false
    private var candidateUpdatePending = false
    private var transientLinkQuery: String?
    private var openingCapture: OpeningCapture?
    var isWaitingForOpeningCapture: Bool { openingCapture != nil }
    var onInvalidatePaste: ((HistoryWindow) -> Void)?
    private(set) var keyboardFocusVersion: UInt64 = 0 {
        didSet { onInvalidatePaste?(self) }
    }
    var showsPasteProgress = false {
        didSet { if oldValue != showsPasteProgress { updateFooter() } }
    }
    private var pages = HistoryPageWindow()
    private var needsMore: Bool { pages.more }
    private var loadedFromEnd: Bool { pages.fromEnd }
    private var capturesSinceRender = 0
    private var pageNeedsRefresh = false
    private var refreshing = false
    private var selectionRange: IndexSet = []
    private weak var dragAnchorEvent: NSEvent?
    private var dragAnchorRow: Int?
    private var pressedClip: (row: Int, id: Int64)?
    private var candidateClick: (target: ClickedCandidate, secondModifiers: NSEvent.ModifierFlags?)?
    private var liftedClip: (sequence: Int, id: Int64)?
    private var selectionRevision: UInt64 = 0
    private var selectionOrder: [Int] = []
    private var unloadedSelection: [Int64]?
    private var offPageEntry: ClipSummary?
    private var offPageOrder: [Int64] = []
    private var selectionRead: (token: HistorySearchCancellation, forPreview: Bool)?
    private var keyboardSelectionRange: KeyboardSelectionRange?
    private var requiresReselection = false
    private var changingSelection = false
    private var previewSelectionUpdatePending = false
    private var staysVisible = false
    private var standaloneFloats = false
    private var standaloneHidden = false
    private(set) var isHistorySuspended = false
    private var switchingWindow = false
    private var applyingDisplayFrame = false
    private struct ResizeAnchor {
        let revision: UInt64
        let first: Int
        let offset: CGFloat
        let lead: (row: Int, visibleHeight: CGFloat)?
    }
    private var liveResizeAnchor: ResizeAnchor?
    private var initialPlacement: Task<Void, Never>?
    private var initialPanelAlpha: CGFloat?
    private var sharingPicker: NSSharingServicePicker?
    private var monitoring = true
    private var showAccessHint = false
    private let pageSize = HistoryPageWindow.pageSize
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
              !isChoosing, sharingPicker == nil, !searchHasMarkedText else { return nil }
        return currentQuery
    }

    struct PasteContext: Equatable {
        let query: Query
        let ids: [Int64]
        let focus: UInt64
        let mode: Mode
        let isPinned: Bool
        let isKey: Bool
    }

    var pasteContext: PasteContext? {
        guard let query = quickPasteQuery else { return nil }
        return PasteContext(query: query, ids: selectedEntryIDs, focus: keyboardFocusVersion,
                            mode: mode, isPinned: isPinnedPanel, isKey: window?.isKeyWindow == true)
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

    init(mode: Mode = .panel, lists: [ClipList] = [], layout: HistoryCollectionLayout = .init(),
         order: [String] = [], showsExtraFilters: Bool = false) {
        self.mode = mode
        self.showsExtraFilters = showsExtraFilters
        let window = Self.makeWindow(for: mode)
        super.init(window: window)
        window.delegate = self
        buildUI()
        updateModeControls()
        setLists(lists, layout: layout, order: order)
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
            window.isMovableByWindowBackground = false
            window.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
            window.level = .popUpMenu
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
        initialPlacement?.cancel()
        searchTask?.cancel()
        searchRequest?.cancel()
        pageRead?.token.cancel()
        selectionRead?.token.cancel()
        countRequest?.cancel()
        for observer in scrollObservers { NotificationCenter.default.removeObserver(observer) }
        if let localEventMonitor { NSEvent.removeMonitor(localEventMonitor) }
    }

    func present(anchor: HistoryPanelAnchor, lists: [ClipList], startIn requestedFilter: HistoryFilter? = nil,
                 targetClipID: Int64? = nil, resume candidate: HistoryPanelSnapshot? = nil,
                 capturedWhileClosed: Int = 0, waitsForOpeningCapture: Bool = false,
                 loadsInitialPageAsynchronously: Bool = false) {
        guard let window else { return }
        // An explicit opening replaces the deferred request. A copy that
        // arrives as the user reopens the window must also include earlier
        // copies made while hidden when locating an off-screen selection.
        let restoring = isHistorySuspended && targetClipID == nil && requestedFilter == nil
        let saved = candidate ?? (restoring ? openingPage?.resume : nil)
        let added = restoring ? capturesSinceRender + (openingPage?.capturedWhileClosed ?? 0) : 0
        let captureOffset = min(Self.maximumBatchSelection, capturedWhileClosed + added)
        isHistorySuspended = false
        let preservesMarkedSearch = targetClipID == nil && requestedFilter == nil && searchHasMarkedText
        openingCapture = nil
        setLists(lists)
        let resume = saved.flatMap { state in sections.contains { $0.filter == state.filter } ? state : nil }
        if let id = targetClipID {
            changeFilter(.all, query: ClipLink.idQuery(for: id), isClipLink: true)
        } else if let resume, !preservesMarkedSearch {
            changeFilter(resume.filter, query: resume.query)
        } else if let requestedFilter {
            changeFilter(requestedFilter, query: "")
        }
        let loadInBackground = loadsInitialPageAsynchronously && onSearch != nil
        if waitsForOpeningCapture {
            openingCapture = OpeningCapture(resume: resume, capturedWhileClosed: captureOffset)
            cancelSearch()
            prepareFirstPage()
            updateFooter()
        } else if loadInBackground {
            if !restoring, isPresented, targetClipID == nil, requestedFilter == nil, resume == nil {
                if hasReadyResults { refreshAfterStorageChange() }
            } else {
                // Resolve the layout before assigning keyboard focus. A picker
                // reopened in the same run-loop turn can still hold old rows.
                cancelSearch()
                prepareFirstPage()
                openingPage = OpeningPage(resume: targetClipID == nil ? resume : nil,
                                          capturedWhileClosed: captureOffset)
                startSearch()
                updateFooter()
            }
        } else if let resume, targetClipID == nil {
            let range = resume.readRange(adding: captureOffset)
            refresh(maximumVisible: range.count, fromEnd: resume.loadedFromEnd, offset: range.lowerBound)
        } else if requestedFilter != nil || targetClipID != nil {
            refresh(maximumVisible: pageSize, fromEnd: false)
        } else {
            refresh()
        }
        if mode == .panel { placePanel(at: anchor, window: window) }
        else if !isPresented { placeStandalone(window) }
        reveal()
        if !preservesMarkedSearch {
            // An empty Vim picker starts in navigation mode, including while
            // the first page is loading. Preserve a restored query's editor.
            if targetClipID != nil || resume?.focusesResults == true || (vimNavigation && searchText.isEmpty) {
                window.makeFirstResponder(style == .grid ? grid : timeline)
            } else {
                window.makeFirstResponder(search)
            }
        }
        if !waitsForOpeningCapture, !loadInBackground, let resume, targetClipID == nil { restoreViewport(resume) }
    }

    func reveal(at explicitAnchor: HistoryPanelAnchor? = nil) {
        guard let window else { return }
        // A second invocation can explicitly request the pointer even while
        // the original menu-bar invocation waits for the source application.
        if mode == .panel, let explicitAnchor { placePanel(at: explicitAnchor, window: window) }
        if mode == .standalone {
            standaloneHidden = false
            if window.isMiniaturized { window.deminiaturize(nil) }
            // A nonactivating picker can own the keyboard while another app
            // is frontmost. Explicitly bringing up the regular window must
            // give its search field and navigation keys to that window.
            NSApp.activate(ignoringOtherApps: true)
        }
        window.makeKeyAndOrderFront(nil)
        resumeStandaloneHistory()
        installKeyMonitor()
        scheduleCandidateShortcutsUpdate()
    }

    func hideStandaloneIfVisible() -> Bool {
        guard mode == .standalone, let window, window.isVisible, !window.isMiniaturized,
              window.attachedSheet == nil, sharingPicker == nil, !window.styleMask.contains(.fullScreen) else { return false }
        closePicker()
        savePanelLocation()
        standaloneHidden = true
        suspendStandaloneHistory()
        window.orderOut(nil)
        removeKeyMonitor()
        return true
    }

    func windowDidMiniaturize(_ notification: Notification) {
        guard notification.object as? NSWindow === window else { return }
        suspendStandaloneHistory()
    }

    func windowDidDeminiaturize(_ notification: Notification) {
        guard notification.object as? NSWindow === window, !standaloneHidden else { return }
        resumeStandaloneHistory()
    }

    // Keep the window and quick-paste query alive. A single bounded opening
    // snapshot replaces resident pages and their previews until the next reveal.
    private func suspendStandaloneHistory() {
        guard mode == .standalone, !isHistorySuspended else { return }
        isHistorySuspended = true
        discardQueuedOpeningInput()
        cancelDeletion()
        let pending = openingPage
        let viewport = panelSnapshot()
        cancelSearch()
        onSuspendHistory?()
        discardCellPreviews()
        // An inline editor still needs its anchor and uncommitted draft.
        if titleEdit != nil {
            titleEditNeedsRefresh = true
            return
        }
        if openingCapture == nil {
            openingPage = pending ?? OpeningPage(resume: viewport, capturedWhileClosed: 0)
        }
        discardLoadedPage()
    }

    private func discardCellPreviews() {
        for cell in listCells.allObjects { cell.discardPreview() }
        for card in gridCards.allObjects { card.discardPreview() }
    }

    // A closed panel must not act as a paste destination or keep the page,
    // its field editor, or clip descriptions in AppKit's cell reuse queues.
    func prepareForRapidReopen() -> Bool {
        guard mode == .panel, !isPresented, !staysVisible, !showsFloatingSidebar,
              !switchingWindow, !isChoosing, !searchHasMarkedText, titleEdit == nil,
              sharingPicker == nil, let window, window.attachedSheet == nil,
              !window.inLiveResize, window.makeFirstResponder(nil) else { return false }
        keyboardFocusVersion &+= 1
        invocationTarget = nil
        invocationEditor = nil
        onPreviewSelectionChange = nil
        onPreviewKey = nil
        onPreviewFind = nil
        trackedOpenItem = nil
        sidebar.menu?.removeAllItems()
        transientLinkQuery = nil
        candidateClick = nil
        dragAnchorRow = nil
        searchText = ""
        cancelSearch()
        discardCellPreviews()
        discardLoadedPage()
        return true
    }

    private func discardLoadedPage() {
        renderedQuery = nil
        cardSearch = nil
        pages = HistoryPageWindow()
        totalMatches = nil
        keyboardSelectionRange = nil
        requiresReselection = false
        updateSelection([])
        guard !entries.isEmpty else { return }
        entries.removeAll()
        changingSelection = true
        timeline.reloadData()
        if style == .grid { grid.reloadData() }
        changingSelection = false
    }

    // A pending read has no result count or empty state yet. Only configure
    // the destination view and remove any rows left from an earlier request.
    private func prepareFirstPage() {
        guard titleEdit == nil else { titleEditNeedsRefresh = true; return }
        refreshing = true
        discardLoadedPage()
        capturesSinceRender = 0
        pageNeedsRefresh = false
        let next = resolveStyle?(filter) ?? style
        if style != next { applyStyle(next) }
        finishRefreshing()
        schedulePreviewSelectionUpdate()
    }

    private func resumeStandaloneHistory() {
        guard isHistorySuspended else { return }
        isHistorySuspended = false
        if titleEdit != nil || renderedQuery == currentQuery {
            reloadVisiblePreviews()
            if titleEdit == nil { refreshAfterStorageChange() }
        } else {
            startSearch()
            updateFooter()
        }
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

        closePicker()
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

        initialPlacement?.cancel()
        savePanelLocation()
        switchingWindow = true
        defer {
            switchingWindow = false
            updateTitleEditorPosition()
        }
        outgoing.makeFirstResponder(nil)
        outgoing.delegate = nil
        outgoing.orderOut(nil)
        stopInitialPlacement()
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

        if let viewport, openingPage == nil {
            restoreViewport(viewport)
        }
        // The standalone sidebar can own the keyboard even though it will
        // be hidden in a floating panel. Don't send typing to an invisible row.
        if focus.isHiddenOrHasHiddenAncestor || !incoming.makeFirstResponder(focus) {
            incoming.makeFirstResponder(search)
        }
        if let editorRange, let field = focus as? NSTextField, let editor = field.currentEditor() as? NSTextView {
            let length = editor.string.utf16.count
            let location = min(editorRange.location, length)
            editor.setSelectedRange(NSRange(location: location, length: min(editorRange.length, length - location)))
        }
        return true
    }

    func windowWillMove(_ notification: Notification) {
        if !applyingDisplayFrame { stopInitialPlacement() }
    }

    func windowWillStartLiveResize(_ notification: Notification) {
        stopInitialPlacement()
        liveResizeAnchor = resizeAnchor()
    }

    func windowDidEndLiveResize(_ notification: Notification) {
        if let anchor = liveResizeAnchor {
            restoreResizeAnchor(anchor)
            liveResizeAnchor = nil
            updateTitleEditorPosition()
            refreshVisibleShortcuts()
            loadMoreIfNeeded()
        }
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
        if let anchor = liveResizeAnchor { restoreResizeAnchor(anchor) }
        scheduleCandidateShortcutsUpdate()
        schedulePreviewSelectionUpdate()
        guard titleEdit != nil else { return }
        window?.contentView?.layoutSubtreeIfNeeded()
        updateTitleEditorPosition(commitIfHidden: liveResizeAnchor == nil)
    }

    // Keep the original row through the entire drag. Rebasing on every
    // frame loses an odd-indexed anchor when a grid changes to two columns.
    private func resizeAnchor() -> ResizeAnchor? {
        guard hasReadyResults, let visible = visibleRows, let first = rowFrame(visible.lowerBound) else { return nil }
        let viewport = (style == .grid ? gridScroll : listScroll).documentVisibleRect
        let lead = selectionOrder.last.flatMap { row -> (Int, CGFloat)? in
            guard visible.contains(row), let frame = rowFrame(row) else { return nil }
            return (row, frame.intersection(viewport).height)
        }
        return ResizeAnchor(revision: selectionRevision, first: visible.lowerBound,
                            offset: viewport.minY - first.minY, lead: lead)
    }

    private func restoreResizeAnchor(_ anchor: ResizeAnchor) {
        // A new query, selection or reordered page supersedes the drag.
        guard selectionRevision == anchor.revision, hasReadyResults else { return }
        window?.contentView?.layoutSubtreeIfNeeded()
        let scroll = style == .grid ? gridScroll : listScroll
        let clip = scroll.contentView
        guard let first = rowFrame(anchor.first), !clip.bounds.isEmpty else { return }
        var target = clip.bounds
        target.origin.y = first.minY + min(anchor.offset, max(0, first.height - 1))
        // Keep a visible selection in view if it would drop below the
        // fold. A deliberately offscreen selection must not pull us back.
        if let lead = anchor.lead, let frame = rowFrame(lead.row) {
            let height = min(lead.visibleHeight, frame.height, target.height)
            target.origin.y = min(max(target.minY, frame.minY + height - target.height), frame.maxY - height)
        }
        let origin = clip.constrainBoundsRect(target).origin
        if origin != clip.bounds.origin {
            clip.scroll(to: origin)
            scroll.reflectScrolledClipView(clip)
        }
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
        stopInitialPlacement()
        if case .last = anchor, window.isVisible { return }
        applyPanelAnchor(anchor, window: window)
        if case .menuBar(let button, let readFrame?) = anchor {
            // AppKit may publish the status window before assigning a menu bar
            // slot. Keep accepting typing and selection while the first frame
            // is offscreen, without flashing at the fallback location.
            if !window.isVisible, button.flatMap({ Self.menuBarScreen(for: $0) }) == nil {
                initialPanelAlpha = window.alphaValue
                window.alphaValue = 0
            }
            settleInitialPlacement(of: window, readFrame: readFrame)
        }
    }

    private func exposeInitialPanel() {
        guard let alpha = initialPanelAlpha else { return }
        initialPanelAlpha = nil
        if let window, window.alphaValue == 0 { window.alphaValue = alpha }
    }

    private func stopInitialPlacement() {
        initialPlacement?.cancel()
        initialPlacement = nil
        exposeInitialPanel()
    }

    private func applyPanelAnchor(_ anchor: HistoryPanelAnchor, window: NSWindow) {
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
        case .menuBar(let button, _):
            anchoredScreen = button.flatMap { Self.menuBarScreen(for: $0) }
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

    private static func menuBarScreen(for frame: NSRect) -> NSScreen? {
        let height = NSStatusBar.system.thickness
        return NSScreen.screens.first {
            HistoryPanelPlacement.containsMenuBarButton(frame, screen: $0.frame, menuBarHeight: height)
        }
    }

    private func settleInitialPlacement(of window: NSWindow, readFrame: @escaping @MainActor () -> NSRect?) {
        // A just-created status window can keep its placeholder while AppKit
        // lays out the panel. Start the fallback clock once the main actor can
        // sample the menu bar, not before the first order-front operation.
        let original = window.frame
        let waitingForSlot = initialPanelAlpha != nil
        initialPlacement = Task { [weak self, weak window] in
            defer {
                if !Task.isCancelled, let self, self.window === window {
                    exposeInitialPanel()
                    initialPlacement = nil
                }
            }
            var expected = original
            var previous: NSRect?
            var applied: NSRect?
            let deadline = ContinuousClock.now + .milliseconds(400)
            for index in 0..<(waitingForSlot ? 20 : 12) {
                try? await Task.sleep(for: .milliseconds(waitingForSlot ? 20 : 80))
                guard !Task.isCancelled, let self, let window, self.window === window,
                      mode == .panel, window.isVisible, !window.inLiveResize,
                      window.frame == expected, window.attachedSheet == nil, !isChoosing else { return }
                let sample = readFrame().flatMap { Self.menuBarScreen(for: $0) == nil ? nil : $0 }
                // Confirm a real slot across distinct samples. A panel which
                // started hidden must never move again after its first paint,
                // even if a late icon appears after we chose the fallback.
                if let frame = sample, frame == previous, frame != applied, !waitingForSlot || index >= 3 {
                    applyPanelAnchor(.menuBar(frame), window: window)
                    if waitingForSlot { return }
                    expected = window.frame
                    applied = frame
                }
                // First layout can occupy the main thread for the entire
                // timeout. Give AppKit the same four opportunities to publish
                // an absent slot as we give a plausible placeholder to move.
                if waitingForSlot && index >= 3 && ContinuousClock.now >= deadline {
                    // A real slot can arrive on the last timer tick. Allow
                    // that sample to settle before choosing the fallback.
                    if sample == nil || (previous != nil && index >= 4) { return }
                }
                previous = sample
            }
        }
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
        guard initialPanelAlpha == nil else { return }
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

    func togglePresentedPanelFromShortcut(onPinnedShortcut: () -> Void = {}) {
        guard mode == .panel, let window, window.isVisible, window.attachedSheet == nil,
              !isChoosing, sharingPicker == nil else { return }
        guard staysVisible else { dismiss(); return }
        if titleEdit == nil, pendingDeletion == nil, !searchHasMarkedText { onPinnedShortcut() }
        if !window.isKeyWindow { reveal() }
    }

    func waitForPinnedCapture() {
        let state = panelSnapshot()
        openingCapture = OpeningCapture(resume: state, capturedWhileClosed: 0, pinnedRefresh: true)
        cancelSearch()
        prepareFirstPage()
        updateFooter()
    }

    func finishPasteConfirmation(manual: Bool) {
        guard mode == .panel else { return }
        guard staysVisible else { dismiss(); return }
        if manual { relinquishKeyboardForManualPaste() }
    }

    func relinquishKeyboardForManualPaste() {
        guard isPinnedPanel, let window, window.isVisible, window.isKeyWindow, window.attachedSheet == nil else { return }
        // Automatic events go directly to the destination process. A physical
        // Command-V needs the keyboard back from the nonactivating panel.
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
        // AppKit can send an action after menuDidClose. Reopening the same
        // query and selection must not revive that menu's commands.
        entryMenuGeneration &+= 1
        pressedClip = nil
        if let liftedClip { endClipDrag(sequence: liftedClip.sequence) }
        initialPlacement?.cancel()
        sharingPicker?.close()
        closePicker()
        cancelDeletion()
        finishTitleEditing(save: true)
        let state = panelSnapshot()
        openingCapture = nil
        cancelSearch()
        savePanelLocation()
        standaloneHidden = false
        isHistorySuspended = false
        if window.isMiniaturized { window.close() }
        else { window.orderOut(nil) }
        stopInitialPlacement()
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
        if isPinnedPanel { onPinnedPanelFocus?() }
        updateCandidateModifiers(NSEvent.modifierFlags)
    }

    func windowDidResignKey(_ notification: Notification) {
        guard notification.object as? NSWindow === window else { return }
        candidateClick = nil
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
                  !self.isChoosing, self.sharingPicker == nil, !self.staysVisible,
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
        if openingCapture != nil {
            // The new collection can have a different layout even before its entries arrive.
            prepareFirstPage()
            updateFooter()
            return
        }
        refresh(maximumVisible: pageSize, fromEnd: false)
    }

    private func navigateFromPicker(_ target: HistoryFilter, search query: String = "") {
        guard openingCapture == nil, onSearch != nil else {
            navigate(target, search: query)
            return
        }
        // Even with an empty search, a collection can need a type index
        // or a smart rule scan. Keep the picker responsive while it loads.
        cancelSearch()
        changeFilter(target, query: query)
        if pageNeedsRefresh { renderedQuery = nil }
        if renderedQuery == currentQuery, !loadedFromEnd, pages.offset == 0 {
            select(entries.isEmpty ? [] : IndexSet(integer: 0))
            refreshMatchCount(for: currentQuery)
            updateCandidateShortcuts()
        } else {
            if renderedQuery == currentQuery { renderedQuery = nil }
            startSearch()
            updateFooter()
            updateCandidateShortcuts()
        }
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
        } else {
            collectionStrip.revealSelection()
        }
        searchText = query
        resetViewport()
    }

    func refresh() {
        refresh(maximumVisible: nil)
    }

    func didCapture(_ count: Int, hasPendingWrites: Bool) {
        // A single Finder copy can produce several pages. Keep only a count
        // while writes are coalesced or an inline title edit defers refresh.
        capturesSinceRender = min(Self.maximumBatchSelection, capturesSinceRender + count)
        if count > 0 { pageNeedsRefresh = true }
        if hasPendingWrites {
            cancelPageRead()
            if hasReadyResults, searchRequest != nil { cancelSearch() }
            return
        }
        refreshAfterStorageChange()
    }

    // Keep the settled results usable while a new copy is being indexed. The
    // selection and scroll position can change while the reader is working.
    func refreshAfterStorageChange(updatedEntry: ClipSummary? = nil, waitingForReorder: Bool = false) {
        if let updatedEntry, unloadedSelection?.first == updatedEntry.id {
            offPageEntry = updatedEntry
        }
        pageNeedsRefresh = true
        guard !isHistorySuspended else { return }
        cancelPageRead()
        guard onSearch != nil, hasReadyResults, titleEdit == nil else {
            guard waitingForReorder else { refresh(); return }
            // A synchronous read here would see the pre-write order or wait
            // for the writer. An opening capture will issue its own search.
            guard openingCapture == nil else { return }
            guard titleEdit == nil else { titleEditNeedsRefresh = true; return }
            searchRequest?.cancel()
            searchRequest = nil
            renderedQuery = nil
            startSearch()
            updateFooter()
            return
        }
        cancelSearch()
        let query = currentQuery
        let fromEnd = loadedFromEnd
        let previous = pages
        let rows = max(pageSize, previous.count)
        let range = previous.readRange(adding: capturesSinceRender)
        let capacity = range.count
        let request = HistorySearchCancellation()
        searchRequest = request
        requestWindow(query, range: range, fromEnd: fromEnd, request: request) { [weak self] page, start in
            guard let self, searchRequest === request, !request.isCancelled else { return }
            searchRequest = nil
            guard hasReadyResults, currentQuery == query, loadedFromEnd == fromEnd else { return }
            guard titleEdit == nil else { titleEditNeedsRefresh = true; return }
            // Both edges can move without changing the number of loaded rows.
            guard pages == previous else { refreshAfterStorageChange(); return }
            guard let page else { return }
            let viewport = refreshViewport(fromEnd: fromEnd, keepPinnedPosition: true)
            let grow = capacity > rows && needsExtraRows(page, rows: rows, viewport: viewport)
            render(page, for: query, maximumVisible: grow ? capacity : rows, fromEnd: fromEnd, offset: start)
            if let viewport { restoreViewport(viewport, restoresSelection: false) }
        }
    }

    private func refreshViewport(fromEnd: Bool, keepPinnedPosition: Bool) -> HistoryPanelSnapshot? {
        let scroll = style == .grid ? gridScroll : listScroll
        let preservePinnedPosition = keepPinnedPosition && isPinnedPanel && scroll.contentView.bounds.minY > 0
        return pages.offset > 0 || (fromEnd && loadedFromEnd) || preservePinnedPosition ? panelSnapshot() : nil
    }

    private func needsExtraRows(_ page: [ClipSummary], rows: Int, viewport: HistoryPanelSnapshot?) -> Bool {
        guard page.count > rows, rows < HistoryPageWindow.capacity else { return false }
        let lastVisible = viewport == nil ? nil : visibleRows?.last
        let edge = max(selectionRange.last ?? -1, lastVisible ?? -1)
        return entries.indices.contains(edge) && !page.prefix(rows).contains(where: { $0.id == entries[edge].id })
    }

    private func refresh(maximumVisible: Int?, fromEnd requestedEnd: Bool? = nil, offset requestedOffset: Int? = nil,
                         preservingUnloadedSelection: Bool = false) {
        guard !isHistorySuspended, openingCapture == nil else { return }
        if maximumVisible == nil, onSearch != nil, renderedQuery != currentQuery,
           searchTask != nil || searchRequest != nil || searchFailed {
            // A capture or metadata refresh invalidates the old query snapshot.
            // Esc or undoing a keystroke must not resurrect that page.
            renderedQuery = nil
            let opening = openingPage
            cancelSearch()
            openingPage = opening
            startSearch()
            updateFooter()
            return
        }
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
        // A capture may also finish before the next shortcut. Keep a scrolled
        // pinned panel on the same clip in both cases, while leaving the top live.
        let viewport = sameQuery ? refreshViewport(fromEnd: fromEnd, keepPinnedPosition: maximumVisible == nil) : nil
        let loadedCount = sameQuery ? entries.count : 0
        var rows = min(HistoryPageWindow.capacity, maximumVisible ?? max(pageSize, loadedCount))
        var offset = requestedOffset ?? (sameQuery && requestedEnd == nil ? pages.offset : 0)
        let fetch = fromEnd ? onEndingPage : onFilter
        var page = fetch?(query.filter, query.text, offset, rows + 1) ?? []
        if offset > 0 && page.isEmpty {
            offset = 0
            page = fetch?(query.filter, query.text, 0, rows + 1) ?? []
        }
        // A new copy can push a selection (including part of a batch) or the
        // bottom of the viewport past the old limit. Only grow the page when
        // that actually happens, even if the user has scrolled back to the top.
        if sameQuery, maximumVisible == nil, !fromEnd, needsExtraRows(page, rows: rows, viewport: viewport) {
            let growth = max(pageSize, capturesSinceRender)
            if offset > 0 { offset += max(0, rows + capturesSinceRender - HistoryPageWindow.capacity) }
            rows = min(HistoryPageWindow.capacity, rows + growth)
            page = fetch?(query.filter, query.text, offset, rows + 1) ?? []
        }
        render(page, for: query, maximumVisible: rows,
               fromEnd: fromEnd, offset: offset, preservingUnloadedSelection: preservingUnloadedSelection)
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
    private var hasReadyResults: Bool { openingCapture == nil && renderedQuery == currentQuery && !isWaitingForPage }

    private func render(_ page: [ClipSummary], for query: Query, maximumVisible: Int? = nil, fromEnd: Bool = false,
                        offset: Int = 0, preservingUnloadedSelection: Bool = false, keepMatchCount: Bool = false) {
        guard titleEdit == nil else {
            titleEditNeedsRefresh = true
            return
        }
        let sameQuery = renderedQuery == query
        let priorIDs = sameQuery ? selectedEntryIDs : []
        let keepsSelection = sameQuery && (preservingUnloadedSelection || unloadedSelection != nil)
        let previousFirst = keepsSelection ? firstSelectedEntry : nil
        let protectsSelection = pageNeedsRefresh && (isPinnedPanel || pages.offset > 0) && !priorIDs.isEmpty
        capturesSinceRender = 0
        pageNeedsRefresh = false
        let nextStyle = resolveStyle?(query.filter) ?? style
        let capacity = maximumVisible ?? pageSize
        let visiblePage = page.prefix(capacity)
        let nextEntries = fromEnd ? Array(visiblePage.reversed()) : Array(visiblePage)
        let hasMore = page.count > capacity
        let sameEdge = loadedFromEnd == fromEnd && pages.offset == offset
        let mustReload = !sameQuery || !sameEdge || nextStyle != style || nextEntries != entries
        let priorOrder = mustReload && keepsSelection && priorIDs.count > 1 ? displayOrder(priorIDs) : []
        let wasGrid = style == .grid
        refreshing = true
        if !sameQuery || !sameEdge { resetViewport() }
        if nextStyle != style { applyStyle(nextStyle) }
        renderedQuery = query
        cardSearch = query.text == transientLinkQuery ? nil : HistoryCardSearch(query.text, load: onLoadSearchContext)
        pages = HistoryPageWindow(offset: offset, count: nextEntries.count, fromEnd: fromEnd, more: hasMore)
        if mustReload {
            entries = nextEntries
            changingSelection = true
            timeline.reloadData()
            if style == .grid || wasGrid { grid.reloadData() }
            changingSelection = false
            if !priorIDs.isEmpty || keepsSelection {
                restoreSelection(priorIDs, keepsUnloaded: keepsSelection)
            } else if nextEntries.isEmpty || requiresReselection {
                select([])
            }
            if unloadedSelection != nil {
                offPageOrder = priorOrder
                offPageEntry = previousFirst
            }
        }
        if entries.isEmpty {
            // There is nothing to reselect. A later insertion into this
            // empty history should behave like any other first clip.
            requiresReselection = false
        } else if protectsSelection, selectedEntryIDs.count != priorIDs.count {
            // Retention may also have removed a selected clip during capture.
            // Never submit a replacement or a partial batch on the next Return.
            clearExpiredSelection()
        } else if !keepsSelection, !requiresReselection, selectionRange.isEmpty {
            select(IndexSet(integer: fromEnd ? entries.count - 1 : 0))
        }
        finishRefreshing()
        if !keepMatchCount || !needsMore || totalMatches == nil { refreshMatchCount(for: query) }
        updateFooter()
        scheduleCandidateShortcutsUpdate()
        schedulePreviewSelectionUpdate()
    }

    // Update AppKit's existing cells, including the rows it keeps just beyond the viewport.
    // Reloading them would also restart thumbnail, excerpt and search context requests.
    func refreshVisibleTimestamps(now: Date = .now) {
        guard isPresented else { return }
        if style == .grid {
            for case let card as HistoryCard in grid.visibleItems() {
                card.refreshTimestamp(now: now)
            }
        } else {
            timeline.enumerateAvailableRowViews { row, _ in
                guard row.numberOfColumns > 0 else { return }
                (row.view(atColumn: 0) as? HistoryCell)?.refreshTimestamp(now: now)
            }
        }
        updateTitleEditorPosition(commitIfHidden: false)
    }

    func reloadVisiblePreviews() {
        guard !isHistorySuspended, window?.isVisible == true else { return }
        if style == .grid {
            grid.reloadItems(at: grid.indexPathsForVisibleItems())
        } else {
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
        // An off-page clip may expire before the user presses Return. Resolve
        // the entire selection or leave the clipboard untouched.
        var resolved: [ClipSummary] = []
        resolved.reserveCapacity(unloadedSelection.count)
        for id in unloadedSelection {
            guard let entry = summaries[id] ?? onResolveEntry?(id) else { return [] }
            resolved.append(entry)
        }
        return resolved
    }

    func orderedForDocumentPaste(_ clips: [ClipSummary]) -> [ClipSummary] {
        guard clips.count > 1, renderedQuery != nil, openingCapture == nil else { return clips }
        let byID = Dictionary(clips.map { ($0.id, $0) }, uniquingKeysWith: { first, _ in first })
        return displayOrder(clips.map(\.id)).compactMap { byID[$0] }
    }

    // Remember only the selected IDs in their display order when jumping
    // between ends. Never scan thousands of intervening clips to paste two.
    private func displayOrder(_ ids: [Int64]) -> [Int64] {
        var remaining = Set(ids)
        var loaded: [Int64] = []
        for entry in entries {
            if remaining.remove(entry.id) != nil { loaded.append(entry.id) }
            if remaining.isEmpty { return loaded }
        }
        // A long selection can straddle both sides of the loaded window.
        // Split the remembered order at the first shared ID, then splice in
        // current rows (including new Shift selections) in their live order.
        let visible = Set(loaded)
        let pivot = offPageOrder.firstIndex(where: visible.contains) ?? (loadedFromEnd ? offPageOrder.count : 0)
        let before = offPageOrder[..<pivot].filter { remaining.remove($0) != nil }
        let after = offPageOrder[pivot...].filter { remaining.remove($0) != nil }
        let other = ids.filter { remaining.remove($0) != nil }
        return loadedFromEnd ? before + other + loaded + after : before + loaded + after + other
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
            let card = HistoryCardLayout.rowCard(in: timeline.rect(ofRow: row), scroll: listScroll)
            frame = timeline.convert(card, to: root)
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
        guard let id = unloadedSelection?.first, visible?.id != id else { return visible }
        return offPageEntry?.id == id ? offPageEntry : nil
    }

    // Switching collections keeps the old rows on screen while the new page
    // loads. Commands sent in the meantime belong to the destination layout.
    private var destinationStyle: HistoryPanelStyle {
        renderedQuery?.filter == filter ? style : resolveStyle?(filter) ?? style
    }

    private func applyStyle(_ value: HistoryPanelStyle) {
        // A keyboard collection change can finish after the user has already
        // entered the results. Keep focus in the newly visible result view.
        let moveFocus = resultsHaveFocus && (style == .grid) != (value == .grid)
        let useGrid = value == .grid
        listScroll.isHidden = useGrid
        gridScroll.isHidden = !useGrid
        // Resolve the sidebar and scroller widths before exposing the first
        // nonempty grid to flow layout. A new window can still have a zero frame.
        if useGrid { window?.contentView?.layoutSubtreeIfNeeded() }
        style = value
        if moveFocus { window?.makeFirstResponder(useGrid ? grid : timeline) }
        updateStyleButton(value)
    }

    private func updateStyleButton(_ value: HistoryPanelStyle) {
        styleButton.image = glyph(value.symbol, uiText("Switch History View"))
            .withSymbolConfiguration(.init(pointSize: 16, weight: .regular))
        styleButton.toolTip = uiText("%@ View · Switch this collection’s layout", value.title)
    }

    private func buildUI() {
        guard let window else { return }
        let root = HistoryBackground()
        root.material = .popover
        root.blendingMode = .behindWindow
        root.state = .active
        window.contentView = root

        configureButton(styleButton, symbol: style.symbol, label: uiText("Switch History View"), action: #selector(showLayouts(_:)))
        configureButton(modeButton, symbol: "square.on.square", label: uiText("Open as Separate Window"), action: #selector(requestModeChange))
        let more = NSButton()
        configureButton(more, symbol: "gearshape", label: uiText("Clipboard Actions"), action: #selector(showActions(_:)))
        configureButton(collectionPickerButton, symbol: "chevron.down", label: uiText("Quick Select Collection…"),
                        action: #selector(showCollectionMenu), usesConstraints: false)
        let add = NSButton()
        configureButton(add, symbol: "plus", label: uiText("Add Collection"), action: #selector(showAddList(_:)),
                        usesConstraints: false)
        let toolbar = NSStackView(views: [modeButton, search, more])
        toolbar.orientation = .horizontal
        toolbar.spacing = 17
        toolbar.alignment = .centerY

        collectionStrip.onChoose = { [weak self] target in self?.chooseCollection(target) }
        collectionStrip.onMenu = { [weak self] target, option in
            guard let self else { return nil }
            invalidatePendingPaste()
            let menu = NSMenu()
            populateCollectionMenu(menu, for: target, option: option)
            return menu
        }
        collectionStrip.sidebar = sidebar
        collectionStrip.onBeginMove = { [weak self] in self?.invalidatePendingPaste() }
        collectionStrip.registerForDraggedTypes(Self.collectionDragTypes)
        collectionStrip.onMove = { [weak self] key, row in self?.moveCollection(key, before: row) ?? false }
        collectionStrip.acceptsDrop = { [weak self] target in self?.acceptsCollectionEntries(target) ?? false }
        collectionStrip.onDrop = { [weak self] info, target in self?.acceptCollectionDrop(info, into: target) ?? false }
        let tabs = HistoryCollectionBar(strip: collectionStrip, overflow: collectionPickerButton, add: add)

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
        contentArea.postsFrameChangedNotifications = true
        NotificationCenter.default.addObserver(self, selector: #selector(sizeEmptyMessage),
                                               name: NSView.frameDidChangeNotification, object: contentArea)
        exampleButton.bezelStyle = .rounded
        exampleButton.controlSize = .regular
        exampleButton.title = uiText("Create Example Clips")
        exampleButton.toolTip = uiText("Add examples to local history without changing the clipboard.")
        exampleButton.target = self
        exampleButton.action = #selector(createExamples)
        exampleButton.isHidden = true
        footer.font = .systemFont(ofSize: NSFont.smallSystemFontSize)
        footer.alignment = .center
        footer.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
        footer.textColor = .secondaryLabelColor
        footer.lineBreakMode = .byTruncatingTail
        undoButton.title = uiText("Undo")
        undoButton.target = self
        undoButton.action = #selector(undoHistoryChange)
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
        let messageCenter = empty.centerYAnchor.constraint(equalTo: contentArea.centerYAnchor)
        emptyCenter = messageCenter
        for view in [listScroll, gridScroll, empty, exampleButton] {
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
            search.heightAnchor.constraint(equalToConstant: 24),
            toolbar.leadingAnchor.constraint(equalTo: root.leadingAnchor, constant: 16),
            toolbar.trailingAnchor.constraint(equalTo: root.trailingAnchor, constant: -16),
            top,
            toolbar.heightAnchor.constraint(equalToConstant: 28),
            tabs.leadingAnchor.constraint(equalTo: root.leadingAnchor, constant: 15),
            tabs.trailingAnchor.constraint(equalTo: root.trailingAnchor, constant: -14),
            tabs.topAnchor.constraint(equalTo: toolbar.bottomAnchor),
            tabs.heightAnchor.constraint(equalToConstant: 49),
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
            messageCenter,
            exampleButton.topAnchor.constraint(equalTo: empty.bottomAnchor, constant: 12),
            exampleButton.centerXAnchor.constraint(equalTo: contentArea.centerXAnchor),
            exampleButton.widthAnchor.constraint(lessThanOrEqualTo: contentArea.widthAnchor, constant: -12),
        ])
        for scroll in [listScroll, gridScroll] {
            let top = scroll.topAnchor.constraint(equalTo: contentArea.topAnchor)
            let bottom = scroll.bottomAnchor.constraint(equalTo: contentArea.bottomAnchor)
            if scroll === listScroll {
                top.constant = HistoryCardLayout.rowInset
                bottom.constant = -HistoryCardLayout.rowInset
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
                    // Ignore intermediate geometry until the original anchor
                    // has been applied. Prefetch once after the drag.
                    guard self?.liveResizeAnchor == nil else { return }
                    self?.updateTitleEditorPosition()
                    self?.loadMoreIfNeeded()
                    self?.refreshVisibleShortcuts()
                    self?.schedulePreviewSelectionUpdate()
                }
            }
            scrollObservers.append(observer)
        }
        gridScroll.isHidden = true
    }

    private func configureButton(_ button: NSButton, symbol: String, label: String, action: Selector,
                                 usesConstraints: Bool = true) {
        button.refusesFirstResponder = true
        button.image = glyph(symbol, label)
        button.bezelStyle = .accessoryBarAction
        button.isBordered = false
        button.target = self
        button.action = action
        button.toolTip = label
        button.setAccessibilityLabel(label)
        if usesConstraints {
            button.widthAnchor.constraint(equalToConstant: 24).isActive = true
            button.heightAnchor.constraint(equalToConstant: 24).isActive = true
        } else {
            button.setFrameSize(NSSize(width: 24, height: 24))
        }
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
        sidebar.registerForDraggedTypes(Self.collectionDragTypes)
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
        timeline.rowHeight = HistoryCardLayout.listCardHeight + HistoryCardLayout.spacing
        timeline.backgroundColor = .clear
        listScroll.drawsBackground = false
        timeline.allowsMultipleSelection = true
        timeline.usesAlternatingRowBackgroundColors = false
        timeline.dataSource = self
        timeline.delegate = self
        timeline.target = self
        timeline.doubleAction = #selector(activateSelection)
        timeline.onContextMenu = { [weak self] row, option in
            self?.entryMenu(at: row, option: option)
        }
        timeline.setAccessibilityLabel(uiText("Clipboard entries"))
        timeline.setDraggingSourceOperationMask(.copy, forLocal: false)
        timeline.setDraggingSourceOperationMask([.copy, .move], forLocal: true)
        timeline.registerForDraggedTypes(Self.dragTypes)
        listScroll.documentView = timeline
        listScroll.hasVerticalScroller = true
        listScroll.verticalScroller?.controlSize = .small
        listScroll.autohidesScrollers = true
    }

    private func configureGrid() {
        let layout = HistoryGridLayout()
        layout.minimumInteritemSpacing = HistoryCardLayout.spacing
        layout.minimumLineSpacing = HistoryCardLayout.spacing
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
        grid.registerForDraggedTypes(Self.dragTypes)
        grid.register(HistoryCard.self, forItemWithIdentifier: HistoryCard.identifier)
        grid.onDoubleClick = { [weak self] row in self?.activateCandidate(at: row) }
        gridScroll.documentView = grid
        gridScroll.hasVerticalScroller = true
        gridScroll.verticalScroller?.controlSize = .small
        // Reserve a legacy scroller before the first flow layout pass so it
        // can't push the second item onto a new row as the grid fills.
        gridScroll.autohidesScrollers = false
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
            navigateFromPicker(.all, search: searchText)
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
        updateStyleButton(destinationStyle)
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
        requiresReselection = false
        listScroll.contentView.scroll(to: .zero)
        gridScroll.contentView.scroll(to: .zero)
        updateSelection([])
    }

    func panelSnapshot() -> HistoryPanelSnapshot? {
        snapshot(forModeSwitch: false)
    }

    private func snapshot(forModeSwitch: Bool) -> HistoryPanelSnapshot? {
        if let openingCapture, !openingCapture.changedQuery, let resume = openingCapture.resume { return resume }
        if let resume = openingPage?.resume { return resume }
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
        let requiredRows = (loadedFromEnd || pages.offset > 0) && hasCurrentRows ? entries.count
            : min(Self.maximumBatchSelection, max((firstVisibleRow ?? 0) + pageSize, lastSelectedRow + 1))
        return HistoryPanelSnapshot(
            filter: query.filter, query: boundedText, selection: selection,
            firstVisibleID: firstVisibleID, visibleOffset: visibleOffset, scrollY: origin,
            requiredRows: min(requiredRows, HistoryPageWindow.capacity), pageOffset: hasCurrentRows ? pages.offset : 0,
            loadedFromEnd: hasCurrentRows && loadedFromEnd,
            keepsUnloadedSelection: hasCurrentRows && unloadedSelection != nil,
            offPageOrder: hasCurrentRows ? offPageOrder : [], style: style,
            focusesResults: window?.firstResponder === timeline || window?.firstResponder === grid,
            offPageEntry: hasCurrentRows && unloadedSelection != nil ? firstSelectedEntry : nil,
            keyboardSelectionRange: hasCurrentRows ? keyboardSelectionRange : nil
        )
    }

    private func restoreViewport(_ state: HistoryPanelSnapshot, restoresSelection: Bool = true, pinnedRefresh: Bool = false) {
        refreshing = true
        defer { finishRefreshing() }
        if restoresSelection, let previous = state.selection, !pinnedRefresh || !previous.isEmpty {
            restoreSelection(previous, keepsUnloaded: state.keepsUnloadedSelection, requiringAll: true)
            // Reversing Shift must shrink only the range added by the keyboard.
            // In a grid the moving end need not be the last ID in selection order.
            if let range = state.keyboardSelectionRange, selectedEntryIDs == previous,
               previous.contains(range.anchorID), previous.contains(range.leadID) {
                keyboardSelectionRange = range
            } else {
                keyboardSelectionRange = nil
            }
            if unloadedSelection != nil {
                offPageOrder = state.offPageOrder
                offPageEntry = state.offPageEntry
            }
        }
        window?.contentView?.layoutSubtreeIfNeeded()
        let scroll = style == .grid ? gridScroll : listScroll
        let clip = scroll.contentView
        let anchor = state.firstVisibleID.flatMap { id in entries.firstIndex { $0.id == id } }.flatMap(rowFrame)
        // On a pinned picker the first slot follows new copies at the top.
        // Farther down, keep the same partially visible row under the pointer.
        let followsTop = pinnedRefresh && !state.loadedFromEnd && state.pageOffset == 0 && state.scrollY <= 0
        let position = followsTop ? 0 : anchor.map { $0.minY + (style == state.style ? state.visibleOffset : 0) } ?? state.scrollY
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
            // During bounds changes AppKit may still have cells from the previous
            // viewport. Anchor scrolling to layout frames at the new position.
            let viewport = gridScroll.documentVisibleRect
            let attributes = grid.collectionViewLayout?.layoutAttributesForElements(in: viewport) ?? []
            let indexes = attributes.compactMap { item -> Int? in
                guard item.representedElementCategory == .item, item.frame.intersects(viewport),
                      let row = item.indexPath?.item, entries.indices.contains(row) else { return nil }
                return row
            }
            guard let first = indexes.min(), let last = indexes.max() else { return nil }
            return first..<(last + 1)
        }
        let rows = NSIntersectionRange(timeline.rows(in: listScroll.documentVisibleRect), NSRange(0..<entries.count))
        return rows.length > 0 ? rows.location..<NSMaxRange(rows) : nil
    }

    func finishOpeningCapture(newCaptures: Int, resetsHistory: Bool, canPaste: Bool,
                              requiresLatestSelection: Int64? = nil,
                              onSuppressedPaste: (() -> Void)? = nil) {
        guard let capture = openingCapture else { return }
        openingCapture = nil
        guard let window, isPresented else { return }
        let hadResultsFocus = resultsHaveFocus
        let isComposing = searchHasMarkedText
        var resume = capture.changedQuery ? nil : capture.resume
        if !capture.changedQuery, !isComposing, resetsHistory, newCaptures > 0 {
            changeFilter(sections.first?.filter ?? .all, query: "")
            resume = nil
            if !isChoosing && !(vimNavigation && hadResultsFocus) { window.makeFirstResponder(search) }
        }

        // The empty placeholder is not a completed page. Hand over the pending
        // keys before starting the read, so editing or dismissal can revoke them.
        renderedQuery = nil
        openingPage = OpeningPage(resume: resume, capturedWhileClosed: capture.capturedWhileClosed,
                                  pinnedRefresh: capture.pinnedRefresh)
        capturesSinceRender = max(capturesSinceRender, newCaptures)
        if window.isKeyWindow, !isComposing, acceptsHistoryCommand {
            searchInput = SearchInput(navigation: capture.navigation, command: capture.command,
                                      destination: pasteDestination?.processIdentifier, clipboardVersion: clipboardVersion?(),
                                      capture: CaptureConfirmation(canPaste: canPaste, latestID: requiresLatestSelection,
                                                                   onSuppressedPaste: onSuppressedPaste))
            // A queued arrow can take focus back from the field editor. Check
            // Edit menu commands against the focus before replaying those keys.
            if !hadResultsFocus {
                switch capture.command {
                case .paste(_, .singleSelection)?, .copy(_)?: searchInput.command = nil
                default: break
                }
            }
        }
        startSearch()
        updateFooter()
    }

    private func openingQueryDidChange() {
        candidateClick = nil
        keyboardFocusVersion &+= 1
        openingPage = nil
        openingCapture?.changedQuery = true
        discardQueuedOpeningInput()
    }

    func discardQueuedOpeningInput() {
        cancelSelectionRead()
        if isWaitingForPage { cancelPageRead() }
        searchInput = SearchInput()
        openingCapture?.navigation.removeAll()
        openingCapture?.command = nil
    }

    @discardableResult
    private func loadMoreIfNeeded(towardEnd requested: Bool? = nil) -> Bool {
        guard !isHistorySuspended, !switchingWindow, titleEdit == nil, pages.incomplete, !refreshing, !entries.isEmpty,
              hasReadyResults, !searchFailed else { return false }
        let towardEnd: Bool
        if let requested {
            guard pages.canLoad(towardEnd: requested) else { return false }
            towardEnd = requested
        } else {
            let nearTop: Bool, nearBottom: Bool
            if style == .grid {
                let bounds = gridScroll.contentView.bounds
                nearTop = bounds.minY < 360
                nearBottom = bounds.maxY > grid.frame.height - 360
            } else {
                let visible = timeline.rows(in: listScroll.contentView.bounds)
                nearTop = visible.location < 10
                nearBottom = NSMaxRange(visible) >= entries.count - 10
            }
            if nearBottom && pages.canLoad(towardEnd: true) { towardEnd = true }
            else if nearTop && pages.canLoad(towardEnd: false) { towardEnd = false }
            else { return false }
        }
        let returning = towardEnd == loadedFromEnd
        let waiting = requested != nil
        if let read = pageRead {
            // A rapid reversal must not promote a prefetch from the opposite edge.
            if case .extend(let back) = read.purpose, returning != back {
                cancelPageRead()
            } else {
                if waiting { waitForPage(read.token) }
                return isWaitingForPage
            }
        }
        let range = pages.request(returning: returning)
        if onSearch != nil {
            if searchRequest != nil || pageNeedsRefresh {
                guard waiting || searchRequest == nil else { return false }
                reloadEdge(returning: returning, waiting: waiting)
            } else {
                readPage(.extend(returning: returning), fromEnd: loadedFromEnd, offset: range.lowerBound,
                         limit: range.count, waiting: waiting)
            }
            return isWaitingForPage
        }
        let fetch = loadedFromEnd ? onEndingPage : onFilter
        let page = fetch?(filter, searchText, range.lowerBound, range.count) ?? []
        if !extendPage(page, returning: returning, waiting: waiting) {
            let viewport = panelSnapshot()
            let replacement = pages.reload(returning: returning)
            refresh(maximumVisible: replacement.count - 1, fromEnd: loadedFromEnd, offset: replacement.lowerBound)
            if let viewport { restoreViewport(viewport, restoresSelection: false) }
        }
        return false
    }

    private func reloadEdge(returning: Bool, waiting: Bool) {
        let replacement = pages.reload(returning: returning)
        readPage(.reload, fromEnd: loadedFromEnd, offset: replacement.lowerBound,
                 limit: replacement.count, waiting: waiting)
    }

    private func waitForPage(_ token: HistorySearchCancellation) {
        guard pageRead?.token === token else { return }
        pageRead?.waiting = true
        updateCandidateShortcuts()
        updateFooter()
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.16) { [weak self, weak token] in
            guard let self, let token, pageRead?.token === token, !searchFailed else { return }
            showsSearchProgress = true
            updateFooter()
        }
    }

    private func cancelPageRead() {
        guard let read = pageRead else { return }
        read.token.cancel()
        pageRead = nil
        if read.waiting {
            searchFailed = false
            showsSearchProgress = false
            searchInput = SearchInput()
            updateFooter()
            updateCandidateShortcuts()
        }
    }

    private func readPage(_ purpose: PageRead.Purpose, fromEnd: Bool, offset: Int = 0, limit: Int, waiting: Bool) {
        guard let onSearch else { return }
        let query = currentQuery
        // Prioritize navigation over a full count on the same serial reader.
        countRequest?.cancel()
        countRequest = nil
        // A jump can supersede an automatic refresh or a scroll prefetch.
        if searchRequest != nil {
            searchRequest?.cancel()
            searchRequest = nil
        }
        pageRead?.token.cancel()
        let requestedWindow = pages
        let read = PageRead(purpose: purpose, fromEnd: fromEnd, offset: offset, limit: limit, waiting: waiting)
        pageRead = read
        searchFailed = false
        if waiting { waitForPage(read.token) }
        let receive: ([ClipSummary]?, HistorySelectionPage?, Int) -> Void = { [weak self] page, selection, start in
            guard let self, let active = pageRead, active.token === read.token, !read.token.isCancelled else { return }
            guard currentQuery == query, renderedQuery == query, openingCapture == nil, titleEdit == nil else {
                cancelPageRead()
                return
            }
            showsSearchProgress = false
            guard let page else {
                // A preview handles Return itself. Let the next arrow retry
                // from the same clip instead of trapping focus on a failed page.
                if isPagingPreview { cancelPageRead(); return }
                // A speculative read can be retried at the next scroll. A
                // keyboard action needs an explicit retry, without submission.
                if active.waiting {
                    searchInput = SearchInput()
                    searchFailed = true
                    updateFooter()
                } else { pageRead = nil }
                return
            }
            if case .locate(let anchor) = purpose {
                let current = isPagingPreview
                    ? onPreviewSelectionChange != nil && searchInput.previewAnchor == anchor && selectedEntryIDs.first == anchor
                    : keyboardSelectionRange?.leadID == anchor && selectedEntryIDs.contains(anchor)
                guard current, page.prefix(limit - 1).contains(where: { $0.id == anchor }) else {
                    let expiredRange = current && !isPagingPreview
                    cancelPageRead()
                    if expiredRange { clearExpiredSelection() }
                    return
                }
            }
            pageRead = nil
            switch purpose {
            case .locate:
                // Restoring a scrolled-away range continues the same gesture.
                // An explicit Home/End jump can start a separate range.
                let range = keyboardSelectionRange
                render(page, for: query, maximumVisible: limit - 1, offset: start, preservingUnloadedSelection: true)
                keyboardSelectionRange = range
            case .extend(let returning):
                guard pages == requestedWindow, extendPage(page, returning: returning, waiting: active.waiting) else {
                    // A capture can move the boundary before its UI notification.
                    // Replace the affected range in one snapshot, keeping the anchor.
                    reloadEdge(returning: returning, waiting: active.waiting)
                    return
                }
            case .reload:
                if page.isEmpty && offset > 0 {
                    readPage(.reload, fromEnd: fromEnd, limit: pageSize + 1, waiting: active.waiting)
                    return
                }
                let viewport = panelSnapshot()
                let original = selectedEntryIDs
                render(page, for: query, maximumVisible: limit - 1, fromEnd: fromEnd, offset: offset)
                if let viewport { restoreViewport(viewport, restoresSelection: false) }
                if !original.isEmpty, original != selectedEntryIDs {
                    // A missing anchor must not turn Down + Return into a paste
                    // relative to the first remaining result.
                    searchInput = SearchInput()
                    clearExpiredSelection()
                    return
                }
            case .boundary:
                render(page, for: query, fromEnd: fromEnd, preservingUnloadedSelection: true, keepMatchCount: !pageNeedsRefresh)
                scrollToResultBoundary(fromEnd: fromEnd)
            case .selectAll:
                guard applySelectAll(selection ?? selectionPage(for: page)) else {
                    searchInput = SearchInput()
                    updateFooter()
                    return
                }
            }
            guard active.waiting else { return }
            updateCandidateShortcuts()
            replaySearchInput(for: query)
        }
        if case .locate(let anchor) = purpose {
            guard let onAnchoredPage else { cancelPageRead(); return }
            onAnchoredPage(query, anchor, limit, read.token) { receive($0?.rows, nil, $0?.offset ?? 0) }
        } else if case .selectAll = purpose, let onSelectAll {
            onSelectAll(query, panelSnapshot()?.firstVisibleID, Self.maximumBatchSelection, read.token) {
                receive($0?.rows, $0, offset)
            }
        } else {
            onSearch(query, offset, limit, fromEnd, read.token) { receive($0, nil, offset) }
        }
    }

    private func extendPage(_ page: [ClipSummary], returning: Bool, waiting: Bool) -> Bool {
        guard let step = pages.move(page, returning: returning, over: entries) else { return false }
        // The user may already be back on the page we were about to evict.
        if !waiting, !step.removed.isEmpty, let visibleRows, visibleRows.overlaps(step.removed) { return true }
        let shiftsRows = step.prepend || !step.removed.isEmpty
        let viewport = shiftsRows ? panelSnapshot() : nil
        let prior = shiftsRows ? selectedEntryIDs : unloadedSelection
        let priorOrder = prior.map(displayOrder) ?? []
        let first = firstSelectedEntry
        refreshing = true
        pages = step.window
        if !step.added.isEmpty {
            changingSelection = true
            if !step.removed.isEmpty {
                // Replace both edges as one AppKit update. No intermediate
                // selection, row count, or candidate numbers escape the swap.
                entries.removeSubrange(step.removed)
                entries.insert(contentsOf: step.added, at: step.prepend ? 0 : entries.count)
                if style == .grid { grid.reloadData() } else { timeline.reloadData() }
            } else {
                let start = step.prepend ? 0 : entries.count
                entries.insert(contentsOf: step.added, at: start)
                let indexes = start..<(start + step.added.count)
                if style == .grid {
                    grid.insertItems(at: Set(indexes.map { IndexPath(item: $0, section: 0) }))
                } else {
                    timeline.insertRows(at: IndexSet(integersIn: indexes), withAnimation: [])
                }
            }
            changingSelection = false
            if let prior {
                restoreSelection(prior, keepsUnloaded: true)
                if unloadedSelection != nil {
                    offPageOrder = priorOrder
                    offPageEntry = first
                }
            }
        }
        if let viewport { restoreViewport(viewport, restoresSelection: false) }
        else { finishRefreshing() }
        if !needsMore || totalMatches == nil { refreshMatchCount(for: currentQuery) }
        updateFooter()
        scheduleCandidateShortcutsUpdate()
        return true
    }

    private func select(_ selected: IndexSet, scrollTo row: Int? = nil, unloadedIDs: [Int64]? = nil) {
        changingSelection = true
        updateSelection(selected, unloadedIDs: unloadedIDs)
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

    private func updateSelection(_ selected: IndexSet, unloadedIDs: [Int64]? = nil) {
        selectionRevision &+= 1
        // Returning to the same row must not revive a pending confirmation.
        // Background page reloads can move the same IDs to different rows.
        if !refreshing, selected != selectionRange || unloadedIDs != unloadedSelection {
            keyboardFocusVersion &+= 1
        }
        if !selected.isEmpty { requiresReselection = false }
        if !refreshing, selectionRead != nil { cancelSelectionRead() }
        unloadedSelection = unloadedIDs
        if offPageEntry?.id != unloadedIDs?.first { offPageEntry = nil }
        if unloadedIDs == nil { offPageOrder = [] }
        selectionOrder.removeAll(where: { !selected.contains($0) })
        let existing = Set(selectionOrder)
        selectionOrder.append(contentsOf: selected.filter { !existing.contains($0) })
        selectionRange = selected
        dragAnchorEvent = nil
    }

    func invalidateSelection(removing ids: Set<Int64>) {
        guard !ids.isDisjoint(with: selectedEntryIDs) else { return }
        cancelSelectionRead()
        clearExpiredSelection()
    }

    private func clearExpiredSelection() {
        keyboardSelectionRange = nil
        requiresReselection = true
        select([])
    }

    private func restoreSelection(_ ids: [Int64], keepsUnloaded: Bool, requiringAll: Bool = false) {
        let indices = Dictionary(uniqueKeysWithValues: entries.enumerated().map { ($0.element.id, $0.offset) })
        let restored = ids.compactMap { indices[$0] }
        // Enforce a complete saved selection even if Return arrives after
        // this read. Off-page IDs are checked together by withSelection.
        if requiringAll, !keepsUnloaded, restored.count != ids.count {
            clearExpiredSelection()
            return
        }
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
        totalMatches = needsMore ? nil : pages.minimumCount
        guard needsMore, let onMatchCount else { return }
        let request = HistorySearchCancellation()
        countRequest = request
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.15) { [weak self, weak request] in
            guard let self, let request, countRequest === request, currentQuery == query else { return }
            onMatchCount(query.filter, query.text, request) { [weak self] count in
                guard let self, countRequest === request, !request.isCancelled,
                      renderedQuery == query, currentQuery == query else { return }
                countRequest = nil
                totalMatches = count
                updateFooter()
            }
        }
    }

    private func announceFooter() {
        NSAccessibility.post(element: footer, notification: .announcementRequested,
                             userInfo: [.announcement: footer.stringValue,
                                        .priority: NSAccessibilityPriorityLevel.medium.rawValue])
    }

    private func updateFooter() {
        let searching = isWaitingForPage || ((renderedQuery != nil || searchRequest != nil || searchTask != nil)
            && renderedQuery != currentQuery)
        let progressText = isWaitingForPage || openingPage != nil ? uiText("Loading clips…") : uiText("Searching…")
        let accessBlocked = monitoring && showAccessHint
        if let request = pendingDeletion, !matchesDeletionSelection(request) {
            clearDeletionConfirmation()
        }
        let isConfirming = pendingDeletion != nil
        cancelDeletionButton.isHidden = !isConfirming
        confirmDeletionButton.isHidden = !isConfirming
        let hasUndo = hasHistoryUndo
        undoButton.isHidden = isConfirming || !hasUndo
        undoButton.toolTip = offersExampleUndo ? uiText("Remove unchanged example clips") : uiText("Restore deleted clips")
        if !undoButton.isHidden {
            undoButton.title = resultsHaveFocus ? uiText("Undo ⌘Z") : uiText("Undo")
        }
        clipboardPermissionButton.isHidden = isConfirming || deletedCount > 0 || !accessBlocked
        let selectionCount = unloadedSelection?.count ?? selectionRange.count
        let offPageCount = hasReadyResults ? max(0, selectionCount - selectionRange.count) : 0
        let wantsAutoPaste = mode == .panel && pastesSelection
        let copiesSelection = !wantsAutoPaste || !automaticPasteAvailable
        // Confirmation, undo and blocked-access controls must always remain reachable.
        let collapsed = hidesStatusBar && !isConfirming && !hasUndo && !accessBlocked
            && !requiresReselection && offPageCount == 0
        if statusBar.isHidden != collapsed {
            statusBar.isHidden = collapsed
            statusBarBottom?.constant = collapsed ? Self.statusBarHeight : 0
        }
        footer.textColor = isConfirming || hasUndo ? .labelColor : .secondaryLabelColor
        if let request = pendingDeletion {
            confirmDeletionButton.title = removesFromUnsearchedHistory ? uiText("Remove") : uiText("Delete")
            footer.stringValue = removesFromUnsearchedHistory
                ? uiText("Remove %lld clips from History?", Int64(request.ids.count))
                : uiText("Delete %lld clips?", Int64(request.ids.count))
        } else if showsPasteProgress, deletedCount == 0, !accessBlocked, !searching {
            footer.stringValue = uiText("Loading clips…")
        } else if offPageCount > 0 {
            footer.stringValue = uiText("%lld selected · %lld on other pages", Int64(selectionCount), Int64(offPageCount))
        } else if deletedCount > 0 {
            if undoIncludesHiddenClips {
                footer.stringValue = deletedCount == 1 ? uiText("Clip removed from History")
                    : uiText("%lld clips removed from History", Int64(deletedCount))
            } else {
                footer.stringValue = deletedCount == 1 ? uiText("Clip deleted") : uiText("%lld clips deleted", Int64(deletedCount))
            }
        } else if offersExampleUndo {
            footer.stringValue = uiText("Added %lld example clips", Int64(exampleState.count))
        } else if !monitoring {
            footer.stringValue = uiText("Capture paused")
        } else if accessBlocked {
            footer.stringValue = uiText("Clipboard access blocked")
        } else if searchFailed {
            footer.stringValue = uiText("Search failed")
        } else if searching {
            footer.stringValue = progressText
        } else if selectionCount > 1 {
            footer.stringValue = copiesSelection
                ? uiText("%lld selected   ·   Return to copy", Int64(selectionCount))
                : uiText("%lld selected   ·   Return to paste", Int64(selectionCount))
        } else if openingCapture != nil {
            footer.stringValue = ""
        } else if requiresReselection {
            footer.stringValue = uiText("History is ready. Choose a clip again.")
        } else if let totalMatches {
            footer.stringValue = totalMatches == 1 ? uiText("1 item") : uiText("%lld items", Int64(totalMatches))
        } else {
            footer.stringValue = uiText("%lld+ items", Int64(pages.minimumCount))
        }
        footer.toolTip = uiText("↑ ↓ Choose   Space Preview")
        // Keep scroll views in the responder chain for queued navigation.
        // Hide obsolete results on slow searches even when the status bar is off.
        let covered = searchFailed || showsSearchProgress
        let opacity: CGFloat = covered ? 0 : searching && openingCapture == nil ? 0.45 : 1
        listScroll.alphaValue = opacity
        gridScroll.alphaValue = opacity
        let canOfferExamples = !covered && !searching && hasReadyResults && entries.isEmpty
            && filter == .all && searchText.isEmpty && monitoring && !accessBlocked
            && !exampleState.offersUndo && !exampleState.busy && !hasUndo
        emptyMessage = nil
        empty.toolTip = nil
        empty.setAccessibilityHelp(nil)
        exampleButton.isHidden = !canOfferExamples
        emptyCenter?.constant = canOfferExamples ? -20 : 0
        if covered {
            empty.stringValue = searchFailed ? uiText("Could not search history. Press Return to retry.") : progressText
            empty.isHidden = false
            return
        }
        if openingCapture != nil {
            empty.stringValue = uiText("Reading the latest copy…")
            empty.isHidden = false
            return
        }
        empty.isHidden = !hasReadyResults || !entries.isEmpty
        guard !empty.isHidden else { return }
        if !searchText.isEmpty {
            empty.stringValue = uiText("No matching clips")
        } else if case .list(let id) = filter, let list = lists.first(where: { $0.id == id }) {
            showEmptyCollection(smart: list.rule != nil)
        } else if filter == .pinned {
            showEmptyCollection(smart: false)
        } else if !monitoring {
            showEmptyMessage(title: uiText("Clipboard capture paused"),
                             detail: uiText("Choose “%@” from the gear menu.", uiText("Resume Capture")))
        } else if accessBlocked {
            showEmptyMessage(title: uiText("Clipboard access blocked"),
                             detail: settingsText("System Settings → Privacy & Security → Paste from Other Apps"))
        } else if filter == .all {
            let detail = shortcutLabel.map {
                uiText("Copy something in another app.\nPress %@, choose a clip, then press Return.", $0)
            } ?? uiText("Copy something in another app to start recording.")
            showEmptyMessage(title: uiText("No clipboard history yet"), detail: detail)
        } else {
            empty.stringValue = uiText("No clips here yet")
        }
    }

    private func showEmptyCollection(smart: Bool) {
        let title = smart ? uiText("No matching items") : uiText("This list is empty")
        let detail = smart ? uiText("Items matching the rules will appear here.") : uiText("Items saved to this list will appear here.")
        showEmptyMessage(title: title, detail: detail)
    }

    private func showEmptyMessage(title: String, detail: String) {
        let paragraph = NSMutableParagraphStyle()
        paragraph.alignment = .center
        paragraph.paragraphSpacing = 5
        let label = NSMutableAttributedString(string: title + "\n" + detail, attributes: [
            .font: NSFont.systemFont(ofSize: 13), .foregroundColor: NSColor.secondaryLabelColor, .paragraphStyle: paragraph
        ])
        label.addAttributes([.font: NSFont.systemFont(ofSize: 16, weight: .semibold), .foregroundColor: NSColor.labelColor],
                            range: NSRange(location: 0, length: title.utf16.count))
        let short = label.attributedSubstring(from: NSRange(location: 0, length: title.utf16.count))
        emptyMessage = (label, short)
        sizeEmptyMessage()
    }

    @objc private func sizeEmptyMessage() {
        guard let emptyMessage, !empty.isHidden else { return }
        // A sidebar can narrow the content even without a window resize.
        // Keep the action visible and restore the full hint as soon as it fits.
        let area = contentArea.bounds.size
        let size = NSSize(width: max(1, area.width - 48), height: .greatestFiniteMagnitude)
        let required = emptyMessage.full.boundingRect(with: size, options: [.usesLineFragmentOrigin, .usesFontLeading])
        let reserve: CGFloat = exampleButton.isHidden ? 8 : 48
        let compact = area.width > 48 && area.height > 0 && ceil(required.height) + reserve > area.height
        empty.attributedStringValue = compact ? emptyMessage.short : emptyMessage.full
        let hint = compact ? emptyMessage.full.string : nil
        empty.toolTip = hint
        empty.setAccessibilityHelp(hint)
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
        listCells.add(cell)
        let entry = entries[row]
        let thumbnail = entry.kind == .image ? onThumbnail?(entry) : nil
        let excerpt = richTextExcerpt(for: entry, in: .rich)
        cell.update(entry, rich: style == .rich, thumbnail: thumbnail, loadThumbnail: onLoadThumbnail,
                    excerpt: excerpt.cached, loadExcerpt: excerpt.load,
                    search: style == .grid ? nil : cardSearch,
                    adaptsRichTextInDarkMode: adaptsRichTextInDarkMode)
        cell.setLifted(liftedClip?.id == entry.id)
        let badge = candidateBadge(at: row)
        cell.setCandidateShortcut(badge.hint, bottomInset: badge.bottomInset)
        return cell
    }

    func tableViewSelectionDidChange(_ notification: Notification) {
        guard !changingSelection else { return }
        if notification.object as? NSTableView === sidebar {
            guard sections.indices.contains(sidebar.selectedRow) else { return }
            let next = sections[sidebar.selectedRow].filter
            guard next != filter else { return }
            guard !searchHasMarkedText else {
                updateCollectionSelection()
                return
            }
            chooseCollection(next, focusSearch: false)
        } else if style != .grid {
            keyboardSelectionRange = nil
            updateSelection(timeline.selectedRowIndexes)
            updateFooter()
            schedulePreviewSelectionUpdate()
        }
    }

    func controlTextDidBeginEditing(_ notification: Notification) {
        if !undoButton.isHidden { undoButton.title = uiText("Undo") }
        guard notification.object as? NSSearchField === search,
              let editor = search.currentEditor() as? NSTextView else { return }
        // The field editor sends selection changes for marked input even when
        // the control sends no text change until the final commit.
        NotificationCenter.default.addObserver(self, selector: #selector(searchSelectionDidChange(_:)),
                                               name: NSTextView.didChangeSelectionNotification, object: editor)
    }

    @objc private func searchSelectionDidChange(_ notification: Notification) {
        guard let editor = notification.object as? NSTextView,
              editor === search.currentEditor(), editor.hasMarkedText() else { return }
        updateCandidateModifiers(candidateModifierFlags)
        invalidatePendingPaste()
        // Cancelling by replacing the marked range with an empty string can
        // clear the mark *after* the last notification, even for a replacement
        // that removed part of the old query. Read only the settled text.
        guard markedSearchCheck == nil else { return }
        let check = DispatchWorkItem { [weak self, weak editor] in
            guard let self else { return }
            markedSearchCheck = nil
            guard let editor, editor === search.currentEditor() else { return }
            settleSearchComposition()
        }
        markedSearchCheck = check
        DispatchQueue.main.async(execute: check)
    }

    private func settleSearchComposition() {
        guard !switchingWindow, !isHistorySuspended, isPresented, !searchHasMarkedText else { return }
        if search.stringValue != committedSearchText { searchTextDidChange() }
        else { updateCandidateModifiers(candidateModifierFlags) }
    }

    func controlTextDidChange(_ notification: Notification) {
        guard notification.object as? NSSearchField === search else { return }
        searchTextDidChange()
    }

    private func searchTextDidChange() {
        // Committing marked text need not generate another flagsChanged.
        // Hide the numbers while composing without forgetting held keys.
        updateCandidateModifiers(candidateModifierFlags)
        if searchHasMarkedText {
            invalidatePendingPaste()
            return
        }
        let previouslyReady = openingCapture == nil && renderedQuery == Query(filter: filter, text: committedSearchText)
        committedSearchText = search.stringValue
        cancelSearch()
        openingQueryDidChange()
        let query = currentQuery
        if pageNeedsRefresh { renderedQuery = nil }
        if let transientLinkQuery, transientLinkQuery != query.text {
            self.transientLinkQuery = nil
            onFilterChanged?(query.filter)
        }
        defer { updateFooter() }
        if previouslyReady != hasReadyResults { updateCandidateShortcuts() }
        if renderedQuery == query, needsMore, totalMatches == nil { refreshMatchCount(for: query) }
        guard openingCapture == nil, renderedQuery != query else { return }
        let generation = searchGeneration
        let task = DispatchWorkItem { [weak self] in
            guard let self, searchGeneration == generation else { return }
            searchTask = nil
            startSearch()
        }
        searchTask = task
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.11, execute: task)
    }

    private func startSearch() {
        guard !isHistorySuspended, openingCapture == nil, searchRequest == nil, !hasReadyResults else { return }
        searchTask?.cancel()
        searchTask = nil
        let query = currentQuery
        let request = HistorySearchCancellation()
        searchRequest = request
        if searchFailed {
            searchFailed = false
            showsSearchProgress = true
            updateFooter()
        } else {
            // Most queries finish before the delay. Avoid flashing a progress
            // screen on every keystroke while still exposing slow searches.
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.16) { [weak self, weak request] in
                guard let self, let request, searchRequest === request else { return }
                showsSearchProgress = true
                updateFooter()
            }
        }
        let resume = openingPage?.resume
        let fromEnd = resume?.loadedFromEnd ?? false
        let additional = fromEnd ? 0 : (openingPage?.capturedWhileClosed ?? 0) + capturesSinceRender
        let range = resume?.readRange(adding: additional) ?? (0..<pageSize)
        requestWindow(query, range: range, fromEnd: fromEnd, request: request) { [weak self] results, start in
            guard let self, searchRequest === request, !request.isCancelled, currentQuery == query else { return }
            searchRequest = nil
            showsSearchProgress = false
            guard let results else {
                searchInput = SearchInput()
                searchFailed = true
                updateFooter()
                return
            }
            let pinnedRefresh = openingPage?.pinnedRefresh == true
            openingPage = nil
            render(results, for: query, maximumVisible: range.count, fromEnd: fromEnd, offset: start)
            if let resume {
                restoreViewport(resume, pinnedRefresh: pinnedRefresh)
                if requiresReselection, let command = searchInput.command {
                    // A queued arrow no longer has its original anchor. Only
                    // an explicit digit identifies a slot in the new viewport.
                    switch command {
                    case .paste(_, .candidate): break
                    default:
                        searchInput.command = nil
                        searchInput.capture?.onSuppressedPaste?()
                    }
                }
            }
            replaySearchInput(for: query)
        }
    }

    // Retention or deletion may have removed a saved range. In that case
    // re-read the origin once, under the same cancellable request.
    private func requestWindow(_ query: Query, range: Range<Int>, fromEnd: Bool, request: HistorySearchCancellation,
                               completion: @escaping ([ClipSummary]?, Int) -> Void) {
        let offset = range.lowerBound
        let limit = range.count + 1
        let receive: ([ClipSummary]?) -> Void = { [weak self] page in
            guard !request.isCancelled else { return }
            if offset > 0, page?.isEmpty == true {
                self?.requestWindow(query, range: 0..<range.count, fromEnd: fromEnd,
                                    request: request, completion: completion)
            } else { completion(page, offset) }
        }
        if let onSearch {
            onSearch(query, offset, limit, fromEnd, request, receive)
        } else {
            let fetch = fromEnd ? onEndingPage : onFilter
            receive(fetch?(query.filter, query.text, offset, limit) ?? [])
        }
    }

    private func replaySearchInput(for query: Query) {
        var input = searchInput
        searchInput = SearchInput()
        guard let window, window.isVisible, acceptsHistoryCommand,
              hasReadyResults, currentQuery == query, !searchHasMarkedText else { return }
        if let anchor = input.previewAnchor {
            // A quick preview can own the keyboard instead of the picker.
            guard onPreviewSelectionChange != nil, selectedEntryIDs.first == anchor else { return }
            for offset in input.previewSteps { _ = moveQuickPreviewSelection(by: offset) }
            return
        }
        guard window.isKeyWindow else { return }
        if input.capture?.latestID != nil, input.capture?.restoredIDs == nil {
            input.capture?.restoredIDs = selectedEntryIDs
        }
        for step in input.navigation { performResultNavigation(step) }
        guard window.isKeyWindow, acceptsHistoryCommand, currentQuery == query else { return }
        // An earlier step may itself need another page. Keep the original
        // clipboard version and destination, even across several page reads.
        if isWaitingForPage {
            searchInput.command = input.command
            searchInput.destination = input.destination
            searchInput.clipboardVersion = input.clipboardVersion
            searchInput.capture = input.capture
            return
        }
        guard let command = input.command, hasReadyResults else { return }
        if let capture = input.capture {
            switch command {
            case .preview: break
            default:
                guard input.destination == pasteDestination?.processIdentifier,
                      input.clipboardVersion == clipboardVersion?() else { return }
                guard capture.canPaste else { capture.onSuppressedPaste?(); return }
                // A number names a visible slot. Scrolling alone, or pressing
                // Up at the top edge, doesn't select a different clip.
                if case .paste(_, .candidate) = command { break }
                if let latest = capture.latestID, let original = capture.restoredIDs,
                   original != [latest], selectedEntryIDs == original {
                    capture.onSuppressedPaste?()
                    return
                }
            }
        }
        guard !entries.isEmpty else { return }
        switch command {
        case .paste(let action, let target):
            guard input.destination == pasteDestination?.processIdentifier,
                  input.clipboardVersion == clipboardVersion?() else { return }
            if case .singleSelection = target, !canPasteSelectedClip { return }
            submitKeyboardPaste(action, target: target, onExpired: input.capture?.onSuppressedPaste)
        case .copy(let action):
            if input.clipboardVersion == clipboardVersion?() {
                perform(action, onExpired: input.capture?.onSuppressedPaste)
            }
        case .preview: previewFromKeyboard()
        case .item, .save: performSingleCommand(command, onExpired: input.capture?.onSuppressedPaste)
        case .navigate: break
        }
    }

    /// Skip the typing delay for an explicit command. Reuse the in-flight
    /// query, keeping only the final confirmation and a bounded set of steps.
    private func waitForSearch(_ command: SearchCommand) -> Bool {
        if openingCapture != nil {
            // Opening and searching both keep only the last explicit action.
            // A later copy or edit must revoke even a numbered paste.
            switch command {
            case .navigate(let step): performResultNavigation(step)
            default: openingCapture?.command = command
            }
            return true
        }
        guard !hasReadyResults else { return false }
        guard onSearch != nil else { refresh(); return false }
        if searchFailed {
            if case .paste(_, .selection) = command {
                if let read = pageRead {
                    readPage(read.purpose, fromEnd: read.fromEnd, offset: read.offset, limit: read.limit, waiting: true)
                } else { startSearch() }
            }
            return true
        }
        switch command {
        case .navigate(let step):
            switch searchInput.command {
            case .preview: break
            default: searchInput.command = nil
            }
            if searchInput.navigation.count < pageSize { searchInput.navigation.append(step) }
            if case .step = step { window?.makeFirstResponder(style == .grid ? grid : timeline) }
        case .paste, .copy:
            if searchInput.capture == nil {
                searchInput.destination = pasteDestination?.processIdentifier
                searchInput.clipboardVersion = clipboardVersion?()
            }
            searchInput.command = command
        case .item, .save, .preview:
            searchInput.command = command
        }
        if !isWaitingForPage { startSearch() }
        return true
    }

    func controlTextDidEndEditing(_ notification: Notification) {
        if notification.object as? NSSearchField === search {
            NotificationCenter.default.removeObserver(self, name: NSTextView.didChangeSelectionNotification, object: nil)
            // Moving focus can end editing before the deferred check runs.
            // AppKit may immediately reuse this field editor for another control.
            markedSearchCheck?.cancel()
            markedSearchCheck = nil
            settleSearchComposition()
            return
        }
        guard !switchingWindow else { return }
        guard let edit = titleEdit, notification.object as? NSTextField === edit.field else { return }
        finishTitleEditing(save: true, restoreFocus: false)
    }

    private var gridColumns: Int { gridScroll.bounds.width < 260 ? 1 : 2 }

    func collectionView(_ collectionView: NSCollectionView, layout collectionViewLayout: NSCollectionViewLayout,
                        insetForSectionAt section: Int) -> NSEdgeInsets {
        HistoryCardLayout.insets(in: gridScroll)
    }

    func collectionView(_ collectionView: NSCollectionView, layout collectionViewLayout: NSCollectionViewLayout,
                        sizeForItemAt indexPath: IndexPath) -> NSSize {
        // The document width can lag behind a scroller style change. Measure
        // from the outer edges, just as we do for the section insets.
        let available = gridScroll.bounds.width - 2 * HistoryCardLayout.margin
        let columns = gridColumns
        let gap = columns == 1 ? 1 : HistoryCardLayout.spacing
        return NSSize(width: max(1, floor((available - gap) / CGFloat(columns))),
                      height: max(1, floor(available / CGFloat(columns))))
    }

    func collectionView(_ collectionView: NSCollectionView, numberOfItemsInSection section: Int) -> Int {
        // AppKit may lay out a hidden scroll view when the window changes size.
        // It must not cache indices from an earlier list search.
        style == .grid ? entries.count : 0
    }

    func collectionView(_ collectionView: NSCollectionView, itemForRepresentedObjectAt indexPath: IndexPath) -> NSCollectionViewItem {
        guard style == .grid, entries.indices.contains(indexPath.item) else { return HistoryCard() }
        let card = collectionView.makeItem(withIdentifier: HistoryCard.identifier, for: indexPath) as! HistoryCard
        gridCards.add(card)
        let entry = entries[indexPath.item]
        let image = entry.kind == .image ? onThumbnail?(entry) : nil
        let excerpt = richTextExcerpt(for: entry, in: .grid)
        card.update(entry, image: image, loadThumbnail: onLoadThumbnail,
                    excerpt: excerpt.cached, loadExcerpt: excerpt.load,
                    search: cardSearch,
                    adaptsRichTextInDarkMode: adaptsRichTextInDarkMode)
        card.setLifted(liftedClip?.id == entry.id)
        let badge = candidateBadge(at: indexPath.item)
        card.setCandidateShortcut(badge.hint, bottomInset: badge.bottomInset)
        card.onMenu = { [weak self, weak card] option in
            guard let self, let card, let row = self.grid.indexPath(for: card)?.item else { return nil }
            return self.entryMenu(at: row, option: option)
        }
        return card
    }

    private func matchesCandidateModifiers(_ flags: NSEvent.ModifierFlags) -> Bool {
        candidatePasteModifier.matches(flags, switchingFormatWith: temporaryPlainTextModifier)
    }

    func updateCandidateModifiers(_ flags: NSEvent.ModifierFlags, force: Bool = false) {
        candidateModifierFlags = flags
        // Marked text owns digit keys even while the previous results remain visible.
        let composing = (window?.firstResponder as? NSTextView)?.hasMarkedText() == true
        let shouldShow = !composing && matchesCandidateModifiers(flags) && titleEdit == nil && pendingDeletion == nil
        guard force || shouldShow != showsCandidateShortcuts else { return }
        showsCandidateShortcuts = shouldShow
        updateCandidateShortcuts(force: true, animated: !composing && !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion)
    }

    func candidateShortcut(at row: Int) -> String? {
        candidateBadge(at: row).hint
    }

    private func candidateBadge(at row: Int) -> (hint: String?, bottomInset: CGFloat) {
        guard showsCandidateShortcuts, hasReadyResults,
              let slot = candidateRows.firstIndex(where: { $0.row == row }) else { return (nil, 0) }
        return ("\(candidatePasteModifier.symbol) \((slot + 1) % 10)", candidateRows[slot].bottomInset)
    }

    private func visibleCandidateRows() -> [CandidateRow] {
        guard hasReadyResults, !entries.isEmpty else { return [] }
        let scroll = style == .grid ? gridScroll : listScroll
        let viewport = scroll.documentVisibleRect
        let rect = HistoryCardLayout.shortcutArea(in: viewport, grid: style == .grid)
        guard !rect.isEmpty else { return [] }
        // At minimum panel height, the list's two outer insets leave slightly
        // less than two thresholds plus a gap. Keep one row reachable there.
        let minimum = min(floor(HistoryCardLayout.listCardHeight * 2 / 3), rect.height - HistoryCardLayout.spacing)
        func candidate(_ row: Int, frame: NSRect) -> CandidateRow? {
            guard frame.intersects(rect), viewport.maxY - frame.minY >= minimum else { return nil }
            return CandidateRow(row: row, bottomInset: max(0, frame.maxY - viewport.maxY))
        }
        if style == .grid {
            let attributes = grid.collectionViewLayout?.layoutAttributesForElements(in: rect) ?? []
            let rows = attributes.compactMap { item -> CandidateRow? in
                guard item.representedElementCategory == .item,
                      let row = item.indexPath?.item, entries.indices.contains(row) else { return nil }
                return candidate(row, frame: item.frame)
            }
            return Array(rows.sorted { $0.row < $1.row }.prefix(10))
        }
        let rows = NSIntersectionRange(timeline.rows(in: rect), NSRange(0..<entries.count))
        return Array((rows.location..<NSMaxRange(rows)).lazy.compactMap { [timeline] row in
            candidate(row, frame: timeline.rect(ofRow: row).insetBy(dx: 0, dy: HistoryCardLayout.rowInset))
        }.prefix(10))
    }

    private func candidateEntry(at slot: Int) -> ClipSummary? {
        window?.contentView?.layoutSubtreeIfNeeded()
        // A search can settle in this key event. Publish the same rows we
        // use for the action, even before the queued layout update runs.
        if showsCandidateShortcuts { updateCandidateShortcuts() }
        // An opening capture may settle after the modifier has been released.
        let rows = showsCandidateShortcuts ? candidateRows : visibleCandidateRows()
        guard rows.indices.contains(slot) else { return nil }
        return entries[rows[slot].row]
    }

    private func finishRefreshing() {
        refreshing = false
        refreshVisibleShortcuts()
    }

    private func refreshVisibleShortcuts() {
        // A digit can arrive in the same event turn as scrolling. During a
        // bulk update, wait for the final viewport and skip intermediate rows.
        guard showsCandidateShortcuts, window?.isVisible == true, !refreshing, !switchingWindow else { return }
        updateCandidateShortcuts()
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
        var changedRows = Set(candidateRows.map(\.row)).union(rows.map(\.row))
        if !force {
            // During a scroll only the clipped last row may have moved.
            for (old, new) in zip(candidateRows, rows) where old == new { changedRows.remove(old.row) }
        }
        candidateRows = rows
        for row in changedRows where entries.indices.contains(row) {
            let badge = candidateBadge(at: row)
            if style == .grid {
                let path = IndexPath(item: row, section: 0)
                let card = grid.item(at: path) as? HistoryCard
                card?.setCandidateShortcut(badge.hint, animated: animated, bottomInset: badge.bottomInset)
            } else {
                let cell = timeline.view(atColumn: 0, row: row, makeIfNecessary: false) as? HistoryCell
                cell?.setCandidateShortcut(badge.hint, animated: animated, bottomInset: badge.bottomInset)
            }
        }
    }

    private func richTextExcerpt(for entry: ClipSummary, in layout: HistoryPanelStyle)
        -> (cached: NSAttributedString?, load: HistoryExcerptRequest?) {
        guard style == layout, entry.kind == .richText || entry.kind == .link else { return (nil, nil) }
        if let cached = onRichTextExcerpt?(entry) {
            // An empty result remembers formats that could not produce a preview.
            return (cached.length > 0 ? cached : nil, nil)
        }
        return (nil, onLoadRichTextExcerpt)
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
        let mask: NSEvent.EventTypeMask = [.keyDown, .flagsChanged, .leftMouseDown, .leftMouseUp,
                                          .rightMouseDown, .otherMouseDown, .scrollWheel]
        localEventMonitor = NSEvent.addLocalMonitorForEvents(matching: mask) { [weak self] event in
            var result: NSEvent? = event
            MainActor.assumeIsolated {
                if let self { result = self.handlePanelEvent(event) }
            }
            return result
        }
    }

    func handlePanelEvent(_ event: NSEvent) -> NSEvent? {
        guard let window else { return event }
        if event.type == .leftMouseUp { pressedClip = nil }
        if event.type == .leftMouseDown, event.window !== window { candidateClick = nil }
        if event.type == .flagsChanged {
            if window.isKeyWindow { updateCandidateModifiers(event.modifierFlags) }
        } else if event.window === window {
            if event.type == .keyDown { return handleKey(event) }
            if event.type == .leftMouseDown || event.type == .rightMouseDown ||
                event.type == .otherMouseDown || event.type == .scrollWheel {
                // Keep the candidate under the pointer during a click, drag or scroll.
                stopInitialPlacement()
            }
            if event.type == .leftMouseDown {
                recordCandidatePress(event)
                if search.bounds.contains(search.convert(event.locationInWindow, from: nil)) {
                    // Leave caret placement in the field editor to AppKit.
                    invalidatePendingPaste()
                } else if openingCapture == nil {
                    discardQueuedOpeningInput()
                }
            }
        }
        return event
    }

    private func removeKeyMonitor() {
        candidateClick = nil
        updateCandidateModifiers([])
        if let localEventMonitor { NSEvent.removeMonitor(localEventMonitor) }
        localEventMonitor = nil
    }

    func beginTitleEditing(_ entry: ClipSummary, save: @escaping (String) -> Void) {
        guard titleEdit == nil, let window, window.isVisible, window.attachedSheet == nil else { return }
        cancelDeletion()
        guard let index = entries.firstIndex(where: { $0.id == entry.id }) else {
            // Home and End move the viewport without moving the selection.
            // Keep that viewport and edit the selected clip in a small sheet.
            if unloadedSelection == [entry.id] { showTitleSheet(for: entry, in: window, save: save) }
            return
        }
        if style == .grid {
            grid.scrollToItems(at: [IndexPath(item: index, section: 0)], scrollPosition: .nearestVerticalEdge)
        } else {
            timeline.scrollRowToVisible(index)
        }
        contentArea.layoutSubtreeIfNeeded()
        guard let frame = titleEditorFrame(for: index) else {
            showTitleSheet(for: entry, in: window, save: save)
            return
        }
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

    private func showTitleSheet(for entry: ClipSummary, in parent: NSWindow, save: @escaping (String) -> Void) {
        let query = currentQuery
        let alert = NSAlert()
        alert.messageText = entry.hasCustomTitle ? uiText("Edit Title") : uiText("Add Title")
        let time = entry.createdAt.formatted(date: .abbreviated, time: .shortened)
        alert.informativeText = [entry.sourceApp, time].compactMap { $0 }.joined(separator: " · ")
        let field = NSTextField(string: entry.title)
        field.setAccessibilityLabel(settingsText("Clip title"))
        field.placeholderString = settingsText("Clip title")
        field.cell?.usesSingleLineMode = true
        field.delegate = self
        field.frame.size = NSSize(width: 240, height: field.fittingSize.height)
        alert.accessoryView = field
        alert.addButton(withTitle: settingsText("Save")).keyEquivalent = "\r"
        alert.addButton(withTitle: uiText("Cancel")).keyEquivalent = "\u{1b}"
        alert.window.initialFirstResponder = field
        titleSheet = alert
        alert.beginSheetModal(for: parent) { [weak self, weak parent] response in
            guard let self else { return }
            titleSheet = nil
            guard response == .alertFirstButtonReturn, let parent,
                  window === parent, parent.isVisible, currentQuery == query, selectedEntryIDs == [entry.id] else { return }
            let title = (field.currentEditor()?.string ?? field.stringValue).trimmingCharacters(in: .whitespacesAndNewlines)
            if !title.isEmpty, title != entry.title { save(title) }
        }
        field.selectText(nil)
    }

    func control(_ control: NSControl, textView: NSTextView, doCommandBy selector: Selector) -> Bool {
        guard let titleSheet, control === titleSheet.accessoryView, !textView.hasMarkedText() else { return false }
        switch selector {
        case #selector(NSResponder.cancelOperation(_:)): titleSheet.buttons[1].performClick(nil)
        case #selector(NSResponder.insertNewline(_:)): titleSheet.buttons[0].performClick(nil)
        default: return false
        }
        return true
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

    private func updateTitleEditorPosition(commitIfHidden: Bool = true) {
        guard !switchingWindow, let edit = titleEdit else { return }
        guard let index = entries.firstIndex(where: { $0.id == edit.entry.id }),
              let frame = titleEditorFrame(for: index) else {
            if commitIfHidden { finishTitleEditing(save: true) }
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
        guard !isChoosing, sharingPicker == nil else { return event }
        if event.isARepeat, event.keyCode == consumedKey { return nil }
        let resolvingPreview = selectionRead?.forPreview == true
        cancelSelectionRead()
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
            pasteFromKeyboard(pasteAction, target: .candidate(index), event: event)
            return nil
        }
        let copyModifiers = modifiers == .command || (panelAction == nil && modifiers == NSEvent.ModifierFlags.command.union(formatModifier))
        if copyModifiers, editing == nil, commandKey == "c" {
            guard !event.isARepeat else { return nil }
            consumedKey = event.keyCode
            let copy = ClipAction.copyUsingTextFormat(modifiers == .command ? defaultTextPasteFormat : format)
            if !waitForSearch(.copy(copy)), hasReadyResults { perform(copy) }
            return nil
        }
        if let panelAction {
            if panelAction == .jumpToCollection || panelAction == .resetHistory { consumedKey = event.keyCode }
            performNavigation(.panel(panelAction))
            return nil
        }
        if resultsHaveFocus, pendingDeletion == nil, onPreviewKey?(event) == true { return nil }
        if commandKey == "v", modifiers == [.command, .option, .shift],
           canPasteSelectedClip || (!hasReadyResults && acceptsResultPaste) {
            pasteFromKeyboard(.pasteUsingTextFormat(.plainText), target: .singleSelection, event: event)
            return nil
        }
        if modifiers == .command {
            if switchesTextFormat, event.keyCode == 36 || event.keyCode == 76 {
                pasteFromKeyboard(pasteAction, event: event)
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
            case "f": focusHistorySearch()
            case "a" where editing == nil: selectAllClips()
            case "v" where canPasteSelectedClip || (!hasReadyResults && acceptsResultPaste):
                pasteFromKeyboard(returnPasteAction(modifiers: []), target: .singleSelection, event: event)
            case "n": perform(.newText)
            case "s":
                if !waitForSearch(.save) { performSingleCommand(.save) }
            case "z" where editing == nil && hasHistoryUndo: undoHistoryChange()
            case ",": perform(.preferences)
            default: return event
            }
            return nil
        }

        let editingSearch = editing != nil || window?.firstResponder === search
        // Space and Escape also work before the popover exists. Dismiss it
        // without waiting for a slow query or looking up an off-page selection.
        if modifiers.isEmpty, pendingDeletion == nil, !editingSearch || searchText.isEmpty,
           event.keyCode == UInt16(kVK_Space) || event.keyCode == UInt16(kVK_Escape),
           resolvingPreview || hasQueuedPreview || onPreviewSelectionChange != nil {
            consumedKey = event.keyCode
            keyboardFocusVersion &+= 1
            openingCapture?.command = nil
            searchInput.command = nil
            if onPreviewSelectionChange != nil { onAction?(.preview, []) }
            return nil
        }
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
            focusHistorySearch()
            (search.currentEditor() as? NSTextView)?.moveToEndOfDocument(nil)
            return nil
        }
        let browsing = !editingSearch && window?.firstResponder !== sidebar
        let navigation: Int
        var byRow = false
        if vim, key == "j" || key == "k" {
            navigation = key == "j" ? 1 : -1
        } else if modifiers.contains(.control), let character = event.charactersIgnoringModifiers {
            navigation = character == "n" ? 1 : character == "p" ? -1 : 0
        } else {
            switch Int(event.keyCode) {
            case kVK_DownArrow, kVK_UpArrow:
                if editingSearch, !modifiers.isEmpty, !searchText.isEmpty { return event }
                if window?.firstResponder === sidebar, modifiers.isEmpty { return event }
                navigation = Int(event.keyCode) == kVK_DownArrow ? 1 : -1
                // Space can already be queued while the incoming page is still
                // loading. Preview navigation follows clips, not grid rows.
                byRow = browsing && !(modifiers.isEmpty && (hasQueuedPreview || onPreviewSelectionChange != nil))
            case kVK_LeftArrow, kVK_RightArrow:
                guard browsing, modifiers.isEmpty || modifiers == .shift else { return event }
                // Don't let AppKit move the old grid's selection while a list loads.
                guard destinationStyle == .grid else { return style == .grid ? nil : event }
                navigation = Int(event.keyCode) == kVK_LeftArrow ? -1 : 1
            default: navigation = 0
            }
        }
        if navigation != 0 {
            performResultNavigation(.step(offset: navigation, byRow: byRow, extending: modifiers.contains(.shift)))
            return nil
        }

        switch event.keyCode {
        case 36, 76:
            pasteFromKeyboard(returnPasteAction(modifiers: modifiers), event: event)
        case 53:
            if !searchText.isEmpty && editing != nil {
                navigateFromPicker(filter)
            } else if mode == .panel {
                dismiss()
            } else {
                return event
            }
        case 49 where editing == nil,
             49 where modifiers.isEmpty && searchText.isEmpty && editing === search.currentEditor():
            consumedKey = event.keyCode
            if !waitForSearch(.preview) { previewFromKeyboard() }
        case UInt16(kVK_Delete), UInt16(kVK_ForwardDelete):
            guard resultsHaveFocus else { return event }
            deleteSelectedClips(event)
        default:
            if editing == nil, window?.firstResponder !== sidebar,
               !modifiers.contains(.control), !modifiers.contains(.command),
               let characters = event.characters, !characters.isEmpty,
               characters.unicodeScalars.allSatisfy({ !CharacterSet.controlCharacters.contains($0)
                   && !(0xf700...0xf747).contains($0.value) }) {
                focusHistorySearch()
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

    private func invalidatePendingPaste() {
        // A search click, context menu or drag can leave the query, selection
        // and key window intact even though the user has moved on.
        keyboardFocusVersion &+= 1
        discardQueuedOpeningInput()
    }

    private func focusHistorySearch() {
        invalidatePendingPaste()
        window?.makeFirstResponder(search)
        if !undoButton.isHidden { undoButton.title = uiText("Undo") }
    }

    private var canFocusHistorySearch: Bool {
        guard let window, window.attachedSheet == nil, !isChoosing, sharingPicker == nil,
              titleEdit == nil, pendingDeletion == nil else { return false }
        return (window.firstResponder as? NSTextView)?.hasMarkedText() != true
    }

    private var acceptsHistoryCommand: Bool { openingCapture == nil && canFocusHistorySearch }

    private var canSaveSelection: Bool {
        guard acceptsHistoryCommand, let entry = singleSelectedEntry else { return false }
        return entry.kind != .file
    }

    private var resultsHaveFocus: Bool {
        style == .grid ? window?.firstResponder === grid : window?.firstResponder === timeline
    }

    private var canEditResults: Bool {
        window?.isKeyWindow == true && acceptsHistoryCommand && resultsHaveFocus && hasReadyResults && !entries.isEmpty
    }

    private var canEditSelection: Bool {
        canEditResults && (unloadedSelection?.count ?? selectionRange.count) > 0
    }

    // Receive undo: before NSWindow's text undo manager, only on the two
    // results views' responder path. Deleting the last row must still be undoable.
    private final class ResultsScrollView: NSScrollView, NSMenuItemValidation {
        private var undoTarget: HistoryWindow? {
            guard let history = window?.delegate as? HistoryWindow, window?.isKeyWindow == true,
                  history.acceptsHistoryCommand, history.resultsHaveFocus, history.hasHistoryUndo else { return nil }
            return history
        }

        func validateMenuItem(_ item: NSMenuItem) -> Bool {
            item.action != #selector(undoResults(_:)) || undoTarget != nil
        }

        @objc(undo:) func undoResults(_ sender: Any?) {
            undoTarget?.undoHistoryChange()
        }
    }

    @objc(save:) func saveSelection(_ sender: Any?) {
        guard window?.isKeyWindow == true, canSaveSelection else { return }
        performSingleCommand(.save)
    }

    @objc(performFindPanelAction:) func findInHistory(_ sender: Any?) {
        guard let item = sender as? NSMenuItem, item.action == #selector(findInHistory(_:)),
              validateMenuItem(item) else { return }
        if item.tag == Int(NSTextFinder.Action.showFindInterface.rawValue) {
            focusHistorySearch()
        } else {
            _ = onPreviewFind?(.move(backwards: item.tag == Int(NSTextFinder.Action.previousMatch.rawValue)))
        }
    }

    @objc(delete:) func deleteSelectedClips(_ sender: Any?) {
        guard canEditSelection else { return }
        // Refresh can select a different clip. A repeated key must never
        // delete that replacement and commit the previous undo batch.
        if let event = (sender as? NSEvent) ?? NSApp.currentEvent,
           event.type == .keyDown, event.isARepeat { return }
        perform(.delete)
    }

    @objc(copy:) func copySelectedClips(_ sender: Any?) {
        guard canEditSelection else { return }
        perform(.copyUsingTextFormat(defaultTextPasteFormat))
    }

    @objc(selectAll:) func selectAllFromMenu(_ sender: Any?) {
        guard canEditResults else { return }
        selectAllClips()
    }

    // The Edit menu's Paste command belongs to the field editor while typing.
    private var acceptsResultPaste: Bool {
        guard let window, window.attachedSheet == nil, !isChoosing, sharingPicker == nil,
              titleEdit == nil, pendingDeletion == nil else { return false }
        return resultsHaveFocus
    }

    // Use the selection count here so menu validation never fetches off-page entries.
    private var canPasteSelectedClip: Bool {
        acceptsResultPaste && hasReadyResults && (unloadedSelection?.count ?? selectionRange.count) == 1
    }

    @objc(paste:) func pasteSelectedClip(_ sender: Any?) {
        guard window?.isKeyWindow == true, canPasteSelectedClip else { return }
        confirmSelection(returnPasteAction(modifiers: []))
    }

    @objc(pasteAsPlainText:) func pasteSelectedClipAsPlainText(_ sender: Any?) {
        guard window?.isKeyWindow == true, canPasteSelectedClip else { return }
        confirmSelection(.pasteUsingTextFormat(.plainText))
    }

    private var singleSelectedEntry: ClipSummary? {
        guard hasReadyResults, (unloadedSelection?.count ?? selectionRange.count) == 1 else { return nil }
        return firstSelectedEntry
    }

    // Menu validation can use the carried summary, but a real command must
    // resolve the original ID again. A reload can remove or reclassify a clip.
    private func performSingleCommand(_ command: SearchCommand, onExpired: (() -> Void)? = nil) {
        guard acceptsHistoryCommand, hasReadyResults, (unloadedSelection?.count ?? selectionRange.count) == 1 else { return }
        withSelection(onExpired: onExpired) { history, selection in
            guard history.acceptsHistoryCommand, let entry = selection.first else { return }
            switch command {
            case .item(let item):
                guard let action = item.action(for: entry.kind) else { return }
                history.onAction?(action, selection)
            case .save where entry.kind != .file:
                history.onAction?(.saveFile, selection)
            default: return
            }
        }
    }

    private func performNavigation(_ command: HistoryNavigation) {
        if case .item = command, pendingDeletion != nil { return }
        cancelDeletion()
        switch command {
        case .statusBar: toggleStatusBar()
        case .item(let item):
            guard !waitForSearch(.item(item)) else { return }
            performSingleCommand(.item(item))
        case .panel(.nextCollection): stepCollection(by: 1)
        case .panel(.previousCollection): stepCollection(by: -1)
        case .panel(.jumpToCollection): showCollectionMenu()
        case .panel(.resetHistory):
            navigateFromPicker(sections.first?.filter ?? .all)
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
            switch openingCapture?.command {
            case .preview: break
            default: openingCapture?.command = nil
            }
            guard count < pageSize else { return }
            openingCapture?.navigation.append(command)
            // Hand off keyboard focus immediately so subsequent arrows, Space and
            // Vim commands have the same meaning as they do with a populated list.
            if case .step = command { window?.makeFirstResponder(style == .grid ? grid : timeline) }
            return
        }
        if case .boundary = command, isWaitingForPage { cancelPageRead() }
        guard !waitForSearch(.navigate(command)) else { return }
        switch command {
        case .selectAll: selectAllClips()
        case .step(let offset, let byRow, let extending):
            let stride = byRow && style == .grid ? gridColumns : 1
            navigateResults(by: offset * stride, extending: extending, command: command)
        case .boundary(let fromEnd): jumpToResultBoundary(fromEnd: fromEnd)
        case .page(let forward):
            let scroll = style == .grid ? gridScroll : listScroll
            window?.contentView?.layoutSubtreeIfNeeded()
            // Load before scrolling if a page would cross the current data boundary.
            let viewport = scroll.documentVisibleRect
            if pages.canLoad(towardEnd: forward), let bounds = scroll.documentView?.bounds,
               forward ? bounds.maxY - viewport.maxY <= viewport.height : viewport.minY - bounds.minY <= viewport.height {
                if loadMoreIfNeeded(towardEnd: forward) {
                    _ = waitForSearch(.navigate(command))
                    return
                }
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
        if pages.canLoad(towardEnd: fromEnd) {
            if onSearch != nil {
                readPage(.boundary, fromEnd: fromEnd, limit: pageSize + 1, waiting: true)
                return
            }
            refresh(maximumVisible: pageSize, fromEnd: fromEnd, preservingUnloadedSelection: true)
        }
        scrollToResultBoundary(fromEnd: fromEnd)
    }

    private func scrollToResultBoundary(fromEnd: Bool) {
        let scroll = style == .grid ? gridScroll : listScroll
        let clip = scroll.contentView
        refreshing = true
        defer { finishRefreshing() }
        window?.contentView?.layoutSubtreeIfNeeded()
        guard let bounds = scroll.documentView?.bounds else { return }
        let y = fromEnd ? bounds.maxY - clip.bounds.height : bounds.minY
        let destination = NSRect(origin: NSPoint(x: clip.bounds.minX, y: y), size: clip.bounds.size)
        clip.scroll(to: clip.constrainBoundsRect(destination).origin)
        scroll.reflectScrolledClipView(clip)
    }

    func moveQuickPreviewSelection(by offset: Int) -> Bool {
        guard offset == -1 || offset == 1, window?.isVisible == true, window?.attachedSheet == nil,
              titleEdit == nil, pendingDeletion == nil else { return false }
        if isWaitingForPage {
            // End or Page Down may be loading for the results view. Let that
            // view queue the step behind its own request.
            guard isPagingPreview else { return false }
            if searchInput.previewSteps.count < pageSize { searchInput.previewSteps.append(offset) }
            return true
        }
        guard hasReadyResults else { return false }
        return navigateResults(by: offset, extending: false, fromQuickPreview: true)
    }

    func confirmQuickPreviewSelection(modifiers: NSEvent.ModifierFlags) -> Bool {
        if isWaitingForPage { return true }
        guard let window, window.isVisible, window.attachedSheet == nil, onAction != nil,
              hasReadyResults, titleEdit == nil, pendingDeletion == nil,
              modifiers != .command || temporaryPlainTextModifier.isHeld(in: modifiers) else { return false }
        guard !selectedEntryIDs.isEmpty else { return false }
        // Restore the picker focus before using its ordinary paste and manual-handoff paths.
        window.makeKey()
        confirmSelection(returnPasteAction(modifiers: modifiers))
        return true
    }

    private func returnPasteAction(modifiers: NSEvent.ModifierFlags) -> ClipAction {
        if modifiers.contains(.shift), temporaryPlainTextModifier != .shift { return .pasteUsingTextFormat(.plainText) }
        let format = temporaryPlainTextModifier.isHeld(in: modifiers) ? defaultTextPasteFormat.toggled : defaultTextPasteFormat
        return .pasteUsingTextFormat(format)
    }

    @discardableResult
    private func navigateResults(by offset: Int, extending: Bool, fromQuickPreview: Bool = false,
                                 command: HistoryResultNavigation? = nil) -> Bool {
        let previewID = fromQuickPreview ? selectedEntryIDs.first : nil
        // A long scroll can evict the preview or the moving end of a Shift
        // range. Neither arrow should start at an unrelated visible edge.
        if fromQuickPreview && previewID == nil { return true }
        if let anchor = previewID ?? (extending ? keyboardSelectionRange?.leadID : nil),
           !entries.contains(where: { $0.id == anchor }) {
            guard onSearch != nil, onAnchoredPage != nil else { return true }
            if let previewID {
                searchInput.previewAnchor = previewID
                searchInput.previewSteps = [offset]
            } else if let command {
                searchInput.navigation = [command]
            }
            readPage(.locate(anchor), fromEnd: false, limit: pageSize + 1, waiting: true)
            return true
        }
        func currentRow() -> Int? {
            if let id = previewID ?? keyboardSelectionRange?.leadID {
                if let row = entries.firstIndex(where: { $0.id == id }) { return row }
                if previewID != nil { return nil }
            }
            return selectionOrder.last
        }
        if let selected = currentRow(), !entries.indices.contains(selected + offset) {
            if loadMoreIfNeeded(towardEnd: offset > 0) {
                if let command { _ = waitForSearch(.navigate(command)) }
                else if let previewID {
                    searchInput.previewAnchor = previewID
                    searchInput.previewSteps = [offset]
                }
                return true
            }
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
        if row < 4 || row >= entries.count - 4 { loadMoreIfNeeded() }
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
        var range = savedRange ?? KeyboardSelectionRange(
            anchorID: currentID, leadID: currentID, originalIDs: Set(selectedEntryIDs))
        let anchorRow: Int
        if let anchor { anchorRow = anchor }
        else if savedRange != nil, let position = offPageOrder.firstIndex(of: range.anchorID) {
            // The anchor can be outside the resident rows. Use its side of
            // the window to distinguish extension from a reversal.
            let visible = Set(entries.map(\.id))
            anchorRow = position < (offPageOrder.firstIndex(where: visible.contains) ?? position) ? -1 : entries.count
        } else { anchorRow = startingRow }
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
        // Keep the last complete selection at the batch limit, including
        // vertical grid steps that cross it by several rows at once.
        guard (carried?.count ?? extended.count) <= Self.maximumBatchSelection else { return }
        range.leadID = newID
        keyboardSelectionRange = range
        select(extended, scrollTo: row, unloadedIDs: carried)
    }

    private func pasteFromKeyboard(_ action: ClipAction, target: KeyboardPasteTarget = .selection, event: NSEvent) {
        // A key held in the preview can begin repeating after focus returns to the picker.
        guard !event.isARepeat else { return }
        consumedKey = event.keyCode
        guard !waitForSearch(.paste(action, target)) else { return }
        submitKeyboardPaste(action, target: target)
    }

    private func submitKeyboardPaste(_ action: ClipAction, target: KeyboardPasteTarget,
                                     onExpired: (() -> Void)? = nil) {
        if case .candidate(let index) = target {
            if let entry = candidateEntry(at: index) { onAction?(action, [entry]) }
        } else {
            confirmSelection(action, onExpired: onExpired)
        }
    }

    private func selectAllClips() {
        guard !waitForSearch(.navigate(.selectAll)), hasReadyResults else { return }
        if pages.incomplete, onSearch != nil {
            readPage(.selectAll, fromEnd: false, limit: Self.maximumBatchSelection + 1, waiting: true)
            return
        }
        let matches = pages.incomplete ? (onFilter?(filter, searchText, 0, Self.maximumBatchSelection + 1) ?? []) : entries
        _ = applySelectAll(selectionPage(for: matches))
    }

    private func selectionPage(for matches: [ClipSummary]) -> HistorySelectionPage? {
        HistorySelectionPage(ids: matches.map(\.id), anchor: panelSnapshot()?.firstVisibleID,
                             maximum: Self.maximumBatchSelection) { offset, limit in
            Array(matches.dropFirst(offset).prefix(limit))
        }
    }

    private func applySelectAll(_ selection: HistorySelectionPage?) -> Bool {
        guard let selection else { return false }
        if selection.ids.count > Self.maximumBatchSelection {
            guard let window else { return false }
            let alert = NSAlert()
            alert.messageText = uiText("More than 10,000 clips match")
            alert.informativeText = uiText("Narrow your search or choose a smaller collection to select the entire result.")
            alert.beginSheetModal(for: window)
            return false
        }
        keyboardSelectionRange = nil
        let matches = selection.rows
        if selection.ids.count > HistoryPageWindow.capacity {
            let viewport = panelSnapshot()
            render(matches, for: currentQuery, maximumVisible: HistoryPageWindow.capacity, offset: selection.offset)
            restoreSelection(selection.ids, keepsUnloaded: true)
            offPageEntry = selection.first
            offPageOrder = selection.ids
            totalMatches = selection.ids.count
            if let viewport { restoreViewport(viewport, restoresSelection: false) }
            updateFooter()
        } else {
            if matches != entries || loadedFromEnd || pages.offset > 0 || needsMore {
                render(matches, for: currentQuery, maximumVisible: matches.count)
            }
            select(IndexSet(integersIn: entries.indices))
        }
        return true
    }

    private func cancelSearch() {
        cancelSelectionRead()
        cancelPageRead()
        openingPage = nil
        searchGeneration &+= 1
        searchInput = SearchInput()
        showsSearchProgress = false
        searchFailed = false
        searchTask?.cancel()
        searchRequest?.cancel()
        countRequest?.cancel()
        countRequest = nil
        searchTask = nil
        searchRequest = nil
    }

    private func perform(_ action: ClipAction, onExpired: (() -> Void)? = nil) {
        finishTitleEditing(save: true)
        switch action {
        case .newText, .preferences, .clipboardPermissions, .undoDelete:
            onAction?(action, [])
            return
        default: break
        }
        withSelection(onExpired: onExpired) { history, selection in
            history.dispatchSelection(action, selection)
        }
    }

    private func dispatchSelection(_ action: ClipAction, _ selection: [ClipSummary]) {
        // Preserve selection order for validation, preview and deletion. Only
        // arrange the outgoing clipboard contents after the last ID check.
        onAction?(action, action.usesDisplayOrder ? orderedForDocumentPaste(selection) : selection)
    }

    private func cancelSelectionRead() {
        selectionRead?.token.cancel()
        selectionRead = nil
    }

    private var hasQueuedPreview: Bool {
        if case .preview? = openingCapture?.command { return true }
        if case .preview? = searchInput.command { return true }
        return false
    }

    private func previewFromKeyboard() {
        guard hasReadyResults else { return }
        withSelection(forPreview: true, onExpired: nil) { history, selection in
            guard let first = selection.first else { return }
            // Only transfer focus once there is a clip to show. A cancelled
            // preview or an empty history must leave the search field alone.
            if history.search.currentEditor() != nil, history.searchText.isEmpty {
                history.window?.makeFirstResponder(history.style == .grid ? history.grid : history.timeline)
            }
            history.onAction?(.preview, [first])
        }
    }

    private func withSelection(forPreview: Bool = false, onExpired: (() -> Void)?,
                               submit: @escaping (HistoryWindow, [ClipSummary]) -> Void) {
        if forPreview, unloadedSelection == nil {
            if let firstSelectedEntry { submit(self, [firstSelectedEntry]) }
            return
        }
        guard let unloaded = unloadedSelection, let onLoadSelection else {
            let selection = hasReadyResults ? selectedEntries() : []
            if let unloadedSelection, selection.map(\.id) != unloadedSelection {
                clearExpiredSelection()
                onExpired?()
                return
            }
            submit(self, selection)
            return
        }
        guard hasReadyResults, let context = pasteContext, context.isKey else { return }
        // A preview only displays the first clip. A paste still needs every
        // ID resolved in order, including records outside the visible page.
        let ids = forPreview ? Array(unloaded.prefix(1)) : unloaded
        cancelSelectionRead()
        let request = HistorySearchCancellation()
        let target = pasteDestination?.processIdentifier
        let version = clipboardVersion?()
        selectionRead = (request, forPreview)
        onLoadSelection(ids, request) { [weak self] clips in
            guard let self, selectionRead?.token === request, !request.isCancelled else { return }
            selectionRead = nil
            guard hasReadyResults, pasteContext == context, clipboardVersion?() == version,
                  pasteDestination?.processIdentifier == target else { return }
            guard let clips, clips.map(\.id) == ids else {
                clearExpiredSelection()
                onExpired?()
                return
            }
            if unloadedSelection != nil { offPageEntry = clips.first }
            submit(self, clips)
        }
    }

    private func confirmSelection(_ action: ClipAction, onExpired: (() -> Void)? = nil) {
        guard hasReadyResults else { return }
        finishTitleEditing(save: true)
        withSelection(onExpired: onExpired) { history, selection in
            guard !selection.isEmpty else { return }
            history.dispatchSelection(action, selection)
        }
    }

    @objc private func activateSelection() {
        activateCandidate(at: timeline.clickedRow)
    }

    func activateCandidate(at row: Int) {
        let click = candidateClick
        candidateClick = nil
        guard let click, let modifiers = click.secondModifiers, clickedCandidate(at: row) == click.target else { return }
        if !selectionRange.contains(row) {
            keyboardSelectionRange = nil
            select(IndexSet(integer: row))
        }
        confirmSelection(returnPasteAction(modifiers: modifiers))
    }
    @objc private func openClipboardPermissions() { perform(.clipboardPermissions) }
    @objc private func undoHistoryChange() {
        cancelDeletion()
        if deletedCount > 0 { perform(.undoDelete) }
        else if offersExampleUndo { onAction?(.undoExamples, []) }
    }

    @objc private func createExamples() {
        guard !exampleButton.isHidden, !exampleState.busy, hasReadyResults, filter == .all,
              searchText.isEmpty, entries.isEmpty else { return }
        onAction?(.createExamples, [])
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
        cancelDeletion()
        withSelection(onExpired: nil) { _, selection in
            if selection.map(\.id) == request.ids { request.confirm(selection) }
        }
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
        else if pinned { window?.level = .floating }
    }

    @objc private func togglePin() {
        if mode == .standalone { standaloneFloats.toggle() }
        else {
            discardQueuedOpeningInput()
            staysVisible.toggle()
            if !staysVisible { window?.level = .modalPanel }
            // On unpin the destination may differ from the original invocation,
            // including when the previously focused application has quit.
            invocationTarget = staysVisible ? nil : currentPasteTarget?()
            invocationEditor = staysVisible ? nil : .current
        }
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
        let previous = destinationStyle
        onStyleChange?(layout)
        guard layout != previous else { return }
        // Discard the old page and its confirmations before handing keyboard
        // focus to the new layout. A pending capture still owns the first read.
        cancelSearch()
        openingQueryDidChange()
        prepareFirstPage()
        guard openingCapture == nil else { updateFooter(); return }
        openingPage = OpeningPage(resume: nil, capturedWhileClosed: 0)
        startSearch()
        updateFooter()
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
        guard preparePicker() else { return }
        activePickerMenu = menu
        if let event = NSApp.currentEvent, event.window === sender.window,
           event.type == .leftMouseUp || event.type == .leftMouseDown {
            NSMenu.popUpContextMenu(menu, with: event, for: sender)
        } else {
            menu.popUp(positioning: nil, at: NSPoint(x: 0, y: sender.bounds.maxY + 3), in: sender)
        }
        if activePickerMenu === menu { activePickerMenu = nil }
        dismissIfFocusLeft()
    }

    private func chooseCollection(_ target: HistoryFilter, focusSearch: Bool = true) {
        guard !searchHasMarkedText, let index = sections.firstIndex(where: { $0.filter == target }) else { return }
        if target != filter || transientLinkQuery != nil {
            navigateFromPicker(target, search: transientLinkQuery == nil ? searchText : "")
        } else {
            // A keyboard jump can land on the active collection without
            // changing the query or moving focus back to the search field.
            if !focusSearch { invalidatePendingPaste() }
            collectionStrip.revealSelection()
        }
        sidebar.scrollRowToVisible(index)
        if focusSearch { focusHistorySearch() }
    }

    private func closePicker() {
        activePickerMenu?.cancelTrackingWithoutAnimation()
        activePickerMenu = nil
        collectionPopover?.close()
    }

    private func preparePicker() -> Bool {
        guard let window, window.isVisible, window.attachedSheet == nil, !isChoosing, sharingPicker == nil,
              (window.firstResponder as? NSTextView)?.hasMarkedText() != true, !searchHasMarkedText else { return false }
        cancelDeletion()
        finishTitleEditing(save: true)
        invalidatePendingPaste()
        return true
    }

    @objc private func showCollectionMenu() {
        guard preparePicker(), let window else { return }
        if HistoryCollectionMenu.prefersSearch(sectionCount: sections.count) {
            presentCollectionPicker()
            return
        }
        let menu = HistoryCollectionMenu(sections: sections)
        activePickerMenu = menu
        let point = NSPoint(x: collectionStrip.bounds.minX, y: collectionStrip.bounds.midY)
        menu.popUp(positioning: nil, at: point, in: collectionStrip)
        guard activePickerMenu === menu else { return }
        activePickerMenu = nil
        if let target = menu.selectedFilter, self.window === window, window.isVisible {
            chooseCollection(target)
        }
        dismissIfFocusLeft()
    }

    func chooseDestination(in menu: HistoryDestinationMenu, for entry: ClipSummary, context: PasteContext,
                    present: @MainActor (HistoryDestinationMenu, NSPoint, NSView) -> Void = { menu, point, view in
                        menu.popUp(positioning: menu.preferredItem, at: point, in: view)
                    }) -> URL? {
        // Right-clicking a pinned panel can leave the other app in focus.
        // Keep that focus intact and reject changes during menu tracking.
        guard context == pasteContext, context.isKey || isPinnedPanel || mode == .standalone,
              singleSelectedEntry == entry, let window, !window.isMiniaturized,
              let root = window.contentView, preparePicker(), let tracking = pasteContext else { return nil }
        let rect = previewRect(for: entry.id) ?? root.bounds
        var point = NSPoint(x: rect.minX + 8, y: root.isFlipped ? rect.maxY : rect.minY)
        if menu.preferredItem != nil, let screen = window.screen {
            let anchor = window.convertPoint(toScreen: root.convert(point, to: nil))
            let origin = HistoryDestinationMenu.adjustedOrigin(anchor, size: menu.size, pointer: NSEvent.mouseLocation,
                                                               screen: screen.visibleFrame)
            point.x += origin.x - anchor.x
        }
        activePickerMenu = menu
        present(menu, point, root)
        guard activePickerMenu === menu else { return nil }
        activePickerMenu = nil
        dismissIfFocusLeft()
        guard self.window === window, window.isVisible, !window.isMiniaturized,
              pasteContext == tracking, singleSelectedEntry == entry else { return nil }
        return menu.selectedURL
    }

    @objc private func showCollectionPicker() {
        // A toolbar menu sends its action before popUpContextMenu returns.
        activePickerMenu = nil
        guard preparePicker() else { return }
        presentCollectionPicker()
    }

    private func presentCollectionPicker() {
        let picker = HistoryCollectionPicker(sections: sections, current: filter)
        let anchor: NSView = collectionPickerButton.isHidden ? collectionStrip : collectionPickerButton
        showPicker(picker, relativeTo: anchor.bounds, of: anchor, edge: .minY) { [weak self] target in
            self?.chooseCollection(target)
        }
    }

    private func showPicker(_ picker: HistoryCollectionPicker, relativeTo rect: NSRect, of anchor: NSView,
                            edge: NSRectEdge, choose: @escaping (HistoryFilter) -> Void) {
        let popover = NSPopover()
        picker.onChoose = { [weak self, weak popover] target in
            guard let self, let popover, collectionPopover === popover, popover.isShown else { return }
            // The command must validate against the original panel selection.
            // Detach first, as normal history commands are disabled while choosing.
            collectionPopover = nil
            popover.close()
            choose(target)
            dismissIfFocusLeft()
        }
        picker.onCancel = { [weak popover] in popover?.close() }
        popover.contentViewController = picker
        popover.behavior = .transient
        popover.animates = false
        popover.delegate = self
        collectionPopover = popover
        popover.show(relativeTo: rect, of: anchor, preferredEdge: edge)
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
        if exampleState.offersUndo {
            menu.addItem(item(uiText("Undo Example Clips"), .undoExamples))
        } else if filter == .all, searchText.isEmpty {
            menu.addItem(item(uiText("Create Example Clips"), .createExamples))
        }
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
        guard let action = sender.clipAction else { return }
        guard let context = sender.context else {
            guard canUseExampleCommand(sender) else { return }
            finishTitleEditing(save: true)
            onAction?(action, [])
            return
        }
        // A refresh can run between menu validation and AppKit dispatching the click.
        guard accepts(context), !action.isPaste || context.destination == pasteDestination?.processIdentifier else { return }
        // Reading off-page summaries a second time would wait on the database while dispatching the click.
        dispatchSelection(action, context.selection)
    }

    private func canUseExampleCommand(_ item: ActionMenuItem) -> Bool {
        switch item.clipAction {
        case .createExamples:
            return !exampleState.busy && !exampleState.offersUndo && hasReadyResults && filter == .all && searchText.isEmpty
        case .undoExamples:
            return !exampleState.busy && exampleState.offersUndo
        default: return true
        }
    }

    private func accepts(_ context: EntryMenuContext) -> Bool {
        guard context.generation == entryMenuGeneration, hasReadyResults, acceptsHistoryCommand,
              context.mode == mode, currentQuery == context.query else { return false }
        // AppKit validates each command separately. Check a large batch only once per selection change.
        if context.validatedSelection != selectionRevision {
            guard selectedEntryIDs == context.ids else { return false }
            context.validatedSelection = selectionRevision
        }
        return true
    }

    private func menuContext(for ids: [Int64]) -> EntryMenuContext {
        EntryMenuContext(generation: entryMenuGeneration, query: currentQuery, ids: ids,
                         mode: mode, destination: pasteDestination?.processIdentifier)
    }

    func entryMenu(at row: Int, option: Bool) -> NSMenu? {
        guard selectContextTarget(at: row) else { return nil }
        invalidatePendingPaste()
        let menu = NSMenu()
        menu.delegate = self
        let local = pasteDestination?.processIdentifier == getpid() && pasteEditor?.isCurrent == true
        let target = local ? uiText("Clip Editor") : pasteTarget?.localizedName
        if let ids = unloadedSelection, let load = onLoadSelection {
            let context = menuContext(for: ids)
            let placeholder = ActionMenuItem(title: uiText("Loading clips…"), action: nil, keyEquivalent: "")
            placeholder.context = context
            menu.addItem(placeholder)
            load(ids, context.cancellation) { [weak self, weak menu, weak placeholder] selected in
                guard let self, let menu, let placeholder, !context.cancellation.isCancelled else { return }
                guard self.accepts(context), let selected, selected.map(\.id) == ids else {
                    placeholder.title = uiText("History is ready. Choose a clip again.")
                    if self.accepts(context) { self.clearExpiredSelection() }
                    return
                }
                self.populateEntryMenu(menu, selected: selected, target: target, option: option, context: context)
                menu.removeItem(placeholder)
            }
        } else {
            populateEntryMenu(menu, selected: selectedEntries(), target: target, option: option)
        }
        return menu.items.isEmpty ? nil : menu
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

    private func formatMenu(pasting: Bool, single: Bool, text: Bool, paths: Bool, links: Bool) -> NSMenuItem {
        let menu = EntryDetailMenu()
        menu.pasting = pasting
        if text {
            let alternate = defaultTextPasteFormat.toggled
            let title = alternate == .plainText ? uiText("Plain Text") : uiText("Original Text")
            let action: ClipAction = pasting ? .pasteUsingTextFormat(alternate) : .copyUsingTextFormat(alternate)
            let choice = item(title, action)
            if pasting && temporaryPlainTextModifier != .off {
                choice.keyEquivalent = "\r"
                choice.keyEquivalentModifierMask = temporaryPlainTextModifier.flags
            } else if !pasting {
                let modifiers = NSEvent.ModifierFlags.command.union(temporaryPlainTextModifier.flags)
                if modifiers != .command, panelShortcutAction(keyCode: UInt16(kVK_ANSI_C), modifiers: modifiers) == nil {
                    choice.keyEquivalent = "c"
                    choice.keyEquivalentModifierMask = modifiers
                }
            }
            menu.addItem(choice)
        }
        if paths { menu.addItem(item(uiText("Full Path"), pasting ? .pastePath : .copyPath)) }
        if links { menu.addItem(item("Markdown", pasting ? .pasteMarkdown : .copyMarkdown)) }
        if single && !pasting {
            if menu.numberOfItems > 0 { menu.addItem(.separator()) }
            menu.addItem(item(uiText("Copy Link to Clip"), .copyLink))
            menu.addItem(item(uiText("Share Clip Link…"), .shareLink))
        }
        return submenu(pasting ? uiText("Paste As") : uiText("Copy As"), menu)
    }

    private func bindActions(in menu: NSMenu, to context: EntryMenuContext) {
        for item in menu.items {
            (item as? ActionMenuItem)?.context = context
            if let child = item.submenu { bindActions(in: child, to: context) }
        }
    }

    private func deferListStyles(in menu: NSMenu, for selected: [ClipSummary], context: EntryMenuContext) {
        guard let load = onTextListStyles, selected.allSatisfy({
            $0.kind.canEditText || ($0.kind == .other && $0.text?.isEmpty == false)
        }) else { return }
        let expand = { [weak self, weak menu] in
            guard let self, let menu, self.accepts(context), !context.cancellation.isCancelled else { return }
            // Both format submenus share a single read and the same cancellation token.
            for submenu in menu.items.compactMap({ $0.submenu as? EntryDetailMenu }) where submenu.stylePlaceholder != nil {
                submenu.onExpand = nil
            }
            let ids = self.orderedForDocumentPaste(selected).map(\.id)
            load(ids, context.cancellation) { [weak self, weak menu] styles in
                guard let self, let menu, !context.cancellation.isCancelled, self.accepts(context) else { return }
                for submenu in menu.items.compactMap({ $0.submenu as? EntryDetailMenu }) {
                    guard let placeholder = submenu.stylePlaceholder else { continue }
                    submenu.stylePlaceholder = nil
                    submenu.removeItem(placeholder)
                    if !styles.isEmpty { submenu.addItem(.separator()) }
                    for style in styles {
                        let label: String
                        switch style {
                        case .withoutBullet: label = uiText("Remove List Markers")
                        case .dash: label = uiText("Plain Text with – Bullets")
                        case .star: label = uiText("Plain Text with * Bullets")
                        case .numbered: label = uiText("Plain Text with Numbering")
                        }
                        submenu.addItem(self.item(label, submenu.pasting ? .pasteTextList(style) : .copyTextList(style)))
                    }
                    self.bindActions(in: submenu, to: context)
                }
            }
        }
        for child in menu.items.compactMap({ $0.submenu as? EntryDetailMenu }) {
            child.delegate = self
            child.onExpand = expand
            child.stylePlaceholder = child.addItem(withTitle: uiText("Loading list styles…"), action: nil, keyEquivalent: "")
        }
    }

    func populateEntryMenu(_ menu: NSMenu, selected: [ClipSummary], target: String?, option: Bool) {
        populateEntryMenu(menu, selected: selected, target: target, option: option, context: menuContext(for: selected.map(\.id)))
    }

    private func populateEntryMenu(_ menu: NSMenu, selected: [ClipSummary], target: String?, option: Bool,
                                   context: EntryMenuContext) {
        guard let first = selected.first else { return }
        context.selection = selected
        let single = selected.count == 1
        let text = selected.contains { $0.kind.canEditText }
            || (single && first.kind == .other && first.text?.isEmpty == false)
        let paths = selected.allSatisfy { $0.kind == .file }
        let links = selected.allSatisfy { $0.kind == .link }
        let count = Int64(selected.count)
        if mode == .panel, pastesSelection, let target, !target.isEmpty {
            let title = single ? uiText("Paste to “%@”", target) : uiText("Paste %lld Items to “%@”", count, target)
            let paste = item(title, .paste, key: "\r")
            paste.keyEquivalentModifierMask = []
            menu.addItem(paste)
            if text || paths || links {
                menu.addItem(formatMenu(pasting: true, single: single, text: text, paths: paths, links: links))
            }
        }
        menu.addItem(item(single ? uiText("Copy") : uiText("Copy %lld Items", count), .copy, key: "c"))
        if single || text || paths || links {
            menu.addItem(formatMenu(pasting: false, single: single, text: text, paths: paths, links: links))
        }
        if text { deferListStyles(in: menu, for: selected, context: context) }
        menu.addItem(.separator())
        if single {
            if first.kind == .image {
                menu.addItem(item(uiText("Save Image…"), .saveFile, key: "s"))
                menu.addItem(item(uiText("Edit Image…"), .editImage, key: "e"))
                menu.addItem(.separator())
            }
            if HistoryItemCommand.open.action(for: first.kind) != nil {
                if first.kind == .file { menu.addItem(item(uiText("Show in Finder"), .revealInFinder)) }
                menu.addItem(item(uiText("Open"), .open, key: "o"))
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
        let addTo = EntryDetailMenu()
        let pins = selected.lazy.filter(\.isPinned).count
        if let load = onMemberships, lists.contains(where: { $0.rule == nil }) {
            addTo.addItem(withTitle: uiText("Loading collections…"), action: nil, keyEquivalent: "")
            addTo.delegate = self
            addTo.onExpand = { [weak self, weak addTo] in
                guard let self, let addTo, self.accepts(context), !context.cancellation.isCancelled else { return }
                addTo.onExpand = nil
                load(context.ids, context.cancellation) { [weak self, weak addTo] counts in
                    guard let self, let addTo, !context.cancellation.isCancelled, self.accepts(context) else { return }
                    addTo.removeAllItems()
                    guard let counts else {
                        addTo.addItem(withTitle: uiText("Could not load collections"), action: nil, keyEquivalent: "")
                        return
                    }
                    self.populateMemberships(addTo, counts, pins: pins, count: context.ids.count)
                    self.bindActions(in: addTo, to: context)
                }
            }
        } else {
            populateMemberships(addTo, [:], pins: pins, count: selected.count)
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
        bindActions(in: menu, to: context)
    }

    private func populateMemberships(_ addTo: NSMenu, _ memberships: [Int64: Int], pins: Int, count: Int) {
        let none = item(uiText("None"), .clearMemberships)
        none.state = memberships.isEmpty && pins == 0 ? .on : .off
        none.toolTip = uiText("Unpin and remove from all regular collections. Keep the clips in history.")
        addTo.addItem(none)
        addTo.addItem(.separator())
        let regular = Set(lists.lazy.filter { $0.rule == nil }.map(\.id))
        let status = CollectionMemberships(counts: memberships, total: count)
        let searchable = HistoryCollectionMenu.prefersSearch(sectionCount: regular.count)
        for section in sections {
            let entry: NSMenuItem
            switch section.filter {
            case .pinned:
                entry = item(section.tabTitle, .pin)
                entry.state = pins == 0 ? .off : pins == count ? .on : .mixed
                entry.setAccessibilityLabel(section.title)
                entry.toolTip = section.title
            case .list(let id) where !searchable && regular.contains(id):
                entry = item(section.title, status.action(for: id))
                entry.state = status.state(for: id)
            default: continue
            }
            addTo.addItem(entry)
        }
        if searchable {
            let find = ActionMenuItem(title: uiText("Find a Collection…"), action: #selector(findMembership(_:)), keyEquivalent: "")
            find.target = self
            find.representedObject = status
            addTo.addItem(find)
        }
    }

    func invalidateMembershipMenus() {
        // Clearing memberships also changes the pinned flags in a menu's
        // selection. An old menu must not dispatch with those snapshots.
        entryMenuGeneration &+= 1
        if (collectionPopover?.contentViewController as? HistoryCollectionPicker)?.editsMemberships == true {
            collectionPopover?.close()
        }
    }

    @objc private func findMembership(_ sender: ActionMenuItem) {
        guard let context = sender.context, accepts(context), let window, !window.isMiniaturized,
              let root = window.contentView, let first = context.ids.first,
              let status = sender.representedObject as? CollectionMemberships, preparePicker() else { return }
        let regular = Set(lists.lazy.filter { $0.rule == nil }.map(\.id))
        let destinations = sections.filter {
            guard case .list(let id) = $0.filter else { return false }
            return regular.contains(id)
        }
        guard !destinations.isEmpty else { return }
        let picker = HistoryCollectionPicker(sections: destinations, current: filter, memberships: status)
        let rect = previewRect(for: first) ?? root.bounds
        showPicker(picker, relativeTo: rect, of: root, edge: .maxX) { [weak self, weak window] target in
            guard let self, let window, self.window === window, window.isVisible, !window.isMiniaturized,
                  accepts(context), case .list(let id) = target, acceptsCollectionEntries(target) else { return }
            dispatchSelection(status.action(for: id), context.selection)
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

    private static let dragTypes = [historyEntryDragType] + MacClipboard.historyDropTypes
    private static let collectionDragTypes = dragTypes + [listDragType]

    private var hasSearchFilter: Bool {
        !searchText.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
    }

    var removesFromUnsearchedHistory: Bool { filter == .all && !hasSearchFilter }

    func acceptsCollectionEntries(_ destination: HistoryFilter) -> Bool {
        switch destination {
        case .pinned: return true
        case .list(let id): return lists.contains { $0.id == id && $0.rule == nil }
        default: return false
        }
    }

    // A merged clip supplies one pasteboard item per file when dragging out,
    // but a drag within the app adds or moves the original clip only once.
    static func draggedEntryIDs(in pasteboard: NSPasteboard) -> [Int64]? {
        guard let items = pasteboard.pasteboardItems, !items.isEmpty else { return nil }
        var seen = Set<Int64>()
        var ids: [Int64] = []
        for item in items {
            guard let raw = item.string(forType: historyEntryDragType),
                  let id = Int64(raw), id > 0 else { return nil }
            if seen.insert(id).inserted { ids.append(id) }
        }
        return ids
    }

    private func acceptCollectionDrop(_ info: NSDraggingInfo, into destination: HistoryFilter) -> Bool {
        guard acceptsCollectionEntries(destination) else { return false }
        if isEntryDrag(info) {
            guard let ids = Self.draggedEntryIDs(in: info.draggingPasteboard) else { return false }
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

    private func acceptEntryMove(_ info: NSDraggingInfo, before row: Int) -> Bool {
        guard canReorderEntries, (0...entries.count).contains(row),
              let ids = Self.draggedEntryIDs(in: info.draggingPasteboard) else { return false }
        // Address the gap by its neighbors, even when part of the dragged block
        // belongs to a different page and the full collection isn't loaded.
        let moving = Set(ids)
        let next = entries[row...].first { !moving.contains($0.id) }?.id
        let previous = entries[..<row].last { !moving.contains($0.id) }?.id
        guard next != nil || previous != nil else { return true }
        return onMoveEntries?(filter, ids, next, previous) == true
    }

    private func clickedCandidate(at row: Int) -> ClickedCandidate? {
        guard let window, hasReadyResults, acceptsHistoryCommand, entries.indices.contains(row) else { return nil }
        return ClickedCandidate(id: entries[row].id, query: currentQuery, style: style, windowNumber: window.windowNumber)
    }

    private func recordCandidatePress(_ event: NSEvent) {
        let previous = candidateClick
        candidateClick = nil
        pressedClip = nil
        let view: NSView = style == .grid ? grid : timeline
        let location = view.convert(event.locationInWindow, from: nil)
        guard view.visibleRect.contains(location) else { return }
        let row = style == .grid ? grid.indexPathForItem(at: location)?.item : timeline.row(at: location)
        guard let row, entries.indices.contains(row) else { return }
        pressedClip = (row, entries[row].id)

        // A capture can replace the row between clicks or before AppKit
        // dispatches the double action. Keep the first identity across mouse-up.
        guard let target = clickedCandidate(at: row) else { return }
        if event.clickCount == 1 {
            candidateClick = (target, nil)
        } else if event.clickCount == 2, previous?.target == target, previous?.secondModifiers == nil {
            candidateClick = (target, event.modifierFlags)
        }
    }

    // AppKit can ask for the writer and begin the session on different
    // passes through the event loop. A copy can change the row in between.
    private var dragOriginIsCurrent: Bool {
        guard let pressedClip else { return true }
        return entries.indices.contains(pressedClip.row) && entries[pressedClip.row].id == pressedClip.id
    }

    private func dragWriter(at row: Int) -> NSPasteboardWriting? {
        guard hasReadyResults, entries.indices.contains(row), dragOriginIsCurrent else { return nil }
        if let onDragSelection, selectionRange.contains(row), (unloadedSelection?.count ?? selectionRange.count) > 1 {
            // AppKit asks once per loaded row, in no guaranteed order. Let a
            // single visible card carry the batch, including off-page IDs.
            // AppKit can request thousands of writers for a single mouse event.
            // Look up grid layout attributes only once for that gesture.
            let event = NSApp.currentEvent
            if let origin = pressedClip?.row, selectionRange.contains(origin) {
                guard row == origin else { return nil }
            } else {
                if dragAnchorEvent == nil || dragAnchorEvent !== event {
                    dragAnchorEvent = event
                    dragAnchorRow = visibleRows.flatMap { visible in visible.first { selectionRange.contains($0) } }
                        ?? selectionRange.first
                }
                guard row == dragAnchorRow else { return nil }
            }
            discardQueuedOpeningInput()
            return onDragSelection(displayOrder(selectedEntryIDs))
        }
        discardQueuedOpeningInput()
        return onDrag?(entries[row])
    }

    func beginClipDrag(rows: IndexSet, sequence: Int) {
        let origin = pressedClip?.row ?? (dragAnchorEvent != nil && dragAnchorEvent === NSApp.currentEvent ? dragAnchorRow : nil)
        guard let row = origin.flatMap({ rows.contains($0) ? $0 : nil }) ?? rows.first else { return }
        beginClipDrag(at: row, sequence: sequence)
    }

    // Lift only once AppKit has accepted a writer. Keep the gap keyed by
    // clip ID across scrolling, view reuse and inserts during the gesture.
    func beginClipDrag(at row: Int, sequence: Int) {
        guard entries.indices.contains(row), dragOriginIsCurrent else { return }
        candidateClick = nil
        invalidatePendingPaste()
        let id = entries[row].id
        if let liftedClip { endClipDrag(sequence: liftedClip.sequence) }
        liftedClip = (sequence, id)
        setLifted(true, at: row)
    }

    func endClipDrag(sequence: Int) {
        guard let lifted = liftedClip, lifted.sequence == sequence else { return }
        pressedClip = nil
        liftedClip = nil
        if let row = entries.firstIndex(where: { $0.id == lifted.id }) { setLifted(false, at: row) }
    }

    private func setLifted(_ lifted: Bool, at row: Int) {
        if style == .grid {
            (grid.item(at: IndexPath(item: row, section: 0)) as? HistoryCard)?.setLifted(lifted)
        } else {
            (timeline.view(atColumn: 0, row: row, makeIfNecessary: false) as? HistoryCell)?.setLifted(lifted)
        }
    }

    func tableView(_ tableView: NSTableView, draggingSession session: NSDraggingSession,
                   willBeginAt screenPoint: NSPoint, forRowIndexes rowIndexes: IndexSet) {
        if tableView === sidebar { invalidatePendingPaste(); return }
        guard tableView === timeline else { return }
        beginClipDrag(rows: rowIndexes, sequence: session.draggingSequenceNumber)
    }

    func tableView(_ tableView: NSTableView, draggingSession session: NSDraggingSession,
                   endedAt screenPoint: NSPoint, operation: NSDragOperation) {
        if tableView === timeline { endClipDrag(sequence: session.draggingSequenceNumber) }
    }

    func collectionView(_ collectionView: NSCollectionView, draggingSession session: NSDraggingSession,
                        willBeginAt screenPoint: NSPoint, forItemsAt indexPaths: Set<IndexPath>) {
        guard let first = indexPaths.first else { return }
        let origin = pressedClip.map { IndexPath(item: $0.row, section: 0) }
        let path = origin.flatMap { indexPaths.contains($0) ? $0 : nil } ?? first
        beginClipDrag(at: path.item, sequence: session.draggingSequenceNumber)
    }

    func collectionView(_ collectionView: NSCollectionView, draggingSession session: NSDraggingSession,
                        endedAt screenPoint: NSPoint, dragOperation operation: NSDragOperation) {
        endClipDrag(sequence: session.draggingSequenceNumber)
    }

    func collectionView(_ collectionView: NSCollectionView, pasteboardWriterForItemAt indexPath: IndexPath) -> NSPasteboardWriting? {
        dragWriter(at: indexPath.item)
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
        return dragWriter(at: row)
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
        if let item = menuItem as? ActionMenuItem {
            if let context = item.context { return accepts(context) }
            return canUseExampleCommand(item)
        }
        let focused = window?.isKeyWindow == true
        switch menuItem.action {
        case #selector(saveSelection(_:)):
            return focused && canSaveSelection
        case #selector(pasteSelectedClip(_:)), #selector(pasteSelectedClipAsPlainText(_:)):
            return focused && canPasteSelectedClip
        case #selector(findInHistory(_:)):
            guard focused, canFocusHistorySearch else { return false }
            switch menuItem.tag {
            case Int(NSTextFinder.Action.showFindInterface.rawValue): return true
            case Int(NSTextFinder.Action.nextMatch.rawValue), Int(NSTextFinder.Action.previousMatch.rawValue):
                return canEditResults && onPreviewFind?(.validate) == true
            default: return false
            }
        case #selector(copySelectedClips(_:)), #selector(deleteSelectedClips(_:)):
            return canEditSelection
        case #selector(selectAllFromMenu(_:)):
            return canEditResults
        default: break
        }
        guard let item = menuItem as? HistoryNavigationItem else { return true }
        if item.command == .statusBar { item.state = hidesStatusBar ? .off : .on }
        guard let window, window.isVisible, window.isKeyWindow, window.attachedSheet == nil,
              !isChoosing, sharingPicker == nil, titleEdit == nil, pendingDeletion == nil,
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
        if let detail = menu as? EntryDetailMenu {
            detail.onExpand?()
        } else if menu === sidebar.menu {
            menu.removeAllItems()
            let row = sidebar.clickedRow
            let option = (NSApp.currentEvent?.modifierFlags ?? NSEvent.modifierFlags).contains(.option)
            populateCollectionMenu(menu, for: sections.indices.contains(row) ? sections[row].filter : nil, option: option)
        }
    }

    func menuWillOpen(_ menu: NSMenu) {
        if menu === sidebar.menu { invalidatePendingPaste(); return }
        guard let open = menu.items.compactMap({ $0 as? ActionMenuItem }).first(where: {
            if case .open? = $0.clipAction { return true }
            return false
        }), let context = open.context, accepts(context), let entry = singleSelectedEntry,
           let resolve = onResolveOpenApplication else { return }
        trackedOpenItem = open
        resolve(entry) { [weak self, weak open] result in
            guard let self, let open, self.trackedOpenItem === open, open.menu != nil,
                  self.accepts(context), !context.cancellation.isCancelled,
                  let name = result?.trimmingCharacters(in: .whitespacesAndNewlines), !name.isEmpty else { return }
            open.title = entry.kind == .file ? uiText("Open File in “%@”", name) : uiText("Open in “%@”", name)
        }
    }

    func menuDidClose(_ menu: NSMenu) {
        if trackedOpenItem?.menu === menu { trackedOpenItem = nil }
        // AppKit closes the menu before sending its action. Cancel reads only.
        if !(menu is EntryDetailMenu) {
            menu.items.compactMap { ($0 as? ActionMenuItem)?.context }.first?.cancellation.cancel()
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
            if HistoryCollectionMenu.prefersSearch(sectionCount: sections.count) {
                let find = menu.addItem(withTitle: uiText("Find a Collection…"),
                                        action: #selector(showCollectionPicker), keyEquivalent: "")
                find.target = self
                return
            }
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
