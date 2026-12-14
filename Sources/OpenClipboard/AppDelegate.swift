import AppKit
import Carbon
import ClipboardCore
import OSLog
import ServiceManagement
import UniformTypeIdentifiers

// Keep scrolling from queuing simultaneous payload reads. AppKit parses the
// bounded result on the main actor only while the requesting cell is current.
private actor HistoryExcerptReader {
    func context(_ entry: ClipSummary, term: String, in store: HistoryStore) -> String? {
        autoreleasepool { try? store.searchContext(for: entry, term: term) }
    }

    func read(_ entry: ClipSummary, in store: HistoryStore) -> ClipboardPayload? {
        autoreleasepool { try? RichCardSource.read(entry, in: store) }
    }
}

@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate {
    private let preferences: AppPreferences
    private let testing: Bool
    private let simulation: Bool
    private let registersGlobalShortcuts: Bool
    private let logger = Logger(subsystem: "dev.openclipboard.app", category: "Application")
    private let work = DispatchQueue(label: "dev.openclipboard.persistence", qos: .utility)
    private let searchQueue = DispatchQueue(label: "dev.openclipboard.search", qos: .userInitiated)
    private var pendingHistoryChange: DispatchGroup?
    private lazy var originalDataExportQueue = DispatchQueue(label: "dev.openclipboard.original-data-export", qos: .utility)
    private var store: HistoryStore?
    private var resettingDatabase = false
    private var recovery: BackgroundRecovery?
    private var interruptedSession = false
    private var presentingRecoveryNotice = false
    private var recoveryNoticeDeadline: ContinuousClock.Instant?
    private var startupFinished = false
    private var pendingReopen = false
    private var pendingClipLinkID: Int64?
    private var board: MacClipboard?
    private var statusItem: NSStatusItem?
    private var statusItemCreatedAt: TimeInterval = 0
    private var navigationItems: [HistoryNavigationItem] = []
    private var hotKeys: (any HotKeyRegistering)?
    private var registeredShortcuts: [ClipboardShortcut?] = []
    private var reservedPanelFallbacks: Set<ClipboardShortcut> = []
    private var isRecordingShortcut = false
    private var shortcutRecoveryObservation: NSKeyValueObservation?
    private var browser: HistoryWindow?
    private var recentPanel: (window: HistoryWindow, until: ContinuousClock.Instant)?
    private var panelExpiry: Task<Void, Never>?
    private var appliedAllLayout: HistoryPanelStyle?
    private var returningToMenuBar: (window: Int, target: pid_t, until: ContinuousClock.Instant)?
    private var dockRemovalObserver: NSObjectProtocol?
    // Keep just the collection metadata when dismissing the picker. Reading it
    // from SQLite while a new capture is being saved would delay the first frame.
    private var cachedLists: [ClipList] = []
    private var cachedPinnedSortMode: ClipListSortMode = .byTime
    private var openingCollections: HistorySearchCancellation?
    private var previousPanel: (state: HistoryPanelSnapshot, captureCount: UInt64)?
    private var captureCount: UInt64 = 0
    private var lastRecordedClipboard: (version: Int, firstEntryID: Int64)?
    private var about: AboutWindowController?
    private var welcome: WelcomeWindowController?
    private var settings: PreferencesWindowController?
    private var lastSettingsPage: (PreferencesPage, ExclusionPreferencesView.Page) = (.general, .apps)
    private var contentRulesWindow: ContentExclusionRulesWindowController?
    private var pasteAccessGuide: PasteAccessGuide?
    private var offeringPasteAccess = false
    private var database: DatabaseWindowController?
    private lazy var previewLoader = ClipPreviewLoader.shared
    private var preview: ClipPreview?
    private var editorRead: HistorySearchCancellation?
    private var imageEditSession: ImageEditSession?
    private var pinnedPreviews: [Int64: ClipPreview] = [:]
    private var previewShares: [UUID: PreviewShare] = [:]
    private var retentionTimer: Timer?
    private var lastScheduledRetention: Retention?
    private var captureRules: [NSRegularExpression] = []
    private var contentExclusions = ClipboardExclusionMatcher([])
    private let thumbnails = NSCache<NSNumber, NSImage>()
    private let thumbnailDecoder = HistoryThumbnailDecoder()
    private var thumbnailGeneration: UInt64 = 0
    private let richTextExcerpts = NSCache<NSNumber, NSAttributedString>()
    private lazy var excerptReader = HistoryExcerptReader()
    private var excerptGeneration: UInt64 = 0
    private var titleRequests: [Int64: (task: Task<Void, Never>, destination: URL, capturedAt: Date)] = [:]
    private var pendingWrites = 0
    private var pendingDrops = 0
    private var latestQueuedCaptureVersion: Int?
    private var manualCaptureVersion: Int?
    private var queuedPayloadBytes = 0
    private var quickPasteTask: Task<Void, Never>?
    private let pasteLoader = PasteSelectionLoader()
    private let pasteEvents: (any PasteEvents)?
    private var singlePasteTask: Task<Void, Never>?
    private var openingCaptureTask: Task<Void, Never>?
    private var openingCaptureDestination: (version: Int, application: NSRunningApplication?)?
    private var documentPaste: (id: UUID, task: Task<Void, Never>)?

    #if DEBUG
    var isLoadingEditorForTesting: Bool { testing && editorRead != nil }
    var isEditingImageForTesting: Bool { testing && imageEditSession != nil }
    var onTestImageMarkup: ((ImageMarkupInput, @escaping ImageEditSession.Completion) throws -> Void)?
    var panelTestPreview: ClipPreview? { testing ? preview : nil }
    var pendingQuickPasteForTesting: Task<Void, Never>? { testing ? quickPasteTask : nil }
    var isLoadingPasteForTesting: Bool { testing && pasteLoader.isPending }
    func waitForPanelWritesForTesting() async {
        guard testing else { return }
        await Self.waitForCaptureWrites(on: work)
    }
    func enqueuePanelWriteForTesting(_ operation: @escaping @Sendable () -> Void) {
        guard testing else { return }
        work.async(execute: operation)
    }
    var onTestPasteAccessAlert: ((NSAlert) -> Void)?
    var onTestQuickPasteScan: (@Sendable (HistorySearchCancellation) -> Void)?

    var panelTestSession: (HistoryStore, MacClipboard, AppPreferences, NSStatusBarButton)? {
        guard testing, startupFinished, let store, let board, let button = statusItem?.button,
              board.inspectionPasteboard.name != .general else { return nil }
        return (store, board, preferences, button)
    }
    #endif
    private var bindings: GlobalShortcutBindings?
    var effectivePanelShortcut: ClipboardShortcut? { bindings?.activeHistory }
    private var captureHUD: CaptureStatusHUD?
    private var memorySource: (any DispatchSourceMemoryPressure)?
    private var memoryPressure: DispatchSource.MemoryPressureEvent = .normal
    private let diagnosticEvents = DiagnosticEvents()
    private var exampleBatch: HistoryExampleBatch?
    private var exampleExpiry: Timer?
    private var exampleState = ExampleClipState() {
        didSet { browser?.exampleState = exampleState }
    }
    private var deleteTimer: Timer?
    private var deletedCount = 0
    private var undoIncludesHiddenClips = false
    private var boardAccessObserver: NSObjectProtocol?
    private var keyboardLayoutObserver: NSObjectProtocol?
    private var calendarObservers: [NSObjectProtocol] = []

    init(arguments: [String] = ProcessInfo.processInfo.arguments, testPasteEvents: (any PasteEvents)? = nil,
         testHotKeys: (any HotKeyRegistering)? = nil) {
        testing = arguments.contains("--test-mode")
        pasteEvents = testing ? testPasteEvents : SystemPasteEvents()
        simulation = arguments.contains("--demo")
        registersGlobalShortcuts = !testing || testHotKeys != nil || arguments.contains("--test-global-shortcuts")
        if testing {
            hotKeys = testHotKeys
            let name = "dev.openclipboard.test.\(UUID().uuidString)"
            preferences = AppPreferences(defaults: UserDefaults(suiteName: name) ?? .standard)
        } else {
            preferences = AppPreferences()
        }
        super.init()
        thumbnails.totalCostLimit = 8 * 1024 * 1024
        richTextExcerpts.countLimit = 48
        richTextExcerpts.totalCostLimit = 256 * 1024
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        let launchEvent = NSAppleEventManager.shared().currentAppleEvent
        let firstWindow: FirstWindow
        do {
            let directory = try makeDataDirectory()
            if !testing {
                guard let running = try BackgroundRecovery.start(in: directory, onHandoff: { NSApp.terminate(nil) })
                else {
                    NSApp.terminate(nil)
                    return
                }
                recovery = running
            }
            let path = try HistoryLocation.activeURL(in: directory)
            firstWindow = Self.firstWindow(event: launchEvent, arguments: ProcessInfo.processInfo.arguments,
                                          manual: !testing && !simulation && recovery?.isManualLaunch == true,
                                          preferences: preferences, historyURL: path)
            guard let history = try loadHistoryStore(at: path) else {
                NSApp.terminate(nil)
                return
            }
            history.setGroupedLinkTextProvider { LinkTitles.indexedGroupText(in: $0) }
            try preferences.installCollections(in: history)
            store = history
            reloadCollectionMetadata()
            interruptedSession = recovery?.beginSession(suggestionsEnabled: !preferences.suppressRecoverySuggestion) == true
        } catch {
            errorAlert(uiText("Open Clipboard could not open its history"), error)
            NSApp.terminate(nil)
            return
        }

        board = MacClipboard(pasteboard: testing ? .withUniqueName() : .general) { [weak self] draft, fromFinder, version in
            guard let self else { return }
            self.capture(draft, fromFinder: !self.testing && fromFinder, clipboardVersion: version)
        }
        board?.onExclusion = { [weak self] ruleID, version in
            self?.recordEarlyExclusion(ruleID, clipboardVersion: version)
        }
        recovery?.onStateChange = { [weak self] in
            guard let self else { return }
            if interruptedSession, recovery?.state != .disabled { interruptedSession = false }
            settings?.refreshRecoveryControl()
            observeRecoveryStatus()
        }
        recovery?.onError = { [weak self] error in
            if let settings = self?.settings { settings.reportRecoveryError(error) }
            else { self?.logger.error("Could not activate clipboard crash recovery") }
        }
        installApplicationMenu()
        if !testing { ClipboardCaptureAutomation.registerAppShortcuts() }
        preferences.onChange = { [weak self] in self?.applyPreferences() }
        preferences.onShortcutRecordingChange = { [weak self] recording in
            guard let self else { return }
            self.isRecordingShortcut = recording
            if recording {
                self.hotKeys?.removeAll()
                self.registeredShortcuts = []
                self.stopMonitoringShortcutRecovery()
            } else {
                self.updateShortcuts()
            }
        }
        applyPreferences(runMaintenance: true)
        board?.start()
        startMemoryPressureMonitoring()
        keyboardLayoutObserver = DistributedNotificationCenter.default().addObserver(
            forName: Notification.Name(kTISNotifySelectedKeyboardInputSourceChanged as String), object: nil, queue: .main
        ) { [weak self] _ in
            MainActor.assumeIsolated {
                // A new input source can put digits on different physical keys.
                self?.updateShortcuts()
                self?.updateShortcutPresentation()
            }
        }
        boardAccessObserver = NSWorkspace.shared.notificationCenter.addObserver(
            forName: NSWorkspace.didWakeNotification, object: nil, queue: .main
        ) { [weak self] _ in
            MainActor.assumeIsolated {
                self?.applyPreferences(runMaintenance: true)
                self?.recoverShortcuts()
            }
        }
        observeCalendarChanges()
        let timer = Timer(timeInterval: 3600, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated { self?.schedulePrune() }
        }
        timer.tolerance = 180
        RunLoop.main.add(timer, forMode: .common)
        retentionTimer = timer
        recovery?.resumeIfEnabled()
        startupFinished = true
        let requestedReopen = pendingReopen
        pendingReopen = false
        if testing && simulation { seedDemo() }
        if let id = pendingClipLinkID {
            pendingClipLinkID = nil
            revealClipLink(id)
        } else if requestedReopen || (testing && simulation) || firstWindow == .history {
            showHistory()
        } else if firstWindow == .welcome {
            openWelcome()
        } else if recovery?.isManualLaunch == true, recoveryNotice != nil,
                  Self.isUnmarkedOpen(launchEvent, arguments: ProcessInfo.processInfo.arguments) {
            // Let launch finish before showing a prompt. Login, automation
            // and background launches only surface it in the actions menu.
            DispatchQueue.main.async { [weak self] in
                guard let self, self.browser?.isPresented != true,
                      self.settings == nil, self.welcome == nil else { return }
                self.reviewRecoveryNotice()
            }
        }
    }

    enum FirstWindow { case none, welcome, history }

    // Check before SQLite opens the file. An existing but empty database is
    // still an installation, even when it has never displayed the panel.
    static func firstWindow(event: NSAppleEventDescriptor?, arguments: [String], manual: Bool,
                            preferences: AppPreferences, historyURL: URL) -> FirstWindow {
        guard manual, !preferences.hasOpenedHistory, preferences.lastHistoryPanelLocation == nil,
              isUnmarkedOpen(event, arguments: arguments) else { return .none }
        return FileManager.default.fileExists(atPath: historyURL.path) ? .history : .welcome
    }

    static func isUnmarkedOpen(_ event: NSAppleEventDescriptor?, arguments: [String]) -> Bool {
        // Launch Services can send the same open event for a regular launch and for open -g.
        guard !arguments.contains("--background"), let event,
              event.eventClass == kCoreEventClass, event.eventID == kAEOpenApplication else { return false }
        let reason = event.paramDescriptor(forKeyword: keyAEPropData)?.enumCodeValue
        return reason != keyAELaunchedAsLogInItem && reason != keyAELaunchedAsServiceItem
    }

    private func loadHistoryStore(at path: URL) throws -> HistoryStore? {
        do {
            return try HistoryStore(url: path)
        } catch let error as HistoryStoreError where error.indicatesDatabaseCorruption {
            let alert = NSAlert()
            alert.messageText = uiText("The clipboard history database is unreadable")
            alert.informativeText = uiText("You can start a new local history. The original database and its journal files will stay where they are.")
            alert.alertStyle = .warning
            alert.addButton(withTitle: uiText("Quit"))
            alert.addButton(withTitle: uiText("Start New History"))
            NSApp.activate()
            guard alert.runModal() == .alertSecondButtonReturn else { return nil }
            return try HistoryLocation.startFresh(in: path.deletingLastPathComponent())
        }
    }

    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        if startupFinished { showHistory() }
        else { pendingReopen = true }
        return false
    }

    func applicationDidBecomeActive(_ notification: Notification) {
        recovery?.resumeIfEnabled()
        settings?.refreshRecoveryControl()
        browser?.setMonitoring(preferences.monitorEnabled, needsAccess: board?.accessStatus == .denied)
        settings?.refreshPasteAccess()
        recoverShortcuts()
        observeDiagnosticStatus()
        updateWelcome()
        if let deadline = recoveryNoticeDeadline {
            // Let AppKit finish handing off keyboard focus before entering
            // a modal loop. Don't interrupt a later, unrelated activation.
            DispatchQueue.main.async { [weak self] in
                guard let self, self.recoveryNoticeDeadline == deadline else { return }
                self.recoveryNoticeDeadline = nil
                if ContinuousClock.now < deadline { self.presentRecoveryNotice() }
            }
        }
    }

    func applicationDidResignActive(_ notification: Notification) {
        // Leaving the Dock can deactivate us *after* the new nonactivating
        // panel became key. Consume only that handoff to the same destination.
        let transition = returningToMenuBar
        returningToMenuBar = nil
        if let transition, ContinuousClock.now < transition.until, let browser, browser.mode == .panel,
           let window = browser.window, window.windowNumber == transition.window, window.isVisible,
           window.attachedSheet == nil, NSApp.modalWindow == nil, NSApp.keyWindow == nil,
           browser.pasteTarget?.processIdentifier == transition.target,
           NSWorkspace.shared.frontmostApplication?.processIdentifier == transition.target {
            browser.reveal()
            return
        }
        browser?.applicationDidDeactivate()
    }

    func applicationDidChangeScreenParameters(_ notification: Notification) {
        browser?.repositionAfterDisplayChange()
    }

    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        ClipboardDialog.confirmEditorTermination(sender)
    }

    func applicationWillTerminate(_ notification: Notification) {
        browser?.savePanelLocation()
        quickPasteTask?.cancel()
        cancelOpeningCapture()
        cancelEditorRead()
        imageEditSession?.cancel()
        imageEditSession = nil
        cancelPasteDelivery()
        if let boardAccessObserver { NSWorkspace.shared.notificationCenter.removeObserver(boardAccessObserver) }
        if let keyboardLayoutObserver { DistributedNotificationCenter.default().removeObserver(keyboardLayoutObserver) }
        cancelDockRemovalObserver()
        for observer in calendarObservers { NotificationCenter.default.removeObserver(observer) }
        stopMonitoringShortcutRecovery()
        retentionTimer?.invalidate()
        cancelTitleRequests()
        memorySource?.cancel()
        memorySource = nil
        deleteTimer?.invalidate()
        work.sync {}
        preferences.contentExclusionHits.flush()
        if deletedCount > 0 { try? store?.commitDeletion() }
        board?.stop()
        if store != nil { recovery?.completeCleanExit() }
    }

    func application(_ application: NSApplication, open urls: [URL]) {
        guard let id = urls.lazy.compactMap(ClipLink.id(from:)).first else { return }
        guard startupFinished else {
            pendingClipLinkID = id
            return
        }
        revealClipLink(id)
    }

    private func revealClipLink(_ id: Int64) {
        guard let store else { return }
        do {
            guard try store.entry(for: id) != nil else {
                showStatus(uiText("This clip is no longer in history"), symbol: "exclamationmark.circle")
                return
            }
            showHistory(targetClipID: id)
        } catch {
            errorAlert(uiText("Could not retrieve the selected clips"), error)
        }
    }

    private func makeDataDirectory() throws -> URL {
        let directory: URL
        if testing {
            let arguments = ProcessInfo.processInfo.arguments
            if let index = arguments.firstIndex(of: "--data-directory"), arguments.indices.contains(index + 1) {
                directory = URL(fileURLWithPath: arguments[index + 1], isDirectory: true)
            } else {
                directory = FileManager.default.temporaryDirectory.appendingPathComponent("open-clipboard-\(UUID().uuidString)", isDirectory: true)
            }
        } else {
            let base = try FileManager.default.url(for: .applicationSupportDirectory, in: .userDomainMask,
                                                    appropriateFor: nil, create: true)
            directory = base.appendingPathComponent("Open Clipboard", isDirectory: true)
        }
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true,
                                               attributes: [.posixPermissions: 0o700])
        return directory
    }

    private func reloadCollectionMetadata() {
        openingCollections?.cancel()
        openingCollections = nil
        guard let store else { return }
        if let lists = try? store.lists() { cachedLists = lists }
        if let sortMode = try? store.pinnedSortMode() { cachedPinnedSortMode = sortMode }
    }

    private struct OpeningMetadata: Sendable {
        let lists: [ClipList]?
        let sortMode: ClipListSortMode?
        let latestExists: Bool
    }

    // Use the same serial reader as the first page. Even a cancelled request
    // must notify its caller, since the capture task may be awaiting it.
    private func readOpeningMetadata(latestID: Int64? = nil,
                                     completion: @escaping @MainActor (OpeningMetadata?) -> Void) {
        openingCollections?.cancel()
        let request = HistorySearchCancellation()
        openingCollections = request
        searchQueue.async { [weak self, store] in
            let lists = request.isCancelled ? nil : try? store?.lists()
            let sortMode = request.isCancelled ? nil : try? store?.pinnedSortMode()
            let exists = latestID.map { !request.isCancelled && (try? store?.entry(for: $0)) != nil } ?? false
            DispatchQueue.main.async { [weak self] in
                guard let self, openingCollections === request, !request.isCancelled else {
                    completion(nil)
                    return
                }
                openingCollections = nil
                completion(OpeningMetadata(lists: lists, sortMode: sortMode, latestExists: exists))
            }
        }
    }

    private func refreshOpeningCollections(in history: HistoryWindow) {
        // Queue this before the first page so a removed collection invalidates
        // its query before replay.
        readOpeningMetadata { [weak self, weak history] metadata in
            guard let self, let metadata, let history, browser === history, history.isPresented else { return }
            let filter = history.filter
            applyCollectionMetadata(to: history, updating: metadata)
            if history.filter != filter { history.refreshAfterStorageChange() }
        }
    }

    private func applyCollectionMetadata(to history: HistoryWindow, updating metadata: OpeningMetadata? = nil) {
        if let lists = metadata?.lists { cachedLists = lists }
        if let sortMode = metadata?.sortMode { cachedPinnedSortMode = sortMode }
        history.pinnedSortMode = cachedPinnedSortMode
        history.setLists(cachedLists, layout: preferences.collectionLayout, order: preferences.sidebarOrder)
    }

    private func discardRecentPanel() {
        panelExpiry?.cancel()
        panelExpiry = nil
        recentPanel = nil
    }

    private func retireBrowser(_ history: HistoryWindow) {
        guard browser === history, !history.isPresented else { return }
        browser = nil
        thumbnailGeneration &+= 1
        thumbnails.removeAllObjects()
        discardRecentPanel()
        guard memoryPressure == .normal, !resettingDatabase, history.prepareForRapidReopen() else { return }
        // Keep the empty AppKit hierarchy separate from the active browser.
        // Capture, quick paste and settings must all see a closed panel.
        let deadline = ContinuousClock.now + .seconds(3)
        recentPanel = (history, deadline)
        panelExpiry = Task { [weak self] in
            do { try await Task.sleep(until: deadline, clock: .continuous) } catch { return }
            guard !Task.isCancelled else { return }
            self?.recentPanel = nil
            self?.panelExpiry = nil
        }
    }

    private func makeBrowser(mode: HistoryWindow.Mode) -> HistoryWindow {
        // The cleanup task can resume late if AppKit is busy tracking a menu.
        let reusable = recentPanel.flatMap { mode == .panel && ContinuousClock.now < $0.until ? $0.window : nil }
        discardRecentPanel()
        let history = reusable ?? HistoryWindow(mode: mode, lists: cachedLists, layout: preferences.collectionLayout,
                                               order: preferences.sidebarOrder,
                                               showsExtraFilters: preferences.showsExtraHistoryFilters)
        history.showsPinButton = preferences.showsPinButton
        history.exampleState = exampleState
        history.hidesStatusBar = preferences.hidesHistoryStatusBar
        history.onStatusBarChange = { [weak self] hidden in self?.preferences.hidesHistoryStatusBar = hidden }
        history.shortcutLabel = effectivePanelShortcut?.displayLabel
        history.panelShortcuts = panelNavigationShortcuts
        history.candidatePasteModifier = preferences.candidatePasteModifier
        history.vimNavigation = preferences.vimNavigation
        history.temporaryPlainTextModifier = preferences.temporaryPlainTextModifier
        history.defaultTextPasteFormat = preferences.defaultTextPasteFormat
        history.pastesSelection = preferences.pasteImmediately
        history.currentPasteTarget = { [weak self] in self?.board?.currentTarget() }
        history.clipboardVersion = { [weak self] in self?.board?.changeCount }
        history.onInvalidatePaste = { [weak self] history in
            if self?.browser === history {
                self?.quickPasteTask?.cancel()
                self?.cancelEditorRead()
            }
            self?.pasteLoader.cancel(in: history)
        }
        history.onPinnedPanelFocus = { [weak self, weak history] in
            guard let self, let history, self.browser === history else { return }
            // A click or shortcut starts a new interaction, even if the last
            // destination hasn't finished activating or consuming a batch.
            self.cancelPasteDelivery()
            if history.isWaitingForOpeningCapture, let board = self.board {
                self.rebindOpeningCapture(history, version: board.changeCount, target: board.currentTarget())
            }
        }
        history.savedSize = { [weak self] key in self?.preferences.historyPanelSize(for: key) }
        history.onSaveSize = { [weak self] key, size in self?.preferences.setHistoryPanelSize(size, for: key) }
        history.onSaveLocation = { [weak self] location in self?.preferences.lastHistoryPanelLocation = location }
        history.savedStandaloneFrame = { [weak self] in self?.preferences.standaloneHistoryFrame }
        history.onSaveStandaloneFrame = { [weak self] frame in self?.preferences.standaloneHistoryFrame = frame }
        history.onSwitchMode = { [weak self, weak history] in
            guard let self, let history, browser === history else { return }
            changeHistoryPresentation(to: history.mode == .panel ? .standalone : .panel)
        }
        history.onModeChange = { [weak self] mode in self?.setHistoryActivationPolicy(for: mode) }
        history.setExtraFiltersVisible(preferences.showsExtraHistoryFilters)
        history.onShowExtraFilters = { [weak self] visible in self?.preferences.showsExtraHistoryFilters = visible }
        history.onFilter = { [store] filter, text, offset, limit in
            Self.query(filter, search: text, offset: offset, limit: limit, store: store)
        }
        history.onEndingPage = { [store] filter, text, offset, limit in
            Self.query(filter, search: text, offset: offset, limit: limit, fromEnd: true, store: store)
        }
        history.onResolveOpenApplication = { [store] entry, completion in
            DispatchQueue.global(qos: .userInitiated).async {
                let name = Self.openApplicationName(for: entry, in: store)
                DispatchQueue.main.async { completion(name) }
            }
        }
        history.onSearch = { [weak self, store, searchQueue] query, offset, limit, fromEnd, cancellation, completion in
            let read = DispatchWorkItem {
                guard !cancellation.isCancelled else { return }
                let results = Self.searchPage(query.filter, search: query.text, offset: offset, limit: limit,
                                              fromEnd: fromEnd, store: store, cancellation: cancellation)
                guard !cancellation.isCancelled else { return }
                DispatchQueue.main.async { completion(results) }
            }
            // A newly opened picker can accept keystrokes immediately, but
            // its numbered slots must reflect the last confirmed selection.
            if let change = self?.pendingHistoryChange { change.notify(queue: searchQueue, work: read) }
            else { searchQueue.async(execute: read) }
        }
        history.onAnchoredPage = { [weak self, store, searchQueue] query, anchor, limit, token, completion in
            let read = DispatchWorkItem {
                guard !token.isCancelled else { return }
                let match = CandidateMatch(filter: query.filter, search: query.text)
                let page = try? store?.pageContaining(
                    anchor, search: query.text, searchScope: .titleAndBody, kind: match.kind,
                    pasteNowUniformType: match.nativeType, listID: match.listID, pinnedOnly: query.filter == .pinned,
                    pinnedFirst: false, since: match.since, limit: limit, alignment: 2,
                    excludingHiddenFromHistory: match.excludesHidden, cancellation: token)
                guard !token.isCancelled else { return }
                DispatchQueue.main.async { completion(page) }
            }
            if let change = self?.pendingHistoryChange { change.notify(queue: searchQueue, work: read) }
            else { searchQueue.async(execute: read) }
        }
        history.onSelectAll = { [weak self, store, searchQueue] query, anchor, maximum, token, completion in
            let read = DispatchWorkItem {
                guard !token.isCancelled else { return }
                let page = Self.selectionPage(query, anchor: anchor, maximum: maximum, store: store, cancellation: token)
                guard !token.isCancelled else { return }
                DispatchQueue.main.async { completion(page) }
            }
            if let change = self?.pendingHistoryChange { change.notify(queue: searchQueue, work: read) }
            else { searchQueue.async(execute: read) }
        }
        history.onMatchCount = { [store, searchQueue] filter, text, cancellation, completion in
            searchQueue.async {
                guard !cancellation.isCancelled, let store else { return }
                let match = CandidateMatch(filter: filter, search: text)
                let count = try? store.countEntries(search: text, searchScope: .titleAndBody, kind: match.kind,
                                                   pasteNowUniformType: match.nativeType, listID: match.listID,
                                                   pinnedOnly: filter == .pinned, since: match.since,
                                                   excludingHiddenFromHistory: match.excludesHidden, cancellation: cancellation)
                guard !cancellation.isCancelled else { return }
                DispatchQueue.main.async { completion(count) }
            }
        }
        history.onFilterChanged = { [weak self] filter in self?.preferences.lastHistoryFilterKey = filter.preferenceKey }
        history.onAction = { [weak self] action, entries in self?.perform(action, entries: entries) }
        history.makeActionsMenu = { [weak self] tools in self?.makeActionsMenu(historyTools: tools) ?? tools }
        if let store {
            let loader = HistoryMenuLoader(store: store)
            history.onLoadSelection = loader.selection
            history.onMemberships = { [weak self, work] ids, token, reply in
                // A second menu can open before the preceding edit reaches
                // SQLite. Keep the read and event-tracking reply on the loader.
                if let change = self?.pendingHistoryChange {
                    change.notify(queue: work) {
                        guard !token.isCancelled else { return }
                        loader.memberships(ids, cancellation: token, completion: reply)
                    }
                } else {
                    loader.memberships(ids, cancellation: token, completion: reply)
                }
            }
            history.onTextListStyles = { [weak self] ids, cancellation, reply in
                guard let self else { return }
                loader.listStyles(ids, limit: self.preferences.clipSizeLimits.pasteBytes(for: ids.count),
                                  cancellation: cancellation, completion: reply)
            }
        }
        history.onThumbnail = { [weak self] entry in self?.thumbnails.object(forKey: NSNumber(value: entry.id)) }
        history.onLoadThumbnail = { [weak self, weak history] id in
            guard let self, let history, browser === history else { return nil }
            return await loadThumbnail(id, in: history)
        }
        history.onRichTextExcerpt = { [weak self] entry in self?.richTextExcerpts.object(forKey: NSNumber(value: entry.id)) }
        history.onLoadSearchContext = { [weak self, weak history] entry, term in
            guard let self, let history, self.browser === history, !history.isHistorySuspended, let store = self.store,
                  self.memoryPressure == .normal, !Task.isCancelled else { return nil }
            let generation = self.excerptGeneration
            let context = await self.excerptReader.context(entry, term: term, in: store)
            guard !Task.isCancelled, self.browser === history, history.isPresented, !history.isHistorySuspended,
                  self.memoryPressure == .normal, generation == self.excerptGeneration else { return nil }
            return context
        }
        configureExcerptLoading(in: history)
        history.adaptsRichTextInDarkMode = preferences.adaptRichTextInDarkMode
        history.resolveStyle = { [weak self] filter in self?.preferences.style(for: filter) ?? .rich }
        history.onStyleChange = { [weak self, weak history] style in
            guard let self, let history else { return }
            preferences.setStyle(style, for: history.filter)
            if history.filter == .all {
                appliedAllLayout = style
                settings?.refreshLayoutControl()
            }
        }
        history.onDrag = { [weak self] entry in self?.dragItem(entry) }
        history.onDragSelection = { [weak self] ids in
            guard let self, let store else { return nil }
            guard let writer = HistoryDragGroup.selection(ids, in: store) else {
                showStatus(uiText("Could not drag the whole selection. Try again."), symbol: "exclamationmark.circle")
                return nil
            }
            return writer
        }
        history.onMoveEntries = { [weak self] filter, ids, next, previous in
            guard let self, let store else { return false }
            do {
                switch filter {
                case .pinned: try store.positionPinned(ids, before: next, after: previous)
                case .list(let id): try store.positionMemberships(ids, before: next, after: previous, listID: id)
                default: return false
                }
                refreshBrowser()
                return true
            } catch {
                errorAlert(uiText("Could not reorder clips"), error)
                return false
            }
        }
        history.onSaveCollectionOrder = { [weak self] keys, changedListIDs in
            guard let self, let store else { return false }
            do {
                if let changedListIDs {
                    try store.reorderLists(changedListIDs)
                    reloadCollectionMetadata()
                }
                preferences.sidebarOrder = keys
                return true
            } catch {
                errorAlert(uiText("Could not reorder collections"), error)
                return false
            }
        }
        history.onDrop = { [weak self] pasteboard, filter, row in
            self?.drop(pasteboard, into: filter, at: row) ?? false
        }
        history.onAddEntriesToList = { [weak self] entryIDs, filter in
            guard let self, let store else { return false }
            do {
                // Manual collections prepend each new member.
                let incoming = Array(entryIDs.reversed())
                switch filter {
                case .pinned: try store.setPinned(true, entryIDs: incoming)
                case .list(let id): try store.setMembership(true, entryIDs: incoming, listID: id)
                default: return false
                }
                refreshBrowser()
                return true
            } catch {
                errorAlert(uiText("Open Clipboard could not complete the action"), error)
                return false
            }
        }
        history.onSuspendHistory = { [weak self, weak history] in
            guard let self, let history, browser === history else { return }
            preview?.close()
            clearHistoryPreviews()
        }
        history.onDismiss = { [weak self, weak history] state in
            self?.returningToMenuBar = nil
            self?.cancelOpeningCapture()
            if self?.browser === history {
                self?.quickPasteTask?.cancel()
                self?.cancelEditorRead()
            }
            if let history { self?.pasteLoader.cancel(in: history) }
            self?.rememberHistoryPanel(state)
            self?.statusItem?.button?.highlight(false)
            self?.preview?.close()
            if self?.browser === history { self?.invalidateRichTextExcerpts() }
            if history?.mode == .standalone { self?.scheduleDockRemoval() }
            DispatchQueue.main.async { [weak self, weak history] in
                if let history { self?.retireBrowser(history) }
            }
        }
        return history
    }

    private func rememberHistoryPanel(_ state: HistoryPanelSnapshot?) {
        guard var state else { return }
        if pendingHistoryChange != nil, !state.loadedFromEnd, state.pageOffset == 0, state.scrollY <= 0 {
            // A pending change can move or remove the first clip. Keep the
            // viewport at the top, still restoring selection by identity.
            state.firstVisibleID = nil
        }
        previousPanel = (state, captureCount)
    }

    // Moving out of the Dock can asynchronously deactivate an already-key
    // viewer or editor. Let AppKit finish the focus change, then stay in the
    // Dock only until the foreground window hands off its keyboard focus.
    private func scheduleDockRemoval() {
        DispatchQueue.main.async { [weak self] in
            guard let self, NSApp.activationPolicy() == .regular,
                  !(self.browser?.mode == .standalone && self.browser?.isPresented == true) else { return }
            self.cancelDockRemovalObserver()
            if NSApp.isActive, let key = NSApp.keyWindow, key.isVisible,
               !key.styleMask.contains(.nonactivatingPanel) {
                self.dockRemovalObserver = NotificationCenter.default.addObserver(
                    forName: NSWindow.didResignKeyNotification, object: key, queue: .main
                ) { [weak self] _ in
                    MainActor.assumeIsolated { self?.scheduleDockRemoval() }
                }
            } else {
                self.setHistoryActivationPolicy(for: .panel)
            }
        }
    }

    private func cancelDockRemovalObserver() {
        guard let dockRemovalObserver else { return }
        NotificationCenter.default.removeObserver(dockRemovalObserver)
        self.dockRemovalObserver = nil
    }

    private func setHistoryActivationPolicy(for mode: HistoryWindow.Mode) {
        cancelDockRemovalObserver()
        // The two-process panel check exercises the actual window transition.
        guard !testing || pasteEvents != nil else { return }
        let policy: NSApplication.ActivationPolicy = mode == .standalone ? .regular : .accessory
        if NSApp.activationPolicy() != policy { NSApp.setActivationPolicy(policy) }
    }

    // Closing a standalone window and immediately opening a new picker can
    // leave the same pending Dock handoff as switching the window in place.
    // Only the original destination may trigger focus recovery.
    private func expectMenuBarHandoff(for history: HistoryWindow, to target: NSRunningApplication?) {
        guard let window = history.window, window.isVisible, let pid = target?.processIdentifier, pid != getpid() else { return }
        returningToMenuBar = (window.windowNumber, pid, .now + .milliseconds(500))
    }

    private func changeHistoryPresentation(to mode: HistoryWindow.Mode) {
        welcome?.close()
        if let history = browser, history.isPresented, history.mode != mode {
            quickPasteTask?.cancel()
            cancelPasteDelivery()
            let leavingDock = mode == .panel && NSApp.activationPolicy() == .regular && NSApp.isActive
            returningToMenuBar = nil
            if history.switchMode(to: mode, anchor: preferredHistoryPanelAnchor) {
                preview?.close()
                // Resolve the destination after removing the standalone window.
                // Otherwise currentTarget sees our departing window as a local editor.
                let target = mode == .panel ? board?.currentTarget() : nil
                history.invocationTarget = target
                history.invocationEditor = mode == .panel ? ClipEditorPaste.current : nil
                if leavingDock { expectMenuBarHandoff(for: history, to: target) }
                if history.isWaitingForOpeningCapture, let version = openingCaptureDestination?.version {
                    rebindOpeningCapture(history, version: version, target: target)
                }
                statusItem?.button?.highlight(mode == .panel && history.isPresented)
            }
        } else {
            showHistory(newWindowMode: mode)
        }
    }

    private func showHistory(anchor: HistoryPanelAnchor? = nil, targetClipID: Int64? = nil,
                             newWindowMode: HistoryWindow.Mode = .panel) {
        recoveryNoticeDeadline = nil
        guard !resettingDatabase else { return }
        welcome?.close()
        quickPasteTask?.cancel()
        cancelPasteDelivery()
        // Remember the frontmost app before the picker takes keyboard focus.
        let target = board?.currentTarget()
        let editor = ClipEditorPaste.current
        let countAtOpen = captureCount
        let clipboard = board?.refreshForHistoryOpening()
        let waitsForCapture = targetClipID == nil && clipboard.map {
            $0.capturePending || latestQueuedCaptureVersion == $0.version
        } == true

        if let history = browser, targetClipID == nil, history.isWaitingForOpeningCapture, let clipboard {
            history.invocationTarget = history.mode == .panel ? target : nil
            history.invocationEditor = history.mode == .panel ? editor : nil
            rebindOpeningCapture(history, version: clipboard.version, target: target)
            history.reveal(at: anchor)
            return
        }
        if let history = browser, history.isPresented, history.mode == .standalone, targetClipID == nil, !waitsForCapture {
            history.reveal()
            return
        }
        let history = browser.flatMap { $0.isPresented || $0.mode == newWindowMode ? $0 : nil }
            ?? makeBrowser(mode: newWindowMode)
        browser = history
        history.invocationTarget = history.mode == .panel ? target : nil
        history.invocationEditor = history.mode == .panel ? editor : nil
        cancelOpeningCapture()
        let wasPresented = history.isPresented
        history.setMonitoring(preferences.monitorEnabled, needsAccess: board?.accessStatus == .denied)
        // Copy-only mode never sends a paste keystroke. Avoid the synchronous
        // system permission check on every shortcut in that mode.
        if history.pastesSelection { history.automaticPasteAvailable = MacClipboard.canPostEvents }
        history.setUndoCount(deletedCount, includesHiddenClips: undoIncludesHiddenClips)
        if !waitsForCapture { refreshOpeningCollections(in: history) }
        let lists = cachedLists
        if targetClipID != nil { preferences.showsAllCollection = true }
        applyCollectionMetadata(to: history)
        let reopen = preferences.historyReopenMode
        var startIn: HistoryFilter?
        var resume: HistoryPanelSnapshot?
        var closedCaptures = 0
        if wasPresented {
            if targetClipID != nil { rememberHistoryPanel(history.panelSnapshot()) }
            else if waitsForCapture { resume = history.panelSnapshot() }
        } else if targetClipID == nil {
            if let previousPanel {
                closedCaptures = Int(min(captureCount &- previousPanel.captureCount, UInt64(HistoryWindow.maximumBatchSelection)))
                if reopen == .restore || (reopen == .unlessCopied && closedCaptures == 0) {
                    resume = previousPanel.state
                } else {
                    startIn = preferences.firstCollection(in: lists)
                }
            } else {
                startIn = preferences.initialCollection(in: lists, hasNewCopies: captureCount > 0)
            }
        }
        let leavingDock = history.mode == .panel && NSApp.activationPolicy() == .regular && NSApp.isActive
        setHistoryActivationPolicy(for: history.mode)
        history.present(anchor: anchor ?? preferredHistoryPanelAnchor, lists: lists,
                        startIn: startIn, targetClipID: targetClipID, resume: resume,
                        capturedWhileClosed: closedCaptures,
                        waitsForOpeningCapture: waitsForCapture, loadsInitialPageAsynchronously: true)
        if leavingDock { expectMenuBarHandoff(for: history, to: target) }
        statusItem?.button?.highlight(history.mode == .panel && history.isPresented)
        if waitsForCapture, let board, let clipboard {
            openingCaptureDestination = (clipboard.version, target)
            finishOpeningHistory(history, board: board, version: clipboard.version,
                                 countAtOpen: countAtOpen, resetsHistory: !wasPresented && reopen == .unlessCopied,
                                 checksRestoredSelection: wasPresented && reopen != .restore)
        }
        if !testing, !preferences.hasOpenedHistory, history.isPresented {
            preferences.hasOpenedHistory = true
        }
    }

    private func cancelOpeningCapture() {
        openingCollections?.cancel()
        openingCollections = nil
        openingCaptureTask?.cancel()
        openingCaptureTask = nil
        openingCaptureDestination = nil
    }

    private func rebindOpeningCapture(_ history: HistoryWindow, version: Int, target: NSRunningApplication?) {
        if openingCaptureDestination?.version != version
            || openingCaptureDestination?.application?.processIdentifier != target?.processIdentifier {
            history.discardQueuedOpeningInput()
        }
        openingCaptureDestination = (version, target)
    }

    private func finishOpeningHistory(_ history: HistoryWindow, board: MacClipboard, version: Int,
                                      countAtOpen: UInt64, resetsHistory: Bool, checksRestoredSelection: Bool) {
        openingCaptureTask = Task { @MainActor [weak self, weak history, work] in
            var clipboardVersion = version
            while !Task.isCancelled {
                let isCurrentCopy = await board.waitForCapture(expectedChangeCount: clipboardVersion)
                guard !Task.isCancelled else { return }
                await Self.waitForCaptureWrites(on: work)
                guard !Task.isCancelled, let self, let history, self.browser === history else { return }
                let latest = self.lastRecordedClipboard
                let latestID = latest?.version == clipboardVersion ? latest?.firstEntryID : nil
                let metadata = await withCheckedContinuation { continuation in
                    self.readOpeningMetadata(latestID: latestID) { continuation.resume(returning: $0) }
                }
                guard !Task.isCancelled, self.browser === history, history.isWaitingForOpeningCapture,
                      let destination = self.openingCaptureDestination else { return }
                let currentVersion = board.changeCount
                if currentVersion != clipboardVersion {
                    self.rebindOpeningCapture(history, version: currentVersion, target: destination.application)
                    clipboardVersion = currentVersion
                    continue
                }
                // A collection edit may have superseded this read. Keep waiting
                // for a consistent snapshot instead of replaying on the old list.
                guard let metadata else { continue }
                self.openingCaptureTask = nil
                self.openingCaptureDestination = nil
                self.applyCollectionMetadata(to: history, updating: metadata)
                let newCaptures = Int(min(self.captureCount &- countAtOpen, UInt64(HistoryWindow.maximumBatchSelection)))
                let canPaste = isCurrentCopy && metadata.latestExists && !board.isPaused
                    && (history.mode == .standalone ||
                        board.currentTarget()?.processIdentifier == destination.application?.processIdentifier)
                history.finishOpeningCapture(
                    newCaptures: newCaptures, resetsHistory: resetsHistory, canPaste: canPaste,
                    requiresLatestSelection: checksRestoredSelection ? latestID : nil,
                    onSuppressedPaste: { [weak self] in
                        self?.showStatus(uiText("History is ready. Choose a clip again."), symbol: "info.circle")
                    }
                )
                return
            }
        }
    }

    private nonisolated static func waitForCaptureWrites(on work: DispatchQueue) async {
        await withCheckedContinuation { (continuation: CheckedContinuation<Void, Never>) in
            // Capture posts its completion before this marker on the same main queue.
            work.async { DispatchQueue.main.async { continuation.resume() } }
        }
    }

    private var preferredHistoryPanelAnchor: HistoryPanelAnchor {
        switch preferences.historyPanelPosition {
        case .centered: return .centered
        case .pointer: return .pointer(NSEvent.mouseLocation)
        case .menuBar: return statusButtonAnchor
        case .lastLocation: return menuBarAnchor
        }
    }

    private var statusButtonAnchor: HistoryPanelAnchor {
        let frame = statusButtonFrame
        // A freshly inserted status item can still report its placeholder
        // position when the first launch or a shortcut opens the panel.
        if statusItem?.isVisible == true, ProcessInfo.processInfo.systemUptime - statusItemCreatedAt < 2 {
            return .menuBar(frame, whileStarting: { [weak self] in self?.statusButtonFrame })
        }
        return .menuBar(frame)
    }

    private var statusButtonFrame: NSRect? {
        guard statusItem?.isVisible == true, let button = statusItem?.button,
              let window = button.window, window.isVisible else { return nil }
        let frame = window.convertToScreen(button.convert(button.bounds, to: nil))
        // A placeholder just below the main display can overlap the menu
        // bar of a lower display. Only trust the status window's own screen.
        guard let screen = window.screen,
              HistoryPanelPlacement.containsMenuBarButton(frame, screen: screen.frame,
                                                          menuBarHeight: NSStatusBar.system.thickness) else { return nil }
        return frame
    }

    private func observeCalendarChanges() {
        for name in [Notification.Name.NSCalendarDayChanged, .NSSystemTimeZoneDidChange, .NSSystemClockDidChange] {
            let observer = NotificationCenter.default.addObserver(forName: name, object: nil, queue: .main) { [weak self] _ in
                MainActor.assumeIsolated {
                    self?.database?.refresh()
                    guard let self, let browser = self.browser, browser.isPresented else { return }
                    browser.refreshVisibleTimestamps()
                    guard browser.hasDateDependentFilter else { return }
                    self.quickPasteTask?.cancel()
                    browser.refresh()
                }
            }
            calendarObservers.append(observer)
        }
    }

    private struct CandidateMatch {
        var kind: ClipKind?
        var nativeType: String?
        var listID: Int64?
        var since: Date?
        let excludesHidden: Bool

        init(filter: HistoryFilter, search: String) {
            switch filter {
            case .all, .pinned: break
            case .today: since = Calendar.current.startOfDay(for: .now)
            case .kind(.text): nativeType = "public.text"
            case .kind(.link): nativeType = "public.url"
            case .kind(.image): nativeType = "public.image"
            case .kind(let clipKind): kind = clipKind
            case .list(let id): listID = id
            }
            excludesHidden = filter == .all && search.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
        }
    }

    nonisolated static func query(_ filter: HistoryFilter, search: String, offset: Int, limit: Int = 81,
                                  fromEnd: Bool = false,
                                  store: HistoryStore?, cancellation: HistorySearchCancellation? = nil) -> [ClipSummary] {
        searchPage(filter, search: search, offset: offset, limit: limit, fromEnd: fromEnd,
                   store: store, cancellation: cancellation) ?? []
    }

    nonisolated static func selectionPage(_ query: HistoryWindow.Query, anchor: Int64?, maximum: Int,
                                          store: HistoryStore?, cancellation: HistorySearchCancellation) -> HistorySelectionPage? {
        guard let store, !cancellation.isCancelled else { return nil }
        let match = CandidateMatch(filter: query.filter, search: query.text)
        guard let ids = try? store.selectionIDs(
            search: query.text, searchScope: .titleAndBody, kind: match.kind, pasteNowUniformType: match.nativeType,
            listID: match.listID, pinnedOnly: query.filter == .pinned, pinnedFirst: false, since: match.since,
            limit: maximum + 1, excludingHiddenFromHistory: match.excludesHidden, cancellation: cancellation
        ) else { return nil }
        return HistorySelectionPage(ids: ids, anchor: anchor, maximum: maximum) { offset, limit in
            searchPage(query.filter, search: query.text, offset: offset, limit: limit, store: store, cancellation: cancellation)
        }
    }

    // A failed search must never look like a successful search with zero matches.
    nonisolated private static func searchPage(_ filter: HistoryFilter, search: String, offset: Int, limit: Int = 81,
                                              fromEnd: Bool = false, store: HistoryStore?,
                                              cancellation: HistorySearchCancellation? = nil) -> [ClipSummary]? {
        guard cancellation?.isCancelled != true, let store else { return nil }
        do {
            if filter == .all, let id = ClipLink.id(fromQuery: search) {
                guard offset == 0, limit > 0, let entry = try store.entry(for: id) else { return [] }
                return [entry]
            }
            let match = CandidateMatch(filter: filter, search: search)
            return try store.entries(search: search, searchScope: .titleAndBody, kind: match.kind,
                                     pasteNowUniformType: match.nativeType, listID: match.listID,
                                     pinnedOnly: filter == .pinned, pinnedFirst: false, since: match.since,
                                     limit: limit, offset: offset, fromEnd: fromEnd,
                                     excludingHiddenFromHistory: match.excludesHidden, cancellation: cancellation)
        } catch is CancellationError {
            return nil
        } catch {
            Logger(subsystem: "dev.openclipboard.app", category: "Application").error("Unable to query clipboard history")
            return nil
        }
    }

    private struct Retention: Sendable, Equatable {
        let count: Int
        let age: HistoryAgeLimit
        let bytes: Int?

        func apply(to store: HistoryStore) throws -> Bool {
            let now = Date.now
            return try store.prune(maxCount: count, maxAge: age.maximumAge(at: now), maxBytes: bytes, now: now)
        }
    }

    private var retention: Retention {
        let megabytes = preferences.historyStorageMB
        return Retention(count: preferences.historyLimit == 0 ? Int.max : preferences.historyLimit,
                         age: preferences.historyAgeLimit,
                         bytes: megabytes == 0 ? nil : megabytes * 1024 * 1024)
    }

    private func schedulePrune(onlyIfLimitsChanged: Bool = false) {
        let retention = retention
        guard let store else { return }
        if onlyIfLimitsChanged, retention == lastScheduledRetention { return }
        lastScheduledRetention = retention
        work.async { [weak self, logger] in
            var changed = false
            do {
                changed = try retention.apply(to: store)
                try store.maintainStorage()
                changed = try store.maintainGroupedLinkIndexes() || changed
            } catch {
                logger.error("Unable to prune clipboard history")
            }
            guard changed else { return }
            DispatchQueue.main.async {
                self?.closeUnavailablePinnedPreviews(in: store)
                if let browser = self?.browser, browser.isPresented {
                    browser.refreshAfterStorageChange(waitingForReorder: true)
                }
                if self?.database?.window?.isVisible == true { self?.database?.refresh() }
            }
        }
    }

    private func applyPreferences(runMaintenance: Bool = false) {
        if !preferences.fetchLinkTitles { cancelTitleRequests() }
        browser?.adaptsRichTextInDarkMode = preferences.adaptRichTextInDarkMode
        browser?.showsPinButton = preferences.showsPinButton
        preview?.setRichTextAdaptationEnabled(preferences.adaptRichTextInDarkMode)
        preview?.setWebPageLoadingAutomatically(preferences.loadWebPagesInPreview)
        for pinned in pinnedPreviews.values {
            pinned.setRichTextAdaptationEnabled(preferences.adaptRichTextInDarkMode)
            pinned.setWebPageLoadingAutomatically(preferences.loadWebPagesInPreview)
        }
        settings?.refreshMonitoringControls()
        let pausesCapture = !preferences.monitorEnabled
        if let board, board.isPaused != pausesCapture {
            browser?.discardQueuedOpeningInput()
            board.isPaused = pausesCapture
        }
        board?.pollingInterval = preferences.clipboardPollingInterval
        board?.excludedBundleIDs = preferences.blockedBundleIDs
        board?.skipConcealed = preferences.skipConcealed
        board?.skipBlank = preferences.skipBlank
        board?.skipUniversalClipboard = preferences.skipUniversalClipboard
        board?.skipAutomaticallyGenerated = preferences.skipAutomaticallyGenerated
        board?.savePlainTextForExcelContentOver100K = preferences.savePlainTextForExcelContentOver100K
        board?.recognizesHexColors = preferences.recognizesHexColors
        board?.useDvorakKeyboardLayout = preferences.useDvorakKeyboardLayout
        board?.maximumBytes = preferences.clipSizeLimits.maximumBytes
        captureRules = preferences.blockedPatterns.compactMap { try? NSRegularExpression(pattern: $0) }
        contentExclusions = ClipboardExclusionMatcher(preferences.contentExclusionRules)
        board?.contentExclusions = contentExclusions
        // Settings only change the layout of All. Retention refreshes the
        // results after a write, and other controls update the live view below.
        let layout = preferences.panelStyle
        let layoutChanged = layout != appliedAllLayout
        appliedAllLayout = layout
        if let browser, browser.isPresented {
            if runMaintenance { browser.refreshVisibleTimestamps() }
            if (layoutChanged && browser.filter == .all) || (runMaintenance && browser.hasDateDependentFilter) {
                browser.refreshAfterStorageChange(waitingForReorder: true)
            }
        }
        browser?.vimNavigation = preferences.vimNavigation
        updateNavigationShortcuts()
        browser?.candidatePasteModifier = preferences.candidatePasteModifier
        browser?.temporaryPlainTextModifier = preferences.temporaryPlainTextModifier
        browser?.defaultTextPasteFormat = preferences.defaultTextPasteFormat
        browser?.pastesSelection = preferences.pasteImmediately
        browser?.setMonitoring(preferences.monitorEnabled, needsAccess: board?.accessStatus == .denied)
        updateStatus()
        updateShortcuts()
        observeDiagnosticStatus()
        updateWelcome()
        schedulePrune(onlyIfLimitsChanged: !runMaintenance)
    }

    private func observeDiagnosticStatus() {
        guard let board else { return }
        diagnosticEvents.observe(.capture(!board.isPaused))
        diagnosticEvents.observe(.interval(board.pollingInterval))
        diagnosticEvents.observe(.access(board.accessStatus))
        diagnosticEvents.observe(.automaticPaste(preferences.pasteImmediately))
        let canPostEvents = MacClipboard.canPostEvents
        browser?.automaticPasteAvailable = canPostEvents
        diagnosticEvents.observe(.sendKeyEvents(canPostEvents))
        observeRecoveryStatus()
        diagnosticEvents.observe(.memory(memoryPressure))
    }

    private var panelNavigationShortcuts: [PanelShortcutAction: ClipboardShortcut] {
        Dictionary(uniqueKeysWithValues: PanelShortcutAction.allCases.compactMap { action in
            guard let shortcut = preferences.panelShortcut(for: action), !shortcut.isStandardMenuShortcut else { return nil }
            return (action, shortcut)
        })
    }

    private func updateNavigationShortcuts() {
        let shortcuts = panelNavigationShortcuts
        browser?.panelShortcuts = shortcuts
        for item in navigationItems { item.update(shortcuts: shortcuts) }
    }

    private func updateShortcuts() {
        guard registersGlobalShortcuts, !isRecordingShortcut else { return }
        let panelShortcut = preferences.panelShortcut
        let otherShortcuts = [preferences.pointerShortcut, preferences.quickPasteShortcut, preferences.pauseShortcut,
                              preferences.clearClipboardShortcut, preferences.clearHistoryShortcut]
        let shortcuts: [ClipboardShortcut?] = [panelShortcut] + otherShortcuts
        let candidates = [ClipboardShortcut.panelDefault] + ClipboardShortcut.panelFallbacks
        let reservedFallbacks = Set(panelNavigationShortcuts.values).intersection(candidates)
            .union(candidates.filter(\.isStandardMenuShortcut))
        let assigned = shortcuts.compactMap { $0 }
        let conflicts = Set(assigned.filter(preferences.conflictsWithCandidatePaste))
        let menuConflicts = Set(assigned.filter(\.isStandardMenuShortcut))
        guard shortcuts != registeredShortcuts || reservedFallbacks != reservedPanelFallbacks
                || conflicts.union(menuConflicts) != Set(bindings?.suspended ?? []) else {
            // Reassigning only a panel shortcut can clear a warning without
            // changing any global registrations.
            if settings?.window?.isVisible == true {
                settings?.setShortcutIssue(shortcutIssue, effectivePanelShortcut: effectivePanelShortcut)
            }
            return
        }
        registeredShortcuts = shortcuts
        reservedPanelFallbacks = reservedFallbacks
        let hotKeys = self.hotKeys ?? HotKey()
        self.hotKeys = hotKeys
        hotKeys.removeAll()
        let panelAction: () -> Void = { [weak self] in self?.toggleHistory() }
        let actions: [() -> Void] = [
            { [weak self] in self?.showHistory(anchor: .pointer(NSEvent.mouseLocation)) },
            { [weak self] in self?.quickPaste() },
            { [weak self] in self?.toggleCapture() },
            { [weak self] in self?.clearCurrentClipboard() },
            { [weak self] in self?.confirmClearHistory() },
        ]
        let other = zip(otherShortcuts, actions).compactMap { shortcut, action in
            shortcut.map { (shortcut: $0, handler: action) }
        }
        var next = GlobalShortcutBindings(history: (panelShortcut, panelAction), other: other, reserved: reservedFallbacks,
                                          candidateConflicts: conflicts, menuConflicts: menuConflicts)
        next.registerMissing(using: hotKeys)
        bindings = next
        updateShortcutPresentation()
        if next.needsRecovery {
            monitorShortcutRecovery()
        } else {
            stopMonitoringShortcutRecovery()
        }
    }

    private var shortcutIssue: String? {
        var lines = [String]()
        let suspended = bindings?.suspended ?? []
        let panel = PanelShortcutAction.allCases.compactMap { preferences.panelShortcut(for: $0) }
        var seen = Set<ClipboardShortcut>()
        let menu = (suspended + panel).filter { $0.isStandardMenuShortcut && seen.insert($0).inserted }
        if !menu.isEmpty {
            lines.append(uiText("Paused %@ to keep standard macOS shortcuts available. Choose different shortcuts to resume.",
                                menu.map(\.displayLabel).joined(separator: ", ")))
        }
        let digits = suspended.filter { !seen.contains($0) }
        if !digits.isEmpty {
            lines.append(uiText("Paused for candidate selection: %@. Change the shortcut or the candidate modifiers to resume.",
                                digits.map(\.displayLabel).joined(separator: ", ")))
        }
        if bindings?.activeHistory == nil, suspended.contains(preferences.panelShortcut) {
            lines.append(uiText("History shortcut unavailable"))
        }
        if let bindings, !bindings.unavailable.isEmpty {
            lines.append(uiText("Shortcut unavailable · %@", bindings.unavailable.map(\.displayLabel).joined(separator: ", ")))
        }
        return lines.isEmpty ? nil : lines.joined(separator: "\n")
    }

    private func updateShortcutPresentation() {
        let state: DiagnosticReport.Shortcut = effectivePanelShortcut.map {
            $0 == preferences.panelShortcut ? .registered : .fallback
        } ?? .unavailable
        diagnosticEvents.observe(.shortcut(state))
        updateNavigationShortcuts()
        updateWelcome()
        browser?.shortcutLabel = effectivePanelShortcut?.displayLabel
        settings?.setShortcutIssue(shortcutIssue, effectivePanelShortcut: effectivePanelShortcut)
        updateStatusTooltip()
    }

    private func monitorShortcutRecovery() {
        guard shortcutRecoveryObservation == nil else { return }
        // Workspace termination notifications omit menu bar and background apps.
        shortcutRecoveryObservation = NSWorkspace.shared.observe(\.runningApplications) { [weak self] _, change in
            guard change.kind != .insertion else { return }
            DispatchQueue.main.async { [weak self] in self?.recoverShortcuts() }
        }
    }

    private func stopMonitoringShortcutRecovery() {
        shortcutRecoveryObservation?.invalidate()
        shortcutRecoveryObservation = nil
    }

    private func recoverShortcuts() {
        guard !isRecordingShortcut, bindings?.needsRecovery == true, let hotKeys else { return }
        if bindings?.registerMissing(using: hotKeys) == true { updateShortcutPresentation() }
        if bindings?.needsRecovery == false { stopMonitoringShortcutRecovery() }
    }

    private func updateStatusTooltip() {
        var lines = ["Open Clipboard"]
        if let effectivePanelShortcut {
            let configured = preferences.panelShortcut
            if effectivePanelShortcut == configured {
                lines.append(uiText("Open History (%@)", effectivePanelShortcut.displayLabel))
            } else {
                lines.append(uiText("Using %@ to open history because %@ is in use.",
                                    effectivePanelShortcut.displayLabel, configured.displayLabel))
            }
        }
        if let shortcutIssue { lines.append(shortcutIssue) }
        statusItem?.button?.toolTip = lines.joined(separator: "\n")
    }

    private func updateStatus() {
        guard preferences.showMenuBarIcon else {
            if let statusItem { NSStatusBar.system.removeStatusItem(statusItem) }
            statusItem = nil
            return
        }
        if statusItem == nil {
            let item = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
            item.button?.target = self
            item.button?.action = #selector(statusClicked)
            item.button?.sendAction(on: [.leftMouseDown, .rightMouseDown])
            statusItem = item
            statusItemCreatedAt = ProcessInfo.processInfo.systemUptime
        }
        let status = preferences.monitorEnabled ? uiText("Capture active") : uiText("Capture paused")
        let icon = NSImage(systemSymbolName: preferences.monitorEnabled ? "list.clipboard" : "pause.circle",
                           accessibilityDescription: status)
            ?? NSImage(systemSymbolName: "doc.on.clipboard", accessibilityDescription: status)
        icon?.isTemplate = true
        statusItem?.button?.image = icon
        statusItem?.button?.setAccessibilityLabel("Open Clipboard")
        statusItem?.button?.highlight(browser?.mode == .panel && browser?.isPresented == true)
        updateStatusTooltip()
    }

    private var menuBarAnchor: HistoryPanelAnchor {
        if preferences.historyPanelPosition == .lastLocation, let last = preferences.lastHistoryPanelLocation,
           NSScreen.screens.contains(where: { HistoryPanelPlacement.displayKey($0) == last.displayKey }) {
            return .last(last)
        }
        return statusItem?.isVisible == true ? statusButtonAnchor : .centered
    }

    enum StatusAction { case toggle, menu }

    static func statusAction(event: NSEvent.EventType?, flags: NSEvent.ModifierFlags) -> StatusAction? {
        if event == .leftMouseDown || event == .rightMouseDown {
            guard !flags.contains(.command) else { return nil } // macOS reorders status items with ⌘-drag.
            if event == .rightMouseDown { return .menu }
        }
        return .toggle // Includes keyboard and VoiceOver activation.
    }

    @objc private func statusClicked() {
        let event = NSApp.currentEvent
        guard let action = Self.statusAction(event: event?.type, flags: event?.modifierFlags ?? []) else { return }
        recoverShortcuts()
        if action == .menu, let button = statusItem?.button {
            makeActionsMenu().popUp(positioning: nil, at: NSPoint(x: 0, y: button.bounds.maxY + 3), in: button)
        } else if welcome != nil {
            showHistory(anchor: menuBarAnchor)
        } else if browser?.hideStandaloneIfVisible() == true {
            preview?.close()
        } else if let browser, browser.mode == .panel, browser.window?.isVisible == true {
            // The status button may have taken focus before the panel's deferred dismissal.
            if browser.window?.attachedSheet == nil { browser.dismiss() }
        } else {
            showHistory(anchor: menuBarAnchor)
        }
        statusItem?.button?.highlight(browser?.mode == .panel && browser?.isPresented == true)
    }

    func makeActionsMenu(historyTools: NSMenu? = nil) -> NSMenu {
        let menu = NSMenu()
        menu.addItem(makeItem(preferences.monitorEnabled ? uiText("Pause Capture") : uiText("Resume Capture"), #selector(toggleCapture)))
        menu.addItem(makePollingIntervalMenuItem())
        menu.addItem(.separator())
        menu.addItem(makeItem(uiText("Database View"), #selector(openDatabase)))
        menu.addItem(makeItem(uiText("Pasteboard Viewer"), #selector(inspectPasteboard)))
        menu.addItem(makeItem(uiText("Save Current Clipboard"), #selector(saveCurrentClipboard)))
        let tools = historyTools ?? NSMenu()
        if historyTools == nil {
            let title = effectivePanelShortcut.map { uiText("Open History (%@)", $0.displayLabel) }
                ?? uiText("Open History")
            tools.title = title
            tools.addItem(makeItem(title, #selector(openHistoryFromMenuBar)))
            if browser?.isPresented == true, browser?.mode == .standalone {
                tools.addItem(makeItem(uiText("Show Floating History"), #selector(restoreHistoryPanel)))
            } else {
                tools.addItem(makeItem(uiText("Open History in Separate Window"), #selector(openHistoryWindow)))
            }
            if effectivePanelShortcut == nil, registersGlobalShortcuts {
                tools.addItem(NSMenuItem(title: uiText("History shortcut unavailable"), action: nil, keyEquivalent: ""))
            }
        }
        if preferences.pasteImmediately, !MacClipboard.canPostEvents {
            tools.addItem(.separator())
            tools.addItem(makeItem(uiText("Enable Auto-Paste…"), #selector(openAccessibilitySettings)))
        }
        menu.addItem(withTitle: tools.title, action: nil, keyEquivalent: "").submenu = tools
        menu.addItem(.separator())
        menu.addItem(makeItem(uiText("Settings…"), #selector(openSettings)))
        if let notice = recoveryNotice {
            menu.addItem(makeItem(notice.menuTitle, #selector(reviewRecoveryNotice)))
        }
        addLoginItems(to: menu)
        menu.addItem(.separator())
        menu.addItem(makeItem(uiText("About Open Clipboard"), #selector(openAbout)))
        menu.addItem(makeItem(uiText("Welcome to Open Clipboard"), #selector(openWelcome)))
        menu.addItem(makeItem(uiText("Release Notes…"), #selector(openReleaseNotes)))
        menu.addItem(.separator())
        menu.addItem(makeItem(uiText("Quit Open Clipboard"), #selector(quit)))
        return menu
    }

    private func installApplicationMenu() {
        let main = NSMenu()
        let app = NSMenuItem()
        app.submenu = NSMenu()
        app.submenu?.addItem(makeItem(uiText("About Open Clipboard"), #selector(openAbout)))
        app.submenu?.addItem(.separator())
        app.submenu?.addItem(makeItem(uiText("Open History"), #selector(openHistory)))
        // The app menu is visible only while the standalone browser is active.
        app.submenu?.addItem(makeItem(uiText("Show Floating History"), #selector(restoreHistoryPanel)))
        app.submenu?.addItem(makeItem(uiText("Clipboard Database…"), #selector(openDatabase)))
        app.submenu?.addItem(makeItem(uiText("Settings…"), #selector(openSettings), key: ","))
        app.submenu?.addItem(makeItem(uiText("Release Notes…"), #selector(openReleaseNotes)))
        app.submenu?.addItem(.separator())
        let services = NSMenu(title: uiText("Services"))
        app.submenu?.addItem(withTitle: services.title, action: nil, keyEquivalent: "").submenu = services
        NSApp.servicesMenu = services
        app.submenu?.addItem(.separator())
        app.submenu?.addItem(withTitle: uiText("Hide Open Clipboard"), action: #selector(NSApplication.hide(_:)),
                             keyEquivalent: "h")
        app.submenu?.addItem(withTitle: uiText("Hide Others"), action: #selector(NSApplication.hideOtherApplications(_:)),
                             keyEquivalent: "h").keyEquivalentModifierMask = [.command, .option]
        app.submenu?.addItem(withTitle: uiText("Show All"), action: #selector(NSApplication.unhideAllApplications(_:)),
                             keyEquivalent: "")
        app.submenu?.addItem(.separator())
        app.submenu?.addItem(makeItem(uiText("Quit Open Clipboard"), #selector(quit), key: "q"))
        main.addItem(app)
        for menu in [EditingMenus.file(), EditingMenus.edit()] {
            main.addItem(withTitle: menu.title, action: nil, keyEquivalent: "").submenu = menu
        }
        navigationItems = HistoryNavigationItem.install(in: main)
        let windowMenu = NSMenu(title: uiText("Window"))
        windowMenu.addItem(NSMenuItem(title: uiText("Minimize"),
                                       action: #selector(NSWindow.performMiniaturize(_:)), keyEquivalent: "m"))
        let windowItem = NSMenuItem(title: windowMenu.title, action: nil, keyEquivalent: "")
        windowItem.submenu = windowMenu
        main.addItem(windowItem)
        let help = NSMenu(title: uiText("Help"))
        help.addItem(makeItem(uiText("Welcome to Open Clipboard"), #selector(openWelcome)))
        help.addItem(makeItem(uiText("Open Clipboard Help"), #selector(openHelp), key: "?"))
        main.addItem(withTitle: help.title, action: nil, keyEquivalent: "").submenu = help
        NSApp.mainMenu = main
        NSApp.windowsMenu = windowMenu
        NSApp.helpMenu = help
    }

    private func makeItem(_ title: String, _ action: Selector, key: String = "") -> NSMenuItem {
        let item = NSMenuItem(title: title, action: action, keyEquivalent: key)
        item.target = self
        return item
    }

    private func makePollingIntervalMenuItem() -> NSMenuItem {
        let title = settingsText("Clipboard Monitoring Interval")
        let parent = NSMenuItem(title: title, action: nil, keyEquivalent: "")
        let submenu = NSMenu(title: title)
        for choice in ClipboardPollingInterval.allCases {
            if choice == .adaptive { submenu.addItem(.separator()) }
            let item = makeItem(choice.title, #selector(setClipboardPollingInterval(_:)))
            item.representedObject = choice.rawValue
            item.state = choice == preferences.clipboardPollingInterval ? .on : .off
            submenu.addItem(item)
        }
        parent.submenu = submenu
        return parent
    }

    private func addLoginItems(to menu: NSMenu) {
        guard !testing else { return }
        let login = LoginItemControlState.current(recoveryState: recovery?.state)
        let item = NSMenuItem(title: settingsText("Open at login"),
                              action: login.isEnabled ? #selector(toggleLoginItem) : nil, keyEquivalent: "")
        item.target = self
        item.state = login.isOn ? .on : .off
        menu.addItem(item)
        if login.requiresApproval {
            menu.addItem(makeItem(settingsText("Login Items Settings…"), #selector(openLoginItemsSettings)))
        }
    }

    @objc private func toggleLoginItem() {
        guard !testing else { return }
        let recoveryState = recovery?.state
        let current = LoginItemControlState.current(recoveryState: recoveryState)
        guard current.isEnabled else { return }
        do {
            try LoginItemControlState.setEnabled(!current.isOn, recoveryState: recoveryState)
            settings?.refreshLoginControl()
        } catch {
            errorAlert(uiText("Could not update the login setting"), error)
        }
    }

    @objc private func openLoginItemsSettings() {
        SMAppService.openSystemSettingsLoginItems()
    }

    @objc private func setClipboardPollingInterval(_ sender: NSMenuItem) {
        guard let key = sender.representedObject as? String, let choice = ClipboardPollingInterval(rawValue: key)
        else { return }
        preferences.clipboardPollingInterval = choice
    }

    @objc private func openHistory() { showHistory() }
    @objc private func openHistoryFromMenuBar() { showHistory(anchor: menuBarAnchor) }
    @objc private func openHistoryWindow() { changeHistoryPresentation(to: .standalone) }
    @objc private func restoreHistoryPanel() { changeHistoryPresentation(to: .panel) }
    @objc private func quit() { NSApp.terminate(nil) }

    private func toggleHistory(anchor: HistoryPanelAnchor? = nil) {
        if welcome == nil, let browser, browser.mode == .panel, browser.isPresented {
            browser.togglePresentedPanelFromShortcut {
                preparePinnedShortcut(browser)
            }
        } else {
            showHistory(anchor: anchor)
        }
    }

    private func preparePinnedShortcut(_ history: HistoryWindow) {
        guard let board else { return }
        quickPasteTask?.cancel()
        cancelPasteDelivery()
        let count = captureCount
        let target = board.currentTarget()
        let copy = board.refreshForHistoryOpening()
        if history.isWaitingForOpeningCapture {
            rebindOpeningCapture(history, version: copy.version, target: target)
            return
        }
        guard copy.capturePending || latestQueuedCaptureVersion == copy.version else { return }
        history.waitForPinnedCapture()
        openingCaptureDestination = (copy.version, target)
        finishOpeningHistory(history, board: board, version: copy.version, countAtOpen: count,
                             resetsHistory: false, checksRestoredSelection: false)
    }

    // The menu-level picker would otherwise cover a normal window owned by
    // this process. Sheets and explicitly pinned panels manage their own focus.
    private func dismissTransientPicker() {
        guard let browser, browser.mode == .panel, !browser.isPinnedPanel,
              browser.window?.attachedSheet == nil else { return }
        browser.dismiss()
    }

    @objc private func openSettings() {
        recoveryNoticeDeadline = nil
        dismissTransientPicker()
        recoverShortcuts()
        settingsController().present()
    }

    private var recoveryNotice: RecoveryNotice? {
        guard let recovery, !recovery.isTransitioning,
              interruptedSession || recovery.pause != nil else { return nil }
        return .current(state: recovery.state, pause: recovery.pause, interrupted: interruptedSession,
                        suppressed: preferences.suppressRecoverySuggestion)
    }

    @objc private func reviewRecoveryNotice() {
        guard !presentingRecoveryNotice, NSApp.modalWindow == nil, recoveryNotice != nil else { return }
        dismissTransientPicker()
        guard NSApp.isActive else {
            recoveryNoticeDeadline = ContinuousClock.now.advanced(by: .seconds(3))
            // An accessory app can start with no key window. Explicitly
            // request activation only for a foreground open or menu click.
            NSApp.activate(ignoringOtherApps: true)
            return
        }
        recoveryNoticeDeadline = nil
        presentRecoveryNotice()
    }

    private func presentRecoveryNotice() {
        guard NSApp.isActive, !presentingRecoveryNotice, NSApp.modalWindow == nil,
              NSApp.keyWindow?.attachedSheet == nil, let recovery, let notice = recoveryNotice else { return }
        presentingRecoveryNotice = true
        defer { presentingRecoveryNotice = false }
        let alert = notice.alert()
        let response = alert.runModal()
        guard recoveryNotice == notice else { return }
        interruptedSession = false
        switch notice.action(for: response, suppress: alert.suppressionButton?.state == .on) {
        case .dismiss: break
        case .suppress:
            preferences.suppressRecoverySuggestion = true
            recovery.stopSuggestions()
        case .enable:
            do {
                try recovery.setEnabled(true)
                if recovery.state == .requiresApproval || recovery.warning != nil { showRecoverySettings() }
            } catch {
                showRecoverySettings()
                settings?.reportRecoveryError(error)
            }
        case .settings:
            showRecoverySettings()
        }
    }

    private func showRecoverySettings() {
        let controller = settingsController()
        controller.restoreSelection(.general, rules: lastSettingsPage.1)
        controller.present()
    }

    @objc private func openAbout() {
        dismissTransientPicker()
        let controller = about ?? AboutWindowController()
        controller.onDiagnosticReport = { [weak self] in self?.makeDiagnosticReport() }
        controller.onClose = { [weak self] in self?.about = nil }
        about = controller
        controller.present()
        refreshUsageIfVisible()
    }

    @objc private func openWelcome() {
        recoveryNoticeDeadline = nil
        dismissTransientPicker()
        recoverShortcuts()
        let controller = welcome ?? WelcomeWindowController()
        controller.onStart = { [weak self] in self?.showHistory() }
        controller.onClose = { [weak self] in self?.welcome = nil }
        welcome = controller
        updateWelcome()
        controller.present()
    }

    private func updateWelcome() {
        guard let welcome else { return }
        let automatic = preferences.pasteImmediately && browser?.mode != .standalone && MacClipboard.canPostEvents
        welcome.update(historyKey: effectivePanelShortcut?.displayLabel, menuBarVisible: preferences.showMenuBarIcon,
                       candidateKey: preferences.candidatePasteModifier.symbol, automaticPaste: automatic)
    }

    private var showsUsage: Bool { about?.window?.isVisible == true || settings?.showsStatistics == true }

    private func refreshUsageIfVisible() {
        guard showsUsage else { return }
        guard let store else {
            settings?.updateStatistics(nil)
            about?.updateStatistics(nil)
            return
        }
        work.async { [weak self, logger] in
            let statistics: HistoryUsageStatistics?
            do { statistics = try store.usageStatistics() }
            catch {
                logger.error("Unable to read clipboard usage statistics")
                statistics = nil
            }
            DispatchQueue.main.async { [weak self] in
                guard let self, self.store === store else { return }
                if let about = self.about, about.window?.isVisible == true { about.updateStatistics(statistics) }
                self.settings?.updateStatistics(statistics)
            }
        }
    }

    private func recordHistoryReuse(_ action: HistoryReuseAction, in store: HistoryStore) {
        let refreshesStatistics = showsUsage
        work.async { [weak self, logger] in
            do { try store.recordReuse(action) }
            catch {
                logger.error("Unable to save clipboard usage statistics")
                return
            }
            if refreshesStatistics {
                DispatchQueue.main.async { [weak self] in self?.refreshUsageIfVisible() }
            }
        }
    }

    @objc private func openAccessibilitySettings() {
        dismissTransientPicker()
        if !testing { PreferencesWindowController.openAccessibilityPrivacySettings() }
        guard !MacClipboard.canPostEvents else { return }
        preferences.hasOfferedPasteAccess = true
        let guide = pasteAccessGuide ?? PasteAccessGuide()
        pasteAccessGuide = guide
        guide.onGrant = { [weak self] in
            self?.browser?.automaticPasteAvailable = true
            self?.settings?.refreshPasteAccess()
        }
        guide.onClose = { [weak self] in self?.pasteAccessGuide = nil }
        guide.present(followSystemSettings: !testing)
    }

    private func offerPasteAccessIfNeeded(returningTo target: NSRunningApplication?) -> Bool {
        guard !preferences.hasOfferedPasteAccess, !offeringPasteAccess, pasteAccessGuide == nil,
              NSApp.modalWindow == nil, let target, !target.isTerminated,
              NSWorkspace.shared.frontmostApplication?.processIdentifier == target.processIdentifier else { return false }
        let alert = PasteAccessGuide.permissionAlert()
        if testing {
            #if DEBUG
            guard let onTestPasteAccessAlert else { return false }
            onTestPasteAccessAlert(alert)
            #else
            return false
            #endif
        } else if MacClipboard.canPostEvents {
            return false
        }
        preferences.hasOfferedPasteAccess = true
        offeringPasteAccess = true
        defer { offeringPasteAccess = false }
        NSApp.activate()
        if alert.runModal() == .alertFirstButtonReturn {
            openAccessibilitySettings()
        } else if !target.isTerminated, NSApp.isActive {
            NSApp.yieldActivation(to: target)
            target.activate()
        }
        return true
    }

    private func observeRecoveryStatus() {
        diagnosticEvents.observe(.recovery(recovery?.state ?? .unavailable, paused: recovery?.canRetryRecovery == true))
    }

    private func makeDiagnosticReport() -> DiagnosticReport? {
        guard let board else { return nil }
        observeDiagnosticStatus()
        return DiagnosticReport(board: board, preferences: preferences, activeShortcut: effectivePanelShortcut,
                                recovery: recovery?.state ?? .unavailable,
                                recoveryPaused: recovery?.canRetryRecovery == true, events: diagnosticEvents)
    }

    private func presentContentRules(suggesting rule: ClipboardExclusionRule? = nil) {
        let controller = contentRulesWindow ?? ContentExclusionRulesWindowController(preferences: preferences)
        contentRulesWindow = controller
        controller.onTestClipboard = { [weak self] in self?.board?.testContentExclusions() ?? .init(.unavailable) }
        controller.onClose = { [weak self] in self?.contentRulesWindow = nil }
        controller.present(suggesting: rule)
    }

    private func refreshVisibleContentRules() {
        if contentRulesWindow?.window?.isVisible == true { contentRulesWindow?.refreshRules() }
        settings?.refreshVisibleContentRules()
    }

    private func refreshVisibleContentRuleStatistics(for ids: Set<UUID>) {
        if contentRulesWindow?.window?.isVisible == true { contentRulesWindow?.refreshStatistics(for: ids) }
        settings?.refreshVisibleContentRuleStatistics(for: ids)
    }

    private func settingsController() -> PreferencesWindowController {
        if let settings { return settings }
        let settings = PreferencesWindowController(preferences: preferences, recovery: recovery)
        self.settings = settings
        settings.historyDatabaseURL = store?.url
        settings.onResetDatabase = { [weak self] in self?.confirmDatabaseReset() }
        settings.setShortcutIssue(shortcutIssue, effectivePanelShortcut: effectivePanelShortcut)
        settings.onReleaseNotes = { [weak self] in self?.openReleaseNotes() }
        settings.onQuit = { [weak self] in self?.quit() }
        settings.onPasteAccess = { [weak self] in self?.openAccessibilitySettings() }
        settings.onDiagnosticReport = { [weak self] in self?.makeDiagnosticReport() }
        settings.onTestClipboard = { [weak self] in self?.board?.testContentExclusions() ?? .init(.unavailable) }
        settings.onShowStatistics = { [weak self] in self?.refreshUsageIfVisible() }
        settings.onClose = { [weak self] page, rules in
            self?.lastSettingsPage = (page, rules)
            self?.settings = nil
        }
        settings.restoreSelection(lastSettingsPage.0, rules: lastSettingsPage.1)
        if resettingDatabase { settings.setDatabaseResetInProgress(true) }
        return settings
    }

    @objc private func openReleaseNotes() {
        let parent = [NSApp.keyWindow, browser?.window, settings?.window, database?.window, about?.window]
            .compactMap { $0 }.first { $0.isVisible && $0.attachedSheet == nil }
        ReleaseNotes.present(relativeTo: parent)
    }

    @objc private func openHelp() {
        let alert = NSAlert()
        alert.messageText = uiText("Open Clipboard Help")
        let open = effectivePanelShortcut.map { uiText("Press %@ to show clipboard history.", $0.displayLabel) }
            ?? uiText("Choose a history shortcut in Settings.")
        let confirm = browser?.mode == .standalone || !preferences.pasteImmediately || !MacClipboard.canPostEvents
            ? uiText("Press Return to copy the selection, then press ⌘V in your app.")
            : uiText("Press Return to paste into your previous app.")
        alert.informativeText = [
            open, uiText("Type to search. Use ↑ and ↓ to select a clip and Space to preview it."), confirm,
            uiText("Use %@1 through %@0 to choose a visible clip.", preferences.candidatePasteModifier.symbol,
                   preferences.candidatePasteModifier.symbol),
            uiText("In the text editor, use ⌘F to find, ⌥⌘F to replace and ⌘S to save.")
        ].joined(separator: "\n\n")
        alert.addButton(withTitle: uiText("Done"))
        if let parent = NSApp.keyWindow, parent.attachedSheet == nil {
            alert.beginSheetModal(for: parent)
        } else {
            alert.runModal()
        }
    }

    @objc private func toggleCapture() {
        setCaptureEnabled(!preferences.monitorEnabled)
        showStatus(preferences.monitorEnabled ? uiText("Clipboard capture resumed") : uiText("Clipboard capture paused"),
                   symbol: preferences.monitorEnabled ? "record.circle" : "pause.circle")
    }

    private func showStatus(_ title: String, symbol: String) {
        let hud = captureHUD ?? CaptureStatusHUD()
        captureHUD = hud
        hud.show(title: title, symbolName: symbol) { [weak self, weak hud] in
            if self?.captureHUD === hud { self?.captureHUD = nil }
        }
    }

    static func copyConfirmation(for action: ClipAction, count: Int, on board: MacClipboard,
                                 reportSingle: Bool = false) -> String? {
        guard count > 0, let owner = board.writtenChangeCount else { return nil }
        let message: String
        switch action {
        case .copyLink: message = uiText("Clip link copied")
        case .copyTextList: message = uiText("Copied to Clipboard")
        default:
            guard count > 1 || reportSingle else { return nil }
            message = count > 1 ? uiText("Copied %lld items", Int64(count)) : uiText("Copied to Clipboard")
        }
        return board.changeCount == owner ? message : nil
    }

    private func showCopyConfirmation(for action: ClipAction, count: Int, reportSingle: Bool = false) {
        guard let board, let message = Self.copyConfirmation(for: action, count: count, on: board,
                                                             reportSingle: reportSingle) else { return }
        showStatus(message, symbol: "doc.on.clipboard")
    }

    private func clearCurrentClipboard() {
        guard let board else { return }
        quickPasteTask?.cancel()
        cancelPasteDelivery()
        board.clearCurrentClipboard()
        showStatus(uiText("System clipboard cleared"), symbol: "checkmark.circle")
    }

    private func confirmClearHistory() {
        guard store != nil, NSApp.modalWindow == nil else { return }
        confirm(uiText("Clear unpinned history?"),
                detail: uiText("Visible unpinned clips in collections will be hidden from History. Visible unpinned clips without a collection will be deleted."),
                confirmTitle: uiText("Clear"), defaultToCancel: true) { [weak self] in
            guard let self, let store else { return }
            do {
                try store.clearHistory()
                closeUnavailablePinnedPreviews(in: store)
                setPendingRemovalStatus(0)
                refreshBrowser()
                showStatus(uiText("Saved history cleared"), symbol: "checkmark.circle")
            } catch {
                errorAlert(uiText("Could not update clipboard history"), error)
            }
        }
    }

    private func confirmDatabaseReset() {
        guard !resettingDatabase, let parent = settings?.window, parent.isVisible,
              parent.attachedSheet == nil, NSApp.modalWindow == nil else { return }
        confirm(uiText("Reset the local database?"),
                detail: uiText("This permanently deletes all clips, including pinned and hidden clips, custom lists and usage statistics. Default lists will be recreated. Settings, exclusions and the system clipboard will stay unchanged. This cannot be undone."),
                confirmTitle: uiText("Reset Database"), defaultToCancel: true, parent: parent) { [weak self] in
            self?.resetDatabase()
        }
    }

    private func resetDatabase() {
        guard !resettingDatabase, let store else { return }
        resettingDatabase = true
        discardRecentPanel()
        settings?.setDatabaseResetInProgress(true)
        quickPasteTask?.cancel()
        cancelOpeningCapture()
        cancelEditorRead()
        imageEditSession?.cancel()
        imageEditSession = nil
        cancelPasteDelivery()
        cancelTitleRequests()
        board?.discardPendingCapture()
        browser?.dismiss()
        database?.close()
        preview?.close()
        let names = Dictionary(uniqueKeysWithValues: DefaultSmartList.allCases.map { ($0, $0.title) })
        // Previously accepted captures and imports must finish before clearing.
        // New copies queue behind the reset on the same serial writer.
        work.async { [weak self] in
            let result = Result {
                let installed = try store.resetHistory(defaultLists: names)
                return (installed, (try? store.lists()) ?? [])
            }
            DispatchQueue.main.async { [weak self] in
                guard let self else { return }
                self.resettingDatabase = false
                self.settings?.setDatabaseResetInProgress(false)
                switch result {
                case .success(let (installed, lists)):
                    self.offerExampleUndo(nil)
                    self.preferences.applyHistoryReset(installed)
                    self.cachedLists = lists
                    self.cachedPinnedSortMode = .byTime
                    self.cancelTitleRequests()
                    self.previousPanel = nil
                    self.captureCount = 0
                    self.lastRecordedClipboard = nil
                    self.setPendingRemovalStatus(0)
                    self.clearHistoryPreviews()
                    for preview in self.pinnedPreviews.values { preview.close() }
                    self.refreshUsageIfVisible()
                    self.showStatus(uiText("Database reset"), symbol: "checkmark.circle")
                case .failure(let error):
                    self.errorAlert(uiText("Could not reset the database"), error, parent: self.settings?.window)
                }
            }
        }
    }

    func setCaptureEnabled(_ enabled: Bool) {
        preferences.monitorEnabled = enabled
    }

    @objc private func openDatabase() {
        showDatabase(collection: nil)
    }

    private func showDatabase(collection: HistorySection?) {
        guard !resettingDatabase, let store else { return }
        let viewer = database ?? DatabaseWindowController(store: store, frameName: "OpenClipboard Database")
        database = viewer
        if browser?.mode == .panel { browser?.dismiss() }
        refreshPendingRemovalStatus()
        viewer.pinnedListName = preferences.pinnedCollectionName ?? "📌"
        viewer.setUndoCount(deletedCount, includesHiddenClips: undoIncludesHiddenClips)
        viewer.onClose = { [weak self, weak viewer] in
            DispatchQueue.main.async {
                if self?.database === viewer, viewer?.window?.isVisible == false { self?.database = nil }
            }
        }
        viewer.onArchive = { [weak self, weak viewer] importing in
            self?.archive(importing: importing, parent: viewer?.window)
        }
        viewer.onImportPasteNow = { [weak self, weak viewer] in
            self?.importPasteNowHistory(parent: viewer?.window)
        }
        viewer.onExportPasteNow = { [weak self, weak viewer] in
            self?.exportPasteNowHistory(parent: viewer?.window)
        }
        viewer.onImportTextFile = { [weak self, weak viewer] filter in
            guard let self, let store = self.store, let viewer else { return }
            self.importTextFile(into: filter, store: store, parent: viewer.window)
        }
        viewer.onExportCollection = { [weak self, weak viewer] filter in
            guard let viewer else { return }
            self?.exportPasteNowHistory(parent: viewer.window, collection: filter)
        }
        viewer.onPreview = { [weak self] entry in self?.perform(.pinnedPreview, entries: [entry]) }
        viewer.onDelete = { [weak self] ids in
            // A database filter limits the visible rows, never the scope of deletion.
            self?.stageDeleteIDs(ids, hidingCollectionMembers: false)
        }
        viewer.onUndoDelete = { [weak self] in self?.undoDelete() }
        viewer.present(collection: collection)
    }

    private func startMemoryPressureMonitoring() {
        guard memorySource == nil else { return }
        let source = DispatchSource.makeMemoryPressureSource(eventMask: [.normal, .warning, .critical], queue: .main)
        source.setEventHandler { [weak self] in
            MainActor.assumeIsolated {
                guard let self, let source = self.memorySource else { return }
                self.handleMemoryPressure(source.data)
            }
        }
        memorySource = source
        source.resume()
    }

    func handleMemoryPressure(_ events: DispatchSource.MemoryPressureEvent) {
        let level: DispatchSource.MemoryPressureEvent
        if events.contains(.critical) { level = .critical }
        else if events.contains(.warning) { level = .warning }
        else if events.contains(.normal) { level = .normal }
        else { return }
        guard level != memoryPressure else { return }
        if (level == .normal) != (memoryPressure == .normal) {
            recovery?.recordPressure(level != .normal, on: work)
        }
        memoryPressure = level
        diagnosticEvents.observe(.memory(level))
        if level != .normal {
            discardRecentPanel()
            clearHistoryPreviews()
            if let store { work.async { store.releaseCachedPages() } }
            if preferences.showMemoryPressureWarnings {
                let title = level == .critical ? uiText("System memory is critically low") : uiText("System memory is low")
                showStatus(title, symbol: "memorychip")
            }
        }
        if let browser {
            configureExcerptLoading(in: browser)
            browser.reloadVisiblePreviews()
        }
    }

    @objc private func inspectPasteboard() {
        guard let board else { return }
        dismissTransientPicker()
        HistoryDialogs.inspect(board.inspectionPasteboard)
    }

    @objc private func saveCurrentClipboard() {
        guard !resettingDatabase, let board else { return }
        let version = board.changeCount
        guard manualCaptureVersion != version else { return }
        manualCaptureVersion = version
        // If monitoring has submitted this generation, the existing write
        // completion will report its outcome. Do not submit it a second time.
        guard latestQueuedCaptureVersion != version else { return }
        Task { @MainActor [weak self] in
            let result = await board.captureManually(expectedChangeCount: version)
            guard let self, manualCaptureVersion == version, latestQueuedCaptureVersion != version else { return }
            switch result {
            case .submitted: break // The writer reports the actual result.
            case .unchanged: finishManualCapture(version, uiText("No new clipboard content to save"))
            case .unknownSource: finishManualCapture(version, uiText("Unknown source. App exclusions are active."))
            case .paused: finishManualCapture(version, uiText("Clipboard capture paused"), symbol: "pause.circle")
            case .denied: finishManualCapture(version, uiText("Clipboard access blocked"), symbol: "exclamationmark.circle")
            case .cancelled: manualCaptureVersion = nil
            }
        }
    }

    private func finishManualCapture(_ version: Int, _ title: @autoclosure () -> String, symbol: String = "info.circle") {
        guard manualCaptureVersion == version else { return }
        manualCaptureVersion = nil
        guard !resettingDatabase, board?.changeCount == version else { return }
        showStatus(title(), symbol: symbol)
    }

    private func recordEarlyExclusion(_ ruleID: UUID, clipboardVersion: Int) {
        let hits = preferences.contentExclusionHits
        let time = Date.now
        guard let lifetime = hits.lifetimes()[ruleID] else { return }
        // Keep early format/source hits in the same order as payload-based hits on the persistence queue.
        work.async { [weak self] in
            guard hits.record(ruleID: ruleID, clipboardVersion: clipboardVersion, at: time, lifetime: lifetime)
            else { return }
            DispatchQueue.main.async { [weak self] in self?.refreshVisibleContentRuleStatistics(for: [ruleID]) }
        }
    }

    private func capture(_ draft: ClipDraft, fromFinder: Bool, clipboardVersion: Int) {
        let drafts = preferences.splitCopiedFiles ? MacClipboard.splitFileDraft(draft) : [draft]
        let bytes = drafts.reduce(0) { $0 + $1.payload.byteCount }
        let limits = preferences.clipSizeLimits
        let maximumBytes = limits.maximumBytes
        guard let store, limits.canQueue(bytes: bytes, clipCount: drafts.count,
                                         pendingWrites: pendingWrites + pendingDrops, queuedBytes: queuedPayloadBytes) else {
            finishManualCapture(clipboardVersion, uiText("Could not update clipboard history"), symbol: "exclamationmark.circle")
            return
        }
        let rules = captureRules
        let contentExclusions = contentExclusions
        let hits = contentExclusions.hasEnabledRules ? preferences.contentExclusionHits : nil
        let hitLifetimes = hits?.lifetimes() ?? [:]
        let retention = retention
        let shouldLookUpTitle = preferences.fetchLinkTitles && !testing
        pendingWrites += 1
        latestQueuedCaptureVersion = clipboardVersion
        queuedPayloadBytes += bytes
        work.async { [weak self, logger] in
            var savedCount = 0
            var firstRecordedID: Int64?
            var writeFailed = false
            var linkRecord: (id: Int64, draft: ClipDraft)?
            var retentionChangedHistory = false
            var removedByRetention = false
            var recordedHit: UUID?
            defer {
                DispatchQueue.main.async { [savedCount, firstRecordedID, linkRecord, retentionChangedHistory,
                                            removedByRetention, recordedHit, writeFailed] in
                    guard let self else { return }
                    self.pendingWrites -= 1
                    if self.pendingWrites == 0 { self.latestQueuedCaptureVersion = nil }
                    self.queuedPayloadBytes -= bytes
                    self.captureCount &+= UInt64(savedCount)
                    if let recordedHit { self.refreshVisibleContentRuleStatistics(for: [recordedHit]) }
                    if let firstRecordedID { self.lastRecordedClipboard = (clipboardVersion, firstRecordedID) }
                    if self.manualCaptureVersion == clipboardVersion {
                        if firstRecordedID != nil {
                            self.finishManualCapture(clipboardVersion, uiText("Saved to clipboard history"), symbol: "checkmark.circle")
                        } else if removedByRetention {
                            self.finishManualCapture(clipboardVersion, uiText("Clip exceeds available history space"), symbol: "exclamationmark.circle")
                        } else if writeFailed {
                            self.finishManualCapture(clipboardVersion, uiText("Could not update clipboard history"), symbol: "exclamationmark.circle")
                        } else {
                            self.finishManualCapture(clipboardVersion, uiText("No new clipboard content to save"))
                        }
                    }
                    if retentionChangedHistory { self.closeUnavailablePinnedPreviews(in: store) }
                    if savedCount > 0, !self.testing, self.preferences.playCaptureSound {
                        PasteFeedback.playCaptureSound(self.preferences.captureTone)
                    }
                    if savedCount > 0 {
                        self.refreshUsageIfVisible()
                        self.refreshPendingRemovalStatus()
                    }
                    if let linkRecord { self.scheduleLinkTitle(for: linkRecord.draft, id: linkRecord.id) }
                    self.browser?.didCapture(savedCount, hasPendingWrites: self.pendingWrites > 0)
                    if self.pendingWrites == 0, self.database?.window?.isVisible == true { self.database?.refresh() }
                }
            }
            var firstExcludedRule: UUID?
            var splitExclusionRules: Set<UUID> = []
            var allowed = drafts.filter { item in
                if let rule = contentExclusions.firstMatchingRule(item) {
                    if firstExcludedRule == nil { firstExcludedRule = rule.id }
                    if drafts.count > 1 { splitExclusionRules.insert(rule.id) }
                    return false
                }
                return !Self.matchesLegacyExclusion(item, rules: rules)
            }
            if splitExclusionRules.count > 1, let rule = contentExclusions.firstMatchingRule(draft),
               splitExclusionRules.contains(rule.id) {
                firstExcludedRule = rule.id
            }
            if let id = firstExcludedRule, let lifetime = hitLifetimes[id],
               hits?.record(ruleID: id, clipboardVersion: clipboardVersion, at: draft.createdAt, lifetime: lifetime) == true {
                recordedHit = id
            }
            guard !allowed.isEmpty else { return }
            let allowsImageType: (String) -> Bool = { type in
                !contentExclusions.excludesPasteboardTypes(CollectionOfOne(type))
            }
            if fromFinder {
                allowed = FinderImageSnapshot.retainingImages(in: allowed, maximumBytes: maximumBytes, allowsType: allowsImageType)
            }
            allowed = allowed.map { Self.annotatedFileImage($0, allowsType: allowsImageType) }
            do {
                let exclusionTypes = QuickExclusionCandidate.privateTypes(in: draft.nativeTypeOrder ?? [])
                firstRecordedID = try store.recordCaptured(allowed, exclusionTypes: exclusionTypes).first
                if allowed.count == 1, let id = firstRecordedID, shouldLookUpTitle, allowed[0].kind == .link,
                   (try? store.entry(for: id)?.title) == allowed[0].title {
                    linkRecord = (id, allowed[0])
                }
                savedCount = allowed.count
                retentionChangedHistory = try retention.apply(to: store)
                // A large clip may have passed the capture filter but have no
                // room beside pinned and saved clips. Don't signal a usable copy.
                if retentionChangedHistory, allowed.count == 1, let id = firstRecordedID,
                   try store.entry(for: id) == nil {
                    savedCount = 0
                    firstRecordedID = nil
                    linkRecord = nil
                    removedByRetention = true
                }
            } catch {
                writeFailed = true
                logger.error("Unable to save clipboard history")
            }
        }
    }

    private nonisolated static func annotatedFileImage(_ draft: ClipDraft, allowsType: (String) -> Bool) -> ClipDraft {
        guard draft.kind == .file else { return draft }
        let hasImage = FinderImageSnapshot.hasImageThumbnail(for: draft, allowsType: allowsType)
        return ClipDraft(kind: draft.kind, title: draft.title, text: draft.text, sourceApp: draft.sourceApp,
                         sourceBundleID: draft.sourceBundleID, payload: draft.payload, createdAt: draft.createdAt,
                         nativeTypeOrder: draft.nativeTypeOrder, hasImageFileThumbnail: hasImage)
    }

    private nonisolated static func matchesLegacyExclusion(_ draft: ClipDraft, rules: [NSRegularExpression]) -> Bool {
        guard let text = draft.text, !rules.isEmpty else { return false }
        let range = NSRange(text.startIndex..<text.endIndex, in: text)
        return rules.contains { $0.firstMatch(in: text, range: range) != nil }
    }

    private func scheduleLinkTitle(for draft: ClipDraft, id: Int64) {
        guard !testing, preferences.fetchLinkTitles, let store,
              let destination = LinkTitles.lookupURL(for: draft) else { return }
        if let pending = titleRequests[id], pending.destination == destination {
            titleRequests[id]?.capturedAt = draft.createdAt
            return
        }
        guard titleRequests.count < 3, titleRequests[id] == nil else { return }
        let originalTitle = draft.title
        let task = Task { [weak self] in
            let title = await LinkTitleResolver.fetch(destination)
            guard let self, !Task.isCancelled, self.preferences.fetchLinkTitles else { return }
            guard let request = self.titleRequests.removeValue(forKey: id), let title else { return }
            let createdAt = request.capturedAt
            self.work.async { [weak self] in
                guard (try? store.updateLinkTitle(title, id: id, ifTitleIs: originalTitle, capturedAt: createdAt)) == true,
                      let updated = try? store.entry(for: id) else { return }
                DispatchQueue.main.async { [weak self] in
                    guard let self, self.store === store else { return }
                    refreshClipTitle(updated)
                }
            }
        }
        titleRequests[id] = (task, destination, draft.createdAt)
    }

    private func cancelTitleRequests() {
        for request in titleRequests.values { request.task.cancel() }
        titleRequests.removeAll()
    }

    private func refreshBrowser(collectionsChanged: Bool = false) {
        refreshPendingRemovalStatus()
        if preferences.pinnedCollectionName == nil, (try? store?.hasPinnedClips()) == true {
            preferences.pinnedCollectionName = "📌"
        }
        if collectionsChanged || browser != nil || database?.window?.isVisible == true {
            reloadCollectionMetadata()
        }
        if let browser { applyCollectionMetadata(to: browser) }
        if let database, database.window?.isVisible == true {
            let layout = preferences.collectionLayout
            database.pinnedListName = layout.pinnedName ?? "📌"
            database.updateCollection(browser?.sections ?? layout.sections(lists: cachedLists, extras: false, order: []))
            database.refresh()
        }
        browser?.refresh()
    }

    private func perform(_ action: ClipAction, entries: [ClipSummary]) {
        guard let store else { return }
        cancelEditorRead()
        pasteLoader.cancel()
        let first = entries.first
        do {
            switch action {
            case .paste, .pasteUsingTextFormat, .quickPastePlainText, .pastePath, .pasteMarkdown, .pasteTextList,
                 .copy, .copyUsingTextFormat, .copyPath, .copyMarkdown, .copyTextList:
                quickPasteTask?.cancel()
                let copiesSelection = browser?.mode == .standalone
                let target: NSRunningApplication?
                if action.isPaste, let browser, !copiesSelection {
                    // The floating picker can keep focus while macOS changes the frontmost app.
                    target = browser.pasteDestination
                } else {
                    target = nil
                }
                pasteOrCopy(action, entries: entries, into: target, copiesSelection: copiesSelection)
            case .preview:
                if let preview {
                    preview.close()
                } else if let first {
                    presentPreview(for: first, pinned: false)
                }
            case .pinnedPreview:
                guard let first else { break }
                if let existing = pinnedPreviews[first.id] {
                    if (preview?.loadingEntry ?? preview?.entry)?.id == first.id { preview?.close() }
                    existing.present(relativeTo: browser?.window)
                } else if let preview, preview.entryID == first.id, preview.canUseContent {
                    preview.pin()
                    pinnedPreviews[first.id]?.present(relativeTo: browser?.window)
                } else {
                    if (preview?.loadingEntry ?? preview?.entry)?.id == first.id { preview?.close() }
                    presentPreview(for: first, pinned: true)
                }
            case .newText:
                let limit = preferences.clipSizeLimits.maximumBytes
                presentTextEditor(.new(listID: browser?.newTextListID), initial: "",
                                  source: EditableClipText(payload: nil, maximumBytes: limit),
                                  maximumBytes: limit, in: store)
            case .importTextFile(let target):
                importTextFile(into: target, store: store)
            case .edit:
                if let first { prepareTextEditor(for: first, in: store) }
            case .editImage:
                if entries.count == 1, let first { editImage(entry: first, in: store) }
            case .rename:
                if let first {
                    browser?.beginTitleEditing(first) { [weak self] title in
                        self?.saveClipTitle(title, for: first.id, in: store)
                    }
                }
            case .pin:
                let pin = !entries.allSatisfy(\.isPinned)
                let ordered = browser?.orderedForDocumentPaste(entries) ?? entries
                try store.setPinned(pin, entryIDs: ordered.reversed().map(\.id))
                refreshBrowser()
            case .delete:
                if entries.count > 1 {
                    browser?.requestDeletionConfirmation(for: entries) { [weak self] selection in
                        self?.stageDelete(selection)
                    }
                } else if first != nil {
                    stageDelete(entries)
                }
            case .undoDelete:
                undoDelete()
            case .saveFile:
                if let first, entries.count == 1 { prepareSave(first, in: store) }
            case .exportOriginalData:
                if entries.count == 1, let first { exportOriginalData(for: first.id) }
            case .copyLink:
                if let first, let board {
                    let owner = board.changeCount
                    pasteLoader.afterCapture(on: board, version: owner, in: browser) { [weak self] in
                        guard board.writeText(ClipLink.url(for: first.id).absoluteString, expectingChangeCount: owner) else { return }
                        self?.showCopyConfirmation(for: .copyLink, count: 1)
                    }
                }
            case .shareLink:
                if let first { browser?.shareLink(ClipLink.url(for: first.id)) }
            case .share:
                if entries.count == 1, let first, let browser { shareClip(first, in: browser) }
            case .addExclusions:
                if entries.count == 1, let first {
                    loadEditorInput(for: first, in: store) { _ in
                        try QuickExclusionCandidate.candidates(for: first, in: store)
                    } present: { app, suggestions in
                        guard let suggestions else { throw ClipEditError.changedClip }
                        app.presentExclusions(suggestions, for: first)
                    }
                }
            case .suggestExclusion(let suggestion):
                if entries.count == 1, let first {
                    loadEditorInput(for: first, in: store) { _ in
                        try ClipboardExclusionRule.suggestion(suggestion, for: first, in: store)
                    } present: { app, rule in
                        guard let rule else {
                            let message: String
                            switch suggestion {
                            case .fileExtension:
                                message = uiText("This file has no extension to exclude")
                            case .exactMatch where [.text, .richText, .link, .color].contains(first.kind):
                                message = uiText("Exact match needs the full value within %lld bytes. Try a keyword rule.",
                                                 Int64(ClipboardExclusionRule.maximumPatternBytes))
                            default:
                                message = uiText("No suggestions for this clip. You can add a rule in Settings.")
                            }
                            app.showStatus(message, symbol: "info.circle")
                            return
                        }
                        app.dismissTransientPicker()
                        app.presentContentRules(suggesting: rule)
                    }
                }
            case .excludeSourceApp:
                if let first, let bundleID = first.sourceBundleID, !bundleID.isEmpty {
                    preferences.blockedBundleIDs.insert(bundleID)
                    settings?.refreshVisibleContentRules()
                    showStatus(uiText("Copies from %@ will be ignored", first.sourceApp ?? bundleID), symbol: "checkmark.circle")
                }
            case .open:
                if entries.count == 1, let first { openDestination(for: first, in: store) }
            case .revealInFinder:
                if let first { revealInFinder(first, in: store) }
            case .clearMemberships:
                let ids = entries.map(\.id)
                changeMemberships(in: store, clearsPins: true) { try store.clearMemberships(for: ids) }
            case .addToList(let list):
                // Resolve the displayed order now, before the picker can
                // switch pages or close. Manual collections prepend members.
                let ids = (browser?.orderedForDocumentPaste(entries) ?? entries).reversed().map(\.id)
                changeMemberships(in: store) { try store.setMembership(true, entryIDs: ids, listID: list) }
            case .removeFromList(let list):
                let ids = entries.map(\.id)
                changeMemberships(in: store) { try store.setMembership(false, entryIDs: ids, listID: list) }
            case .showInHistory:
                try store.setHiddenFromHistory(false, entryIDs: entries.map(\.id))
                refreshBrowser()
            case .newList, .newSmartList:
                editList(smart: action.isSmartList)
            case .editList(let section):
                if section.filter == .pinned {
                    editList(section, smart: false)
                } else if case .list(let id) = section.filter, let list = try store.lists().first(where: { $0.id == id }) {
                    editList(section, smart: list.rule != nil, rule: list.rule)
                }
            case .createExamples:
                changeExamples(removing: false, in: store)
            case .undoExamples:
                changeExamples(removing: true, in: store)
            case .restoreCollections:
                try preferences.installCollections(in: store, restoringMissing: true)
                refreshBrowser(collectionsChanged: true)
            case .collectionDatabase(let section):
                showDatabase(collection: section)
            case .sortListByTime(let filter):
                switch filter {
                case .pinned: try store.setPinnedSortMode(.byTime)
                case .list(let id): try store.setListSortMode(.byTime, listID: id)
                default: return
                }
                refreshBrowser(collectionsChanged: true)
            case .deleteList(let section):
                confirmDeleteCollection(section)
            case .preferences: openSettings()
            case .clipboardPermissions: PreferencesWindowController.openClipboardPrivacySettings()
            case .clear: confirmClearHistory()
            case .clearClipboard:
                confirm(uiText("Clear the current clipboard?"),
                        detail: uiText("Clipboard history will remain available."),
                        confirmTitle: uiText("Clear")) { [weak self] in
                    self?.clearCurrentClipboard()
                }
            case .export: archive(importing: false)
            case .exportPasteNow: exportPasteNowHistory()
            case .importArchive: archive(importing: true)
            case .importPasteNow: importPasteNowHistory()
            }
        } catch {
            errorAlert(uiText("Open Clipboard could not complete the action"), error)
        }
    }

    private func changeMemberships(in store: HistoryStore, clearsPins: Bool = false,
                                   _ change: @escaping @Sendable () throws -> Void) {
        guard !resettingDatabase else { return }
        enqueueHistoryChange(in: store) { [weak self] in
            do {
                try change()
                if clearsPins {
                    DispatchQueue.main.async { [weak self] in
                        guard let self, self.store === store, !resettingDatabase else { return }
                        browser?.invalidateMembershipMenus()
                    }
                }
            } catch {
                DispatchQueue.main.async { [weak self] in
                    guard let self, self.store === store, !resettingDatabase else { return }
                    errorAlert(uiText("Open Clipboard could not complete the action"), error)
                }
            }
        }
    }

    private enum ExampleChange {
        case added(HistoryExampleBatch?)
        case removed(Int, Set<Int64>)
    }

    private func changeExamples(removing: Bool, in store: HistoryStore) {
        guard !resettingDatabase, !exampleState.busy, removing == (exampleBatch != nil) else { return }
        let previous = exampleBatch
        let limits = retention
        exampleExpiry?.invalidate()
        exampleState.busy = true
        work.async { [weak self] in
            let result = Result<ExampleChange, Error> {
                if let previous {
                    let count = try store.undoExamples(previous)
                    let missing = previous.ids.filter { (try? store.entry(for: $0)) == nil }
                    return .removed(count, Set(missing))
                }
                return .added(try store.addExamples(ExampleClips.drafts(), maximumCount: limits.count,
                                                   maximumBytes: limits.bytes))
            }
            DispatchQueue.main.async { [weak self] in
                guard let self, self.store === store else { return }
                if resettingDatabase { offerExampleUndo(nil); return }
                switch result {
                case .failure(let error):
                    offerExampleUndo(previous)
                    errorAlert(uiText("Could not update example clips"), error)
                    return
                case .success(.added(let batch)):
                    guard let batch, !batch.ids.isEmpty else {
                        offerExampleUndo(nil)
                        showStatus(batch == nil ? uiText("Not enough space in history for examples")
                                              : uiText("Example clips already exist"), symbol: "info.circle")
                        return
                    }
                    offerExampleUndo(batch)
                    if browser?.isPresented != true || deletedCount > 0 {
                        showStatus(uiText("Added %lld example clips", Int64(batch.ids.count)), symbol: "checkmark.circle")
                    }
                case .success(.removed(let count, let missing)):
                    offerExampleUndo(nil)
                    for (id, controller) in pinnedPreviews where missing.contains(id) { controller.close() }
                    if let id = (preview?.loadingEntry ?? preview?.entry)?.id, missing.contains(id) { preview?.close() }
                    browser?.invalidateSelection(removing: missing)
                    showStatus(count == 0 ? uiText("No unchanged examples to remove")
                                          : uiText("Removed %lld example clips", Int64(count)), symbol: "checkmark.circle")
                }
                if browser?.isPresented == true { browser?.refreshAfterStorageChange(waitingForReorder: true) }
                if database?.window?.isVisible == true { database?.refresh() }
            }
        }
    }

    // Keep this separate from a pending deletion. Creating examples must not
    // commit it, change its deadline or replace its undo action.
    private func offerExampleUndo(_ batch: HistoryExampleBatch?) {
        exampleExpiry?.invalidate()
        exampleExpiry = nil
        exampleBatch = batch
        exampleState = ExampleClipState(count: batch?.ids.count ?? 0)
        guard batch != nil else { return }
        let timer = Timer(timeInterval: 12, repeats: false) { [weak self] _ in
            MainActor.assumeIsolated { self?.offerExampleUndo(nil) }
        }
        RunLoop.main.add(timer, forMode: .common)
        exampleExpiry = timer
    }

    private func stageDelete(_ entries: [ClipSummary]) {
        stageDeleteIDs(entries.map(\.id), hidingCollectionMembers: browser?.removesFromUnsearchedHistory == true)
    }

    private func stageDeleteIDs(_ ids: [Int64], hidingCollectionMembers: Bool) {
        guard let store, !ids.isEmpty else { return }
        do {
            let batch = try store.stageDeletion(ids, hidingCollectionMembers: hidingCollectionMembers)
            let deletedIDs = Set(batch.deletedIDs)
            guard !deletedIDs.isEmpty || !batch.hiddenIDs.isEmpty else { return }
            for (id, controller) in pinnedPreviews where deletedIDs.contains(id) { controller.close() }
            setPendingRemovalStatus(deletedIDs.count + batch.hiddenIDs.count, includesHiddenClips: !batch.hiddenIDs.isEmpty)
            refreshBrowser()
            deleteTimer?.invalidate()
            let timer = Timer(timeInterval: 12, repeats: false) { [weak self] _ in
                MainActor.assumeIsolated { self?.commitDeletion() }
            }
            RunLoop.main.add(timer, forMode: .common)
            deleteTimer = timer
        } catch {
            errorAlert(uiText("Could not delete clips"), error)
        }
    }

    private func refreshPendingRemovalStatus() {
        guard deletedCount > 0, let store, let batch = try? store.pendingDeletionBatch() else { return }
        let count = batch.deletedIDs.count + batch.hiddenIDs.count
        let includesHidden = !batch.hiddenIDs.isEmpty
        guard count != deletedCount || includesHidden != undoIncludesHiddenClips else { return }
        setPendingRemovalStatus(count, includesHiddenClips: includesHidden)
    }

    private func setPendingRemovalStatus(_ count: Int, includesHiddenClips: Bool = false) {
        deletedCount = count
        undoIncludesHiddenClips = includesHiddenClips
        if count == 0 {
            deleteTimer?.invalidate()
            deleteTimer = nil
        }
        browser?.setUndoCount(count, includesHiddenClips: includesHiddenClips)
        database?.setUndoCount(count, includesHiddenClips: includesHiddenClips)
    }

    private func presentExclusions(_ suggestions: [QuickExclusionCandidate], for entry: ClipSummary) {
        let dialog = QuickExclusionForm().makeDialog(
            candidates: self.preferences.availableExclusions(suggestions), appName: entry.sourceApp,
            manage: { [weak self] in self?.presentContentRules() }
        ) { [weak self] selected in
            guard let self else { return }
            let result = try self.preferences.addExclusions(selected)
            self.refreshVisibleContentRules()
            let message = result.duplicates > 0
                ? uiText("Added %lld rules, skipped %lld duplicates", Int64(result.added), Int64(result.duplicates))
                : uiText("Exclusions saved")
            self.showStatus(message, symbol: "checkmark.circle")
        }
        // A nonactivating picker can stay above a newly key window. Keep
        // pinned and standalone history visible by attaching the form there.
        dismissTransientPicker()
        dialog.present(parent: browser?.window)
    }

    private nonisolated static func openApplicationName(for entry: ClipSummary, in store: HistoryStore?) -> String? {
        guard let store else { return nil }
        let destination: URL?
        if entry.kind == .file {
            guard let files = try? FilePreviewGroup.read(entry, in: store, query: nil),
                  files.entries.count == 1 else { return nil }
            destination = files.entries.first?.url
        } else {
            guard let payload = try? ClipReference.read(entry, in: store, forMenu: true) else { return nil }
            destination = ClipPresentation.openDestination(for: entry.kind, in: payload)
        }
        guard let destination, let app = NSWorkspace.shared.urlForApplication(toOpen: destination) else { return nil }
        let name = FileManager.default.displayName(atPath: app.path)
        return name.lowercased().hasSuffix(".app") ? String(name.dropLast(4)) : name
    }

    @MainActor
    struct DestinationRequest {
        private weak var history: HistoryWindow?
        let context: HistoryWindow.PasteContext

        init?(for entry: ClipSummary, in history: HistoryWindow?) {
            guard let history, let context = history.pasteContext, context.ids == [entry.id] else { return nil }
            self.history = history
            self.context = context
        }

        func currentHistory(in browser: HistoryWindow?) -> HistoryWindow? {
            // A contextual click may leave a pinned window non-key. Match its
            // original focus state and reject a move away and back to the same ID.
            guard let history, history === browser, let window = history.window,
                  window.isVisible, !window.isMiniaturized, history.pasteContext == context else { return nil }
            return history
        }

        func shareAnchor(for entry: ClipSummary, in browser: HistoryWindow?) -> NSView? {
            guard let history = currentHistory(in: browser),
                  let anchor = history.shareAnchor(for: entry.id),
                  history.visibleEntries.contains(entry) else { return nil }
            return anchor
        }
    }

    private func openDestination(for entry: ClipSummary, in store: HistoryStore) {
        guard HistoryItemCommand.open.action(for: entry.kind) != nil,
              let request = DestinationRequest(for: entry, in: browser) else { return }
        let query = request.context.query.text
        if entry.kind == .file {
            openFile(for: entry, in: store, request: request)
            return
        }
        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            let payload = try? ClipReference.read(entry, in: store)
            let group = entry.kind == .link ? payload.flatMap(LinkTitles.linkGroup(in:)) : nil
            let preferredIndex = group?.preferredIndex(for: query)
            let url = group == nil ? payload.flatMap { ClipPresentation.openDestination(for: entry.kind, in: $0) } : nil
            DispatchQueue.main.async { [weak self] in
                guard let self, self.store === store, let history = request.currentHistory(in: self.browser) else { return }
                let destination: URL?
                if let group {
                    guard let menu = HistoryDestinationMenu(group: group, preferredIndex: preferredIndex) else {
                        showStatus(uiText("Could not open this clip"), symbol: "exclamationmark.circle")
                        return
                    }
                    guard let selected = history.chooseDestination(in: menu, for: entry, context: request.context) else { return }
                    destination = selected
                } else {
                    destination = url
                }
                guard let destination, NSWorkspace.shared.urlForApplication(toOpen: destination) != nil,
                      testing || NSWorkspace.shared.open(destination) else {
                    showStatus(uiText("Could not open this clip"), symbol: "exclamationmark.circle")
                    return
                }
            }
        }
    }

    private func openFile(for entry: ClipSummary, in store: HistoryStore, request: DestinationRequest) {
        let query = request.context.query.text
        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            let group = try? FilePreviewGroup.read(entry, in: store, query: query)
            DispatchQueue.main.async { [weak self] in
                guard let self, self.store === store, let history = request.currentHistory(in: self.browser) else { return }
                guard let group, let first = group.entries.first else {
                    showStatus(uiText("The complete file list could not be previewed."), symbol: "info.circle")
                    return
                }
                let file: URL
                if group.entries.count == 1 {
                    file = first.url
                } else {
                    let index = preview?.entry == entry ? preview?.selectedFileIndex : nil
                    guard let menu = HistoryDestinationMenu(files: group, preferredIndex: index),
                          let selected = history.chooseDestination(in: menu, for: entry, context: request.context) else { return }
                    file = selected
                }
                // The picker invalidates the previous focus token. Capture the
                // selection again before looking up a possibly offline volume.
                guard let chosen = DestinationRequest(for: entry, in: history) else { return }
                openSelectedFile(file, in: store, request: chosen)
            }
        }
    }

    private func openSelectedFile(_ file: URL, in store: HistoryStore, request: DestinationRequest) {
        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            let exists = FileManager.default.fileExists(atPath: file.path)
            let supported = exists && NSWorkspace.shared.urlForApplication(toOpen: file) != nil
            DispatchQueue.main.async { [weak self] in
                guard let self, self.store === store, request.currentHistory(in: self.browser) != nil else { return }
                if !exists {
                    showStatus(uiText("The original files could not be found"), symbol: "exclamationmark.circle")
                } else if !supported || (!testing && !NSWorkspace.shared.open(file)) {
                    showStatus(uiText("Could not open this clip"), symbol: "exclamationmark.circle")
                }
            }
        }
    }

    private func revealInFinder(_ entry: ClipSummary, in store: HistoryStore) {
        guard let request = DestinationRequest(for: entry, in: browser) else { return }
        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            let group = try? FilePreviewGroup.read(entry, in: store, query: nil)
            let existing = group?.entries.map(\.url).filter { FileManager.default.fileExists(atPath: $0.path) } ?? []
            DispatchQueue.main.async { [weak self] in
                guard let self, self.store === store, request.currentHistory(in: self.browser) != nil else { return }
                if existing.isEmpty {
                    showStatus(uiText("The original files could not be found"), symbol: "exclamationmark.circle")
                } else if !testing {
                    NSWorkspace.shared.activateFileViewerSelecting(existing)
                }
            }
        }
    }

    private func undoDelete() {
        do {
            guard let store else { return }
            try store.undoDeletion()
            setPendingRemovalStatus(0)
            refreshBrowser()
        } catch {
            errorAlert(uiText("Could not restore clips"), error)
        }
    }

    private func commitDeletion() {
        do {
            try store?.commitDeletion()
            setPendingRemovalStatus(0)
        } catch {
            errorAlert(uiText("Could not finish deleting clips"), error)
        }
    }

    private func refreshClipTitle(_ entry: ClipSummary?) {
        if let entry {
            preview?.applyRename(entry)
            pinnedPreviews[entry.id]?.applyRename(entry)
        }
        browser?.refreshAfterStorageChange(updatedEntry: entry)
        database?.refresh()
    }

    private func saveClipTitle(_ title: String, for id: Int64, in store: HistoryStore) {
        work.async { [weak self] in
            let result = Result {
                try store.rename(id, title: title)
                return try store.entry(for: id)
            }
            DispatchQueue.main.async { [weak self] in
                guard let self, self.store === store else { return }
                switch result {
                case .success(let entry):
                    refreshClipTitle(entry)
                    if entry == nil { showStatus(uiText("History is ready. Choose a clip again."), symbol: "info.circle") }
                case .failure(let error):
                    errorAlert(uiText("Could not update clipboard history"), error)
                }
            }
        }
    }

    private func performStoreChange(collectionsChanged: Bool = false, _ change: (HistoryStore) throws -> Void) {
        guard let store else { return }
        do {
            try change(store)
            refreshBrowser(collectionsChanged: collectionsChanged)
        } catch {
            errorAlert(uiText("Could not update clipboard history"), error)
        }
    }

    private func cancelEditorRead() {
        editorRead?.cancel()
        editorRead = nil
    }

    // Text editing and both exclusion menus share a single pending read.
    // Moving the selection, dismissing the picker or starting another action
    // invalidates the request even if the same clip is selected again.
    private func loadEditorInput<Value>(for entry: ClipSummary, in store: HistoryStore,
                                        read: @escaping @Sendable (HistorySearchCancellation) throws -> Value,
                                        present: @escaping @MainActor (AppDelegate, Value) throws -> Void) {
        guard !resettingDatabase, let history = browser, let context = history.pasteContext,
              context.ids.first == entry.id else { return }
        let request = HistorySearchCancellation()
        editorRead = request
        originalDataExportQueue.async { [weak self, weak history] in
            guard !request.isCancelled else { return }
            let result = autoreleasepool { Result { try read(request) } }
            DispatchQueue.main.async { [weak self, weak history] in
                guard let self, editorRead === request else { return }
                editorRead = nil
                guard !resettingDatabase, self.store === store, let history, browser === history,
                      let window = history.window, window.isVisible, !window.isMiniaturized,
                      history.pasteContext == context, NSApp.modalWindow == nil else { return }
                do {
                    try present(self, result.get())
                } catch {
                    errorAlert(uiText("Open Clipboard could not complete the action"), error)
                }
            }
        }
    }

    private func prepareTextEditor(for entry: ClipSummary, in store: HistoryStore) {
        let limit = preferences.clipSizeLimits.maximumBytes
        loadEditorInput(for: entry, in: store) { request in
            try TextEditInput(entry: entry, in: store, maximumBytes: limit, cancellation: request)
        } present: { app, input in
            let (initial, source) = try input.editorContents()
            app.presentTextEditor(input.target, initial: initial, source: source, maximumBytes: limit, in: store)
        }
    }

    private func presentTextEditor(_ target: TextEditTarget, initial: String, source: EditableClipText,
                                   maximumBytes: Int, in store: HistoryStore) {
        let id = target.entryID
        let concealed = source.concealed
        dismissTransientPicker()
        HistoryDialogs.editText(title: id == nil ? uiText("New Text Clip") : uiText("Edit Text Clip"), initial: initial,
                                source: source, isExistingClip: id != nil, maximumBytes: maximumBytes) { [weak self] value, format in
            guard let self, self.store === store, !resettingDatabase else { throw ClipEditError.changedClip }
            let colors = preferences.recognizesHexColors
            try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Void, Error>) in
                self.work.async {
                    continuation.resume(with: Result {
                        try target.save(value, formatted: format, concealed: concealed, recognizesHexColors: colors, in: store)
                    })
                }
            }
            if let id {
                invalidateRichTextExcerpts(for: id)
                refreshEditedPreviews(for: id)
            } else {
                refreshUsageIfVisible()
            }
            browser?.refreshAfterStorageChange()
            if id != nil { browser?.reloadVisiblePreviews() }
            database?.refresh()
            schedulePrune()
        }
    }

    private func editImage(entry: ClipSummary, in store: HistoryStore, from requested: ClipPreview? = nil) {
        guard entry.kind == .image, !resettingDatabase else { return }
        if let imageEditSession {
            imageEditSession.reveal()
            return
        }
        let origin = requested ?? (preview?.entryID == entry.id ? preview : pinnedPreviews[entry.id])
        guard origin?.canUseContent != false else { return }
        let displayed = origin?.selectedImagePage
        let version = origin?.contentVersion
        let history = requested == nil ? browser : nil
        let context = history?.pasteContext
        let session = ImageEditSession(reader: originalDataExportQueue, writer: work,
                                       maximumBytes: preferences.clipSizeLimits.maximumBytes)
        #if DEBUG
        if testing { session.testMarkup = onTestImageMarkup }
        #endif
        imageEditSession = session
        session.begin(entry: entry, store: store, displayed: displayed, presentIfCurrent: { [weak self, weak history, weak origin] in
            guard let self, self.store === store, !resettingDatabase else { return false }
            if let version {
                guard let origin, origin.canUseContent, origin.entryID == entry.id, origin.contentVersion == version,
                      origin.selectedImagePage?.index == displayed?.index,
                      (origin.isPinned ? pinnedPreviews[entry.id] === origin : preview === origin) else { return false }
            }
            if let context {
                guard let history, browser === history, history.window?.isVisible == true,
                      history.pasteContext == context else { return false }
            }
            if history != nil || origin?.isPinned == false { dismissTransientPicker() }
            return true
        }) { [weak self, weak session] result in
            guard let self, let session, imageEditSession === session else { return }
            imageEditSession = nil
            do {
                guard try result.get() else { return }
                thumbnailGeneration &+= 1
                thumbnails.removeObject(forKey: NSNumber(value: entry.id))
                refreshEditedPreviews(for: entry.id)
                browser?.refreshAfterStorageChange()
                browser?.reloadVisiblePreviews()
                database?.refresh()
                schedulePrune()
            } catch {
                errorAlert(uiText("Could not save image changes"), error)
            }
        }
    }

    nonisolated static func textDraft(_ value: String, formatted: ClipboardRepresentation? = nil,
                                      recognizesHexColors: Bool = false, createdAt: Date = .now) -> ClipDraft {
        let representation = ClipboardRepresentation(type: NSPasteboard.PasteboardType.string.rawValue, data: Data(value.utf8))
        let color = formatted == nil && recognizesHexColors ? ClipboardHexColor.recognized(in: value) : nil
        let title = color?.hexString ?? ClipDraft.suggestedTitle(for: value) ?? uiText("Text")
        let formats = formatted.map { [$0, representation] } ?? [representation]
        let payload = ClipboardPayload(items: [ClipboardItem(representations: formats)])
        let kind: ClipKind = formatted != nil ? .richText : (color == nil ? .text : .color)
        return ClipDraft(kind: kind, title: title, text: value, sourceApp: "Open Clipboard",
                         sourceBundleID: "dev.openclipboard.app", payload: payload, createdAt: createdAt)
    }

    private func importTextFile(into target: HistoryFilter, store: HistoryStore, parent: NSWindow? = nil) {
        let listID: Int64?
        switch target {
        case .list(let id): listID = id
        case .all, .pinned: listID = nil
        case .today, .kind: return
        }
        let panel = NSOpenPanel()
        panel.title = uiText("Import Text Lines…")
        panel.canChooseFiles = true
        panel.canChooseDirectories = false
        panel.allowsMultipleSelection = false
        let maximumBytes = preferences.clipSizeLimits.textImportBytes
        let recognizesHexColors = preferences.recognizesHexColors
        present(panel, parent: parent) { [weak self, weak parent] url in
            self?.work.async { [weak self, weak parent] in
                do {
                    let lines = try TextFileImport.lines(at: url, maximumBytes: maximumBytes)
                    let now = Date.now
                    var seen: Set<Data> = []
                    let drafts = lines.enumerated().compactMap { index, line -> ClipDraft? in
                        guard seen.insert(Data(line.utf8)).inserted else { return nil }
                        return Self.textDraft(String(line), recognizesHexColors: recognizesHexColors,
                                              createdAt: now.addingTimeInterval(-Double(index) * 0.000_001))
                    }
                    // New members receive increasing positions, so insert from the last line to the first.
                    let ids = try store.recordBatch(Array(drafts.reversed()), listID: listID, pinned: target == .pinned)
                    DispatchQueue.main.async { [weak self] in
                        guard let self else { return }
                        if ids.isEmpty {
                            showStatus(uiText("The file does not contain any text lines."), symbol: "info.circle")
                            return
                        }
                        refreshBrowser()
                        schedulePrune()
                        showStatus(uiText("Imported %lld clips", Int64(Set(ids).count)), symbol: "checkmark.circle")
                    }
                } catch {
                    DispatchQueue.main.async { [weak self, weak parent] in
                        self?.errorAlert(uiText("Could not import the text file"), error, parent: parent)
                    }
                }
            }
        }
    }

    private func editList(_ existing: HistorySection? = nil, smart: Bool, rule: SmartListRule? = nil) {
        HistoryDialogs.editList(existingName: existing?.tabTitle, smart: smart, rule: rule,
                                parent: browser?.window, store: store) { [weak self] name, rule in
            guard let self, let store else { return }
            let target = try preferences.saveCollection(in: store, editing: existing, name: name, rule: rule)
            refreshBrowser(collectionsChanged: true)
            if existing == nil { browser?.navigate(target) }
        }
    }

    private func confirmDeleteCollection(_ section: HistorySection) {
        let detail: String
        switch section.filter {
        case .all: detail = uiText("All will return on the next launch. No clips will be deleted.")
        case .pinned: detail = uiText("This will unpin all clips. No clips will be deleted.")
        case .list: detail = uiText("This list cannot be recovered. Its clips will not be deleted.")
        default: return
        }
        confirm(uiText("Delete the list “%@”?", section.tabTitle), detail: detail, confirmTitle: uiText("Delete")) { [weak self] in
            guard let self else { return }
            performStoreChange(collectionsChanged: true) { store in
                try self.preferences.deleteCollection(section.filter, in: store)
                if self.previousPanel?.state.filter == section.filter { self.previousPanel = nil }
            }
        }
    }

    private func presentPreview(for entry: ClipSummary, pinned: Bool) {
        let controller = ClipPreview(entry: entry, pinned: pinned,
                                     adaptsRichTextInDarkMode: preferences.adaptRichTextInDarkMode,
                                     loadsWebPagesAutomatically: preferences.loadWebPagesInPreview)
        controller.savedPinnedContentSize = preferences.pinnedPreviewContentSize
        controller.savedQuickContentSize = preferences.quickPreviewContentSize
        controller.onSaveQuickContentSize = { [weak self] size in self?.preferences.quickPreviewContentSize = size }
        controller.onSavePinnedContentSize = { [weak self] size in self?.preferences.pinnedPreviewContentSize = size }
        let history = browser
        controller.onEditImage = { [weak self] preview in
            guard let self, let store, preview.canUseContent else { return }
            editImage(entry: preview.entry, in: store, from: preview)
        }
        controller.onCopyClip = { [weak self] preview in self?.copyPreviewedClip(preview) }
        controller.onShareClip = { [weak self] preview, anchor in self?.sharePreviewedClip(preview, from: anchor) }
        controller.onClose = { [weak self] preview in
            guard let self else { return }
            self.endQuickPreview(preview)
            if self.pinnedPreviews[preview.entryID] === preview {
                self.pinnedPreviews.removeValue(forKey: preview.entryID)
            }
        }
        if pinned {
            pinnedPreviews[entry.id] = controller
            loadPreview(entry, into: controller)
        } else {
            controller.onPin = { [weak self] preview in
                guard let self else { return }
                self.endQuickPreview(preview)
                if let existing = self.pinnedPreviews[preview.entryID] {
                    preview.close()
                    existing.present(relativeTo: self.browser?.window)
                } else {
                    self.pinnedPreviews[preview.entryID] = preview
                }
            }
            controller.isVimNavigationEnabled = { [weak history] in history?.vimNavigation == true }
            controller.onNavigate = { [weak history] offset in
                history?.moveQuickPreviewSelection(by: offset) ?? false
            }
            controller.onConfirmSelection = { [weak history, weak controller] modifiers in
                guard controller?.canUseContent == true else { return false }
                return history?.confirmQuickPreviewSelection(modifiers: modifiers) ?? false
            }
            history?.onPreviewSelectionChange = { [weak self] entry in
                self?.updateQuickPreview(for: entry)
            }
            history?.onPreviewKey = { [weak controller] event in
                controller?.handleResultKey(event) == true
            }
            history?.onPreviewFind = { [weak controller] command in
                controller?.handleResultFind(command) == true
            }
            preview = controller
            updateQuickPreview(for: entry)
        }
    }

    private func loadPreview(_ entry: ClipSummary, into controller: ClipPreview) {
        guard let store else { return }
        let query = browser?.previewQuery(for: entry)
        controller.load(entry, in: store, using: previewLoader, query: query) { [weak self] controller, result in
            guard let self else { return }
            if controller.isPinned {
                guard pinnedPreviews[entry.id] === controller else { return }
            } else {
                guard preview === controller, browser?.window?.isVisible == true else { controller.close(); return }
                // Selection notifications are coalesced. A new key may have moved
                // the selection before its notification reached this controller.
                guard controller.isCurrentSelection?(entry.id) == true else {
                    if browser?.quickPasteQuery == nil { controller.close() }
                    return
                }
            }
            do {
                guard let content = try result.get() else { controller.close(); return }
                controller.update(content)
                if controller.window == nil {
                    controller.present(relativeTo: browser?.window,
                                       rect: controller.isPinned ? nil : browser?.previewRect(for: entry.id),
                                       cascade: max(0, pinnedPreviews.count - 1))
                } else if !controller.isPinned {
                    controller.reposition(at: browser?.previewRect(for: entry.id))
                }
            } catch {
                controller.close()
                errorAlert(uiText("Could not retrieve the selected clips"), error)
            }
        }
    }

    private func closeUnavailablePinnedPreviews(in store: HistoryStore) {
        do {
            for (id, controller) in pinnedPreviews {
                if try store.entry(for: id) == nil { controller.close() }
            }
        } catch {
            logger.error("Unable to check pinned previews against clipboard history")
        }
    }

    private func endQuickPreview(_ controller: ClipPreview) {
        guard preview === controller else { return }
        preview = nil
        browser?.onPreviewSelectionChange = nil
        browser?.onPreviewKey = nil
        browser?.onPreviewFind = nil
    }

    private func copyPreviewedClip(_ preview: ClipPreview) {
        guard preview.canUseContent else { return }
        pasteOrCopy(.copyUsingTextFormat(.original), entries: [preview.entry], into: nil, reportsCopy: true,
                    sourcePreview: preview)
    }

    private func sharePreviewedClip(_ preview: ClipPreview, from anchor: NSView) {
        guard preview.canUseContent else { return }
        let entryID = preview.entryID
        let version = preview.contentVersion
        prepareShare(entryID, anchor: { [weak preview, weak anchor] in
            guard let preview, let anchor, preview.canUseContent, preview.contentVersion == version,
                  anchor.window === preview.window, anchor.window?.isVisible == true else { return nil }
            return anchor
        }) { [weak preview] share, view in preview?.presentShare(share, from: view) }
    }

    private func shareClip(_ entry: ClipSummary, in history: HistoryWindow) {
        guard let request = DestinationRequest(for: entry, in: history) else { return }
        prepareShare(entry.id, anchor: { [weak self] in
            request.shareAnchor(for: entry, in: self?.browser)
        }) { [weak history] share, view in
            history?.presentShare(share, from: view)
        }
    }

    private func prepareShare(_ entryID: Int64, anchor: @escaping @MainActor () -> NSView?,
                              present: @escaping @MainActor (PreviewShare, NSView) -> Void) {
        guard let store else { return }
        let activeDirectories = Set(previewShares.values.compactMap(\.stagingDirectory))
        originalDataExportQueue.async { [weak self] in
            do {
                let item = try PreviewShareItem.prepare(entryID: entryID, in: store, keeping: activeDirectories)
                DispatchQueue.main.async { [weak self] in
                    guard let self, self.store === store, let view = anchor() else {
                        item.discardStagedFile()
                        return
                    }
                    let id = UUID()
                    let share = PreviewShare(item: item) { [weak self] in self?.previewShares.removeValue(forKey: id) }
                    self.previewShares[id] = share
                    present(share, view)
                }
            } catch {
                DispatchQueue.main.async { [weak self] in
                    guard let self, self.store === store, anchor() != nil else { return }
                    self.errorAlert(uiText("Could not prepare this clip for sharing"), error)
                }
            }
        }
    }

    private func refreshEditedPreviews(for id: Int64) {
        for controller in [preview, pinnedPreviews[id]].compactMap({ $0 }) {
            let requested = controller.loadingEntry ?? controller.entry
            if requested.id == id { loadPreview(requested, into: controller) }
        }
    }

    private func updateQuickPreview(for entry: ClipSummary?) {
        guard let preview else { return }
        guard let entry, let history = browser, history.window?.isVisible == true else {
            preview.close()
            return
        }
        guard let query = history.quickPasteQuery else { return }
        preview.isCurrentSelection = { [weak history] id in
            guard let history, history.window?.isVisible == true, !history.isWaitingForOpeningCapture, !history.isPagingPreview,
                  let current = history.pasteContext else { return false }
            return current.query == query && current.ids.first == id
        }
        if preview.entryID == entry.id { preview.reposition(at: history.previewRect(for: entry.id)) }
        if preview.matches(entry, query: history.previewQuery(for: entry)) { return }
        loadPreview(entry, into: preview)
    }

    private func pasteOrCopy(_ action: ClipAction, entries: [ClipSummary], into target: NSRunningApplication?,
                             expectingChangeCount expected: Int? = nil, copiesSelection: Bool = false,
                             reportsCopy: Bool = false, quickEditor: ClipEditorPaste? = nil,
                             sourcePreview: ClipPreview? = nil) {
        guard let board, let store, !entries.isEmpty else { return }
        cancelPasteDelivery()
        let automatically = preferences.pasteImmediately
        let format = textFormat(for: action)
        let destination = target?.bundleIdentifier?.lowercased()
        let targetPID = target?.processIdentifier ?? -1
        let maySequence = !testing && entries.count > 1 && action.supportsDocumentSequence
            && targetPID > 0 && targetPID != getpid() && automatically
            && destination != FinderImageSnapshot.finderBundleID
        // Snapshot before reading or converting any payload. A second copy during
        // preparation belongs to the user, including when confirming a single row.
        let submissionOwner = expected ?? board.changeCount
        let picker = quickPasteHistory
        let context = picker?.pasteContext
        let editor: ClipEditorPaste?
        if target?.processIdentifier != getpid() { editor = nil }
        else if case .quickPastePlainText = action { editor = quickEditor }
        else { editor = picker?.pasteEditor }
        let limit = preferences.clipSizeLimits.pasteBytes(for: entries.count)
        let previewVersion = sourcePreview?.contentVersion
        let submit: @MainActor (PasteSelectionLoader.Output) -> Void = { [weak self, weak picker, weak sourcePreview] result in
            guard let self, board.changeCount == submissionOwner,
                  sourcePreview?.contentVersion == previewVersion, sourcePreview?.canUseContent != false else { return }
            // A deferred copy from history is tied to that selection too.
            // Pinned previews own their content independently of the picker.
            if previewVersion == nil {
                guard self.quickPasteHistory === picker, picker?.pasteContext == context else { return }
            }
            if action.isPaste {
                guard self.preferences.pasteImmediately == automatically, NSApp.modalWindow == nil else { return }
                if let editor, !editor.isCurrent { return }
                if let target {
                    guard !target.isTerminated else { return }
                    if let current = board.currentTarget(), current.processIdentifier != target.processIdentifier { return }
                }
            }
            self.submitPaste(action, entries: entries, loaded: result, into: target, format: format,
                             automatically: automatically, maySequence: maySequence, copiesSelection: copiesSelection,
                             reportsCopy: reportsCopy, submissionOwner: submissionOwner, editor: editor)
        }
        let origin = sourcePreview == nil ? picker : nil
        let reference: ClipReference? = switch action {
        case .pastePath, .copyPath: .file
        case .pasteMarkdown, .copyMarkdown: .link
        default: nil
        }
        let listStyle: PlainTextListStyle? = switch action {
        case .copyTextList(let style), .pasteTextList(let style): style
        default: nil
        }
        // Document sequences inspect original image types before formatting.
        // Quick paste to Word also removes OLE formats before conversion.
        let plainTextIDs: Set<Int64>
        if case .quickPastePlainText = action, let entry = entries.first, entry.kind != .file,
           destination != "com.microsoft.word", !automatically || destination != FinderImageSnapshot.finderBundleID {
            plainTextIDs = [entry.id]
        } else if format == .plainText, !maySequence {
            plainTextIDs = Set(entries.lazy.filter { $0.kind.canEditText }.map(\.id))
        } else {
            plainTextIDs = []
        }
        pasteLoader.afterCapture(on: board, version: submissionOwner, in: origin) { [weak self, weak origin] in
            self?.pasteLoader.load(entries, from: store, limit: limit, in: origin, listStyle: listStyle,
                                   plainTextIDs: plainTextIDs, reference: reference, completion: submit)
        }
    }

    private func submitPaste(_ action: ClipAction, entries: [ClipSummary], loaded: PasteSelectionLoader.Output,
                             into target: NSRunningApplication?, format: TextPasteFormat?, automatically: Bool,
                             maySequence: Bool, copiesSelection: Bool, reportsCopy: Bool,
                             submissionOwner: Int, editor: ClipEditorPaste?) {
        guard let store, let board else { return }
        let destinationBundleID = target?.bundleIdentifier?.lowercased()
        let word = destinationBundleID == "com.microsoft.word"
        let targetPID = target?.processIdentifier ?? -1
        do {
            guard let originals = try loaded.get() else {
                showStatus(uiText("Some selected clips are no longer in history"), symbol: "exclamationmark.circle")
                browser?.refresh()
                return
            }
            let payloads = word && format == .original ? originals.map(DocumentPasteSequence.originalForWord) : originals
            guard payloads.allSatisfy({ !$0.items.isEmpty }) else {
                NSSound.beep()
                return
            }
            let clips = Array(zip(entries, payloads))
            if let target, maySequence,
               let mode = DocumentPasteSequence.mode(for: clips, targetBundleID: target.bundleIdentifier,
                                                     markdown: action.isMarkdown),
               MacClipboard.canPostEvents {
                let foreground = NSWorkspace.shared.frontmostApplication?.processIdentifier
                guard board.changeCount == submissionOwner, !target.isTerminated,
                      foreground == target.processIdentifier || foreground == getpid() || foreground == nil else { return }
                let ranked = orderedDocumentClips(clips, entries: entries)
                let prepared = mode == .images && !word ? ranked.map { entry, payload in
                    (entry, DocumentPasteSequence.withConcreteImageTypes(payload))
                } : ranked
                let steps = documentPasteSteps(for: prepared, action: action, format: format)
                guard steps.count == prepared.count else {
                    showStatus(uiText("Could not format every link as Markdown"), symbol: "exclamationmark.circle")
                    return
                }
                if beginDocumentPaste(steps, into: target, on: board, from: store, expecting: submissionOwner,
                                      insertsSeparators: mode == .withSeparators) { return }
                guard board.changeCount == submissionOwner else { return }
            }
            let payload = ClipboardPayload(items: payloads.flatMap(\.items))
            let concealed = ClipReference.isConcealed(payload)
            let written: Bool
            switch action {
            case .pastePath, .copyPath:
                guard let paths = ClipPresentation.completeFilePaths(payload) else {
                    showStatus(uiText("Could not read all file paths"), symbol: "exclamationmark.circle")
                    return
                }
                written = board.writeText(paths, concealed: concealed, expectingChangeCount: submissionOwner)
            case .copyMarkdown, .pasteMarkdown:
                var markdown = ""
                guard entries.count == payloads.count else { return }
                for (entry, value) in zip(entries, payloads) {
                    if !markdown.isEmpty { markdown.append("\n") }
                    let remaining = LinkTitles.maximumMarkdownBytes - markdown.utf8.count
                    guard let lines = LinkTitles.markdown(for: value, title: entry.title, maximumBytes: remaining) else {
                        showStatus(uiText("Could not format every link as Markdown"), symbol: "exclamationmark.circle")
                        return
                    }
                    markdown.append(lines)
                }
                written = board.writeText(markdown, concealed: concealed, expectingChangeCount: submissionOwner)
            case .copyTextList, .pasteTextList:
                written = board.write(payload, expectingChangeCount: submissionOwner)
            case .quickPastePlainText:
                let source = entries.first?.sourceBundleID
                let keepsFinderFormats = automatically && destinationBundleID == FinderImageSnapshot.finderBundleID
                let original = word ? DocumentPasteSequence.originalForWord(payload) : payload
                let prepared = keepsFinderFormats || entries.first?.kind == .file
                    ? original : BatchPaste.preferringPlainText(original, kind: entries.first?.kind)
                written = board.write(prepared, sourceBundleID: source, expectingChangeCount: submissionOwner)
            default:
                let usesPlainText = format == .plainText
                let formatted = if usesPlainText {
                    zip(entries, payloads).map { entry, value in
                        entry.kind.canEditText ? BatchPaste.preferringPlainText(value, kind: entry.kind) : value
                    }
                } else {
                    payloads
                }
                if DocumentBatchPaste.supportsTarget(target?.bundleIdentifier),
                   let document = DocumentBatchPaste.make(zip(entries, formatted).map { ($0.kind, $1) }) {
                    written = board.write(document, expectingChangeCount: submissionOwner)
                } else if entries.count > 1, entries.allSatisfy({ $0.kind.canEditText }),
                          let combined = BatchPaste.concatenateText(formatted) {
                    written = board.write(combined, expectingChangeCount: submissionOwner)
                } else {
                    let prepared = usesPlainText ? ClipboardPayload(items: formatted.flatMap(\.items)) : payload
                    written = board.write(prepared, sourceBundleID: entries.count == 1 ? entries[0].sourceBundleID : nil,
                                          expectingChangeCount: submissionOwner)
                }
            }
            guard written else {
                if submissionOwner == board.changeCount { NSSound.beep() }
                return
            }
            // Both local and external destinations snapshot the viewport on dismissal.
            if preferences.movePastedToTop {
                updateRecency(entries.map(\.id), in: store, at: .now)
            }
            if action.isPaste, !copiesSelection, targetPID == getpid() {
                // Use the app's own text system and pasteboard. A local edit
                // never needs a synthetic key event or Accessibility access.
                browser?.finishPasteConfirmation(manual: true)
                let inserted = automatically && board.writtenChangeCount == board.changeCount
                    && editor?.insert(from: board.inspectionPasteboard) == true
                recordHistoryReuse(inserted ? .paste : .copy, in: store)
                if !inserted { showCopyConfirmation(for: action, count: entries.count, reportSingle: true) }
                return
            }
            // For an external app, count a paste only after posting the event.
            if !action.isPaste || copiesSelection || !automatically || pasteEvents == nil {
                recordHistoryReuse(.copy, in: store)
            }
            guard action.isPaste, !copiesSelection else {
                showCopyConfirmation(for: action, count: entries.count, reportSingle: reportsCopy || action.isPaste)
                return
            }
            let picker = browser
            let focusVersion = picker?.keyboardFocusVersion
            picker?.finishPasteConfirmation(manual: !automatically)
            guard let pasteEvents, let owner = board.writtenChangeCount else { return }
            singlePasteTask = Task { @MainActor [weak self, weak picker] in
                defer { if !Task.isCancelled { self?.singlePasteTask = nil } }
                let result = await board.completePaste(into: target, expectingChangeCount: owner,
                                                       automatically: automatically, using: pasteEvents)
                if automatically { self?.recordHistoryReuse(result == .eventSent ? .paste : .copy, in: store) }
                guard !Task.isCancelled, board.changeCount == owner,
                      result == .readyForManualPaste || result == .needsPermission else { return }
                if automatically, let picker, self?.browser === picker, picker.keyboardFocusVersion == focusVersion {
                    picker.relinquishKeyboardForManualPaste()
                }
                if result == .needsPermission, self?.offerPasteAccessIfNeeded(returningTo: target) == true { return }
                self?.showStatus(uiText("Copied. Press ⌘V in the destination app."), symbol: "doc.on.clipboard")
            }
        } catch PasteSelectionLoader.PreparationError.textList {
            showStatus(uiText("Could not format the clip as a text list"), symbol: "exclamationmark.circle")
        } catch HistoryStoreError.selectionTooLarge {
            let alert = NSAlert()
            alert.messageText = uiText("The selected clips are too large to copy together")
            alert.informativeText = uiText("Select fewer clips and try again.")
            if let window = browser?.window, window.isVisible { alert.beginSheetModal(for: window) }
            else { alert.runModal() }
        } catch {
            errorAlert(uiText("Could not retrieve the selected clips"), error)
        }
    }

    private func updateRecency(_ ids: [Int64], in store: HistoryStore, at date: Date) {
        guard !ids.isEmpty else { return }
        enqueueHistoryChange(in: store) { [logger] in
            do { try store.touch(ids, at: date) }
            catch { logger.error("Unable to update history order after clipboard reuse") }
        }
    }

    private func enqueueHistoryChange(in store: HistoryStore, _ change: @escaping @Sendable () -> Void) {
        // The serial capture queue guarantees the newest write also waits
        // for every earlier membership or recency change.
        let write = DispatchGroup()
        pendingHistoryChange = write
        work.async(group: write, execute: change)
        // Register the refresh now. Its onSearch waits for this write just
        // like a new query. Typing, changing collections or dismissing can
        // supersede it without a late refresh discarding the user's next key.
        if let browser, browser.isPresented {
            browser.refreshAfterStorageChange(waitingForReorder: true)
        }
        write.notify(queue: .main) { [weak self] in
            guard let self, pendingHistoryChange === write else { return }
            pendingHistoryChange = nil
            guard self.store === store, !resettingDatabase else { return }
            database?.refresh()
        }
    }

    private func orderedDocumentClips(_ clips: [(ClipSummary, ClipboardPayload)], entries: [ClipSummary])
        -> [(ClipSummary, ClipboardPayload)] {
        guard let browser else { return clips }
        let ordered = browser.orderedForDocumentPaste(entries)
        guard ordered != entries else { return clips }
        let payloads = Dictionary(uniqueKeysWithValues: clips.map { ($0.0.id, $0.1) })
        let ranked = ordered.compactMap { entry in payloads[entry.id].map { (entry, $0) } }
        return ranked.count == clips.count ? ranked : clips
    }

    private func documentPasteSteps(for clips: [(ClipSummary, ClipboardPayload)], action: ClipAction,
                                    format: TextPasteFormat?) -> [DocumentPasteSequence.Step] {
        var remaining = LinkTitles.maximumMarkdownBytes
        return clips.compactMap { entry, payload in
            let contents: DocumentPasteSequence.Contents
            switch action {
            case .pasteMarkdown:
                guard let text = LinkTitles.markdown(for: payload, title: entry.title, maximumBytes: remaining) else { return nil }
                remaining -= text.utf8.count + 1
                contents = .text(text, concealed: ClipReference.isConcealed(payload))
            default:
                let asPlainText = format == .plainText && entry.kind.canEditText
                contents = .original(asPlainText ? BatchPaste.preferringPlainText(payload, kind: entry.kind) : payload)
            }
            return DocumentPasteSequence.Step(entry: entry, contents: contents)
        }
    }

    private func beginDocumentPaste(_ steps: [DocumentPasteSequence.Step], into target: NSRunningApplication,
                                    on board: MacClipboard, from store: HistoryStore, expecting version: Int,
                                    insertsSeparators: Bool) -> Bool {
        guard !target.isTerminated, let first = steps.first,
              let owner = DocumentPasteSequence.write(first, to: board, expecting: version) else { return false }
        let id = UUID()
        let picker = browser
        let focusVersion = picker?.keyboardFocusVersion
        picker?.finishPasteConfirmation(manual: false)
        let targetPID = target.processIdentifier
        let timestamp = Date.now
        let task = Task { @MainActor [weak self, weak picker] in
            let notifications = NSWorkspace.shared.notificationCenter
            let activation = notifications.addObserver(forName: NSWorkspace.didActivateApplicationNotification,
                                                       object: nil, queue: .main) { [weak self] notification in
                guard let application = notification.userInfo?[NSWorkspace.applicationUserInfoKey] as? NSRunningApplication,
                      application.processIdentifier != targetPID else { return }
                DispatchQueue.main.async { [weak self] in
                    guard self?.documentPaste?.id == id else { return }
                    self?.cancelDocumentPaste()
                }
            }
            defer {
                notifications.removeObserver(activation)
                if self?.documentPaste?.id == id { self?.documentPaste = nil }
            }
            let outcome = await DocumentPasteSequence.run(steps, firstOwner: owner, mayContinue: { version in
                !target.isTerminated && NSWorkspace.shared.frontmostApplication?.processIdentifier == targetPID
                    && board.writtenChangeCount == version && board.changeCount == version
            }, writeNext: { step, version in
                DocumentPasteSequence.write(step, to: board, expecting: version)
            }, send: { version, requiresFrontmost in
                await board.completePaste(into: target, expectingChangeCount: version, automatically: true,
                                          requiresFrontmost: requiresFrontmost)
            }, onFirstDelivery: {
                // Count a batch once when its first event goes out. A long
                // sequence can still be active when the user quits.
                self?.recordHistoryReuse(.paste, in: store)
            }, separate: insertsSeparators ? { version in
                board.postPasteSeparator(into: target, expectingChangeCount: version)
            } : nil)
            if outcome.sentCount == 0 { self?.recordHistoryReuse(.copy, in: store) }
            guard let self, documentPaste?.id == id else { return }
            if preferences.movePastedToTop && outcome.sentCount > 0 {
                self.updateRecency(steps.prefix(outcome.sentCount).map { $0.entry.id }, in: store, at: timestamp)
            }
            guard !outcome.completed, NSWorkspace.shared.frontmostApplication?.processIdentifier == targetPID else { return }
            if let picker, browser === picker, picker.keyboardFocusVersion == focusVersion {
                picker.relinquishKeyboardForManualPaste()
            }
            showStatus(uiText("Batch paste stopped after %lld of %lld items", Int64(outcome.sentCount), Int64(steps.count)),
                       symbol: "pause.circle")
        }
        documentPaste = (id, task)
        return true
    }

    private func cancelDocumentPaste() {
        documentPaste?.task.cancel()
        documentPaste = nil
    }

    private func cancelPasteDelivery() {
        pasteLoader.cancel()
        singlePasteTask?.cancel()
        singlePasteTask = nil
        cancelDocumentPaste()
    }

    private func textFormat(for action: ClipAction) -> TextPasteFormat? {
        switch action {
        case .pasteUsingTextFormat(let format), .copyUsingTextFormat(let format):
            return format
        case .copy where preferences.temporaryPlainTextModifier == .command:
            return preferences.defaultTextPasteFormat
        case .paste, .copy:
            let format = preferences.defaultTextPasteFormat
            let modifiers = NSApp.currentEvent?.modifierFlags ?? NSEvent.modifierFlags
            return preferences.temporaryPlainTextModifier.isHeld(in: modifiers) ? format.toggled : format
        default:
            return nil
        }
    }

    private var quickPasteHistory: HistoryWindow? {
        guard let browser, browser.isPresented else { return nil }
        return browser
    }

    private func quickPasteQuery(_ displayed: HistoryWindow.Query?, in store: HistoryStore) async -> HistoryWindow.Query? {
        if preferences.quickPasteSource == .latest { return HistoryWindow.Query(filter: .all, text: "") }
        if let displayed { return displayed }
        func resolve(lists: () -> [ClipList]) -> HistoryWindow.Query {
            let reopen = preferences.historyReopenMode
            if let previousPanel, reopen == .restore || (reopen == .unlessCopied && captureCount == previousPanel.captureCount) {
                return HistoryWindow.Query(filter: previousPanel.state.filter, text: previousPanel.state.query)
            }
            let first = previousPanel == nil
                ? preferences.initialCollection(in: lists(), hasNewCopies: captureCount > 0)
                : preferences.firstCollection(in: lists())
            return HistoryWindow.Query(filter: first, text: "")
        }

        // Built-in destinations and restored queries require no metadata.
        // Only a list-dependent choice needs to wait for the latest list IDs.
        var needsLists = false
        let immediate = resolve { needsLists = true; return [] }
        guard needsLists else { return immediate }
        let lists: [ClipList]? = await withCheckedContinuation { continuation in
            work.async { continuation.resume(returning: try? store.lists()) }
        }
        guard let lists, !Task.isCancelled else { return nil }
        return resolve { lists }
    }

    func quickPaste() {
        guard !resettingDatabase, let store, let board else { return }
        quickPasteTask?.cancel()
        let history = quickPasteHistory
        let source = preferences.quickPasteSource
        let historyQuery = history?.quickPasteQuery
        guard NSApp.modalWindow == nil, history == nil || historyQuery != nil else { return }
        cancelPasteDelivery()
        history?.discardQueuedOpeningInput()
        let mode = history?.mode
        let focusVersion = history?.keyboardFocusVersion
        let wasKey = history?.window?.isKeyWindow
        let pinnedPanel = history?.isPinnedPanel == true
        let copiesSelection = mode == .standalone
        let target: NSRunningApplication?
        if copiesSelection { target = nil }
        else if let history, !pinnedPanel { target = history.invocationTarget }
        else { target = board.currentTarget() }
        let editor = history == nil ? ClipEditorPaste.current : history?.pasteEditor
        let version = board.changeCount
        quickPasteTask = Task { @MainActor [weak self, weak history, work] in
            defer { if !Task.isCancelled { self?.quickPasteTask = nil } }
            guard await board.waitForCapture(expectedChangeCount: version), let self else { return }
            if historyQuery == nil, preferences.historyReopenMode == .unlessCopied, pendingWrites > 0 {
                await Self.waitForCaptureWrites(on: work)
                guard !Task.isCancelled, board.changeCount == version else { return }
            }
            guard let query = await quickPasteQuery(historyQuery, in: store),
                  !Task.isCancelled, board.changeCount == version else { return }
            // Pass the capture queue in order, but never run the search on it.
            // Even a rare term in a large history must leave the writer free.
            #if DEBUG
            let cancellation = onTestQuickPasteScan.map { HistorySearchCancellation(onProgress: $0) }
                ?? HistorySearchCancellation()
            #else
            let cancellation = HistorySearchCancellation()
            #endif
            let entry: ClipSummary? = await withTaskCancellationHandler {
                await withCheckedContinuation { continuation in
                    work.async { [searchQueue = self.searchQueue] in
                        searchQueue.async {
                            continuation.resume(returning: Self.query(query.filter, search: query.text, offset: 0,
                                                                      limit: 1, store: store, cancellation: cancellation).first)
                        }
                    }
                }
            } onCancel: { cancellation.cancel() }
            guard !Task.isCancelled, let entry, board.changeCount == version, preferences.quickPasteSource == source,
                  await quickPasteQuery(historyQuery, in: store) == query,
                  !Task.isCancelled, board.changeCount == version, preferences.quickPasteSource == source, NSApp.modalWindow == nil,
                  quickPasteHistory === history, history?.mode == mode, history?.quickPasteQuery == historyQuery,
                  history?.keyboardFocusVersion == focusVersion, history?.window?.isKeyWindow == wasKey,
                  (history?.isPinnedPanel == true) == pinnedPanel,
                  copiesSelection || target?.processIdentifier == board.currentTarget()?.processIdentifier else { return }
            pasteOrCopy(.quickPastePlainText, entries: [entry], into: target, expectingChangeCount: version,
                        copiesSelection: copiesSelection, quickEditor: editor)
        }
    }

    private func archive(importing: Bool, parent: NSWindow? = nil) {
        guard let store else { return }
        let panel: NSSavePanel
        if importing {
            let open = NSOpenPanel()
            open.canChooseFiles = true
            open.canChooseDirectories = false
            panel = open
        } else {
            panel = NSSavePanel()
            panel.nameFieldStringValue = uiText("Open Clipboard History.ocarchive")
        }
        panel.allowedContentTypes = [UTType(filenameExtension: "ocarchive") ?? .data]
        present(panel, parent: parent) { [weak self] url in
            self?.work.async { [weak self] in
                do {
                    if importing { try store.importArchive(from: url) }
                    else { try store.exportArchive(to: url) }
                    if importing { DispatchQueue.main.async { self?.refreshAfterImport() } }
                } catch {
                    DispatchQueue.main.async { self?.errorAlert(importing ? uiText("Could not import archive") : uiText("Could not export archive"), error) }
                }
            }
        }
    }

    private func importPasteNowHistory(parent: NSWindow? = nil) {
        guard let store else { return }
        let panel = NSOpenPanel()
        panel.title = uiText("Import from PasteNow…")
        panel.canChooseFiles = true
        panel.canChooseDirectories = false
        panel.allowsMultipleSelection = false
        panel.allowedContentTypes = [.json]
        let rulesOption = NSButton(checkboxWithTitle: uiText("Also import PasteNow exclusion rules"), target: nil, action: nil)
        rulesOption.state = .off
        rulesOption.sizeToFit()
        panel.accessoryView = rulesOption
        panel.isAccessoryViewDisclosed = true
        let collectionName = uiText("Imported from PasteNow")
        present(panel, parent: parent) { [weak self, weak parent] url in
            let importsRules = rulesOption.state == .on
            self?.work.async { [weak self, weak parent] in
                do {
                    let result = try store.importPasteNowExportSummary(from: url, collectionName: collectionName)
                    DispatchQueue.main.async { [weak self, weak parent] in
                        self?.finishPasteNowImport(result, importsRules: importsRules, parent: parent)
                    }
                } catch {
                    DispatchQueue.main.async { [weak self] in
                        self?.errorAlert(uiText("Could not import the PasteNow export"), error)
                    }
                }
            }
        }
    }

    private func exportPasteNowHistory(parent: NSWindow? = nil, collection: HistoryFilter? = nil) {
        guard let store else { return }
        let scope: PasteNowExportScope
        switch collection ?? .all {
        case .all: scope = .all
        case .pinned: scope = .pinned
        case .list(let id): scope = .list(id)
        case .today, .kind: return
        }
        let window = parent ?? browser?.window
        let panel = NSSavePanel()
        panel.title = uiText("Export for PasteNow…")
        let timestamp = DateFormatter()
        timestamp.locale = Locale(identifier: "en_US_POSIX")
        timestamp.dateFormat = "yyyy-MM-dd-HH-mm"
        panel.nameFieldStringValue = "PasteNow-Export-\(timestamp.string(from: Date())).json"
        panel.allowedContentTypes = [.json]
        let rulesOption: NSButton?
        if case .all = scope {
            let option = NSButton(checkboxWithTitle: uiText("Include PasteNow-compatible exclusion rules"),
                                  target: nil, action: nil)
            option.state = .off
            option.sizeToFit()
            panel.accessoryView = option
            rulesOption = option
        } else {
            rulesOption = nil
        }
        present(panel, parent: window) { [weak self, weak window] url in
            guard let self else { return }
            let includesRules = rulesOption?.state == .on
            let rules = includesRules ? preferences.contentExclusionRules : []
            let blockedApps = includesRules ? preferences.blockedBundleIDs : []
            let legacyPatterns = includesRules ? preferences.blockedPatterns : []
            originalDataExportQueue.async { [weak self, weak window] in
                do {
                    let exclusions: PasteNowExclusions = includesRules
                        ? ClipboardExclusionRule.pasteNowExport(rules: rules, blockedApps: blockedApps,
                                                               legacyTextPatterns: legacyPatterns)
                        : .init()
                    let summary = try store.exportPasteNow(to: url, exclusions: exclusions, scope: scope)
                    DispatchQueue.main.async { [weak self, weak window] in
                        self?.finishPasteNowExport(summary, parent: window)
                    }
                } catch {
                    DispatchQueue.main.async { [weak self, weak window] in
                        self?.errorAlert(uiText("Could not export for PasteNow"), error, parent: window)
                    }
                }
            }
        }
    }

    private func finishPasteNowExport(_ summary: PasteNowExportSummary, parent: NSWindow?) {
        let title = uiText("Exported %lld records for PasteNow", Int64(summary.recordCount))
        var details: [String] = []
        if summary.splitClipCount > 0 {
            details.append(uiText("Split %lld clips with multiple clipboard items into separate records.", Int64(summary.splitClipCount)))
        }
        if summary.additionalMembershipCount > 0 {
            details.append(uiText("Used separate records for %lld additional collection memberships.", Int64(summary.additionalMembershipCount)))
        }
        if summary.pinnedClipCount > 0 {
            details.append(uiText("Exported %lld pinned clips to the 📌 collection.", Int64(summary.pinnedClipCount)))
        }
        if summary.skippedClipCount > 0 {
            details.append(uiText("Skipped %lld unreadable clips.", Int64(summary.skippedClipCount)))
        }
        if summary.skippedSmartListCount > 0 {
            details.append(uiText("Skipped %lld smart collections with unsupported rules.", Int64(summary.skippedSmartListCount)))
        }
        if summary.smartListCount > 0 {
            details.append(uiText("PasteNow 2.44 imports new smart collections without restoring their rules."))
        }
        if summary.applicationRuleCount > 0 || summary.contentRuleCount > 0 {
            details.append(uiText("Included %lld application exclusions and %lld content exclusions.",
                                  Int64(summary.applicationRuleCount), Int64(summary.contentRuleCount)))
        }
        if summary.skippedExclusionRuleCount > 0 {
            details.append(uiText("Skipped %lld exclusion rules that could not be transferred.", Int64(summary.skippedExclusionRuleCount)))
        }
        if summary.applicationRuleCount > 0 {
            details.append(uiText("PasteNow 2.44 does not link newly imported application exclusions to their apps."))
        }
        guard !details.isEmpty else {
            showStatus(title, symbol: "checkmark.circle")
            return
        }
        let alert = NSAlert()
        alert.messageText = title
        alert.informativeText = details.joined(separator: "\n")
        alert.addButton(withTitle: uiText("OK"))
        if let parent, parent.isVisible, parent.attachedSheet == nil { alert.beginSheetModal(for: parent) }
        else {
            NSApp.activate()
            alert.runModal()
        }
    }

    private func refreshAfterImport() {
        if let store {
            preview?.refreshTitleAfterImport(in: store, on: work)
            for pinned in pinnedPreviews.values { pinned.refreshTitleAfterImport(in: store, on: work) }
        }
        refreshBrowser(collectionsChanged: true)
    }

    private func finishPasteNowImport(_ result: PasteNowImportSummary, importsRules: Bool, parent: NSWindow?) {
        refreshAfterImport()
        var parts: [String] = []
        if result.clipCount > 0 || result.smartListCount == 0 {
            parts.append(uiText("Imported %lld clips", Int64(result.clipCount)))
        }
        if result.smartListCount > 0 {
            parts.append(uiText("Imported %lld smart collections", Int64(result.smartListCount)))
        }
        if result.skippedSmartListCount > 0 {
            parts.append(uiText("Skipped %lld smart collections with unsupported rules", Int64(result.skippedSmartListCount)))
        }
        let symbol = result.skippedSmartListCount == 0 ? "checkmark.circle" : "info.circle"
        guard importsRules else {
            showStatus(parts.joined(separator: " · "), symbol: symbol)
            return
        }
        let merge = ClipboardExclusionRule.mergingPasteNow(result.exclusions, with: preferences.contentExclusionRules,
                                                           blockedApps: preferences.blockedBundleIDs)
        do {
            try preferences.setContentExclusionRules(merge.rules)
        } catch {
            showStatus(parts.joined(separator: " · "), symbol: symbol)
            errorAlert(uiText("Could not import the PasteNow exclusion rules"), error)
            return
        }
        if merge.addedCount > 0 { refreshVisibleContentRules() }
        parts.append(uiText("Added %lld exclusion rules", Int64(merge.addedCount)))
        parts.append(uiText("Skipped %lld duplicate exclusion rules", Int64(merge.duplicateCount)))
        parts.append(uiText("Skipped %lld unsupported exclusion rules", Int64(merge.skippedCount)))
        parts.append(uiText("Skipped %lld exclusion rules beyond the limit", Int64(merge.capacityCount)))
        let alert = NSAlert()
        alert.alertStyle = .informational
        alert.messageText = uiText("PasteNow Import Complete")
        alert.informativeText = parts.joined(separator: "\n")
        alert.addButton(withTitle: uiText("Done"))
        if let window = parent ?? browser?.window, window.isVisible, window.attachedSheet == nil {
            alert.beginSheetModal(for: window)
        } else if NSApp.modalWindow == nil {
            NSApp.activate()
            alert.runModal()
        } else {
            showStatus(parts.joined(separator: " · "), symbol: symbol)
        }
    }

    private enum SaveContent {
        case images(ClipPreviewLoader.ImageGroup)
        case clip(ClipboardPayload)
    }

    private func prepareSave(_ entry: ClipSummary, in store: HistoryStore) {
        guard let history = browser else { return }
        let focus = history.keyboardFocusVersion
        originalDataExportQueue.async { [weak self, weak history] in
            let result = Result<SaveContent, Error> {
                if let group = try ClipPreviewLoader.ImageGroup.indexedGroup(for: entry, in: store) {
                    return .images(group)
                }
                guard let payload = try store.payload(for: entry.id) else { throw HistoryStoreError.unreadablePayload }
                if entry.kind == .image, payload.items.count > 1 {
                    return .images(.embedded(ClipPreviewLoader.ImageGroup.images(in: payload)))
                }
                return .clip(payload)
            }
            DispatchQueue.main.async { [weak self, weak history] in
                guard let self, let history, history === self.browser, self.store === store,
                      history.window?.isVisible == true, history.window?.attachedSheet == nil,
                      history.keyboardFocusVersion == focus, history.pasteContext?.ids == [entry.id] else { return }
                switch result {
                case .success(.images(let group)): self.saveImageGroup(group)
                case .success(.clip(let payload)): self.saveToFile(entry, payload: payload)
                case .failure(let error): self.errorAlert(uiText("Could not save the clip"), error)
                }
            }
        }
    }

    private func saveImageGroup(_ group: ClipPreviewLoader.ImageGroup) {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.canCreateDirectories = true
        panel.allowsMultipleSelection = false
        panel.prompt = uiText("Save Images")
        panel.message = uiText("Save all %lld images in a new folder.", Int64(group.count))
        present(panel) { [weak self] folder in
            self?.originalDataExportQueue.async { [weak self] in
                let result = Result { try ImageGroupExport.save(group, in: folder) }
                DispatchQueue.main.async { [weak self] in
                    switch result {
                    case .success: self?.showStatus(uiText("Saved %lld images", Int64(group.count)), symbol: "folder")
                    case .failure(let error): self?.errorAlert(uiText("Could not save the clip"), error)
                    }
                }
            }
        }
    }

    private func saveToFile(_ entry: ClipSummary, payload: ClipboardPayload) {
        let panel = NSSavePanel()
        if entry.kind.canEditText {
            panel.nameFieldStringValue = uiText("Clipboard Text.txt")
            present(panel) { [weak self] url in
                self?.originalDataExportQueue.async { [weak self] in
                    do { try EditableClipText.saveText(payload, kind: entry.kind, to: url) }
                    catch {
                        DispatchQueue.main.async { self?.errorAlert(uiText("Could not save the clip"), error) }
                    }
                }
            }
            return
        }
        let data: Data
        if let image = ClipPresentation.imageRepresentation(payload) {
            data = image.data
            let ext = UTType(image.type)?.preferredFilenameExtension ?? "image"
            panel.nameFieldStringValue = uiText("Clipboard Image.%@", ext)
        } else if let text = ClipPresentation.plainText(payload) {
            panel.nameFieldStringValue = uiText("Clipboard Text.txt")
            data = Data(text.utf8)
        } else if let representation = payload.items.first?.representations.first {
            data = representation.data
            panel.nameFieldStringValue = uiText("Clipboard Clip.%@", UTType(representation.type)?.preferredFilenameExtension ?? "bin")
        } else {
            return
        }
        present(panel) { [weak self] url in
            self?.originalDataExportQueue.async { [weak self] in
                do { try data.write(to: url, options: .atomic) }
                catch { DispatchQueue.main.async { self?.errorAlert(uiText("Could not save the clip"), error) } }
            }
        }
    }

    private func exportOriginalData(for id: Int64) {
        guard let store else { return }
        let panel = NSSavePanel()
        panel.nameFieldStringValue = uiText("Clipboard Data.json")
        panel.allowedContentTypes = [.json]
        present(panel) { [weak self] url in
            self?.originalDataExportQueue.async { [weak self] in
                do {
                    if try !store.exportOriginalData(for: id, to: url) {
                        DispatchQueue.main.async {
                            self?.showStatus(uiText("Some selected clips are no longer in history"),
                                             symbol: "exclamationmark.circle")
                        }
                    }
                } catch {
                    DispatchQueue.main.async { self?.errorAlert(uiText("Could not export original data"), error) }
                }
            }
        }
    }

    private func present(_ panel: NSSavePanel, parent: NSWindow? = nil, action: @escaping (URL) -> Void) {
        let finish: (NSApplication.ModalResponse) -> Void = { [weak panel] response in
            guard response == .OK, let url = panel?.url else { return }
            action(url)
        }
        if let window = parent ?? browser?.window, window.isVisible {
            panel.beginSheetModal(for: window, completionHandler: finish)
        } else {
            NSApp.activate()
            finish(panel.runModal())
        }
    }

    private func confirm(_ title: String, detail: String = "", confirmTitle: String,
                         defaultToCancel: Bool = false, parent: NSWindow? = nil, action: @escaping () -> Void) {
        let alert = NSAlert()
        alert.messageText = title
        alert.informativeText = detail
        alert.alertStyle = .warning
        let first = alert.addButton(withTitle: defaultToCancel ? uiText("Cancel") : confirmTitle)
        let second = alert.addButton(withTitle: defaultToCancel ? confirmTitle : uiText("Cancel"))
        if defaultToCancel { second.hasDestructiveAction = true }
        func setCancelAsDefault() {
            // AppKit lays out the buttons and resets their shortcuts while presenting the alert.
            alert.window.defaultButtonCell = first.cell as? NSButtonCell
            first.keyEquivalent = "\r"
            second.keyEquivalent = ""
        }
        let confirmResponse: NSApplication.ModalResponse = defaultToCancel ? .alertSecondButtonReturn : .alertFirstButtonReturn
        let complete: (NSApplication.ModalResponse) -> Void = { response in
            if response == confirmResponse { action() }
        }
        if let parent = parent ?? browser?.window, parent.isVisible {
            guard parent.attachedSheet == nil else { return }
            alert.beginSheetModal(for: parent, completionHandler: complete)
            if defaultToCancel { setCancelAsDefault() }
        } else if NSApp.modalWindow == nil {
            if defaultToCancel {
                NSApp.activate()
                RunLoop.main.perform(inModes: [.modalPanel]) {
                    MainActor.assumeIsolated { setCancelAsDefault() }
                }
            }
            complete(alert.runModal())
        }
    }

    private func errorAlert(_ title: String, _ error: Error, parent: NSWindow? = nil) {
        let alert = NSAlert()
        alert.messageText = title
        if let storeError = error as? HistoryStoreError, case .unreadablePayload = storeError {
            alert.informativeText = uiText("An unreadable clip was hidden. Its original data remains in the database.")
            refreshBrowser()
        } else {
            alert.informativeText = error.localizedDescription
        }
        alert.alertStyle = .warning
        if let parent = parent ?? browser?.window, parent.attachedSheet == nil, parent.isVisible {
            alert.beginSheetModal(for: parent)
        } else {
            NSApp.activate()
            alert.runModal()
        }
    }

    private func clearHistoryPreviews() {
        thumbnailGeneration &+= 1
        thumbnails.removeAllObjects()
        invalidateRichTextExcerpts()
    }

    private func loadThumbnail(_ id: Int64, in history: HistoryWindow) async -> NSImage? {
        guard !Task.isCancelled, memoryPressure == .normal, let store, history.isPresented,
              !history.isHistorySuspended else { return nil }
        let key = NSNumber(value: id)
        if let cached = thumbnails.object(forKey: key) { return cached }
        let generation = thumbnailGeneration
        guard let image = await thumbnailDecoder.decode(id, in: store),
              !Task.isCancelled, thumbnailGeneration == generation, browser === history,
              history.isPresented, !history.isHistorySuspended else { return nil }
        thumbnails.setObject(image, forKey: key, cost: Int(image.size.width * image.size.height) * 4)
        return image
    }

    private func configureExcerptLoading(in history: HistoryWindow) {
        guard memoryPressure == .normal else {
            history.onLoadRichTextExcerpt = nil
            return
        }
        history.onLoadRichTextExcerpt = { [weak self, weak history] entry in
            guard let self, let history, self.browser === history else { return nil }
            return await self.loadRichTextExcerpt(for: entry, in: history)
        }
    }

    private func invalidateRichTextExcerpts(for id: Int64? = nil) {
        excerptGeneration &+= 1
        if let id { richTextExcerpts.removeObject(forKey: NSNumber(value: id)) }
        else { richTextExcerpts.removeAllObjects() }
    }

    private func loadRichTextExcerpt(for entry: ClipSummary, in history: HistoryWindow) async -> NSAttributedString? {
        guard !Task.isCancelled, memoryPressure == .normal, let store, history.isPresented, !history.isHistorySuspended,
              entry.kind == .richText || entry.kind == .link else { return nil }
        let key = NSNumber(value: entry.id)
        if let cached = richTextExcerpts.object(forKey: key) { return cached.length > 0 ? cached : nil }
        let generation = excerptGeneration
        let payload = await excerptReader.read(entry, in: store)
        guard !Task.isCancelled, generation == excerptGeneration, memoryPressure == .normal,
              browser === history, history.isPresented, !history.isHistorySuspended else { return nil }
        let excerpt = autoreleasepool { payload.flatMap(RichTextPreview.excerpt) ?? NSAttributedString() }
        richTextExcerpts.setObject(excerpt, forKey: key, cost: excerpt.length * 24)
        return excerpt.length > 0 ? excerpt : nil
    }

    private func dragItem(_ entry: ClipSummary) -> NSPasteboardWriting? {
        guard let store else { return nil }
        let writer = store.ifAvailable {
            HistoryDragGroup.writer(for: HistoryDrag.writers(for: entry, store: store))
        }
        if writer == nil {
            showStatus(uiText("Could not drag the whole selection. Try again."), symbol: "exclamationmark.circle")
        }
        return writer
    }

    private func drop(_ pasteboard: NSPasteboard, into filter: HistoryFilter, at row: Int) -> Bool {
        guard let store, let draft = MacClipboard.draft(
            from: pasteboard, maximumBytes: preferences.clipSizeLimits.maximumBytes,
            skipConcealed: preferences.skipConcealed, skipBlank: preferences.skipBlank,
            skipUniversalClipboard: preferences.skipUniversalClipboard,
            skipAutomaticallyGenerated: preferences.skipAutomaticallyGenerated,
            contentExclusions: contentExclusions, recognizesHexColors: preferences.recognizesHexColors
        ) else { return false }
        let drafts = preferences.splitCopiedFiles ? MacClipboard.splitFileDraft(draft) : [draft]
        let contentExclusions = contentExclusions
        let allowed = drafts.filter { !contentExclusions.excludes($0) && !Self.matchesLegacyExclusion($0, rules: captureRules) }
        guard !allowed.isEmpty else { return false }

        let current = browser?.filter == filter ? browser?.visibleEntries ?? [] : []
        let insertsAtRow = (0...current.count).contains(row)
        // All the nearest neighbors could themselves be in the incoming batch.
        let candidates = allowed.count + 1
        let next = insertsAtRow ? current.dropFirst(row).prefix(candidates).map(\.id) : []
        let previous = insertsAtRow ? current.prefix(row).suffix(candidates).reversed().map(\.id) : []
        let listID: Int64?
        // During an asynchronous opening the sidebar can predate a newly created
        // list. Let recordDropped validate the target inside its write transaction.
        // A drop onto a known smart list's results still goes to ordinary history.
        if case .list(let id) = filter, !cachedLists.contains(where: { $0.id == id && $0.rule != nil }) {
            listID = id
        } else {
            listID = nil
        }
        // The dragging pasteboard is valid only during the drop. Queue the
        // immutable representations with the same limits as captured clips,
        // without counting a drag as a new system clipboard change.
        let bytes = allowed.reduce(0) { $0 + $1.payload.byteCount }
        guard preferences.clipSizeLimits.canQueue(bytes: bytes, clipCount: allowed.count,
                                                  pendingWrites: pendingWrites + pendingDrops,
                                                  queuedBytes: queuedPayloadBytes) else { return false }
        pendingDrops += 1
        queuedPayloadBytes += bytes
        work.async { [weak self] in
            let result = Result<Void, Error> {
                // Annotate image files without archiving arbitrary dropped files.
                let clips = allowed.map { clip in
                    Self.annotatedFileImage(clip) { type in
                        !contentExclusions.excludesPasteboardTypes(CollectionOfOne(type))
                    }
                }
                _ = try store.recordDropped(clips, listID: listID, pinned: filter == .pinned,
                                            before: next, after: previous)
            }
            DispatchQueue.main.async { [weak self] in
                guard let self else { return }
                self.pendingDrops -= 1
                self.queuedPayloadBytes -= bytes
                guard self.store === store else { return }
                switch result {
                case .success:
                    self.refreshBrowser(collectionsChanged: true)
                    self.schedulePrune()
                case .failure(let error):
                    self.errorAlert(uiText("Could not save dropped clip"), error)
                }
            }
        }
        return true
    }

    private func seedDemo() {
        guard (try? store?.entries(limit: 1).isEmpty) == true else { return }
        let demo = [
            "Weekly notes\nReview the final copy and draft a changelog.",
            "swift build -c release",
            "Keep the release checklist handy.",
            "Measurement baseline: menu bar only",
        ]
        for line in demo.reversed() { _ = try? store?.record(Self.textDraft(line)) }
        _ = try? store?.createList(name: "Release Notes")
        _ = try? store?.createList(name: "Build Commands", rule: SmartListRule(search: "swift", kinds: [.text]))
    }
}

private extension ClipAction {
    var isMarkdown: Bool {
        if case .pasteMarkdown = self { return true }
        if case .copyMarkdown = self { return true }
        return false
    }

    var supportsDocumentSequence: Bool {
        switch self {
        case .paste, .pasteUsingTextFormat, .pasteMarkdown: return true
        default: return false
        }
    }

    var isSmartList: Bool {
        if case .newSmartList = self { return true }
        return false
    }
}
