import AppKit
import Carbon

@MainActor
protocol HotKeyRegistering: AnyObject {
    func register(_ shortcut: ClipboardShortcut, handler: @escaping () -> Void) throws
    func unregister(_ shortcut: ClipboardShortcut)
    func removeAll()
}

/// Tracks failed bindings separately so recovering one shortcut never interrupts another.
@MainActor
struct GlobalShortcutBindings {
    typealias Binding = (shortcut: ClipboardShortcut, handler: () -> Void)

    private let history: Binding
    private let fallbacks: [ClipboardShortcut]
    private var pending: [Binding]
    private(set) var activeHistory: ClipboardShortcut?
    let suspended: [ClipboardShortcut]

    init(history: Binding, other: [Binding], reserved: Set<ClipboardShortcut>,
         candidateConflicts: Set<ClipboardShortcut> = [], menuConflicts: Set<ClipboardShortcut> = []) {
        self.history = history
        // Only a preference or layout change can release a protected key.
        // Retrying an unrelated registration must never take that key.
        let conflicts = candidateConflicts.union(menuConflicts)
        var seen = Set<ClipboardShortcut>()
        self.suspended = ([history.shortcut] + other.map(\.shortcut)).filter {
            conflicts.contains($0) && seen.insert($0).inserted
        }
        self.pending = other.filter { !conflicts.contains($0.shortcut) }
        let assigned = reserved.union(other.map(\.shortcut)).union(conflicts)
        var choices = ClipboardShortcut.panelFallbacks
        if conflicts.contains(history.shortcut) { choices.insert(.panelDefault, at: 0) }
        self.fallbacks = choices.filter { $0 != history.shortcut && !assigned.contains($0) }
    }

    private var historySuspended: Bool { suspended.contains(history.shortcut) }

    var needsRecovery: Bool {
        if !pending.isEmpty { return true }
        if historySuspended { return activeHistory == nil && !fallbacks.isEmpty }
        return activeHistory != history.shortcut
    }

    var unavailable: [ClipboardShortcut] {
        (activeHistory == nil && !historySuspended ? [history.shortcut] : []) + pending.map(\.shortcut)
    }

    private mutating func registerFallback(using keys: HotKeyRegistering) {
        for shortcut in fallbacks {
            if (try? keys.register(shortcut, handler: history.handler)) != nil {
                activeHistory = shortcut
                return
            }
        }
    }

    @discardableResult
    mutating func registerMissing(using keys: HotKeyRegistering) -> Bool {
        let previous = activeHistory
        let count = pending.count
        if historySuspended {
            if activeHistory == nil { registerFallback(using: keys) }
        } else if activeHistory != history.shortcut {
            do {
                try keys.register(history.shortcut, handler: history.handler)
                // Hold the working fallback until macOS accepts the requested shortcut.
                if let previous { keys.unregister(previous) }
                activeHistory = history.shortcut
            } catch HotKey.RegistrationError.conflict where activeHistory == nil {
                registerFallback(using: keys)
            } catch {
                // Retain the current registration and keep trying the other commands.
            }
        }
        pending.removeAll { binding in
            (try? keys.register(binding.shortcut, handler: binding.handler)) != nil
        }
        return activeHistory != previous || count != pending.count
    }
}

@MainActor
final class HotKey: HotKeyRegistering {
    enum RegistrationError: LocalizedError {
        case conflict
        case invalidShortcut
        case system(OSStatus)

        var errorDescription: String? {
            switch self {
            case .conflict:
                return NSLocalizedString("This shortcut is already in use.", comment: "Global shortcut error")
            case .invalidShortcut:
                return NSLocalizedString(
                    "Use a function key or add a modifier key to this shortcut.",
                    comment: "Global shortcut error"
                )
            case .system(let status):
                return String(
                    format: NSLocalizedString("macOS could not register the shortcut (%d).", comment: "Global shortcut error"),
                    status
                )
            }
        }
    }

    private struct Registration {
        let reference: EventHotKeyRef
        let identifier: UInt32
        let handler: () -> Void
    }

    private static let signature: OSType = 0x4F43_4C50 // OCLP
    private var eventHandler: EventHandlerRef?
    private var registrations: [ClipboardShortcut: Registration] = [:]
    private var nextID: UInt32 = 1

    deinit {
        for registration in registrations.values {
            UnregisterEventHotKey(registration.reference)
        }
        if let eventHandler {
            RemoveEventHandler(eventHandler)
        }
    }

    func register(_ shortcut: ClipboardShortcut, handler: @escaping () -> Void) throws {
        let modifiers = Self.carbonModifiers(from: shortcut.modifiers)
        guard modifiers != 0 || shortcut.isFunctionKey else { throw RegistrationError.invalidShortcut }
        guard registrations[shortcut] == nil else { throw RegistrationError.conflict }
        try installEventHandlerIfNeeded()

        let identifier = nextID
        nextID &+= 1
        let keyID = EventHotKeyID(signature: Self.signature, id: identifier)
        var reference: EventHotKeyRef?
        let status = RegisterEventHotKey(
            UInt32(shortcut.keyCode), modifiers, keyID, GetApplicationEventTarget(),
            UInt32(kEventHotKeyExclusive), &reference
        )
        guard status != eventHotKeyExistsErr else { throw RegistrationError.conflict }
        guard status == noErr, let reference else { throw RegistrationError.system(status) }
        registrations[shortcut] = Registration(reference: reference, identifier: identifier, handler: handler)
    }

    func unregister(_ shortcut: ClipboardShortcut) {
        guard let registration = registrations.removeValue(forKey: shortcut) else { return }
        UnregisterEventHotKey(registration.reference)
    }

    func removeAll() {
        for registration in registrations.values {
            UnregisterEventHotKey(registration.reference)
        }
        registrations.removeAll()
    }

    private func installEventHandlerIfNeeded() throws {
        guard eventHandler == nil else { return }
        var event = EventTypeSpec(eventClass: OSType(kEventClassKeyboard), eventKind: UInt32(kEventHotKeyPressed))
        let status = InstallEventHandler(
            GetApplicationEventTarget(),
            { _, event, data in
                guard let event, let data else { return OSStatus(eventNotHandledErr) }
                var hotKey = EventHotKeyID()
                let status = GetEventParameter(
                    event, EventParamName(kEventParamDirectObject), EventParamType(typeEventHotKeyID),
                    nil, MemoryLayout<EventHotKeyID>.size, nil, &hotKey
                )
                guard status == noErr else { return status }
                return MainActor.assumeIsolated {
                    let hotKeys = Unmanaged<HotKey>.fromOpaque(data).takeUnretainedValue()
                    return hotKeys.handle(hotKey)
                }
            },
            1, &event, Unmanaged.passUnretained(self).toOpaque(), &eventHandler
        )
        guard status == noErr else { throw RegistrationError.system(status) }
    }

    private func handle(_ hotKey: EventHotKeyID) -> OSStatus {
        guard hotKey.signature == Self.signature,
              let registration = registrations.values.first(where: { $0.identifier == hotKey.id }) else {
            return OSStatus(eventNotHandledErr)
        }
        registration.handler()
        return noErr
    }

    private static func carbonModifiers(from rawValue: UInt) -> UInt32 {
        let flags = NSEvent.ModifierFlags(rawValue: rawValue)
        var result: UInt32 = 0
        if flags.contains(.command) { result |= UInt32(cmdKey) }
        if flags.contains(.option) { result |= UInt32(optionKey) }
        if flags.contains(.control) { result |= UInt32(controlKey) }
        if flags.contains(.shift) { result |= UInt32(shiftKey) }
        return result
    }
}
