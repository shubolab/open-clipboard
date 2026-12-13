import AppKit
import Carbon

@MainActor
final class HotKey {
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
