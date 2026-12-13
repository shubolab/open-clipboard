import AppKit
import Carbon
import ClipboardCore
import OSLog
import ServiceManagement
import UniformTypeIdentifiers

@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate {
    private let preferences: AppPreferences
    private let testing: Bool
    private let simulation: Bool
    private let registersGlobalShortcuts: Bool
    private let logger = Logger(subsystem: "dev.openclipboard.app", category: "Application")
    private let work = DispatchQueue(label: "dev.openclipboard.persistence", qos: .utility)
    private let searchQueue = DispatchQueue(label: "dev.openclipboard.search", qos: .userInitiated)
    private lazy var originalDataExportQueue = DispatchQueue(label: "dev.openclipboard.original-data-export", qos: .utility)
    private var store: HistoryStore?
    private var recovery: BackgroundRecovery?
    private var startupFinished = false
    private var pendingReopen = false
    private var pendingClipLinkID: Int64?
    private var board: MacClipboard?
    private var statusItem: NSStatusItem?
    private var navigationItems: [HistoryNavigationItem] = []
    private var hotKeys: HotKey?
    private var registeredShortcuts: [ClipboardShortcut?] = []
    private var reservedPanelFallbacks: Set<ClipboardShortcut> = []
    private var isRecordingShortcut = false
    private var panelShortcutRecoveryObservation: NSKeyValueObservation?
    private var browser: HistoryWindow?
    private var previousPanel: (state: HistoryPanelSnapshot, captureCount: UInt64)?
    private var captureCount: UInt64 = 0
    private var lastRecordedClipboard: (version: Int, firstEntryID: Int64)?
    private var about: AboutWindowController?
    private var settings: PreferencesWindowController?
    private var pasteAccessGuide: PasteAccessGuide?
    private var offeringPasteAccess = false
    private var database: DatabaseWindowController?
    private var preview: ClipPreview?
    private var imageEditor: ImageMarkupController?
    private var pinnedPreviews: [Int64: ClipPreview] = [:]
    private var previewShares: [UUID: PreviewShare] = [:]
    private var retentionTimer: Timer?
    private var captureRules: [NSRegularExpression] = []
    private var contentExclusions = ClipboardExclusionMatcher([])
    private let thumbnails = NSCache<NSNumber, NSImage>()
    private let richTextExcerpts = NSCache<NSNumber, NSAttributedString>()
    private var titleRequests: [Int64: (task: Task<Void, Never>, destination: URL, capturedAt: Date)] = [:]
    private var pendingWrites = 0
    private var latestQueuedCaptureVersion: Int?
    private var queuedPayloadBytes = 0
    private var quickPasteTask: Task<Void, Never>?
    private var singlePasteTask: Task<Void, Never>?
    private var openingCaptureTask: Task<Void, Never>?
    private var openingCaptureDestination: (version: Int, application: NSRunningApplication?)?
    private var documentPaste: (id: UUID, task: Task<Void, Never>)?
    private var unavailableSecondaryShortcuts: [ClipboardShortcut] = []
    private(set) var effectivePanelShortcut: ClipboardShortcut?
    private var captureHUD: CaptureStatusHUD?
    private var memorySource: (any DispatchSourceMemoryPressure)?
    private var memoryPressure: DispatchSource.MemoryPressureEvent = .normal
    private var deleteTimer: Timer?
    private var deletedCount = 0
    private var undoIncludesHiddenClips = false
    private var boardAccessObserver: NSObjectProtocol?
    private var keyboardLayoutObserver: NSObjectProtocol?
    private var calendarObservers: [NSObjectProtocol] = []

    init(arguments: [String] = ProcessInfo.processInfo.arguments) {
        testing = arguments.contains("--test-mode")
        simulation = arguments.contains("--demo")
        registersGlobalShortcuts = !testing || arguments.contains("--test-global-shortcuts")
        if testing {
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
        let opensHistory = !testing && !simulation && !preferences.hasOpenedHistory
            && preferences.lastHistoryPanelLocation == nil
            && Self.isUnmarkedOpen(NSAppleEventManager.shared().currentAppleEvent,
                                   arguments: ProcessInfo.processInfo.arguments)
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
            guard let history = try loadHistoryStore(in: directory) else {
                NSApp.terminate(nil)
                return
            }
            try preferences.installCollections(in: history)
            store = history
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
        recovery?.onStateChange = { [weak self] in self?.settings?.refreshRecoveryControl() }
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
                self.stopMonitoringPanelShortcutRecovery()
            } else {
                self.updateShortcuts()
            }
        }
        applyPreferences()
        board?.start()
        startMemoryPressureMonitoring()
        keyboardLayoutObserver = DistributedNotificationCenter.default().addObserver(
            forName: Notification.Name(kTISNotifySelectedKeyboardInputSourceChanged as String), object: nil, queue: .main
        ) { [weak self] _ in
            MainActor.assumeIsolated { self?.updateShortcutPresentation() }
        }
        boardAccessObserver = NSWorkspace.shared.notificationCenter.addObserver(
            forName: NSWorkspace.didWakeNotification, object: nil, queue: .main
        ) { [weak self] _ in
            MainActor.assumeIsolated {
                self?.applyPreferences()
                self?.recoverHistoryShortcut()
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
        } else if requestedReopen || (testing && simulation) || (opensHistory && recovery?.isManualLaunch == true) {
            showHistory()
        }
    }

    static func isUnmarkedOpen(_ event: NSAppleEventDescriptor?, arguments: [String]) -> Bool {
        // Launch Services can send the same open event for a regular launch and for open -g.
        guard !arguments.contains("--background"), let event,
              event.eventClass == kCoreEventClass, event.eventID == kAEOpenApplication else { return false }
        let reason = event.paramDescriptor(forKeyword: keyAEPropData)?.enumCodeValue
        return reason != keyAELaunchedAsLogInItem && reason != keyAELaunchedAsServiceItem
    }

    private func loadHistoryStore(in directory: URL) throws -> HistoryStore? {
        let path = try HistoryLocation.activeURL(in: directory)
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
            return try HistoryLocation.startFresh(in: directory)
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
        browser?.automaticPasteAvailable = MacClipboard.canPostEvents
        settings?.refreshPasteAccess()
        recoverHistoryShortcut()
    }

    func applicationDidResignActive(_ notification: Notification) { browser?.applicationDidDeactivate() }

    func applicationDidChangeScreenParameters(_ notification: Notification) {
        browser?.repositionAfterDisplayChange()
    }

    func applicationWillTerminate(_ notification: Notification) {
        browser?.savePanelLocation()
        quickPasteTask?.cancel()
        cancelOpeningCapture()
        cancelPasteDelivery()
        if let boardAccessObserver { NSWorkspace.shared.notificationCenter.removeObserver(boardAccessObserver) }
        if let keyboardLayoutObserver { DistributedNotificationCenter.default().removeObserver(keyboardLayoutObserver) }
        for observer in calendarObservers { NotificationCenter.default.removeObserver(observer) }
        stopMonitoringPanelShortcutRecovery()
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

    private func makeBrowser(mode: HistoryWindow.Mode) -> HistoryWindow {
        let history = HistoryWindow(mode: mode)
        history.showsPinButton = preferences.showsPinButton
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
        history.pinnedSortMode = (try? store?.pinnedSortMode()) ?? .byTime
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
        history.setSidebarOrder(preferences.sidebarOrder)
        history.onFilter = { [store] filter, text, offset, limit in
            Self.query(filter, search: text, offset: offset, limit: limit, store: store)
        }
        history.onEndingPage = { [store] filter, text, offset, limit in
            Self.query(filter, search: text, offset: offset, limit: limit, fromEnd: true, store: store)
        }
        history.onResolveEntry = { [store] id in try? store?.entry(for: id) }
        history.onSearch = { [store, searchQueue] filter, text, cancellation, completion in
            searchQueue.async {
                let results = Self.query(filter, search: text, offset: 0, store: store, cancellation: cancellation)
                guard !cancellation.isCancelled else { return }
                DispatchQueue.main.async { completion(results) }
            }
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
        history.onQueryAll = { [store] filter, text in
            Self.query(filter, search: text, offset: 0, limit: HistoryWindow.maximumBatchSelection + 1, store: store)
        }
        history.onFilterChanged = { [weak self] filter in self?.preferences.lastHistoryFilterKey = filter.preferenceKey }
        history.onAction = { [weak self] action, entries in self?.perform(action, entries: entries) }
        history.makeActionsMenu = { [weak self] tools in self?.makeActionsMenu(historyTools: tools) ?? tools }
        history.onMemberships = { [store] ids in (try? store?.membershipCounts(for: ids)) ?? [:] }
        history.onTextListStyles = { [store] entry in
            guard entry.kind.canEditText || (entry.kind == .other && entry.text?.isEmpty == false),
                  let payload = try? store?.payload(for: entry.id) else { return [] }
            return BatchPaste.textListStyles(for: payload)
        }
        history.onThumbnail = { [weak self] entry in self?.thumbnail(for: entry) }
        history.onRichTextExcerpt = { [weak self] entry in self?.richTextExcerpt(for: entry) }
        history.adaptsRichTextInDarkMode = preferences.adaptRichTextInDarkMode
        history.resolveStyle = { [weak self] filter in self?.preferences.style(for: filter) ?? .rich }
        history.onStyleChange = { [weak self, weak history] style in
            guard let self, let history else { return }
            preferences.setStyle(style, for: history.filter)
            if history.filter == .all { settings?.refreshLayoutControl() }
        }
        history.onDrag = { [weak self] entry in self?.dragItem(entry) }
        history.onReorderEntries = { [weak self] filter, ordered in
            guard let self, let store else { return false }
            do {
                switch filter {
                case .pinned: try store.reorderPinned(ordered)
                case .list(let id): try store.reorderMemberships(ordered, listID: id)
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
                if let changedListIDs { try store.reorderLists(changedListIDs) }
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
                switch filter {
                case .pinned: try store.setPinned(true, entryIDs: entryIDs)
                case .list(let id): try store.setMembership(true, entryIDs: entryIDs, listID: id)
                default: return false
                }
                refreshBrowser()
                return true
            } catch {
                errorAlert(uiText("Open Clipboard could not complete the action"), error)
                return false
            }
        }
        history.onDismiss = { [weak self, weak history] state in
            self?.cancelOpeningCapture()
            self?.rememberHistoryPanel(state)
            self?.statusItem?.button?.highlight(false)
            self?.preview?.close()
            if history?.mode == .standalone { self?.setHistoryActivationPolicy(for: .panel) }
            DispatchQueue.main.async { [weak self, weak history] in
                if self?.browser === history, history?.isPresented == false {
                    self?.browser = nil
                    self?.thumbnails.removeAllObjects()
                    self?.richTextExcerpts.removeAllObjects()
                }
            }
        }
        return history
    }

    private func rememberHistoryPanel(_ state: HistoryPanelSnapshot?) {
        if let state { previousPanel = (state, captureCount) }
    }

    private func setHistoryActivationPolicy(for mode: HistoryWindow.Mode) {
        guard !testing else { return }
        let policy: NSApplication.ActivationPolicy = mode == .standalone ? .regular : .accessory
        if NSApp.activationPolicy() != policy { NSApp.setActivationPolicy(policy) }
    }

    private func changeHistoryPresentation(to mode: HistoryWindow.Mode) {
        if let history = browser, history.isPresented, history.mode != mode {
            quickPasteTask?.cancel()
            cancelPasteDelivery()
            let target = mode == .panel ? board?.currentTarget() : nil
            if history.switchMode(to: mode, anchor: preferredHistoryPanelAnchor) {
                history.invocationTarget = target
                statusItem?.button?.highlight(mode == .panel && history.isPresented)
                preview?.close()
            }
        } else {
            showHistory(newWindowMode: mode)
        }
    }

    private func showHistory(anchor: HistoryPanelAnchor? = nil, targetClipID: Int64? = nil,
                             newWindowMode: HistoryWindow.Mode = .panel) {
        quickPasteTask?.cancel()
        cancelPasteDelivery()
        // Remember the frontmost app before the picker takes keyboard focus.
        let target = board?.currentTarget()
        let countAtOpen = captureCount
        let clipboard = board?.refreshForHistoryOpening()
        let waitsForCapture = targetClipID == nil && clipboard.map {
            $0.capturePending || latestQueuedCaptureVersion == $0.version
        } == true

        if let history = browser, targetClipID == nil, history.isWaitingForOpeningCapture, let clipboard {
            history.invocationTarget = history.mode == .panel ? target : nil
            rebindOpeningCapture(history, version: clipboard.version, target: target)
            history.reveal()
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
        cancelOpeningCapture()
        let wasPresented = history.isPresented
        history.setMonitoring(preferences.monitorEnabled, needsAccess: board?.accessStatus == .denied)
        history.automaticPasteAvailable = MacClipboard.canPostEvents
        history.setUndoCount(deletedCount, includesHiddenClips: undoIncludesHiddenClips)
        let lists = (try? store?.lists()) ?? []
        if targetClipID != nil { preferences.showsAllCollection = true }
        history.setLists(lists, layout: preferences.collectionLayout, order: preferences.sidebarOrder)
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
        setHistoryActivationPolicy(for: history.mode)
        history.present(anchor: anchor ?? preferredHistoryPanelAnchor, lists: lists,
                        startIn: startIn, targetClipID: targetClipID, resume: resume,
                        capturedWhileClosed: closedCaptures,
                        waitsForOpeningCapture: waitsForCapture)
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
                guard let destination = self.openingCaptureDestination else { return }
                let currentVersion = board.changeCount
                if currentVersion != clipboardVersion {
                    self.rebindOpeningCapture(history, version: currentVersion, target: destination.application)
                    clipboardVersion = currentVersion
                    continue
                }
                self.openingCaptureTask = nil
                self.openingCaptureDestination = nil
                let target = destination.application
                let newCaptures = Int(min(self.captureCount &- countAtOpen, UInt64(HistoryWindow.maximumBatchSelection)))
                let copiesSelection = history.mode == .standalone
                let latest = self.lastRecordedClipboard
                let canPaste = isCurrentCopy && !board.isPaused
                    && (copiesSelection || board.currentTarget()?.processIdentifier == target?.processIdentifier)
                    && latest.map { recorded in
                        recorded.version == clipboardVersion && (try? self.store?.entry(for: recorded.firstEntryID)) != nil
                    } == true
                if let paste = history.finishOpeningCapture(
                    newCaptures: newCaptures, resetsHistory: resetsHistory, canPaste: canPaste,
                    requiresLatestSelection: checksRestoredSelection ? latest?.firstEntryID : nil,
                    onSuppressedPaste: {
                        self.showStatus(uiText("History is ready. Choose a clip again."), symbol: "info.circle")
                    }
                ) {
                    self.quickPasteTask?.cancel()
                    self.pasteOrCopy(paste.action, entries: paste.entries, into: copiesSelection ? nil : target,
                                     expectingChangeCount: clipboardVersion,
                                     copiesSelection: copiesSelection)
                }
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
        guard statusItem?.isVisible == true, let button = statusItem?.button,
              let window = button.window, window.isVisible else { return .menuBar(nil) }
        let frame = window.convertToScreen(button.convert(button.bounds, to: nil))
        return .menuBar(frame)
    }

    private func observeCalendarChanges() {
        for name in [Notification.Name.NSCalendarDayChanged, .NSSystemTimeZoneDidChange, .NSSystemClockDidChange] {
            let observer = NotificationCenter.default.addObserver(forName: name, object: nil, queue: .main) { [weak self] _ in
                MainActor.assumeIsolated {
                    self?.database?.refresh()
                    guard let self, let browser = self.browser, browser.isPresented, browser.hasDateDependentFilter else { return }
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

    private nonisolated static func query(_ filter: HistoryFilter, search: String, offset: Int, limit: Int = 81,
                                          fromEnd: Bool = false,
                                          store: HistoryStore?, cancellation: HistorySearchCancellation? = nil) -> [ClipSummary] {
        guard cancellation?.isCancelled != true, let store else { return [] }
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
            return []
        } catch {
            Logger(subsystem: "dev.openclipboard.app", category: "Application").error("Unable to query clipboard history")
            return []
        }
    }

    private struct Retention: Sendable {
        let count: Int
        let age: TimeInterval?
        let bytes: Int?

        func apply(to store: HistoryStore) throws {
            try store.prune(maxCount: count, maxAge: age, maxBytes: bytes)
        }
    }

    private var retention: Retention {
        let days = preferences.historyAgeDays
        let megabytes = preferences.historyStorageMB
        return Retention(count: preferences.historyLimit == 0 ? Int.max : preferences.historyLimit,
                         age: days == 0 ? nil : Double(days) * 86400,
                         bytes: megabytes == 0 ? nil : megabytes * 1024 * 1024)
    }

    private func schedulePrune() {
        let retention = retention
        guard let store else { return }
        work.async { [weak self, logger] in
            var appliedRetention = false
            do {
                try retention.apply(to: store)
                appliedRetention = true
                try store.maintainStorage()
            } catch {
                logger.error("Unable to prune clipboard history")
            }
            DispatchQueue.main.async { [appliedRetention] in
                if appliedRetention { self?.closeUnavailablePinnedPreviews(in: store) }
                self?.browser?.refresh()
                if self?.database?.window?.isVisible == true { self?.database?.refresh() }
            }
        }
    }

    private func applyPreferences() {
        if !preferences.fetchLinkTitles { cancelTitleRequests() }
        browser?.adaptsRichTextInDarkMode = preferences.adaptRichTextInDarkMode
        browser?.showsPinButton = preferences.showsPinButton
        preview?.setRichTextAdaptationEnabled(preferences.adaptRichTextInDarkMode)
        preview?.setWebPageLoadingAutomatically(preferences.loadWebPagesInPreview)
        for pinned in pinnedPreviews.values {
            pinned.setRichTextAdaptationEnabled(preferences.adaptRichTextInDarkMode)
            pinned.setWebPageLoadingAutomatically(preferences.loadWebPagesInPreview)
        }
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
        board?.maximumBytes = preferences.maxClipMB * 1024 * 1024
        captureRules = preferences.blockedPatterns.compactMap { try? NSRegularExpression(pattern: $0) }
        contentExclusions = ClipboardExclusionMatcher(preferences.contentExclusionRules)
        board?.contentExclusions = contentExclusions
        browser?.refresh()
        browser?.vimNavigation = preferences.vimNavigation
        updateNavigationShortcuts()
        browser?.candidatePasteModifier = preferences.candidatePasteModifier
        browser?.temporaryPlainTextModifier = preferences.temporaryPlainTextModifier
        browser?.defaultTextPasteFormat = preferences.defaultTextPasteFormat
        browser?.pastesSelection = preferences.pasteImmediately
        browser?.setMonitoring(preferences.monitorEnabled, needsAccess: board?.accessStatus == .denied)
        updateStatus()
        updateShortcuts()
        schedulePrune()
    }

    private var panelNavigationShortcuts: [PanelShortcutAction: ClipboardShortcut] {
        Dictionary(uniqueKeysWithValues: PanelShortcutAction.allCases.compactMap { action in
            preferences.panelShortcut(for: action).map { (action, $0) }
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
        let reservedFallbacks = Set(panelNavigationShortcuts.values).intersection(ClipboardShortcut.panelFallbacks)
        guard shortcuts != registeredShortcuts || reservedFallbacks != reservedPanelFallbacks else { return }
        registeredShortcuts = shortcuts
        reservedPanelFallbacks = reservedFallbacks
        let hotKeys = self.hotKeys ?? HotKey()
        self.hotKeys = hotKeys
        hotKeys.removeAll()
        let panelAction: () -> Void = { [weak self] in self?.toggleHistory() }
        let assigned = Set(otherShortcuts.compactMap { $0 }).union(reservedFallbacks)
        effectivePanelShortcut = registerPanelShortcut(panelShortcut, excluding: assigned, using: hotKeys,
                                                      action: panelAction)
        let actions: [() -> Void] = [
            { [weak self] in self?.showHistory(anchor: .pointer(NSEvent.mouseLocation)) },
            { [weak self] in self?.quickPaste() },
            { [weak self] in self?.toggleCapture() },
            { [weak self] in self?.clearCurrentClipboard() },
            { [weak self] in self?.confirmClearHistory() },
        ]
        unavailableSecondaryShortcuts.removeAll()
        for (shortcut, action) in zip(otherShortcuts, actions) {
            guard let shortcut else { continue }
            do { try hotKeys.register(shortcut, handler: action) }
            catch { unavailableSecondaryShortcuts.append(shortcut) }
        }
        updateShortcutPresentation()
        if effectivePanelShortcut != panelShortcut {
            monitorPanelShortcutRecovery()
        } else {
            stopMonitoringPanelShortcutRecovery()
        }
    }

    private var shortcutIssue: String? {
        var unavailable = unavailableSecondaryShortcuts
        if registersGlobalShortcuts, effectivePanelShortcut == nil {
            unavailable.insert(preferences.panelShortcut, at: 0)
        }
        guard !unavailable.isEmpty else { return nil }
        return uiText("Shortcut unavailable · %@", unavailable.map(\.displayLabel).joined(separator: ", "))
    }

    private func updateShortcutPresentation() {
        updateNavigationShortcuts()
        browser?.shortcutLabel = effectivePanelShortcut?.displayLabel
        settings?.setShortcutIssue(shortcutIssue, effectivePanelShortcut: effectivePanelShortcut)
        updateStatusTooltip()
    }

    private func monitorPanelShortcutRecovery() {
        guard panelShortcutRecoveryObservation == nil else { return }
        // Workspace termination notifications omit menu bar and background apps.
        panelShortcutRecoveryObservation = NSWorkspace.shared.observe(\.runningApplications) { [weak self] _, change in
            guard change.kind != .insertion else { return }
            DispatchQueue.main.async { [weak self] in self?.recoverHistoryShortcut() }
        }
    }

    private func stopMonitoringPanelShortcutRecovery() {
        panelShortcutRecoveryObservation?.invalidate()
        panelShortcutRecoveryObservation = nil
    }

    private func recoverHistoryShortcut() {
        let preferred = preferences.panelShortcut
        guard !isRecordingShortcut, effectivePanelShortcut != preferred, let hotKeys else { return }
        let open: () -> Void = { [weak self] in self?.toggleHistory() }
        if let fallback = effectivePanelShortcut {
            guard (try? hotKeys.register(preferred, handler: open)) != nil else { return }
            hotKeys.unregister(fallback)
            effectivePanelShortcut = preferred
        } else {
            let assigned = Set(registeredShortcuts.dropFirst().compactMap { $0 }).union(reservedPanelFallbacks)
            guard let recovered = registerPanelShortcut(preferred, excluding: assigned, using: hotKeys, action: open)
            else { return }
            effectivePanelShortcut = recovered
        }
        if effectivePanelShortcut == preferred { stopMonitoringPanelShortcutRecovery() }
        updateShortcutPresentation()
    }

    private func registerPanelShortcut(_ shortcut: ClipboardShortcut, excluding assigned: Set<ClipboardShortcut>,
                                       using hotKeys: HotKey, action: @escaping () -> Void) -> ClipboardShortcut? {
        do {
            try hotKeys.register(shortcut, handler: action)
            return shortcut
        } catch HotKey.RegistrationError.conflict {
            for alternative in ClipboardShortcut.panelFallbacks where alternative != shortcut && !assigned.contains(alternative) {
                if (try? hotKeys.register(alternative, handler: action)) != nil { return alternative }
            }
            return nil
        } catch {
            return nil
        }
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
        recoverHistoryShortcut()
        if action == .menu, let button = statusItem?.button {
            makeActionsMenu().popUp(positioning: nil, at: NSPoint(x: 0, y: button.bounds.maxY + 3), in: button)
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
        addLoginItems(to: menu)
        menu.addItem(.separator())
        menu.addItem(makeItem(uiText("About Open Clipboard"), #selector(openAbout)))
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
        app.submenu?.addItem(makeItem(uiText("Quit Open Clipboard"), #selector(quit), key: "q"))
        main.addItem(app)
        let edit = NSMenuItem()
        edit.submenu = NSMenu(title: uiText("Edit"))
        for (name, action, key) in [(uiText("Undo"), "undo:", "z"), (uiText("Redo"), "redo:", "Z"),
                                    (uiText("Cut"), "cut:", "x"), (uiText("Copy"), "copy:", "c"),
                                    (uiText("Paste"), "paste:", "v"), (uiText("Select All"), "selectAll:", "a")] {
            edit.submenu?.addItem(NSMenuItem(title: name, action: Selector(action), keyEquivalent: key))
        }
        if let menu = edit.submenu { HistoryDialogs.installEditorFontMenu(in: menu) }
        main.addItem(edit)
        navigationItems = HistoryNavigationItem.install(in: main)
        let windowMenu = NSMenu(title: uiText("Window"))
        windowMenu.addItem(NSMenuItem(title: uiText("Close Window"),
                                       action: #selector(NSWindow.performClose(_:)), keyEquivalent: "w"))
        windowMenu.addItem(NSMenuItem(title: uiText("Minimize"),
                                       action: #selector(NSWindow.performMiniaturize(_:)), keyEquivalent: "m"))
        let windowItem = NSMenuItem(title: windowMenu.title, action: nil, keyEquivalent: "")
        windowItem.submenu = windowMenu
        main.addItem(windowItem)
        NSApp.mainMenu = main
        NSApp.windowsMenu = windowMenu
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
        if let browser, browser.mode == .panel, browser.isPresented {
            guard !browser.isPinnedPanel, browser.window?.attachedSheet == nil else { return }
            browser.dismiss()
        } else {
            showHistory(anchor: anchor)
        }
    }

    @objc private func openSettings() {
        recoverHistoryShortcut()
        settingsController().present()
    }

    @objc private func openAbout() {
        let controller = about ?? AboutWindowController()
        controller.onClose = { [weak self] in self?.about = nil }
        about = controller
        controller.present()
        refreshUsageIfVisible()
    }

    private func refreshUsageIfVisible() {
        guard let about, about.window?.isVisible == true, let store else { return }
        work.async { [weak about, logger] in
            let statistics: HistoryUsageStatistics?
            do { statistics = try store.usageStatistics() }
            catch {
                logger.error("Unable to read clipboard usage statistics")
                statistics = nil
            }
            DispatchQueue.main.async { [weak about] in
                guard let about, about.window?.isVisible == true else { return }
                about.updateStatistics(statistics)
            }
        }
    }

    private func recordHistoryReuse(_ action: HistoryReuseAction, in store: HistoryStore) {
        let refreshesStatistics = about?.window?.isVisible == true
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
        if !testing { PreferencesWindowController.openAccessibilityPrivacySettings() }
        guard !MacClipboard.canPostEvents else { return }
        let guide = pasteAccessGuide ?? PasteAccessGuide()
        pasteAccessGuide = guide
        guide.onGrant = { [weak self] in
            self?.browser?.automaticPasteAvailable = true
            self?.settings?.refreshPasteAccess()
        }
        guide.onClose = { [weak self] in self?.pasteAccessGuide = nil }
        guide.present(followSystemSettings: !testing)
    }

    private func offerPasteAccess(returningTo target: NSRunningApplication?) {
        guard !testing, !offeringPasteAccess, !MacClipboard.canPostEvents else { return }
        if pasteAccessGuide != nil {
            openAccessibilitySettings()
            return
        }
        offeringPasteAccess = true
        defer { offeringPasteAccess = false }
        NSApp.activate()
        if PasteAccessGuide.permissionAlert().runModal() == .alertFirstButtonReturn {
            openAccessibilitySettings()
        } else if let target, !target.isTerminated, NSApp.isActive {
            NSApp.yieldActivation(to: target)
            target.activate()
        }
    }

    private func settingsController() -> PreferencesWindowController {
        let settings = self.settings ?? PreferencesWindowController(preferences: preferences, recovery: recovery)
        self.settings = settings
        settings.setShortcutIssue(shortcutIssue, effectivePanelShortcut: effectivePanelShortcut)
        settings.onReleaseNotes = { [weak self] in self?.openReleaseNotes() }
        settings.onPasteAccess = { [weak self] in self?.openAccessibilitySettings() }
        settings.onTestClipboard = { [weak self] in self?.board?.testContentExclusions() ?? .init(.unavailable) }
        return settings
    }

    @objc private func openReleaseNotes() {
        let parent = [NSApp.keyWindow, browser?.window, settings?.window, database?.window, about?.window]
            .compactMap { $0 }.first { $0.isVisible && $0.attachedSheet == nil }
        ReleaseNotes.present(relativeTo: parent)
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

    func setCaptureEnabled(_ enabled: Bool) {
        preferences.monitorEnabled = enabled
    }

    @objc private func openDatabase() {
        showDatabase(collection: nil)
    }

    private func showDatabase(collection: HistorySection?) {
        guard let store else { return }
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
        memoryPressure = level
        if level != .normal {
            thumbnails.removeAllObjects()
            richTextExcerpts.removeAllObjects()
            if let store { work.async { store.releaseCachedPages() } }
            if preferences.showMemoryPressureWarnings {
                let title = level == .critical ? uiText("System memory is critically low") : uiText("System memory is low")
                showStatus(title, symbol: "memorychip")
            }
        }
        browser?.reloadVisiblePreviews()
    }

    @objc private func inspectPasteboard() {
        guard let board else { return }
        HistoryDialogs.inspect(board.inspectionPasteboard)
    }

    private func recordEarlyExclusion(_ ruleID: UUID, clipboardVersion: Int) {
        let hits = preferences.contentExclusionHits
        let time = Date.now
        guard let lifetime = hits.lifetimes()[ruleID] else { return }
        // Keep early format/source hits in the same order as payload-based hits on the persistence queue.
        work.async { [weak self] in
            guard hits.record(ruleID: ruleID, clipboardVersion: clipboardVersion, at: time, lifetime: lifetime)
            else { return }
            DispatchQueue.main.async { [weak self] in self?.settings?.refreshVisibleContentRuleStatistics(for: [ruleID]) }
        }
    }

    private func capture(_ draft: ClipDraft, fromFinder: Bool, clipboardVersion: Int) {
        let drafts = preferences.splitCopiedFiles ? MacClipboard.splitFileDraft(draft) : [draft]
        let bytes = drafts.reduce(0) { $0 + $1.payload.byteCount }
        let maximumBytes = preferences.maxClipMB * 1024 * 1024
        let budget = max(24 * 1024 * 1024, maximumBytes)
        guard let store, pendingWrites < 8, bytes <= budget - queuedPayloadBytes else { return }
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
            var linkRecord: (id: Int64, draft: ClipDraft)?
            var appliedRetention = false
            var recordedHit: UUID?
            defer {
                DispatchQueue.main.async { [savedCount, firstRecordedID, linkRecord, appliedRetention, recordedHit] in
                    guard let self else { return }
                    self.pendingWrites -= 1
                    if self.pendingWrites == 0 { self.latestQueuedCaptureVersion = nil }
                    self.queuedPayloadBytes -= bytes
                    self.captureCount &+= UInt64(savedCount)
                    if let recordedHit { self.settings?.refreshVisibleContentRuleStatistics(for: [recordedHit]) }
                    if let firstRecordedID { self.lastRecordedClipboard = (clipboardVersion, firstRecordedID) }
                    if appliedRetention { self.closeUnavailablePinnedPreviews(in: store) }
                    if savedCount > 0, !self.testing, self.preferences.playCaptureSound {
                        PasteFeedback.playCaptureSound(self.preferences.captureTone)
                    }
                    if savedCount > 0 {
                        self.refreshUsageIfVisible()
                        self.refreshPendingRemovalStatus()
                    }
                    if let linkRecord { self.scheduleLinkTitle(for: linkRecord.draft, id: linkRecord.id) }
                    if self.pendingWrites == 0 {
                        self.browser?.refresh()
                        if self.database?.window?.isVisible == true { self.database?.refresh() }
                    }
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
                try retention.apply(to: store)
                appliedRetention = true
            } catch {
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
                guard (try? store.updateLinkTitle(title, id: id, ifTitleIs: originalTitle, capturedAt: createdAt)) == true else { return }
                DispatchQueue.main.async { self?.refreshBrowser() }
            }
        }
        titleRequests[id] = (task, destination, draft.createdAt)
    }

    private func cancelTitleRequests() {
        for request in titleRequests.values { request.task.cancel() }
        titleRequests.removeAll()
    }

    private func refreshBrowser() {
        refreshPendingRemovalStatus()
        if preferences.pinnedCollectionName == nil, (try? store?.hasPinnedClips()) == true {
            preferences.pinnedCollectionName = "📌"
        }
        if browser != nil || database?.window?.isVisible == true, let lists = try? store?.lists() {
            let layout = preferences.collectionLayout
            browser?.setLists(lists, layout: layout, order: preferences.sidebarOrder)
            if let database, database.window?.isVisible == true {
                database.pinnedListName = layout.pinnedName ?? "📌"
                database.updateCollection(browser?.sections ?? layout.sections(lists: lists, extras: false, order: []))
                database.refresh()
            }
        }
        browser?.pinnedSortMode = (try? store?.pinnedSortMode()) ?? .byTime
        browser?.refresh()
    }

    private func perform(_ action: ClipAction, entries: [ClipSummary]) {
        guard let store else { return }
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
                    target = browser.pasteTarget
                } else {
                    target = nil
                }
                pasteOrCopy(action, entries: entries, into: target, copiesSelection: copiesSelection)
            case .preview:
                if let preview {
                    preview.close()
                } else if let first, let payload = try store.payload(for: first.id) {
                    presentPreview(for: first, payload: payload, pinned: false)
                }
            case .pinnedPreview:
                guard let first else { break }
                if let existing = pinnedPreviews[first.id] {
                    if preview?.entryID == first.id { preview?.close() }
                    existing.present(relativeTo: browser?.window)
                } else if let preview, preview.entryID == first.id {
                    preview.pin()
                    pinnedPreviews[first.id]?.present(relativeTo: browser?.window)
                } else if let payload = try store.payload(for: first.id) {
                    presentPreview(for: first, payload: payload, pinned: true)
                }
            case .newText:
                try editText(listID: browser?.newTextListID)
            case .importTextFile(let target):
                importTextFile(into: target, store: store)
            case .edit:
                if let first { try editText(entry: first) }
            case .editImage:
                if entries.count == 1, let first { try editImage(entry: first, in: store) }
            case .rename:
                if let first {
                    browser?.beginTitleEditing(first) { [weak self] title in
                        self?.performStoreChange { try $0.rename(first.id, title: title) }
                    }
                }
            case .pin:
                let pin = !entries.allSatisfy(\.isPinned)
                try store.setPinned(pin, entryIDs: entries.map(\.id))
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
                if let first, let payload = try store.payload(for: first.id) { saveToFile(first, payload: payload) }
            case .exportOriginalData:
                if entries.count == 1, let first { exportOriginalData(for: first.id) }
            case .copyLink:
                if let first { _ = board?.writeText(ClipLink.url(for: first.id).absoluteString) }
            case .shareLink:
                if let first { browser?.shareLink(ClipLink.url(for: first.id)) }
            case .share:
                if entries.count == 1, let first, let browser { shareClip(first.id, in: browser) }
            case .addExclusions:
                if entries.count == 1, let first { addExclusions(for: first, in: store) }
            case .suggestExclusion(let suggestion):
                if let first, let payload = try store.payload(for: first.id) {
                    let rule = ClipboardExclusionRule.suggestion(suggestion, for: first, payload: payload)
                    if rule == nil, case .fileExtension = suggestion {
                        showStatus(uiText("This file has no extension to exclude"), symbol: "info.circle")
                        return
                    }
                    settingsController().presentContentRules(suggesting: rule)
                }
            case .excludeSourceApp:
                if let first, let bundleID = first.sourceBundleID, !bundleID.isEmpty {
                    preferences.blockedBundleIDs.insert(bundleID)
                    settings?.reflectExcludedApp(bundleID)
                    showStatus(uiText("Copies from %@ will be ignored", first.sourceApp ?? bundleID), symbol: "checkmark.circle")
                }
            case .open:
                if entries.count == 1, let first { openDestination(for: first, in: store) }
            case .revealInFinder:
                if let first, let payload = try store.payload(for: first.id) {
                    revealInFinder(payload)
                }
            case .clearMemberships:
                try store.clearMemberships(for: entries.map(\.id))
                refreshBrowser()
            case .addToList(let list):
                try store.setMembership(true, entryIDs: entries.map(\.id), listID: list)
                refreshBrowser()
            case .removeFromList(let list):
                try store.setMembership(false, entryIDs: entries.map(\.id), listID: list)
                refreshBrowser()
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
            case .restoreCollections:
                try preferences.installCollections(in: store, restoringMissing: true)
                refreshBrowser()
            case .collectionDatabase(let section):
                showDatabase(collection: section)
            case .sortListByTime(let filter):
                switch filter {
                case .pinned: try store.setPinnedSortMode(.byTime)
                case .list(let id): try store.setListSortMode(.byTime, listID: id)
                default: return
                }
                refreshBrowser()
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

    private func addExclusions(for entry: ClipSummary, in store: HistoryStore) {
        guard let history = browser else { return }
        originalDataExportQueue.async { [weak self, weak history] in
            do {
                guard let payload = try store.payload(for: entry.id) else { return }
                let types = try store.exclusionTypes(for: entry.id)
                let suggestions = QuickExclusionCandidate.candidates(for: entry, payload: payload, advertisedTypes: types)
                DispatchQueue.main.async { [weak self, weak history] in
                    guard let self, let history, history === self.browser, history.isPresented,
                          history.selectedEntries().first?.id == entry.id else { return }
                    let dialog = QuickExclusionForm().makeDialog(
                        candidates: self.preferences.availableExclusions(suggestions), appName: entry.sourceApp,
                        manage: { [weak self] in self?.settingsController().presentContentRules() }
                    ) { [weak self] selected in
                        guard let self else { return }
                        let result = try self.preferences.addExclusions(selected)
                        if let id = result.blockedApp { self.settings?.reflectExcludedApp(id) }
                        self.settings?.refreshVisibleContentRules()
                        let message = result.duplicates > 0
                            ? uiText("Added %lld rules, skipped %lld duplicates", Int64(result.added), Int64(result.duplicates))
                            : uiText("Exclusions saved")
                        self.showStatus(message, symbol: "checkmark.circle")
                    }
                    dialog.present(parent: nil)
                }
            } catch {
                DispatchQueue.main.async { [weak self] in self?.errorAlert(uiText("Could not retrieve the selected clips"), error) }
            }
        }
    }

    private func openDestination(for entry: ClipSummary, in store: HistoryStore) {
        guard HistoryItemCommand.open.action(for: entry.kind) != nil else { return }
        // File records can contain large Finder previews. Decode only on explicit
        // action and keep file system checks off the main thread.
        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            let url = (try? store.payload(for: entry.id)).flatMap {
                ClipPresentation.openDestination(for: entry.kind, in: $0)
            }
            let missing = url.map { $0.isFileURL && !FileManager.default.fileExists(atPath: $0.path) } ?? false
            DispatchQueue.main.async { [weak self] in
                guard let self else { return }
                if missing {
                    showStatus(uiText("The original files could not be found"), symbol: "exclamationmark.circle")
                    return
                }
                guard let url, NSWorkspace.shared.urlForApplication(toOpen: url) != nil,
                      testing || NSWorkspace.shared.open(url) else {
                    showStatus(uiText("Could not open this clip"), symbol: "exclamationmark.circle")
                    return
                }
            }
        }
    }

    private func revealInFinder(_ payload: ClipboardPayload) {
        let files = ClipPresentation.fileURLs(payload)
        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            let existing = files.filter { FileManager.default.fileExists(atPath: $0.path) }
            DispatchQueue.main.async { [weak self] in
                if existing.isEmpty {
                    self?.showStatus(uiText("The original files could not be found"), symbol: "exclamationmark.circle")
                } else {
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

    private func performStoreChange(_ change: (HistoryStore) throws -> Void) {
        guard let store else { return }
        do {
            try change(store)
            refreshBrowser()
        } catch {
            errorAlert(uiText("Could not update clipboard history"), error)
        }
    }

    private func editText(entry: ClipSummary? = nil, listID: Int64? = nil) throws {
        guard let store else { return }
        let payload = try entry.flatMap { try store.payload(for: $0.id) }
        if entry != nil && payload == nil { return }
        let limit = preferences.maxClipMB * 1024 * 1024
        let source = EditableClipText(payload: payload, maximumBytes: limit, allowsHTMLFormatting: true)
        var previous = source.formattedText.map(EditableClipText.plainText)
            ?? payload.flatMap(ClipPresentation.plainText) ?? entry?.text ?? ""
        if previous.isEmpty, entry?.kind == .color, let color = payload.flatMap(ColorClipPresentation.nativeColor) {
            previous = color.hexString
        }
        if previous.isEmpty, source.requiresConversion {
            previous = payload?.items.compactMap(ClipboardHTMLText.inItem).joined(separator: "\n") ?? ""
        }
        HistoryDialogs.editText(title: entry == nil ? uiText("New Text Clip") : uiText("Edit Text Clip"), initial: previous,
                                source: source, isExistingClip: entry != nil, maximumBytes: limit,
                                parent: browser?.window) { [weak self] value, format in
            let recognizesHexColors = self?.preferences.recognizesHexColors ?? false
            if let entry {
                try store.editText(value, id: entry.id, formatted: format, concealed: source.concealed,
                                   recognizesHexColors: recognizesHexColors)
                self?.richTextExcerpts.removeObject(forKey: NSNumber(value: entry.id))
                self?.refreshEditedPreviews(for: entry.id, in: store)
            } else {
                try store.recordCaptured([Self.textDraft(value, recognizesHexColors: recognizesHexColors)], listID: listID)
                self?.refreshUsageIfVisible()
            }
            self?.refreshBrowser()
            if entry != nil { self?.browser?.reloadVisiblePreviews() }
            self?.schedulePrune()
        }
    }

    private func editImage(entry: ClipSummary, in store: HistoryStore) throws {
        if let imageEditor {
            imageEditor.showWindow(nil)
            return
        }
        guard entry.kind == .image, let original = try store.payload(for: entry.id), original.items.count == 1,
              let image = ClipPresentation.imageRepresentation(original) else { throw ImageMarkupError.unsupportedImage }
        let editor = try ImageMarkupController(representation: image, maximumBytes: preferences.maxClipMB * 1_024 * 1_024)
        imageEditor = editor
        editor.present { [weak self] result in
            guard let self else { return }
            self.imageEditor = nil
            do {
                guard let edited = try result.get() else { return }
                guard try store.replaceImage(edited, id: entry.id, ifUnchanged: original) else {
                    throw ImageMarkupError.changedClip
                }
                self.thumbnails.removeObject(forKey: NSNumber(value: entry.id))
                self.refreshEditedPreviews(for: entry.id, in: store)
                self.refreshBrowser()
                self.browser?.reloadVisiblePreviews()
                self.schedulePrune()
            } catch {
                self.errorAlert(uiText("Could not save image changes"), error)
            }
        }
    }

    private nonisolated static func textDraft(_ value: String, recognizesHexColors: Bool = false,
                                              createdAt: Date = .now) -> ClipDraft {
        let representation = ClipboardRepresentation(type: NSPasteboard.PasteboardType.string.rawValue, data: Data(value.utf8))
        let color = recognizesHexColors ? ClipboardHexColor.recognized(in: value) : nil
        let title = color?.hexString ?? value.split(whereSeparator: \.isNewline).first.map { String($0.prefix(140)) }
            ?? uiText("Text")
        let payload = ClipboardPayload(items: [ClipboardItem(representations: [representation])])
        return ClipDraft(kind: color == nil ? .text : .color, title: title, text: value, sourceApp: "Open Clipboard",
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
        let maximumBytes = min(preferences.maxClipMB, 16) * 1024 * 1024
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
                                parent: browser?.window) { [weak self] name, rule in
            guard let self, let store else { return }
            let target = try preferences.saveCollection(in: store, editing: existing, name: name, rule: rule)
            refreshBrowser()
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
            performStoreChange { store in
                try self.preferences.deleteCollection(section.filter, in: store)
                if self.previousPanel?.state.filter == section.filter { self.previousPanel = nil }
            }
        }
    }

    private func presentPreview(for entry: ClipSummary, payload: ClipboardPayload, pinned: Bool) {
        let controller = ClipPreview(entry: entry, payload: payload,
                                     adaptsRichTextInDarkMode: preferences.adaptRichTextInDarkMode,
                                     loadsWebPagesAutomatically: preferences.loadWebPagesInPreview)
        controller.savedPinnedContentSize = preferences.pinnedPreviewContentSize
        controller.savedQuickContentSize = preferences.quickPreviewContentSize
        controller.onSaveQuickContentSize = { [weak self] size in self?.preferences.quickPreviewContentSize = size }
        controller.onSavePinnedContentSize = { [weak self] size in self?.preferences.pinnedPreviewContentSize = size }
        let cascade = pinnedPreviews.count
        let history = browser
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
            controller.pin()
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
            controller.onNavigate = { [weak history] offset in
                history?.moveQuickPreviewSelection(by: offset) ?? false
            }
            controller.onConfirmSelection = { [weak history] modifiers in
                history?.confirmQuickPreviewSelection(modifiers: modifiers) ?? false
            }
            history?.onPreviewSelectionChange = { [weak self] entry in
                self?.updateQuickPreview(for: entry)
            }
            preview = controller
        }
        controller.present(relativeTo: history?.window, rect: pinned ? nil : history?.previewRect(for: entry.id),
                           cascade: pinned ? cascade : 0)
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
    }

    private func copyPreviewedClip(_ preview: ClipPreview) {
        guard let store else { return }
        do {
            guard let entry = try store.entry(for: preview.entryID) else {
                preview.close()
                showStatus(uiText("Some selected clips are no longer in history"), symbol: "exclamationmark.circle")
                return
            }
            pasteOrCopy(.copyUsingTextFormat(.original), entries: [entry], into: nil, reportsCopy: true)
        } catch {
            errorAlert(uiText("Could not retrieve the selected clips"), error)
        }
    }

    private func sharePreviewedClip(_ preview: ClipPreview, from anchor: NSView) {
        let entryID = preview.entryID
        prepareShare(entryID, anchor: { [weak preview, weak anchor] in
            guard let preview, let anchor, preview.entryID == entryID,
                  anchor.window === preview.window, anchor.window?.isVisible == true else { return nil }
            return anchor
        }) { share, view in share.show(relativeTo: view) }
    }

    private func shareClip(_ id: Int64, in history: HistoryWindow) {
        prepareShare(id, anchor: { [weak history] in history?.shareAnchor(for: id) }) { [weak history] share, view in
            history?.presentShare(share, from: view)
        }
    }

    private func prepareShare(_ entryID: Int64, anchor: @escaping @MainActor () -> NSView?,
                              present: @escaping @MainActor (PreviewShare, NSView) -> Void) {
        guard let store else { return }
        let activeDirectories = Set(previewShares.values.compactMap(\.stagingDirectory))
        originalDataExportQueue.async { [weak self] in
            do {
                guard let entry = try store.entry(for: entryID) else { throw PreviewShareError.unavailable }
                guard entry.byteCount <= PreviewShareItem.maximumBytes else { throw PreviewShareError.tooLarge }
                guard let payload = try store.payload(for: entryID, maximumEncodedBytes: PreviewShareItem.maximumBytes) else {
                    throw PreviewShareError.unavailable
                }
                let item = try PreviewShareItem.prepare(entry: entry, payload: payload, keeping: activeDirectories)
                DispatchQueue.main.async { [weak self] in
                    guard let self, let view = anchor() else {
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
                    guard anchor() != nil else { return }
                    self?.errorAlert(uiText("Could not prepare this clip for sharing"), error)
                }
            }
        }
    }

    private func refreshEditedPreviews(for id: Int64, in store: HistoryStore) {
        let openPreviews = [preview, pinnedPreviews[id]].compactMap { $0 }.filter { $0.entryID == id }
        guard !openPreviews.isEmpty, let entry = try? store.entry(for: id),
              let payload = try? store.payload(for: id) else { return }
        for controller in openPreviews { controller.update(entry: entry, payload: payload) }
    }

    private func updateQuickPreview(for entry: ClipSummary?) {
        guard let preview else { return }
        guard let entry else {
            preview.close()
            return
        }
        preview.reposition(at: browser?.previewRect(for: entry.id))
        guard preview.entryID != entry.id || preview.title != entry.title else { return }
        guard let payload = try? store?.payload(for: entry.id) else {
            preview.close()
            return
        }
        preview.update(entry: entry, payload: payload)
    }

    private func pasteOrCopy(_ action: ClipAction, entries: [ClipSummary], into target: NSRunningApplication?,
                             expectingChangeCount expected: Int? = nil, copiesSelection: Bool = false,
                             reportsCopy: Bool = false) {
        guard let board, let store, !entries.isEmpty else { return }
        cancelPasteDelivery()
        let automatically = preferences.pasteImmediately
        let format = textFormat(for: action)
        let destinationBundleID = target?.bundleIdentifier?.lowercased()
        let word = destinationBundleID == "com.microsoft.word"
        let targetPID = target?.processIdentifier ?? -1
        let maySequence = !testing && entries.count > 1 && action.supportsDocumentSequence
            && targetPID > 0 && targetPID != getpid() && automatically
            && destinationBundleID != FinderImageSnapshot.finderBundleID
        let sequenceOwner = maySequence ? (expected ?? board.changeCount) : nil
        var submissionOwner = expected
        do {
            let byteBudget = max(32 * 1024 * 1024, preferences.maxClipMB * 1024 * 1024)
            guard entries.reduce(0, { $0 + $1.byteCount }) <= byteBudget else {
                let alert = NSAlert()
                alert.messageText = uiText("The selected clips are too large to copy together")
                alert.informativeText = uiText("Select fewer clips and try again.")
                if let window = browser?.window { alert.beginSheetModal(for: window) }
                else { alert.runModal() }
                return
            }
            let originals = try entries.compactMap { try store.payload(for: $0.id) }
            guard originals.count == entries.count else {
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
            if let target, let sequenceOwner,
               let mode = DocumentPasteSequence.mode(for: clips, targetBundleID: target.bundleIdentifier),
               MacClipboard.canPostEvents {
                let foreground = NSWorkspace.shared.frontmostApplication?.processIdentifier
                guard board.changeCount == sequenceOwner, !target.isTerminated,
                      foreground == target.processIdentifier || foreground == getpid() || foreground == nil else { return }
                let ranked = orderedDocumentClips(clips, entries: entries)
                let prepared = mode == .images && !word ? ranked.map { entry, payload in
                    (entry, DocumentPasteSequence.withConcreteImageTypes(payload))
                } : ranked
                let steps = documentPasteSteps(for: prepared, action: action, format: format)
                if beginDocumentPaste(steps, into: target, on: board, from: store, expecting: sequenceOwner,
                                      insertsSeparators: mode == .withSeparators) { return }
                guard board.changeCount == sequenceOwner else { return }
                submissionOwner = sequenceOwner
            }
            let payload = ClipboardPayload(items: payloads.flatMap(\.items))
            let concealed = payload.items.contains { item in
                item.representations.contains { $0.type == MacClipboard.concealedType.rawValue }
            }
            let written: Bool
            switch action {
            case .pastePath, .copyPath:
                let paths = ClipPresentation.fileURLs(payload).map(\.path)
                written = !paths.isEmpty && board.writeText(paths.joined(separator: "\n"), concealed: concealed,
                                                           expectingChangeCount: submissionOwner)
            case .copyMarkdown, .pasteMarkdown:
                let links = zip(entries, payloads).compactMap { entry, value -> String? in
                    guard let url = ClipPresentation.linkText(value) else { return nil }
                    return ClipLink.markdown(title: entry.title, destination: url)
                }
                written = links.count == entries.count && board.writeText(links.joined(separator: "\n"), concealed: concealed,
                                                                         expectingChangeCount: submissionOwner)
            case .copyTextList(let style), .pasteTextList(let style):
                guard payloads.count == 1, let source = payloads.first,
                      let text = BatchPaste.textList(source, style: style) else {
                    showStatus(uiText("Could not format the clip as a text list"), symbol: "exclamationmark.circle")
                    return
                }
                written = board.writeText(text, concealed: concealed, expectingChangeCount: submissionOwner)
            case .quickPastePlainText:
                let source = entries.first?.sourceBundleID
                let keepsFinderFormats = automatically && destinationBundleID == FinderImageSnapshot.finderBundleID
                let original = word ? DocumentPasteSequence.originalForWord(payload) : payload
                let prepared = keepsFinderFormats || entries.first?.kind == .file
                    ? original : BatchPaste.preferringPlainText(original)
                written = board.write(prepared, sourceBundleID: source, expectingChangeCount: submissionOwner)
            default:
                let usesPlainText = format == .plainText
                let formatted = if usesPlainText {
                    zip(entries, payloads).map { entry, value in
                        entry.kind.canEditText ? BatchPaste.preferringPlainText(value) : value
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
                if submissionOwner == nil || submissionOwner == board.changeCount { NSSound.beep() }
                return
            }
            recordHistoryReuse(action.isPaste && !copiesSelection && automatically ? .paste : .copy, in: store)
            if preferences.movePastedToTop {
                let now = Date.now
                for (index, entry) in entries.enumerated() {
                    try store.touch(entry.id, at: now.addingTimeInterval(-Double(index) * 0.001))
                }
                browser?.refresh()
            }
            if case .copyTextList = action {
                showStatus(uiText("Copied to Clipboard"), symbol: "doc.on.clipboard")
                return
            }
            guard action.isPaste else {
                if reportsCopy { showStatus(uiText("Copied to Clipboard"), symbol: "doc.on.clipboard") }
                return
            }
            if copiesSelection {
                showStatus(uiText("Copied to Clipboard"), symbol: "doc.on.clipboard")
                return
            }
            let picker = browser
            let pickerFocusVersion = picker?.keyboardFocusVersion
            picker?.dismissAfterPaste()
            guard !testing, let owner = board.writtenChangeCount else { return }
            singlePasteTask = Task { @MainActor [weak self, weak picker] in
                defer { if !Task.isCancelled { self?.singlePasteTask = nil } }
                let result = await board.completePaste(into: target, expectingChangeCount: owner,
                                                       automatically: automatically)
                guard !Task.isCancelled, board.changeCount == owner,
                      result == .readyForManualPaste || result == .needsPermission else { return }
                if let picker, self?.browser === picker, picker.keyboardFocusVersion == pickerFocusVersion {
                    picker.relinquishKeyboardForManualPaste()
                }
                if result == .needsPermission {
                    self?.offerPasteAccess(returningTo: target)
                    return
                }
                self?.showStatus(uiText("Copied. Press ⌘V in the destination app."), symbol: "doc.on.clipboard")
            }
        } catch {
            errorAlert(uiText("Could not retrieve the selected clips"), error)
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
        clips.map { entry, payload in
            let contents: DocumentPasteSequence.Contents
            switch action {
            case .pasteMarkdown:
                let markdown = ClipPresentation.linkText(payload).flatMap {
                    ClipLink.markdown(title: entry.title, destination: $0)
                }
                let text = markdown ?? (entry.kind == .file ? "" : BatchPaste.plainText(payload, requiringEveryItem: false) ?? "")
                let concealed = payload.items.contains { item in
                    item.representations.contains { $0.type == MacClipboard.concealedType.rawValue }
                }
                contents = .text(text, concealed: concealed)
            default:
                let asPlainText = format == .plainText && entry.kind.canEditText
                contents = .original(asPlainText ? BatchPaste.preferringPlainText(payload) : payload)
            }
            return DocumentPasteSequence.Step(entry: entry, contents: contents)
        }
    }

    private func beginDocumentPaste(_ steps: [DocumentPasteSequence.Step], into target: NSRunningApplication,
                                    on board: MacClipboard, from store: HistoryStore, expecting version: Int,
                                    insertsSeparators: Bool) -> Bool {
        guard !target.isTerminated, let first = steps.first,
              let owner = DocumentPasteSequence.write(first, to: board, expecting: version) else { return false }
        recordHistoryReuse(.paste, in: store)
        let id = UUID()
        let picker = browser
        let focusVersion = picker?.keyboardFocusVersion
        picker?.dismissAfterPaste()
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
            }, separate: insertsSeparators ? { version in
                board.postPasteSeparator(into: target, expectingChangeCount: version)
            } : nil)
            guard let self, documentPaste?.id == id else { return }
            if preferences.movePastedToTop && outcome.sentCount > 0 {
                do {
                    for (index, step) in steps.prefix(outcome.sentCount).enumerated() {
                        try store.touch(step.entry.id, at: timestamp.addingTimeInterval(-Double(index) * 0.001))
                    }
                    browser?.refresh()
                } catch {
                    logger.error("Unable to update recency after document paste")
                }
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
        singlePasteTask?.cancel()
        singlePasteTask = nil
        cancelDocumentPaste()
    }

    private func textFormat(for action: ClipAction) -> TextPasteFormat? {
        switch action {
        case .pasteUsingTextFormat(let format), .copyUsingTextFormat(let format):
            return format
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

    private var closedHistoryQuickPasteQuery: HistoryWindow.Query {
        let reopen = preferences.historyReopenMode
        if let previousPanel, reopen == .restore || (reopen == .unlessCopied && captureCount == previousPanel.captureCount) {
            return HistoryWindow.Query(filter: previousPanel.state.filter, text: previousPanel.state.query)
        }
        let first = previousPanel == nil
            ? preferences.initialCollection(in: (try? store?.lists()) ?? [], hasNewCopies: captureCount > 0)
            : preferences.firstCollection(in: (try? store?.lists()) ?? [])
        return HistoryWindow.Query(filter: first, text: "")
    }

    private func quickPaste() {
        guard let store, let board else { return }
        quickPasteTask?.cancel()
        let history = quickPasteHistory
        let historyQuery = history?.quickPasteQuery
        guard NSApp.modalWindow == nil, history == nil || historyQuery != nil else { return }
        cancelPasteDelivery()
        history?.discardQueuedOpeningInput()
        let mode = history?.mode
        let focusVersion = history?.keyboardFocusVersion
        let pinnedPanel = history?.isPinnedPanel == true
        let copiesSelection = mode == .standalone
        let target: NSRunningApplication?
        if copiesSelection { target = nil }
        else if let history, !pinnedPanel { target = history.invocationTarget }
        else { target = board.currentTarget() }
        let version = board.changeCount
        quickPasteTask = Task { @MainActor [weak self, weak history, work] in
            defer { if !Task.isCancelled { self?.quickPasteTask = nil } }
            guard await board.waitForCapture(expectedChangeCount: version), let self else { return }
            if historyQuery == nil, preferences.historyReopenMode == .unlessCopied, pendingWrites > 0 {
                await Self.waitForCaptureWrites(on: work)
                guard !Task.isCancelled, board.changeCount == version else { return }
            }
            let query = historyQuery ?? closedHistoryQuickPasteQuery
            // Query the first row after the pending capture and independently of the loaded page.
            let entry: ClipSummary? = await withCheckedContinuation { continuation in
                work.async {
                    continuation.resume(returning: Self.query(query.filter, search: query.text, offset: 0,
                                                              limit: 1, store: store).first)
                }
            }
            guard !Task.isCancelled, let entry, board.changeCount == version, NSApp.modalWindow == nil,
                  quickPasteHistory === history, history?.mode == mode, history?.quickPasteQuery == historyQuery,
                  history?.keyboardFocusVersion == focusVersion, (history?.isPinnedPanel == true) == pinnedPanel,
                  historyQuery != nil || closedHistoryQuickPasteQuery == query,
                  copiesSelection || target?.processIdentifier == board.currentTarget()?.processIdentifier else { return }
            pasteOrCopy(.quickPastePlainText, entries: [entry], into: target, expectingChangeCount: version,
                        copiesSelection: copiesSelection)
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
                    if importing { DispatchQueue.main.async { self?.refreshBrowser() } }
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

    private func finishPasteNowImport(_ result: PasteNowImportSummary, importsRules: Bool, parent: NSWindow?) {
        refreshBrowser()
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
        if merge.addedCount > 0 { settings?.refreshVisibleContentRules() }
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

    private func saveToFile(_ entry: ClipSummary, payload: ClipboardPayload) {
        let panel = NSSavePanel()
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
            do { try data.write(to: url, options: .atomic) }
            catch { self?.errorAlert(uiText("Could not save the clip"), error) }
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
                         defaultToCancel: Bool = false, action: @escaping () -> Void) {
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
        if let parent = browser?.window, parent.isVisible {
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

    private func thumbnail(for entry: ClipSummary) -> NSImage? {
        guard memoryPressure == .normal else { return nil }
        let key = NSNumber(value: entry.id)
        if let cached = thumbnails.object(forKey: key) { return cached }
        guard let payload = try? store?.payload(for: entry.id),
              let image = ClipPresentation.thumbnail(payload) else { return nil }
        thumbnails.setObject(image, forKey: key, cost: Int(image.size.width * image.size.height) * 4)
        return image
    }

    private func richTextExcerpt(for entry: ClipSummary) -> NSAttributedString? {
        let limit = RichTextPreview.maximumExcerptPayloadBytes
        guard memoryPressure == .normal, entry.byteCount <= limit else { return nil }
        let key = NSNumber(value: entry.id)
        if let cached = richTextExcerpts.object(forKey: key) { return cached.length > 0 ? cached : nil }
        let payload = try? store?.payload(for: entry.id, maximumEncodedBytes: limit)
        let excerpt = payload.flatMap(RichTextPreview.excerpt) ?? NSAttributedString()
        richTextExcerpts.setObject(excerpt, forKey: key, cost: excerpt.length * 24)
        return excerpt.length > 0 ? excerpt : nil
    }

    private func dragItem(_ entry: ClipSummary) -> NSPasteboardWriting? {
        let item = NSPasteboardItem()
        guard let payload = try? store?.payload(for: entry.id), let first = payload.items.first else { return nil }
        let prepared = FinderImageSnapshot.forClipboard(first)
        for representation in prepared.representations {
            let type = NSPasteboard.PasteboardType(representation.type)
            item.setData(representation.data, forType: type)
        }
        item.setString(String(entry.id), forType: HistoryWindow.historyEntryDragType)
        if let image = (entry.kind == .image ? ClipPresentation.imageRepresentation(payload) : prepared.missingSourceImage) {
            let type = NSPasteboard.PasteboardType(image.type)
            if !item.types.contains(type) { item.setData(image.data, forType: type) }
            if let promise = HistoryImageFilePromise(representation: image, clipID: entry.id, item: item) {
                return promise
            }
        }
        return item
    }

    private func drop(_ pasteboard: NSPasteboard, into filter: HistoryFilter, at row: Int) -> Bool {
        guard let store,
              let draft = MacClipboard.draft(from: pasteboard, maximumBytes: preferences.maxClipMB * 1024 * 1024,
                                             skipConcealed: preferences.skipConcealed, skipBlank: preferences.skipBlank,
                                             skipUniversalClipboard: preferences.skipUniversalClipboard,
                                             skipAutomaticallyGenerated: preferences.skipAutomaticallyGenerated,
                                             contentExclusions: contentExclusions,
                                             recognizesHexColors: preferences.recognizesHexColors),
              !contentExclusions.excludes(draft), !Self.matchesLegacyExclusion(draft, rules: captureRules)
        else { return false }
        let current = browser?.filter == filter ? browser?.visibleEntries ?? [] : []
        let insertsAtRow = (0...current.count).contains(row)
        let next = insertsAtRow ? current.dropFirst(row).prefix(2).map(\.id) : []
        let previous = insertsAtRow ? current.prefix(row).suffix(2).reversed().map(\.id) : []
        if draft.kind == .file {
            let contentExclusions = contentExclusions
            work.async { [weak self] in
                let annotated = Self.annotatedFileImage(draft) { type in
                    !contentExclusions.excludesPasteboardTypes(CollectionOfOne(type))
                }
                let result = Result {
                    try Self.storeDroppedClip(annotated, in: store, filter: filter, before: next, after: previous)
                }
                DispatchQueue.main.async { [weak self] in
                    if let self { _ = self.finishDrop(result) }
                }
            }
            return true
        }
        return finishDrop(Result { try Self.storeDroppedClip(draft, in: store, filter: filter, before: next, after: previous) })
    }

    private nonisolated static func storeDroppedClip(_ draft: ClipDraft, in store: HistoryStore, filter: HistoryFilter,
                                                    before next: [Int64], after previous: [Int64]) throws {
        if filter == .pinned {
            try store.recordPinned(draft, before: next.first, after: previous.first)
            return
        }
        let id = try store.record(draft)
        if case .list(let list) = filter, try store.lists().contains(where: { $0.id == list && $0.rule == nil }) {
            try store.setMembership(true, entryID: id, listID: list)
            try store.positionMembership(id, before: next.first { $0 != id }, after: previous.first { $0 != id }, listID: list)
        }
    }

    private func finishDrop(_ result: Result<Void, Error>) -> Bool {
        do {
            try result.get()
            refreshBrowser()
            schedulePrune()
            return true
        } catch {
            errorAlert(uiText("Could not save dropped clip"), error)
            return false
        }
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
    var supportsDocumentSequence: Bool {
        switch self {
        case .paste, .pasteUsingTextFormat, .pasteMarkdown: return true
        default: return false
        }
    }

    var isPaste: Bool {
        switch self {
        case .paste, .pasteUsingTextFormat, .quickPastePlainText, .pastePath, .pasteMarkdown, .pasteTextList: return true
        default: return false
        }
    }

    var isSmartList: Bool {
        if case .newSmartList = self { return true }
        return false
    }
}
