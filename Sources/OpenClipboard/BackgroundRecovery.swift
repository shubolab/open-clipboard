import AppKit
import Darwin
import Foundation
import ServiceManagement

@objc private protocol RecoveryActivationProtocol {
    func confirmTakeover(reply: @escaping (Bool) -> Void)
}

private final class RecoveryActivation: NSObject, NSXPCListenerDelegate, RecoveryActivationProtocol {
    func listener(_ listener: NSXPCListener, shouldAcceptNewConnection connection: NSXPCConnection) -> Bool {
        guard connection.effectiveUserIdentifier == geteuid() else { return false }
        connection.exportedInterface = NSXPCInterface(with: RecoveryActivationProtocol.self)
        connection.exportedObject = self
        connection.resume()
        return true
    }

    func confirmTakeover(reply: @escaping (Bool) -> Void) {
        reply(true)
    }
}

@MainActor
final class BackgroundRecovery {
    enum State: Equatable {
        case unavailable
        case disabled
        case requiresApproval
        case enabled
    }

    private enum LaunchMode: Equatable {
        case manual
        case managed
        case disable(RecoveryDisableRequest)
    }

    private enum RecoveryError: LocalizedError {
        case unavailable
        case managedLaunchFailed
        case manualLaunchFailed
        case editorBusy
        case crashLoopPaused(RecoveryPause)
        case launchHistoryUnavailable

        var errorDescription: String? {
            switch self {
            case .unavailable:
                return uiText("Use the packaged Open Clipboard app to enable crash recovery.")
            case .managedLaunchFailed:
                return uiText("macOS has enabled the background item, but this Open Clipboard instance is still running manually.")
            case .manualLaunchFailed:
                return uiText("Open Clipboard could not switch back to a manually launched instance.")
            case .editorBusy:
                return uiText("Finish editing or saving your clips, then try changing crash recovery again.")
            case .crashLoopPaused(let pause):
                return pause.explanation
            case .launchHistoryUnavailable:
                return uiText("Open Clipboard could not check its restart history. Automatic recovery is paused while this copy remains open.")
            }
        }
    }

    private static let serviceName = "dev.openclipboard.app.recovery"
    private static let managedArgument = "--openclipboard-recovery-agent"
    private static let disableArgument = "--openclipboard-disable-recovery"
    private static let manualHandoffTimeout: TimeInterval = 10
    static let plistName = serviceName + ".plist"

    private let directory: URL
    private let instance: Instance
    private let launchHistory: RecoveryLaunchHistory
    private var manualMarker: ManualSessionMarker?
    private var suggestionsEnabled = false
    private let mode: LaunchMode
    private let listener: NSXPCListener?
    private let listenerDelegate: RecoveryActivation?
    private let onHandoff: () -> Void
    private var connection: NSXPCConnection?
    private var activationID: UUID?
    private var pendingDisable: RecoveryDisableRequest?
    private var disableWaitTask: Task<Void, Never>?
    private var startupError: Error?
    private var suppressResume = false
    private var lastActivationState: State?
    private var reportedActivationFailure = false
    private(set) var isTransitioning = false
    private(set) var warning: Error?
    var onError: ((Error) -> Void)?
    var onStateChange: (() -> Void)?

    private var service: SMAppService { .agent(plistName: Self.plistName) }

    var isManagedProcess: Bool { mode == .managed }
    var isManualLaunch: Bool { mode == .manual }

    var pause: RecoveryPause? {
        guard case .crashLoopPaused(let pause) = warning as? RecoveryError else { return nil }
        return pause
    }

    // Only the instance holding the database lock reaches here. A managed
    // launch or a handoff from the background service is never a cold reopen.
    func beginSession(suggestionsEnabled: Bool) -> Bool {
        self.suggestionsEnabled = suggestionsEnabled
        let marker = ManualSessionMarker(directory: directory)
        guard !isManagedProcess, suggestionsEnabled, state == .disabled else {
            try? marker.discard()
            return false
        }
        manualMarker = marker
        let interrupted = (try? marker.begin()) == true
        return interrupted && isManualLaunch
    }

    func stopSuggestions() {
        suggestionsEnabled = false
        try? manualMarker?.finish()
        manualMarker = nil
    }

    func recordPressure(_ high: Bool, on queue: DispatchQueue) {
        guard isManagedProcess else { return }
        let history = launchHistory
        queue.async { try? history.recordPressure(high) }
    }

    var canRetryRecovery: Bool {
        guard !isManagedProcess, state == .enabled, let error = warning as? RecoveryError else { return false }
        switch error {
        case .crashLoopPaused, .launchHistoryUnavailable, .managedLaunchFailed, .editorBusy: return true
        case .unavailable, .manualLaunchFailed: return false
        }
    }

    var state: State {
        let agentURL = Bundle.main.bundleURL
            .appendingPathComponent("Contents/Library/LaunchAgents", isDirectory: true)
            .appendingPathComponent(Self.plistName)
        guard FileManager.default.fileExists(atPath: agentURL.path) else { return .unavailable }
        switch service.status {
        case .enabled: return .enabled
        case .requiresApproval: return .requiresApproval
        case .notRegistered, .notFound: return .disabled
        @unknown default: return .unavailable
        }
    }

    static func start(in directory: URL, onHandoff: @escaping () -> Void) throws -> BackgroundRecovery? {
        let arguments = ProcessInfo.processInfo.arguments
        guard let mode = launchMode(arguments: arguments, in: directory) else { return nil }
        let disableRequest: RecoveryDisableRequest?
        if case .disable(let request) = mode {
            guard (try? request.acknowledge()) == true else { return nil }
            disableRequest = request
        } else {
            disableRequest = nil
        }
        let launchHistory = RecoveryLaunchHistory(directory: directory)
        // A rejected LaunchAgent exits normally without acknowledging the manual process's takeover request.
        if mode == .managed && (try? launchHistory.reserveLaunch()) != true { return nil }
        // The managed copy answers before it owns the database. The already-running copy
        // can then quit and release the lock without making two clipboard monitors active.
        let listener = mode == .managed ? NSXPCListener(machServiceName: serviceName) : nil
        let activation = listener.map { _ in RecoveryActivation() }
        listener?.delegate = activation
        listener?.resume()

        let lock: Instance?
        do {
            lock = try acquireInstance(in: directory, waiting: mode != .manual, disableRequest: disableRequest)
        } catch {
            listener?.invalidate()
            throw error
        }
        guard let lock, disableRequest?.isValid != false else {
            listener?.invalidate()
            return nil
        }
        let recovery = BackgroundRecovery(directory: directory, instance: lock, launchHistory: launchHistory, mode: mode,
                                          listener: listener, listenerDelegate: activation, onHandoff: onHandoff)
        if let disableRequest {
            do {
                try disableRequest.cancel()
                if recovery.state == .enabled || recovery.state == .requiresApproval {
                    try recovery.service.unregister()
                }
            } catch {
                recovery.startupError = error
                recovery.suppressResume = true
            }
        }
        return recovery
    }

    private init(directory: URL, instance: Instance, launchHistory: RecoveryLaunchHistory, mode: LaunchMode,
                 listener: NSXPCListener?, listenerDelegate: RecoveryActivation?, onHandoff: @escaping () -> Void) {
        self.directory = directory
        self.instance = instance
        self.launchHistory = launchHistory
        self.mode = mode
        self.listener = listener
        self.listenerDelegate = listenerDelegate
        self.onHandoff = onHandoff
    }

    deinit {
        listener?.invalidate()
        connection?.invalidate()
        disableWaitTask?.cancel()
        try? pendingDisable?.cancel()
    }

    func completeCleanExit() {
        abandonManualLaunch()
        stopSuggestions()
        guard isManagedProcess else { return }
        try? launchHistory.reset()
    }

    func resumeIfEnabled() {
        if let error = startupError, let onError {
            startupError = nil
            onError(error)
        }
        guard !isManagedProcess, !suppressResume else { return }
        let state = state
        if state != lastActivationState {
            lastActivationState = state
            reportedActivationFailure = false
            warning = nil
        }
        guard state == .enabled, !isTransitioning, connection == nil, !reportedActivationFailure else { return }
        if let guardError = launchGuardError() {
            reportActivationFailure(guardError)
            return
        }
        guard canHandOffToManagedLaunch() else { return }
        let attempt = UUID()
        let connection = NSXPCConnection(machServiceName: Self.serviceName)
        connection.remoteObjectInterface = NSXPCInterface(with: RecoveryActivationProtocol.self)
        self.connection = connection
        activationID = attempt
        connection.resume()

        let proxy = connection.remoteObjectProxyWithErrorHandler { [weak self] _ in
            DispatchQueue.main.async { self?.completeActivation(attempt, confirmed: false) }
        } as? RecoveryActivationProtocol
        proxy?.confirmTakeover { [weak self] confirmed in
            DispatchQueue.main.async { self?.completeActivation(attempt, confirmed: confirmed) }
        }
        DispatchQueue.main.asyncAfter(deadline: .now() + 20) { [weak self] in
            self?.completeActivation(attempt, confirmed: false)
        }
    }

    private func completeActivation(_ attempt: UUID, confirmed: Bool) {
        guard activationID == attempt else { return }
        activationID = nil
        connection?.invalidate()
        connection = nil
        guard state == .enabled else { return }
        if confirmed {
            guard canHandOffToManagedLaunch() else { return }
            reportedActivationFailure = false
            warning = nil
            onHandoff()
        } else {
            reportActivationFailure(launchGuardError() ?? .managedLaunchFailed)
        }
    }

    private func launchGuardError() -> RecoveryError? {
        do {
            return try launchHistory.pause().map(RecoveryError.crashLoopPaused)
        } catch {
            return .launchHistoryUnavailable
        }
    }

    private func reportActivationFailure(_ error: RecoveryError) {
        guard !reportedActivationFailure else { return }
        reportedActivationFailure = true
        warning = error
        onError?(error)
        onStateChange?()
    }

    private func canHandOffToManagedLaunch() -> Bool {
        guard ClipboardDialog.blocksRecoveryHandoff else { return true }
        // Wait for an explicit retry, even if the editor closes before the
        // next activation notification.
        reportActivationFailure(.editorBusy)
        return false
    }

    func setEnabled(_ enabled: Bool) throws {
        guard state != .unavailable else { throw RecoveryError.unavailable }
        guard !isTransitioning else { return }
        activationID = nil
        connection?.invalidate()
        connection = nil
        // Failed retries must leave the saved reason and retry button
        // available. Only clear the previous warning after a successful change.
        if enabled {
            if !isManagedProcess {
                if reportedActivationFailure && ClipboardDialog.blocksRecoveryHandoff {
                    throw RecoveryError.editorBusy
                }
                guard canHandOffToManagedLaunch() else { return }
                try launchHistory.reset()
            }
            if state == .disabled {
                do {
                    try service.register()
                } catch {
                    // macOS may register the item and then report that approval is pending.
                    guard state == .requiresApproval else { throw error }
                }
            }
        } else if state != .disabled {
            if mode == .managed {
                try handOffToManualLaunch()
            } else {
                try service.unregister()
                if manualMarker == nil { _ = beginSession(suggestionsEnabled: suggestionsEnabled) }
            }
        }
        reportedActivationFailure = false
        warning = nil
        if enabled {
            suppressResume = false
            resumeIfEnabled()
        }
        onStateChange?()
    }

    func openApprovalSettings() {
        SMAppService.openSystemSettingsLoginItems()
    }

    func prepareManualLaunch() throws -> RecoveryDisableRequest {
        guard !isTransitioning else { throw RecoveryError.manualLaunchFailed }
        guard !ClipboardDialog.blocksRecoveryHandoff else { throw RecoveryError.editorBusy }
        let request = RecoveryDisableRequest(directory: directory, token: UUID())
        try request.create()
        pendingDisable = request
        isTransitioning = true
        return request
    }

    private func handOffToManualLaunch() throws {
        let request = try prepareManualLaunch()
        let launch = Process()
        launch.executableURL = URL(fileURLWithPath: "/usr/bin/open")
        launch.arguments = ["-n", "-g", Bundle.main.bundleURL.path, "--args", Self.disableArgument, request.token.uuidString]
        launch.terminationHandler = { [weak self] result in
            guard result.terminationReason != .exit || result.terminationStatus != 0 else { return }
            DispatchQueue.main.async { self?.failManualLaunch(request) }
        }
        do {
            try launch.run()
        } catch {
            abandonManualLaunch()
            throw error
        }
        let deadline = ProcessInfo.processInfo.systemUptime + Self.manualHandoffTimeout
        disableWaitTask = Task { @MainActor [weak self] in
            // "open" only submits a launch request. Wait for the replacement itself
            // while this process still owns the history database.
            while !Task.isCancelled, ProcessInfo.processInfo.systemUptime < deadline {
                guard self?.pendingDisable == request else { return }
                if request.acknowledgedProcess != nil {
                    self?.confirmManualLaunch(request)
                    return
                }
                do { try await Task.sleep(for: .milliseconds(100)) }
                catch { return }
            }
            self?.failManualLaunch(request)
        }
    }

    func confirmManualLaunch(_ request: RecoveryDisableRequest) {
        guard pendingDisable == request else { return }
        // An editor may have changed while the replacement was launching.
        guard !ClipboardDialog.blocksRecoveryHandoff else {
            failManualLaunch(request, reason: .editorBusy)
            return
        }
        // The replacement consumes the request after this process releases its lock.
        pendingDisable = nil
        disableWaitTask = nil
        onHandoff()
    }

    private func failManualLaunch(_ request: RecoveryDisableRequest, reason: RecoveryError = .manualLaunchFailed) {
        guard pendingDisable == request else { return }
        abandonManualLaunch()
        warning = reason
        onError?(reason)
        onStateChange?()
    }

    private func abandonManualLaunch() {
        disableWaitTask?.cancel()
        disableWaitTask = nil
        try? pendingDisable?.cancel()
        pendingDisable = nil
        isTransitioning = false
    }

    private static func launchMode(arguments: [String], in directory: URL) -> LaunchMode? {
        if arguments.contains(managedArgument) { return .managed }
        guard let index = arguments.firstIndex(of: disableArgument) else { return .manual }
        guard let rawToken = arguments.dropFirst(index + 1).first, let token = UUID(uuidString: rawToken)
        else { return nil }
        let request = RecoveryDisableRequest(directory: directory, token: token)
        return request.isValid ? .disable(request) : nil
    }

    private static func acquireInstance(in directory: URL, waiting: Bool,
                                        disableRequest: RecoveryDisableRequest?) throws -> Instance? {
        let url = directory.appendingPathComponent(".application.lock")
        let deadline = ProcessInfo.processInfo.systemUptime + 30
        repeat {
            guard disableRequest?.isValid != false else { return nil }
            if let instance = try Instance(locking: url) { return instance }
            if !waiting { return nil }
            Thread.sleep(forTimeInterval: 0.10)
        } while ProcessInfo.processInfo.systemUptime < deadline
        return nil
    }

    final class Instance {
        private let descriptor: Int32

        init?(locking url: URL) throws {
            let fd = url.withUnsafeFileSystemRepresentation { path -> Int32 in
                guard let path else { return -1 }
                return Darwin.open(path, O_CREAT | O_RDWR | O_CLOEXEC | O_NOFOLLOW, 0o600)
            }
            guard fd >= 0 else { throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO) }
            if flock(fd, LOCK_EX | LOCK_NB) != 0 {
                let failure = errno
                Darwin.close(fd)
                if failure == EWOULDBLOCK { return nil }
                throw POSIXError(POSIXErrorCode(rawValue: failure) ?? .EIO)
            }
            descriptor = fd
        }

        deinit { Darwin.close(descriptor) }
    }
}

struct RecoveryLaunchHistory {
    private struct Ledger: Codable {
        var recent: [Date] = []
        var suspended = false
        // Optional for compatibility with the original two-field file.
        var activeSession: UUID?
        var pressuredLaunches: [Date]?
        var pause: RecoveryPause?
    }

    static let rapidLimit = 3
    static let hourlyLimit = 8
    static let lowDiskThreshold: Int64 = 256 * 1_024 * 1_024
    private static let maximumFileBytes = 4_096
    private let directory: URL
    private let session = UUID()

    init(directory: URL) {
        self.directory = directory
    }

    private var file: URL { directory.appendingPathComponent(".recovery-launch-history") }
    private var lock: URL { directory.appendingPathComponent(".recovery-launch-history.lock") }

    private static func availableSpace(_ url: URL) -> Int64? {
        (try? url.resourceValues(forKeys: [.volumeAvailableCapacityForImportantUsageKey]))?
            .volumeAvailableCapacityForImportantUsage
    }

    func reserveLaunch(at now: Date = .now, availableBytes: (URL) -> Int64? = Self.availableSpace) throws -> Bool {
        try withLock {
            var ledger = try load()
            guard !ledger.suspended else { return false }
            ledger.recent = ledger.recent.filter { (0..<3_600).contains(now.timeIntervalSince($0)) }
            ledger.pressuredLaunches = ledger.pressuredLaunches?.filter { ledger.recent.contains($0) }
            let rapid = ledger.recent.filter { now.timeIntervalSince($0) < 120 }
            if rapid.count >= Self.rapidLimit || ledger.recent.count >= Self.hourlyLimit {
                let isRapid = rapid.count >= Self.rapidLimit
                let counted = isRapid ? rapid : ledger.recent
                let pressure = ledger.pressuredLaunches?.contains(where: { counted.contains($0) }) == true
                // Sample only at suspension. Keep the value even if the user
                // frees disk space before manually reopening the app.
                let lowDisk = availableBytes(directory).flatMap { (0..<Self.lowDiskThreshold).contains($0) ? $0 : nil }
                ledger.pause = RecoveryPause(reason: isRapid ? .rapid : .hourly,
                                             memoryPressure: pressure, lowDiskBytes: lowDisk)
                ledger.suspended = true
                ledger.activeSession = nil
                try save(ledger)
                return false
            }
            ledger.recent.append(now)
            ledger.activeSession = session
            try save(ledger)
            return true
        }
    }

    func recordPressure(_ high: Bool) throws {
        try withLock {
            var ledger = try load()
            guard !ledger.suspended, ledger.activeSession == session, let launch = ledger.recent.last else { return }
            var flagged = ledger.pressuredLaunches ?? []
            guard flagged.contains(launch) != high else { return }
            if high { flagged.append(launch) } else { flagged.removeAll { $0 == launch } }
            ledger.pressuredLaunches = flagged.isEmpty ? nil : flagged
            try save(ledger)
        }
    }

    func pause() throws -> RecoveryPause? {
        try withLock {
            let ledger = try load()
            guard ledger.suspended else { return nil }
            return ledger.pause ?? RecoveryPause(reason: .rapid, memoryPressure: false, lowDiskBytes: nil)
        }
    }

    func reset() throws {
        try withLock {
            do {
                try FileManager.default.removeItem(at: file)
            } catch let error as CocoaError where error.code == .fileNoSuchFile {
                return
            }
        }
    }

    private func withLock<Result>(_ body: () throws -> Result) throws -> Result {
        guard let held = try BackgroundRecovery.Instance(locking: lock) else { throw POSIXError(.EWOULDBLOCK) }
        return try withExtendedLifetime(held, body)
    }

    private func load() throws -> Ledger {
        let descriptor = file.withUnsafeFileSystemRepresentation { path -> Int32 in
            guard let path else { return -1 }
            return Darwin.open(path, O_RDONLY | O_CLOEXEC | O_NOFOLLOW | O_NONBLOCK)
        }
        if descriptor < 0 {
            let failure = errno
            if failure == ENOENT { return Ledger() }
            throw POSIXError(POSIXErrorCode(rawValue: failure) ?? .EIO)
        }
        let handle = FileHandle(fileDescriptor: descriptor, closeOnDealloc: true)
        guard let bytes = try handle.read(upToCount: Self.maximumFileBytes + 1),
              bytes.count <= Self.maximumFileBytes else { throw CocoaError(.fileReadCorruptFile) }
        return try JSONDecoder().decode(Ledger.self, from: bytes)
    }

    private func save(_ ledger: Ledger) throws {
        try JSONEncoder().encode(ledger).write(to: file, options: .atomic)
    }
}
