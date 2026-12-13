import AppKit
import Carbon
import ClipboardCore
import UniformTypeIdentifiers

func settingsText(_ english: String, _ arguments: CVarArg...) -> String {
    let localized = NSLocalizedString(english, tableName: "Settings", value: english, comment: "")
    guard !arguments.isEmpty else { return localized }
    return String(format: localized, locale: .current, arguments: arguments)
}

struct KeyboardLayout {
    private static let commandModifier = UInt32(cmdKey >> 8)
    private let data: CFData
    private let keyboardType: UInt32

    init?(inputSource: TISInputSource) {
        guard let property = TISGetInputSourceProperty(inputSource, kTISPropertyUnicodeKeyLayoutData) else { return nil }
        let data = Unmanaged<CFData>.fromOpaque(property).takeUnretainedValue()
        guard CFDataGetLength(data) >= MemoryLayout<UCKeyboardLayout>.size else { return nil }
        self.data = data
        keyboardType = UInt32(LMGetKbdType())
    }

    static var current: Self? {
        if let source = TISCopyCurrentKeyboardLayoutInputSource()?.takeRetainedValue(),
           let layout = Self(inputSource: source) {
            return layout
        }
        guard let source = TISCopyCurrentASCIICapableKeyboardLayoutInputSource()?.takeRetainedValue() else { return nil }
        return Self(inputSource: source)
    }

    func displayLabel(for keyCode: UInt16, includesCommand: Bool) -> String? {
        withLayout { layout in
            if includesCommand, let label = displayKey(keyCode, modifiers: Self.commandModifier, in: layout) {
                return label
            }
            return displayKey(keyCode, modifiers: 0, in: layout)
        }
    }

    var commandVKeyCode: UInt16? {
        withLayout { layout in
            for keyCode in UInt16(0)..<UInt16(128) {
                var deadKeyState: UInt32 = 0
                var length = 0
                var character: UniChar = 0
                let status = UCKeyTranslate(layout, keyCode, UInt16(kUCKeyActionDown), Self.commandModifier,
                                            keyboardType, OptionBits(kUCKeyTranslateNoDeadKeysMask),
                                            &deadKeyState, 1, &length, &character)
                if status == noErr, length == 1, character == 118 || character == 86 { return keyCode }
            }
            return nil
        }
    }

    private func displayKey(_ keyCode: UInt16, modifiers: UInt32, in layout: UnsafePointer<UCKeyboardLayout>) -> String? {
        var deadKeyState: UInt32 = 0
        var length = 0
        var characters = [UniChar](repeating: 0, count: 8)
        let status = UCKeyTranslate(layout, keyCode, UInt16(kUCKeyActionDisplay), modifiers,
                                    keyboardType, OptionBits(kUCKeyTranslateNoDeadKeysMask),
                                    &deadKeyState, characters.count, &length, &characters)
        guard status == noErr, length > 0 else { return nil }
        return String(decoding: characters.prefix(length), as: UTF16.self).uppercased()
    }

    private func withLayout<Result>(_ read: (UnsafePointer<UCKeyboardLayout>) -> Result?) -> Result? {
        guard let bytes = CFDataGetBytePtr(data) else { return nil }
        return withExtendedLifetime(data) {
            bytes.withMemoryRebound(to: UCKeyboardLayout.self, capacity: 1, read)
        }
    }
}

struct ClipboardShortcut: Codable, Hashable {
    var keyCode: UInt16
    var modifiers: UInt

    static let panelDefault = Self(
        keyCode: UInt16(kVK_ANSI_V), modifiers: NSEvent.ModifierFlags([.command, .shift]).rawValue
    )
    static let panelFallbacks = [
        Self(keyCode: UInt16(kVK_ANSI_V), modifiers: NSEvent.ModifierFlags([.control, .option, .command]).rawValue),
        Self(keyCode: UInt16(kVK_ANSI_V), modifiers: NSEvent.ModifierFlags([.control, .shift, .command]).rawValue),
        Self(keyCode: UInt16(kVK_ANSI_V), modifiers: NSEvent.ModifierFlags([.control, .option, .shift, .command]).rawValue)
    ]
    static let candidateDigits: [UInt16: Int] = [
        UInt16(kVK_ANSI_1): 1, UInt16(kVK_ANSI_2): 2, UInt16(kVK_ANSI_3): 3, UInt16(kVK_ANSI_4): 4,
        UInt16(kVK_ANSI_5): 5, UInt16(kVK_ANSI_6): 6, UInt16(kVK_ANSI_7): 7, UInt16(kVK_ANSI_8): 8,
        UInt16(kVK_ANSI_9): 9, UInt16(kVK_ANSI_0): 0,
        UInt16(kVK_ANSI_Keypad1): 1, UInt16(kVK_ANSI_Keypad2): 2, UInt16(kVK_ANSI_Keypad3): 3,
        UInt16(kVK_ANSI_Keypad4): 4, UInt16(kVK_ANSI_Keypad5): 5, UInt16(kVK_ANSI_Keypad6): 6,
        UInt16(kVK_ANSI_Keypad7): 7, UInt16(kVK_ANSI_Keypad8): 8, UInt16(kVK_ANSI_Keypad9): 9,
        UInt16(kVK_ANSI_Keypad0): 0
    ]

    var displayLabel: String {
        let flags = NSEvent.ModifierFlags(rawValue: modifiers)
        let symbols: [(NSEvent.ModifierFlags, String)] = [
            (.control, "⌃"), (.option, "⌥"), (.shift, "⇧"), (.command, "⌘")
        ]
        return symbols.filter { flags.contains($0.0) }.map(\.1).joined() + keyLabel(includesCommand: flags.contains(.command))
    }

    var isFunctionKey: Bool {
        Self.specialKeys[Int(keyCode)]?.hasPrefix("F") ?? false
    }

    var isReservedInHistoryPanel: Bool {
        if [kVK_Return, kVK_ANSI_KeypadEnter, kVK_Escape].contains(Int(keyCode)) { return true }
        let flags = NSEvent.ModifierFlags(rawValue: modifiers)
        let modifierCount = modifiers.nonzeroBitCount
        if (1...2).contains(modifierCount),
           Self.candidateDigits[keyCode] != nil || Int(keyLabel(includesCommand: false)).map({ (0...9).contains($0) }) == true {
            return true
        }
        guard flags.contains(.command) else { return false }
        if flags == .command, [kVK_LeftArrow, kVK_RightArrow, kVK_UpArrow, kVK_DownArrow].contains(Int(keyCode)) {
            return true
        }
        let standardCommandKeys = ["X", "C", "V", "A", "Z", "F", "S", "E", "T", "O", "N", ",", "/"]
        let commandLabel = keyLabel(includesCommand: true)
        if flags == .command, standardCommandKeys.contains(commandLabel) { return true }
        return modifierCount <= 2 && commandLabel == "C"
    }

    private func keyLabel(includesCommand: Bool) -> String {
        if let label = Self.specialKeys[Int(keyCode)] { return label }
        return KeyboardLayout.current?.displayLabel(for: keyCode, includesCommand: includesCommand)
            ?? settingsText("Key %d", Int32(keyCode))
    }

    private static let specialKeys: [Int: String] = [
        kVK_Return: "↩", kVK_Tab: "⇥", kVK_Space: settingsText("Space"),
        kVK_Delete: "⌫", kVK_ForwardDelete: "⌦", kVK_Escape: "⎋",
        kVK_LeftArrow: "←", kVK_RightArrow: "→", kVK_UpArrow: "↑", kVK_DownArrow: "↓",
        kVK_Home: "↖", kVK_End: "↘", kVK_PageUp: "⇞", kVK_PageDown: "⇟", kVK_ANSI_KeypadEnter: "⌤",
        kVK_F1: "F1", kVK_F2: "F2", kVK_F3: "F3", kVK_F4: "F4", kVK_F5: "F5",
        kVK_F6: "F6", kVK_F7: "F7", kVK_F8: "F8", kVK_F9: "F9", kVK_F10: "F10",
        kVK_F11: "F11", kVK_F12: "F12", kVK_F13: "F13", kVK_F14: "F14", kVK_F15: "F15",
        kVK_F16: "F16", kVK_F17: "F17", kVK_F18: "F18", kVK_F19: "F19", kVK_F20: "F20"
    ]

    static func recorded(from event: NSEvent) -> Self? {
        let flags = event.modifierFlags.intersection([.command, .control, .option, .shift])
        let hasModifiers = !flags.intersection([.command, .control, .option]).isEmpty
        let shortcut = Self(keyCode: event.keyCode, modifiers: flags.rawValue)
        return hasModifiers || shortcut.isFunctionKey ? shortcut : nil
    }
}

enum PanelShortcutAction: String, CaseIterable {
    case previousCollection, nextCollection, jumpToCollection, resetHistory

    var title: String {
        switch self {
        case .previousCollection: return settingsText("Select previous collection")
        case .nextCollection: return settingsText("Select next collection")
        case .jumpToCollection: return settingsText("Select a collection quickly")
        case .resetHistory: return settingsText("Reset history view")
        }
    }

    var defaultShortcut: ClipboardShortcut? {
        switch self {
        case .previousCollection: return shortcut(kVK_ANSI_LeftBracket, [.command, .shift])
        case .nextCollection: return shortcut(kVK_ANSI_RightBracket, [.command, .shift])
        case .jumpToCollection: return nil
        case .resetHistory: return shortcut(kVK_ANSI_R, .command)
        }
    }

    var legacyShortcut: ClipboardShortcut? {
        switch self {
        case .previousCollection: return shortcut(kVK_Tab, [.control, .shift])
        case .nextCollection: return shortcut(kVK_Tab, .control)
        case .jumpToCollection, .resetHistory: return nil
        }
    }

    fileprivate var defaultsKey: String { "panelLocalShortcut." + rawValue }

    private func shortcut(_ key: Int, _ flags: NSEvent.ModifierFlags) -> ClipboardShortcut {
        ClipboardShortcut(keyCode: UInt16(key), modifiers: flags.rawValue)
    }
}

enum HistoryPanelStyle: String, CaseIterable {
    case compact, rich, grid

    var title: String {
        switch self {
        case .compact: return settingsText("Plain List")
        case .rich: return settingsText("Rich List")
        case .grid: return settingsText("Grid View")
        }
    }

    var symbol: String {
        switch self {
        case .compact: return "list.dash"
        case .rich: return "text.badge.star"
        case .grid: return "square.grid.2x2"
        }
    }
}

enum CandidatePasteModifier: String, CaseIterable {
    case command, option, control, shift

    var flags: NSEvent.ModifierFlags {
        switch self {
        case .command: return .command
        case .option: return .option
        case .control: return .control
        case .shift: return .shift
        }
    }

    var symbol: String {
        switch self {
        case .command: return "⌘"
        case .option: return "⌥"
        case .control: return "⌃"
        case .shift: return "⇧"
        }
    }

    var title: String {
        switch self {
        case .command: return settingsText("⌘ Command")
        case .option: return settingsText("⌥ Option")
        case .control: return settingsText("⌃ Control")
        case .shift: return settingsText("⇧ Shift")
        }
    }
}

enum TextPasteFormat: String, CaseIterable {
    case original, plainText

    var toggled: Self { self == .original ? .plainText : .original }

    var title: String {
        switch self {
        case .original: return settingsText("Original format")
        case .plainText: return settingsText("Plain text")
        }
    }
}

enum TemporaryPlainTextModifier: String, CaseIterable {
    case off, option, control, shift, command

    static let defaultValue = Self.option

    var flags: NSEvent.ModifierFlags {
        switch self {
        case .off: return []
        case .option: return .option
        case .control: return .control
        case .shift: return .shift
        case .command: return .command
        }
    }

    var title: String {
        switch self {
        case .off: return settingsText("Off")
        case .option: return settingsText("⌥ Option")
        case .control: return settingsText("⌃ Control")
        case .shift: return settingsText("⇧ Shift")
        case .command: return settingsText("⌘ Command")
        }
    }

    func isHeld(in modifiers: NSEvent.ModifierFlags) -> Bool {
        self != .off && modifiers.contains(flags)
    }
}

enum HistoryReopenMode: String, CaseIterable {
    case unlessCopied, reset, restore

    var title: String {
        switch self {
        case .unlessCopied: return settingsText("Reset when there are new clips")
        case .reset: return settingsText("Always reset to the default view")
        case .restore: return settingsText("Keep the previous view")
        }
    }

    var explanation: String {
        switch self {
        case .unlessCopied: return settingsText("Scroll to the top and exit search when there are new clips.")
        case .reset: return settingsText("Always scroll to the top and exit search.")
        case .restore: return settingsText("Keep the search and scroll position.")
        }
    }
}

enum ClipboardPollingInterval: String, CaseIterable {
    case veryFrequent, frequent, normal, adaptive

    static let defaultValue = Self.frequent

    var seconds: TimeInterval? {
        switch self {
        case .veryFrequent: return 0.1
        case .frequent: return 0.5
        case .normal: return 1
        case .adaptive: return nil
        }
    }

    var title: String {
        switch self {
        case .veryFrequent: return settingsText("Very Frequent (0.1 Seconds)")
        case .frequent: return settingsText("Frequent (0.5 Seconds)")
        case .normal: return settingsText("Normal (1 Second)")
        case .adaptive: return settingsText("Adaptive")
        }
    }
}

@MainActor
final class AppPreferences {
    static let shared = AppPreferences()

    var onChange: (() -> Void)?
    var onShortcutRecordingChange: ((Bool) -> Void)?

    private let defaults: UserDefaults

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        var values: [String: Any] = [
            "historyLimit": 2_000, "historyAgeDays": 30,
            "historyStorageMB": 128, "maxClipMB": 16,
            "monitorEnabled": true, "skipConcealed": true, "skipBlank": true,
            "skipUniversalClipboard": false, "skipAutomaticallyGenerated": true,
            "savePlainTextForExcelContentOver100K": true,
            "splitCopiedFiles": true, "playCaptureSound": false, "captureTone": CaptureTone.pop.rawValue,
            "fetchLinkTitles": false, "adaptRichTextInDarkMode": true, "loadWebPagesInPreview": true,
            "recognizesHexColors": false,
            "pasteImmediately": true, "movePastedToTop": false,
            "vimNavigation": false,
            "showMemoryPressureWarnings": false,
            "showMenuBarIcon": true, "showAtPointer": false
        ]
        values["panelShortcut"] = try? JSONEncoder().encode(ClipboardShortcut.panelDefault)
        defaults.register(defaults: values)
        resolveHiddenMenuBarPosition()
        // The previous version saved a quick-select preference even on background
        // launches. Check it before initializing it here. Empty data means unbound.
        let quickSelect = PanelShortcutAction.jumpToCollection.defaultsKey
        if defaults.object(forKey: "quickPasteShortcut") == nil {
            let upgrading = hasOpenedHistory || defaults.object(forKey: quickSelect) != nil
                || defaults.object(forKey: "lastHistoryPanelLocation") != nil
            let oldShortcut = ClipboardShortcut(keyCode: UInt16(kVK_ANSI_V),
                                                modifiers: NSEvent.ModifierFlags([.option, .command]).rawValue)
            let migrated = upgrading ? try? JSONEncoder().encode(oldShortcut) : nil
            defaults.set(migrated ?? Data(), forKey: "quickPasteShortcut")
        }
        if defaults.object(forKey: quickSelect) == nil {
            let oldShortcut = ClipboardShortcut(keyCode: UInt16(kVK_ANSI_J), modifiers: NSEvent.ModifierFlags.command.rawValue)
            let migrated = hasOpenedHistory ? try? JSONEncoder().encode(oldShortcut) : nil
            defaults.set(migrated ?? Data(), forKey: quickSelect)
        }
    }

    var hasOpenedHistory: Bool {
        get { defaults.bool(forKey: "hasOpenedHistory") }
        set { defaults.set(newValue, forKey: "hasOpenedHistory") }
    }

    var historyLimit: Int {
        get { defaults.integer(forKey: "historyLimit") }
        set { set(max(0, newValue), for: "historyLimit", previous: historyLimit) }
    }
    var historyAgeDays: Int {
        get { defaults.integer(forKey: "historyAgeDays") }
        set { set(max(0, newValue), for: "historyAgeDays", previous: historyAgeDays) }
    }
    var historyStorageMB: Int {
        get { defaults.integer(forKey: "historyStorageMB") }
        set { set(max(0, newValue), for: "historyStorageMB", previous: historyStorageMB) }
    }
    var maxClipMB: Int {
        get { defaults.integer(forKey: "maxClipMB") }
        set { set(max(1, newValue), for: "maxClipMB", previous: maxClipMB) }
    }
    var blockedBundleIDs: Set<String> {
        get { Set(defaults.stringArray(forKey: "blockedBundleIDs") ?? []) }
        set {
            set(newValue.sorted(), for: "blockedBundleIDs", previous: blockedBundleIDs.sorted())
        }
    }
    var blockedPatterns: [String] {
        get { defaults.stringArray(forKey: "blockedPatterns") ?? [] }
        set { set(newValue, for: "blockedPatterns", previous: blockedPatterns) }
    }
    var contentExclusionRules: [ClipboardExclusionRule] {
        guard let data = defaults.data(forKey: "contentExclusionRules") else { return [] }
        return (try? ClipboardExclusionArchive.decode(data)) ?? []
    }
    lazy var contentExclusionHits = ContentExclusionHits(defaults: defaults, ruleIDs: Set(contentExclusionRules.map(\.id)))

    func setContentExclusionRules(_ rules: [ClipboardExclusionRule]) throws {
        try setExclusions(rules: rules, apps: blockedBundleIDs)
    }

    func setExclusions(rules: [ClipboardExclusionRule], apps: Set<String>) throws {
        let changesRules = rules != contentExclusionRules
        guard changesRules || apps != blockedBundleIDs else { return }
        // Encode and validate the complete selection before changing either preference.
        if changesRules {
            let data = try ClipboardExclusionArchive.encode(rules)
            let hits = contentExclusionHits
            defaults.set(data, forKey: "contentExclusionRules")
            hits.retainRules(Set(rules.map(\.id)))
        }
        if apps != blockedBundleIDs { defaults.set(apps.sorted(), forKey: "blockedBundleIDs") }
        onChange?()
    }
    var monitorEnabled: Bool {
        get { defaults.bool(forKey: "monitorEnabled") }
        set { set(newValue, for: "monitorEnabled", previous: monitorEnabled) }
    }

    var clipboardPollingInterval: ClipboardPollingInterval {
        get {
            defaults.string(forKey: "clipboardPollingInterval").flatMap(ClipboardPollingInterval.init)
                ?? .defaultValue
        }
        set { set(newValue.rawValue, for: "clipboardPollingInterval", previous: clipboardPollingInterval.rawValue) }
    }
    var skipConcealed: Bool {
        get { defaults.bool(forKey: "skipConcealed") }
        set { set(newValue, for: "skipConcealed", previous: skipConcealed) }
    }
    var skipBlank: Bool {
        get { defaults.bool(forKey: "skipBlank") }
        set { set(newValue, for: "skipBlank", previous: skipBlank) }
    }
    var skipUniversalClipboard: Bool {
        get { defaults.bool(forKey: "skipUniversalClipboard") }
        set { set(newValue, for: "skipUniversalClipboard", previous: skipUniversalClipboard) }
    }
    var skipAutomaticallyGenerated: Bool {
        get { defaults.bool(forKey: "skipAutomaticallyGenerated") }
        set { set(newValue, for: "skipAutomaticallyGenerated", previous: skipAutomaticallyGenerated) }
    }
    var savePlainTextForExcelContentOver100K: Bool {
        get { defaults.bool(forKey: "savePlainTextForExcelContentOver100K") }
        set { set(newValue, for: "savePlainTextForExcelContentOver100K", previous: savePlainTextForExcelContentOver100K) }
    }
    var splitCopiedFiles: Bool {
        get { defaults.bool(forKey: "splitCopiedFiles") }
        set { set(newValue, for: "splitCopiedFiles", previous: splitCopiedFiles) }
    }
    var fetchLinkTitles: Bool {
        get { defaults.bool(forKey: "fetchLinkTitles") }
        set { set(newValue, for: "fetchLinkTitles", previous: fetchLinkTitles) }
    }

    var adaptRichTextInDarkMode: Bool {
        get { defaults.bool(forKey: "adaptRichTextInDarkMode") }
        set { set(newValue, for: "adaptRichTextInDarkMode", previous: adaptRichTextInDarkMode) }
    }

    var loadWebPagesInPreview: Bool {
        get { defaults.bool(forKey: "loadWebPagesInPreview") }
        set { set(newValue, for: "loadWebPagesInPreview", previous: loadWebPagesInPreview) }
    }

    var recognizesHexColors: Bool {
        get { defaults.bool(forKey: "recognizesHexColors") }
        set { set(newValue, for: "recognizesHexColors", previous: recognizesHexColors) }
    }

    var playCaptureSound: Bool {
        get { defaults.bool(forKey: "playCaptureSound") }
        set { set(newValue, for: "playCaptureSound", previous: playCaptureSound) }
    }
    var captureTone: CaptureTone {
        get { defaults.string(forKey: "captureTone").flatMap(CaptureTone.init(rawValue:)) ?? .pop }
        set { set(newValue.rawValue, for: "captureTone", previous: captureTone.rawValue) }
    }
    var pasteImmediately: Bool {
        get { defaults.bool(forKey: "pasteImmediately") }
        set { set(newValue, for: "pasteImmediately", previous: pasteImmediately) }
    }
    var movePastedToTop: Bool {
        get { defaults.bool(forKey: "movePastedToTop") }
        set { set(newValue, for: "movePastedToTop", previous: movePastedToTop) }
    }
    var vimNavigation: Bool {
        get { defaults.bool(forKey: "vimNavigation") }
        set { set(newValue, for: "vimNavigation", previous: vimNavigation) }
    }
    var showMenuBarIcon: Bool {
        get { defaults.bool(forKey: "showMenuBarIcon") }
        set {
            guard newValue != showMenuBarIcon else { return }
            defaults.set(newValue, forKey: "showMenuBarIcon")
            resolveHiddenMenuBarPosition()
            onChange?()
        }
    }
    private func resolveHiddenMenuBarPosition() {
        guard !showMenuBarIcon, historyPanelPosition == .menuBar else { return }
        defaults.set(HistoryPanelPosition.pointer.rawValue, forKey: "historyPanelPosition")
    }
    var historyPanelPositionChoices: [HistoryPanelPosition] {
        let showsIcon = showMenuBarIcon
        let current = historyPanelPosition
        return HistoryPanelPosition.allCases.filter {
            switch $0 {
            case .menuBar: return showsIcon
            case .centered: return current == .centered
            case .pointer, .lastLocation: return true
            }
        }
    }
    var historyPanelPosition: HistoryPanelPosition {
        get {
            defaults.string(forKey: "historyPanelPosition").flatMap(HistoryPanelPosition.init)
                ?? (defaults.bool(forKey: "showAtPointer") ? .pointer : .menuBar)
        }
        set {
            let position = newValue == .menuBar && !showMenuBarIcon ? .pointer : newValue
            set(position.rawValue, for: "historyPanelPosition", previous: historyPanelPosition.rawValue)
        }
    }
    var lastHistoryPanelLocation: HistoryPanelLocation? {
        get {
            guard let value = defaults.dictionary(forKey: "lastHistoryPanelLocation"),
                  let displayKey = value["display"] as? String, !displayKey.isEmpty,
                  let x = value["x"] as? Double, let y = value["y"] as? Double, x.isFinite, y.isFinite else { return nil }
            return HistoryPanelLocation(displayKey: displayKey, offset: NSPoint(x: x, y: y))
        }
        set {
            guard let newValue, newValue != lastHistoryPanelLocation,
                  newValue.offset.x.isFinite, newValue.offset.y.isFinite else { return }
            defaults.set(["display": newValue.displayKey, "x": Double(newValue.offset.x), "y": Double(newValue.offset.y)],
                         forKey: "lastHistoryPanelLocation")
        }
    }
    var standaloneHistoryFrame: NSRect? {
        get {
            guard let value = defaults.string(forKey: "standaloneHistoryFrame") else { return nil }
            let frame = NSRectFromString(value)
            guard frame.origin.x.isFinite, frame.origin.y.isFinite, frame.width.isFinite,
                  frame.height.isFinite, frame.width > 0, frame.height > 0 else { return nil }
            return frame
        }
        set {
            guard let newValue, newValue != standaloneHistoryFrame else { return }
            defaults.set(NSStringFromRect(newValue), forKey: "standaloneHistoryFrame")
        }
    }
    var quickPreviewContentSize: NSSize? {
        get { previewSize(for: "quickPreviewContentSize") }
        set { setPreviewSize(newValue, key: "quickPreviewContentSize") }
    }
    var pinnedPreviewContentSize: NSSize? {
        get { previewSize(for: "pinnedPreviewContentSize") }
        set { setPreviewSize(newValue, key: "pinnedPreviewContentSize") }
    }
    private func previewSize(for key: String) -> NSSize? {
        guard let value = defaults.dictionary(forKey: key),
              let width = value["width"] as? Double, let height = value["height"] as? Double else { return nil }
        let size = NSSize(width: width, height: height)
        return QuickPreviewSize.valid(size) ? size : nil
    }
    private func setPreviewSize(_ size: NSSize?, key: String) {
        guard let size else { defaults.removeObject(forKey: key); return }
        guard QuickPreviewSize.valid(size), size != previewSize(for: key) else { return }
        defaults.set(["width": Double(size.width), "height": Double(size.height)], forKey: key)
    }
    var showMemoryPressureWarnings: Bool {
        get { defaults.bool(forKey: "showMemoryPressureWarnings") }
        set { set(newValue, for: "showMemoryPressureWarnings", previous: showMemoryPressureWarnings) }
    }
    var historyReopenMode: HistoryReopenMode {
        get {
            if let mode = defaults.string(forKey: "historyReopenMode").flatMap(HistoryReopenMode.init(rawValue:)) { return mode }
            return defaults.bool(forKey: "resetHistoryViewOnOpen") ? .reset : .unlessCopied
        }
        set { set(newValue.rawValue, for: "historyReopenMode", previous: historyReopenMode.rawValue) }
    }
    var lastHistoryFilterKey: String? {
        get { defaults.string(forKey: "lastHistoryFilterKey") }
        set { defaults.set(newValue, forKey: "lastHistoryFilterKey") }
    }
    var hidesHistoryStatusBar: Bool {
        get { defaults.bool(forKey: "hideStatusBar") }
        set { defaults.set(newValue, forKey: "hideStatusBar") }
    }
    var showsPinButton: Bool {
        get { defaults.bool(forKey: "showsPinButton") }
        set { set(newValue, for: "showsPinButton", previous: showsPinButton) }
    }
    var panelStyle: HistoryPanelStyle {
        get { style(for: .all) }
        set {
            guard newValue != panelStyle else { return }
            setStyle(newValue, for: .all)
            onChange?()
        }
    }
    var sidebarOrder: [String] {
        get { defaults.stringArray(forKey: "sidebarOrder") ?? [] }
        set { defaults.set(newValue, forKey: "sidebarOrder") }
    }

    private(set) var defaultListIDs: [DefaultSmartList: Int64] = [:]

    /// Resolve the legacy filter keys once, keeping explicit per-list choices ahead of defaults.
    func installCollections(in store: HistoryStore, restoringMissing: Bool = false) throws {
        // Pins have no row in lists, so reserve a renamed pin before SQLite resolves other conflicts.
        let pin = pinnedCollectionName
        let names = Dictionary(uniqueKeysWithValues: DefaultSmartList.allCases.map {
            ($0, $0.title == pin ? $0.title + " (2)" : $0.title)
        })
        defaultListIDs = try store.installDefaultSmartLists(named: names, restoringMissing: restoringMissing)
        let aliases = Dictionary(uniqueKeysWithValues: defaultListIDs.map {
            ($0.key.legacyFilter.preferenceKey, HistoryFilter.list($0.value).preferenceKey)
        })
        let saved = sidebarOrder
        var seen = Set<String>()
        let order = saved.map { aliases[$0] ?? $0 }.filter { seen.insert($0).inserted }
        if saved != order { sidebarOrder = order }
        if let last = lastHistoryFilterKey, let resolved = aliases[last] { lastHistoryFilterKey = resolved }
        var styles = defaults.dictionary(forKey: "panelStylesByFilter") as? [String: String] ?? [:]
        let oldStyles = styles
        for (old, current) in aliases {
            if let legacy = styles.removeValue(forKey: old), styles[current] == nil { styles[current] = legacy }
        }
        if styles != oldStyles { defaults.set(styles, forKey: "panelStylesByFilter") }
        if restoringMissing {
            showsAllCollection = true
            if pinnedCollectionName == nil { pinnedCollectionName = "📌" }
        } else if pinnedCollectionName == nil, try store.hasPinnedClips() { pinnedCollectionName = "📌" }
    }

    // The All collection is recreated on application launch.
    var showsAllCollection = true

    var pinnedCollectionName: String? {
        get {
            let name = defaults.string(forKey: "pinnedCollectionName") ?? "📌"
            return name.isEmpty ? nil : name
        }
        set { defaults.set(newValue ?? "", forKey: "pinnedCollectionName") }
    }

    func forgetCollection(_ filter: HistoryFilter) {
        let key = filter.preferenceKey
        if lastHistoryFilterKey == key { lastHistoryFilterKey = nil }
        if sidebarOrder.contains(key) { sidebarOrder = sidebarOrder.filter { $0 != key } }
        if case .list(let id) = filter { defaultListIDs = defaultListIDs.filter { $0.value != id } }
        var styles = defaults.dictionary(forKey: "panelStylesByFilter") as? [String: String] ?? [:]
        if styles.removeValue(forKey: key) != nil { defaults.set(styles, forKey: "panelStylesByFilter") }
    }
    var showsExtraHistoryFilters: Bool {
        get {
            if let saved = defaults.object(forKey: "showsExtraHistoryFilters") as? Bool { return saved }
            let styles = defaults.dictionary(forKey: "panelStylesByFilter") ?? [:]
            let order = sidebarOrder
            return HistoryFilter.extraFilters.contains {
                let key = $0.preferenceKey
                return order.contains(key) || key == lastHistoryFilterKey || styles[key] != nil
            }
        }
        set { defaults.set(newValue, forKey: "showsExtraHistoryFilters") }
    }

    var visibleSidebarOrder: [String] {
        var hidden = showsExtraHistoryFilters ? [] : HistoryFilter.extraFilters.map(\.preferenceKey)
        if !showsAllCollection { hidden.append("all") }
        if pinnedCollectionName == nil { hidden.append("pinned") }
        return sidebarOrder.filter { !hidden.contains($0) }
    }

    func historyPanelSize(for displayKey: String) -> CGSize? {
        let sizes = defaults.dictionary(forKey: "historyPanelSizesByDisplay") as? [String: [String: Double]]
        guard let size = sizes?[displayKey], let width = size["width"], let height = size["height"],
              width.isFinite, height.isFinite, width > 0, height > 0 else { return nil }
        return CGSize(width: width, height: height)
    }

    func setHistoryPanelSize(_ size: CGSize, for displayKey: String) {
        guard size.width.isFinite, size.height.isFinite, size.width > 0, size.height > 0 else { return }
        let dimensions = ["width": Double(size.width), "height": Double(size.height)]
        var sizes = defaults.dictionary(forKey: "historyPanelSizesByDisplay") as? [String: [String: Double]] ?? [:]
        guard sizes[displayKey] != dimensions else { return }
        sizes[displayKey] = dimensions
        defaults.set(sizes, forKey: "historyPanelSizesByDisplay")
    }

    func style(for filter: HistoryFilter) -> HistoryPanelStyle {
        let overrides = defaults.dictionary(forKey: "panelStylesByFilter") as? [String: String] ?? [:]
        if let saved = overrides[filter.preferenceKey].flatMap(HistoryPanelStyle.init) { return saved }
        // Retain the fallback for users who set a global layout in earlier releases.
        if let previous = defaults.string(forKey: "panelStyle").flatMap(HistoryPanelStyle.init) { return previous }
        let source: HistoryFilter
        if case .list(let id) = filter, let role = defaultListIDs.first(where: { $0.value == id })?.key {
            source = role.legacyFilter
        } else { source = filter }
        switch source {
        case .kind(.text): return .compact
        case .kind(.image): return .grid
        default: return .rich
        }
    }

    func setStyle(_ style: HistoryPanelStyle, for filter: HistoryFilter) {
        var overrides = defaults.dictionary(forKey: "panelStylesByFilter") as? [String: String] ?? [:]
        overrides[filter.preferenceKey] = style.rawValue
        defaults.set(overrides, forKey: "panelStylesByFilter")
    }

    var panelShortcut: ClipboardShortcut {
        get { shortcut(for: "panelShortcut") ?? .panelDefault }
        set { setShortcut(newValue, for: "panelShortcut", previous: panelShortcut) }
    }
    func panelShortcut(for action: PanelShortcutAction) -> ClipboardShortcut? {
        guard let data = defaults.data(forKey: action.defaultsKey) else { return action.defaultShortcut }
        if data.isEmpty { return nil }
        return (try? JSONDecoder().decode(ClipboardShortcut.self, from: data)) ?? action.defaultShortcut
    }

    func setPanelShortcut(_ value: ClipboardShortcut?, for action: PanelShortcutAction) {
        setShortcut(value, for: action.defaultsKey, previous: panelShortcut(for: action))
    }

    var quickPasteShortcut: ClipboardShortcut? {
        get { shortcut(for: "quickPasteShortcut") }
        set { setShortcut(newValue, for: "quickPasteShortcut", previous: quickPasteShortcut) }
    }
    var pauseShortcut: ClipboardShortcut? {
        get { shortcut(for: "pauseShortcut") }
        set { setShortcut(newValue, for: "pauseShortcut", previous: pauseShortcut) }
    }
    var pointerShortcut: ClipboardShortcut? {
        get { shortcut(for: "pointerShortcut") }
        set { setShortcut(newValue, for: "pointerShortcut", previous: pointerShortcut) }
    }
    var clearClipboardShortcut: ClipboardShortcut? {
        get { shortcut(for: "clearClipboardShortcut") }
        set { setShortcut(newValue, for: "clearClipboardShortcut", previous: clearClipboardShortcut) }
    }
    var clearHistoryShortcut: ClipboardShortcut? {
        get { shortcut(for: "clearHistoryShortcut") }
        set { setShortcut(newValue, for: "clearHistoryShortcut", previous: clearHistoryShortcut) }
    }
    var candidatePasteModifier: CandidatePasteModifier {
        get { defaults.string(forKey: "candidatePasteModifier").flatMap(CandidatePasteModifier.init(rawValue:)) ?? .command }
        set { set(newValue.rawValue, for: "candidatePasteModifier", previous: candidatePasteModifier.rawValue) }
    }
    var defaultTextPasteFormat: TextPasteFormat {
        get { defaults.string(forKey: "defaultTextPasteFormat").flatMap(TextPasteFormat.init(rawValue:)) ?? .original }
        set { set(newValue.rawValue, for: "defaultTextPasteFormat", previous: defaultTextPasteFormat.rawValue) }
    }
    var temporaryPlainTextModifier: TemporaryPlainTextModifier {
        get {
            defaults.string(forKey: "temporaryPlainTextModifier").flatMap(TemporaryPlainTextModifier.init(rawValue:))
                ?? .defaultValue
        }
        set { set(newValue.rawValue, for: "temporaryPlainTextModifier", previous: temporaryPlainTextModifier.rawValue) }
    }

    private func set<T: Equatable>(_ value: T, for key: String, previous: T) {
        guard value != previous else { return }
        defaults.set(value, forKey: key)
        onChange?()
    }

    private func shortcut(for key: String) -> ClipboardShortcut? {
        guard let data = defaults.data(forKey: key) else { return nil }
        return try? JSONDecoder().decode(ClipboardShortcut.self, from: data)
    }

    private func setShortcut(_ value: ClipboardShortcut?, for key: String, previous: ClipboardShortcut?) {
        guard value != previous else { return }
        let data = value.flatMap { try? JSONEncoder().encode($0) }
        defaults.set(data ?? Data(), forKey: key)
        onChange?()
    }
}

@MainActor
private final class NumberSetting: NSTextField, NSTextFieldDelegate {
    private let range: ClosedRange<Int>
    private let readValue: () -> Int
    private let writeValue: (Int) -> Void

    init(range: ClosedRange<Int>, read: @escaping () -> Int, write: @escaping (Int) -> Void) {
        self.range = range
        readValue = read
        writeValue = write
        super.init(frame: .zero)
        translatesAutoresizingMaskIntoConstraints = false
        widthAnchor.constraint(equalToConstant: 85).isActive = true
        alignment = .right
        font = .monospacedDigitSystemFont(ofSize: NSFont.systemFontSize, weight: .regular)
        bezelStyle = .roundedBezel
        isBezeled = true
        delegate = self
        target = self
        action = #selector(commit)
        integerValue = read()
    }

    required init?(coder: NSCoder) { return nil }

    func controlTextDidEndEditing(_ note: Notification) { commit() }

    @objc private func commit() {
        if let value = Int(stringValue.trimmingCharacters(in: .whitespacesAndNewlines)), range.contains(value) {
            writeValue(value)
        } else {
            NSSound.beep()
        }
        integerValue = readValue()
    }
}

private final class ScrollingPreferencesPane: NSView {
    override var isFlipped: Bool { true }
}

@MainActor
final class PreferencesWindowController: NSWindowController, NSWindowDelegate {
    private enum ShortcutAction: Hashable {
        case panel, pointer, quickPaste, pause, clearClipboard, clearHistory
        case local(PanelShortcutAction)

        static let globalCases: [Self] = [.panel, .pointer, .quickPaste, .pause, .clearClipboard, .clearHistory]
        static let localCases = PanelShortcutAction.allCases.map(Self.local)
        static var allCases: [Self] { globalCases + localCases }

        var title: String {
            switch self {
            case .panel: return settingsText("Show clipboard history")
            case .pointer: return settingsText("Show history at pointer")
            case .quickPaste: return settingsText("Quick paste as plain text")
            case .pause: return settingsText("Pause or resume recording")
            case .clearClipboard: return settingsText("Clear current clipboard")
            case .clearHistory: return settingsText("Clear saved history")
            case .local(let action): return action.title
            }
        }
    }

    private let preferences: AppPreferences
    private let recovery: BackgroundRecovery?
    private weak var recoveryToggle: NSButton?
    private weak var recoveryApprovalButton: NSButton?
    private weak var recoveryRetryButton: NSButton?
    private let recoveryStatus = NSTextField(wrappingLabelWithString: "")
    private var recoveryError: String?
    private let tabs = NSTabViewController()
    private var controlActions: [ObjectIdentifier: (NSControl) -> Void] = [:]
    private var refreshActions: [() -> Void] = []
    private var shortcutButtons: [ShortcutAction: NSButton] = [:]
    private var recordedAction: ShortcutAction?
    private var keyMonitor: Any?
    private var shortcutStatus = NSTextField(labelWithString: "")
    private var shortcutStatusFooter: NSView?
    private var shortcutIssue = NSTextField(labelWithString: "")
    private var shortcutFallback = NSTextField(labelWithString: "")
    private var effectivePanelShortcut: ClipboardShortcut?
    private weak var loginToggle: NSButton?
    private weak var layoutControl: NSPopUpButton?
    private let loginStatus = NSTextField(wrappingLabelWithString: "")
    private var exclusionStatus = NSTextField(labelWithString: "")
    private var bundleEditor = NSTextView()
    private var contentRulesWindow: ContentExclusionRulesWindowController?

    var onReleaseNotes: (() -> Void)?
    var onPasteAccess: (() -> Void)?
    private weak var pasteAccessButton: NSButton?
    var onTestClipboard: (() -> ClipboardExclusionTestReport)? {
        didSet { contentRulesWindow?.onTestClipboard = onTestClipboard }
    }

    init(preferences: AppPreferences, recovery: BackgroundRecovery? = nil) {
        self.preferences = preferences
        self.recovery = recovery
        let window = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 570, height: 500),
            styleMask: [.titled, .closable], backing: .buffered, defer: false
        )
        super.init(window: window)
        window.title = settingsText("Open Clipboard Settings")
        window.isReleasedWhenClosed = false
        window.delegate = self
        window.contentViewController = tabs
        tabs.tabStyle = .toolbar
        tabs.addTabViewItem(tab(settingsText("General"), symbol: "gearshape", content: generalPane()))
        tabs.addTabViewItem(tab(settingsText("Shortcuts"), symbol: "keyboard", content: shortcutsPane()))
        tabs.addTabViewItem(tab(settingsText("History"), symbol: "clock", content: historyPane()))
        tabs.addTabViewItem(tab(settingsText("Privacy"), symbol: "lock.shield", content: privacyPane()))
        window.center()
    }

    required init?(coder: NSCoder) { return nil }

    func present() {
        refreshActions.forEach { $0() }
        refreshRecoveryControl()
        NSApp.activate(ignoringOtherApps: true)
        showWindow(nil)
        window?.makeKeyAndOrderFront(nil)
    }

    func presentContentRules(suggesting rule: ClipboardExclusionRule? = nil) {
        let controller = contentRulesWindow ?? ContentExclusionRulesWindowController(preferences: preferences)
        contentRulesWindow = controller
        controller.onTestClipboard = onTestClipboard
        controller.onClose = { [weak self] in self?.contentRulesWindow = nil }
        controller.present(suggesting: rule)
    }

    func refreshVisibleContentRules() {
        guard let controller = contentRulesWindow, controller.window?.isVisible == true else { return }
        controller.refreshRules()
    }

    func refreshVisibleContentRuleStatistics(for ids: Set<UUID>) {
        guard let controller = contentRulesWindow, controller.window?.isVisible == true else { return }
        controller.refreshStatistics(for: ids)
    }

    func setShortcutIssue(_ text: String?, effectivePanelShortcut: ClipboardShortcut?) {
        self.effectivePanelShortcut = effectivePanelShortcut
        shortcutIssue.stringValue = text ?? ""
        shortcutIssue.isHidden = text?.isEmpty != false
        refreshShortcuts()
    }

    func windowDidResignKey(_ notification: Notification) {
        endShortcutRecording()
    }

    func windowWillClose(_ notification: Notification) {
        endShortcutRecording()
    }

    private func tab(_ label: String, symbol: String, content: NSView) -> NSTabViewItem {
        let container = NSViewController()
        container.view = content
        let item = NSTabViewItem(viewController: container)
        item.label = label
        item.image = NSImage(systemSymbolName: symbol, accessibilityDescription: label)
        return item
    }

    private func makePane(_ views: [NSView], spacing: CGFloat = 13, scrollable: Bool = false) -> NSView {
        let container = scrollable ? ScrollingPreferencesPane() : NSView()
        let stack = NSStackView(views: views)
        stack.translatesAutoresizingMaskIntoConstraints = false
        stack.orientation = .vertical
        stack.alignment = .leading
        stack.spacing = spacing
        container.addSubview(stack)
        let inset: CGFloat = scrollable ? 20 : 24
        let bottom = scrollable ? stack.bottomAnchor.constraint(equalTo: container.bottomAnchor, constant: -22)
            : stack.bottomAnchor.constraint(lessThanOrEqualTo: container.bottomAnchor, constant: -22)
        NSLayoutConstraint.activate([
            stack.leadingAnchor.constraint(equalTo: container.leadingAnchor, constant: inset),
            stack.trailingAnchor.constraint(equalTo: container.trailingAnchor, constant: -inset),
            stack.topAnchor.constraint(equalTo: container.topAnchor, constant: 22),
            bottom
        ])
        return container
    }

    private func makeScrollablePane(_ views: [NSView], spacing: CGFloat = 13) -> NSScrollView {
        let scroll = NSScrollView()
        scroll.hasVerticalScroller = true
        scroll.autohidesScrollers = true
        let document = makePane(views, spacing: spacing, scrollable: true)
        document.translatesAutoresizingMaskIntoConstraints = false
        scroll.documentView = document
        NSLayoutConstraint.activate([
            document.leadingAnchor.constraint(equalTo: scroll.contentView.leadingAnchor),
            document.topAnchor.constraint(equalTo: scroll.contentView.topAnchor),
            document.widthAnchor.constraint(equalTo: scroll.contentView.widthAnchor),
        ])
        return scroll
    }

    private func generalPane() -> NSView {
        let prefs = preferences
        let login = NSButton(checkboxWithTitle: settingsText("Open at login"), target: nil, action: nil)
        bind(login) { [weak self] sender in
            self?.setLoginEnabled((sender as? NSButton)?.state == .on)
        }
        loginToggle = login
        loginStatus.font = .systemFont(ofSize: NSFont.smallSystemFontSize)
        loginStatus.textColor = .secondaryLabelColor
        loginStatus.preferredMaxLayoutWidth = 508
        refreshLoginControl()
        let style = NSPopUpButton(frame: .zero, pullsDown: false)
        style.addItems(withTitles: HistoryPanelStyle.allCases.map(\.title))
        bind(style) { sender in
            guard let index = (sender as? NSPopUpButton)?.indexOfSelectedItem,
                  HistoryPanelStyle.allCases.indices.contains(index) else { return }
            prefs.panelStyle = HistoryPanelStyle.allCases[index]
        }
        layoutControl = style
        refreshActions.append { [weak self] in self?.refreshLayoutControl() }
        let position = NSPopUpButton(frame: .zero, pullsDown: false)
        let refreshPosition = { [weak position] in
            guard let position else { return }
            let choices = prefs.historyPanelPositionChoices
            let titles = choices.map(\.title)
            if position.itemTitles != titles {
                position.removeAllItems()
                position.addItems(withTitles: titles)
            }
            position.selectItem(at: choices.firstIndex(of: prefs.historyPanelPosition) ?? 0)
        }
        bind(position) { sender in
            let choices = prefs.historyPanelPositionChoices
            guard let index = (sender as? NSPopUpButton)?.indexOfSelectedItem, choices.indices.contains(index) else { return }
            prefs.historyPanelPosition = choices[index]
            refreshPosition()
        }
        refreshActions.append(refreshPosition)
        let tones = CaptureTone.allCases
        let tonePopup = NSPopUpButton(frame: .zero, pullsDown: false)
        tonePopup.addItems(withTitles: tones.map(\.rawValue))
        tonePopup.setAccessibilityLabel(settingsText("Clipboard save sound"))
        bind(tonePopup) { sender in
            guard let index = (sender as? NSPopUpButton)?.indexOfSelectedItem, tones.indices.contains(index) else { return }
            prefs.captureTone = tones[index]
            PasteFeedback.playCaptureSound(prefs.captureTone)
        }
        refreshActions.append { [weak tonePopup] in
            tonePopup?.selectItem(withTitle: prefs.captureTone.rawValue)
        }
        let soundCheckbox = checkBox(settingsText("Play a sound after saving a clip"), key: \.playCaptureSound)
        let soundSpacer = NSView()
        soundSpacer.setContentHuggingPriority(.defaultLow, for: .horizontal)
        let soundControls = NSStackView(views: [soundCheckbox, soundSpacer, tonePopup])
        soundControls.alignment = .centerY
        soundControls.spacing = 10
        soundControls.widthAnchor.constraint(equalToConstant: 508).isActive = true
        let accessibility = button(PasteAccessGuide.settingsTitle) { [weak self] _ in self?.onPasteAccess?() }
        pasteAccessButton = accessibility
        refreshPasteAccess()
        let releaseNotes = button(settingsText("Release Notes…")) { [weak self] _ in
            self?.onReleaseNotes?()
        }
        let links = NSStackView(views: [accessibility, releaseNotes])
        links.spacing = 12
        let loadWebPages = checkBox(settingsText("Load web pages in link previews"), key: \.loadWebPagesInPreview)
        loadWebPages.toolTip = settingsText("Opening a link preview connects to the website.")
        var behavior: [NSView] = [login, loginStatus]
        if recovery != nil { behavior.append(contentsOf: recoveryControls()) }
        return makeScrollablePane([
            heading(settingsText("Appearance")),
            checkBox(settingsText("Show in the menu bar"), key: \.showMenuBarIcon, didChange: refreshPosition),
            row(settingsText("When activated by shortcut"), position),
            historyReopenModeRow(),
            row(settingsText("Layout for All"), style),
            checkBox(settingsText("Show the pin button instead of the window button"), key: \.showsPinButton),
            checkBox(settingsText("Adapt rich previews to Dark Mode"), key: \.adaptRichTextInDarkMode),
            loadWebPages,
            checkBox(settingsText("Recognize HEX colors automatically"), key: \.recognizesHexColors),
            separator(),
            heading(settingsText("Behavior")),
        ] + behavior + [
            checkBox(settingsText("Paste into the previous app when selecting a clip"), key: \.pasteImmediately),
            checkBox(settingsText("Move reused clips to the top of history"), key: \.movePastedToTop),
            soundControls,
            help(settingsText("Direct paste requires “%@” permission. You can still copy and press ⌘V.", PasteAccessGuide.paneName)),
            links
        ])
    }

    private func recoveryControls() -> [NSView] {
        let checkbox = NSButton(checkboxWithTitle: settingsText("Restart after an unexpected quit"), target: nil, action: nil)
        bind(checkbox) { [weak self] sender in
            guard let self else { return }
            recoveryError = nil
            do { try recovery?.setEnabled((sender as? NSButton)?.state == .on) }
            catch { reportRecoveryError(error) }
            refreshRecoveryControl()
        }
        let approval = button(settingsText("Login Items Settings…")) { [weak self] _ in
            self?.recovery?.openApprovalSettings()
        }
        let retry = button(uiText("Retry Crash Recovery")) { [weak self] _ in
            guard let self else { return }
            recoveryError = nil
            do { try recovery?.setEnabled(true) }
            catch { reportRecoveryError(error) }
            refreshRecoveryControl()
        }
        let controls = NSStackView(views: [checkbox, approval, retry])
        controls.alignment = .centerY
        controls.spacing = 12
        recoveryToggle = checkbox
        recoveryApprovalButton = approval
        recoveryRetryButton = retry
        retry.isHidden = true
        recoveryStatus.font = .systemFont(ofSize: NSFont.smallSystemFontSize)
        recoveryStatus.textColor = .secondaryLabelColor
        recoveryStatus.preferredMaxLayoutWidth = 508
        recoveryStatus.isHidden = true
        return [controls, recoveryStatus]
    }

    func refreshRecoveryControl() {
        refreshLoginControl()
        guard let recovery, let checkbox = recoveryToggle else { return }
        let state = recovery.state
        checkbox.state = (state == .enabled || state == .requiresApproval) ? .on : .off
        checkbox.isEnabled = state != .unavailable && !recovery.isTransitioning
        recoveryApprovalButton?.isHidden = state != .requiresApproval
        recoveryRetryButton?.isHidden = !recovery.canRetryRecovery
        if let recoveryError = recoveryError ?? recovery.warning?.localizedDescription {
            recoveryStatus.stringValue = recoveryError
        } else {
            switch state {
            case .requiresApproval:
                recoveryStatus.stringValue = settingsText("Allow Open Clipboard in Login Items to activate crash recovery.")
            case .unavailable:
                recoveryStatus.stringValue = settingsText("Open the packaged app to use crash recovery.")
            case .enabled, .disabled:
                recoveryStatus.stringValue = ""
            }
        }
        recoveryStatus.isHidden = recoveryStatus.stringValue.isEmpty
    }

    func refreshPasteAccess() {
        pasteAccessButton?.title = MacClipboard.canPostEvents ? PasteAccessGuide.settingsTitle : uiText("Enable Auto-Paste…")
    }

    func refreshLayoutControl() {
        layoutControl?.selectItem(at: HistoryPanelStyle.allCases.firstIndex(of: preferences.panelStyle) ?? 0)
    }

    func refreshLoginControl() {
        guard let loginToggle else { return }
        let state = LoginItemControlState.current(recoveryState: recovery?.state)
        loginToggle.state = state.isOn ? .on : .off
        loginToggle.isEnabled = state.isEnabled
        if !state.isEnabled {
            loginStatus.stringValue = state.requiresApproval
                ? settingsText("Open Clipboard will start at login after you approve crash recovery.")
                : settingsText("Turn off crash recovery to change the separate login setting.")
        } else if state.requiresApproval {
            loginStatus.stringValue = settingsText("Allow Open Clipboard in System Settings → General → Login Items.")
        } else {
            loginStatus.stringValue = ""
        }
        loginStatus.isHidden = loginStatus.stringValue.isEmpty
    }

    func reportRecoveryError(_ error: Error) {
        if recovery?.warning == nil { recoveryError = error.localizedDescription }
        refreshRecoveryControl()
    }

    private func shortcutsPane() -> NSView {
        shortcutStatus = help("")
        shortcutIssue = help("")
        shortcutFallback = help("")
        shortcutFallback.isHidden = true
        shortcutIssue.textColor = .systemRed
        shortcutIssue.isHidden = true
        var views: [NSView] = [heading(settingsText("Global shortcuts"))]
        views.append(contentsOf: ShortcutAction.globalCases.map(shortcutRow))
        views.append(help(settingsText("Click a shortcut to replace it. Press Escape to cancel recording.")))
        views.append(shortcutFallback)
        views.append(shortcutIssue)
        views.append(separator())
        views.append(heading(settingsText("History panel shortcuts")))
        views.append(contentsOf: ShortcutAction.localCases.map(shortcutRow))
        views.append(candidatePasteModifierRow())
        views.append(defaultTextPasteFormatRow())
        views.append(textPasteFormatModifierRow())
        views.append(checkBox(settingsText("Use H, J, K, and L for navigation outside search"), key: \.vimNavigation))
        refreshActions.append { [weak self] in self?.refreshShortcuts() }
        let scroll = makeScrollablePane(views, spacing: 9)
        let footer = NSView()
        shortcutStatus.translatesAutoresizingMaskIntoConstraints = false
        footer.addSubview(shortcutStatus)
        NSLayoutConstraint.activate([
            shortcutStatus.leadingAnchor.constraint(equalTo: footer.leadingAnchor, constant: 20),
            shortcutStatus.trailingAnchor.constraint(equalTo: footer.trailingAnchor, constant: -20),
            shortcutStatus.topAnchor.constraint(equalTo: footer.topAnchor, constant: 8),
            shortcutStatus.bottomAnchor.constraint(equalTo: footer.bottomAnchor)
        ])
        shortcutStatusFooter = footer
        footer.isHidden = true
        let container = NSStackView(views: [scroll, footer])
        container.orientation = .vertical
        container.alignment = .leading
        container.setCustomSpacing(0, after: scroll)
        container.edgeInsets = NSEdgeInsets(top: 0, left: 0, bottom: 8, right: 0)
        scroll.widthAnchor.constraint(equalTo: container.widthAnchor).isActive = true
        footer.widthAnchor.constraint(equalTo: container.widthAnchor).isActive = true
        return container
    }

    private func shortcutRow(_ action: ShortcutAction) -> NSView {
        let record = button(settingsText("Record…")) { [weak self] _ in self?.startShortcutRecording(action) }
        record.setContentHuggingPriority(.defaultHigh, for: .horizontal)
        record.widthAnchor.constraint(greaterThanOrEqualToConstant: 107).isActive = true
        shortcutButtons[action] = record
        let clear = button(action == .panel ? settingsText("Reset") : settingsText("Clear")) { [weak self] _ in
            self?.setShortcut(action == .panel ? .panelDefault : nil, for: action)
        }
        let controls = NSStackView(views: [record, clear])
        controls.spacing = 6
        if case .local(let panelAction) = action, panelAction.defaultShortcut != nil {
            let reset = button(settingsText("Reset")) { [weak self] _ in
                self?.setShortcut(panelAction.defaultShortcut, for: action)
            }
            controls.addArrangedSubview(reset)
        }
        return row(action.title, controls)
    }

    private func candidatePasteModifierRow() -> NSView {
        let popup = NSPopUpButton()
        let choices = CandidatePasteModifier.allCases
        popup.addItems(withTitles: choices.map(\.title))
        bind(popup) { [weak self] sender in
            guard let index = (sender as? NSPopUpButton)?.indexOfSelectedItem, choices.indices.contains(index) else { return }
            self?.preferences.candidatePasteModifier = choices[index]
        }
        refreshActions.append { [weak self, weak popup] in
            guard let self, let index = choices.firstIndex(of: preferences.candidatePasteModifier) else { return }
            popup?.selectItem(at: index)
        }
        return row(settingsText("Paste a candidate with modifier + digit"), popup)
    }

    private func defaultTextPasteFormatRow() -> NSView {
        let popup = NSPopUpButton()
        let choices = TextPasteFormat.allCases
        popup.addItems(withTitles: choices.map(\.title))
        bind(popup) { [weak self] sender in
            guard let index = (sender as? NSPopUpButton)?.indexOfSelectedItem, choices.indices.contains(index) else { return }
            self?.preferences.defaultTextPasteFormat = choices[index]
        }
        refreshActions.append { [weak self, weak popup] in
            guard let self, let index = choices.firstIndex(of: preferences.defaultTextPasteFormat) else { return }
            popup?.selectItem(at: index)
        }
        return row(settingsText("Default text format"), popup)
    }

    private func textPasteFormatModifierRow() -> NSView {
        let popup = NSPopUpButton()
        let choices = TemporaryPlainTextModifier.allCases
        popup.addItems(withTitles: choices.map(\.title))
        bind(popup) { [weak self] sender in
            guard let index = (sender as? NSPopUpButton)?.indexOfSelectedItem, choices.indices.contains(index) else { return }
            self?.preferences.temporaryPlainTextModifier = choices[index]
        }
        refreshActions.append { [weak self, weak popup] in
            guard let self, let index = choices.firstIndex(of: preferences.temporaryPlainTextModifier) else { return }
            popup?.selectItem(at: index)
        }
        return row(settingsText("Hold to switch text format"), popup)
    }

    private func historyPane() -> NSView {
        let prefs = preferences
        return makePane([
            heading(settingsText("Retention limits")),
            row(settingsText("Maximum history clips"), NumberSetting(
                range: 0...1_000_000, read: { prefs.historyLimit }, write: { prefs.historyLimit = $0 }
            )),
            row(settingsText("Keep history for (days)"), NumberSetting(
                range: 0...3_650, read: { prefs.historyAgeDays }, write: { prefs.historyAgeDays = $0 }
            )),
            row(settingsText("Maximum history payload (MiB)"), NumberSetting(
                range: 0...32_768, read: { prefs.historyStorageMB }, write: { prefs.historyStorageMB = $0 }
            )),
            help(settingsText("Open Clipboard removes the oldest history first. Enter 0 for no limit.")),
            separator(),
            heading(settingsText("Capture limit")),
            row(settingsText("Maximum new clip (MiB)"), NumberSetting(
                range: 1...512, read: { prefs.maxClipMB }, write: { prefs.maxClipMB = $0 }
            )),
            checkBox(settingsText("Record copied files as separate clips"), key: \.splitCopiedFiles),
            separator(),
            checkBox(settingsText("Show reminders when system memory is low"), key: \.showMemoryPressureWarnings),
            checkBox(settingsText("Look up missing link titles online"), key: \.fetchLinkTitles),
            help(settingsText("When enabled, the linked website receives an HTTPS request."))
        ])
    }

    private func historyReopenModeRow() -> NSView {
        let popup = NSPopUpButton()
        let choices = HistoryReopenMode.allCases
        let explanation = help(preferences.historyReopenMode.explanation)
        popup.addItems(withTitles: choices.map(\.title))
        bind(popup) { [weak self, weak explanation] sender in
            guard let index = (sender as? NSPopUpButton)?.indexOfSelectedItem, choices.indices.contains(index) else { return }
            self?.preferences.historyReopenMode = choices[index]
            explanation?.stringValue = choices[index].explanation
        }
        refreshActions.append { [weak self, weak popup, weak explanation] in
            guard let self, let index = choices.firstIndex(of: preferences.historyReopenMode) else { return }
            popup?.selectItem(at: index)
            explanation?.stringValue = choices[index].explanation
        }
        let stack = NSStackView(views: [row(settingsText("When the panel opens"), popup), explanation])
        stack.orientation = .vertical
        stack.alignment = .trailing
        stack.spacing = 4
        return stack
    }

    private func privacyPane() -> NSView {
        let bundles = multilineEditor(height: 60)
        bundleEditor = bundles.editor
        exclusionStatus = help("")
        refreshActions.append { [weak self] in
            guard let self else { return }
            self.bundleEditor.string = self.preferences.blockedBundleIDs.sorted().joined(separator: "\n")
            self.exclusionStatus.stringValue = ""
        }
        let pickApp = button(settingsText("Choose Apps…")) { [weak self] _ in self?.pickBlockedApps() }
        let apply = button(settingsText("Apply Exclusions")) { [weak self] _ in self?.applyExclusions() }
        let rules = button(settingsText("Content Rules…")) { [weak self] _ in self?.presentContentRules() }
        let capture = checkBox(settingsText("Record clipboard changes"), key: \.monitorEnabled)
        var views: [NSView] = [capture]
        if #available(macOS 15.4, *) {
            let permission = button(settingsText("Clipboard Permission…")) { _ in
                Self.openClipboardPrivacySettings()
            }
            permission.toolTip = settingsText("System Settings → Privacy & Security → Paste from Other Apps")
            let controls = NSStackView(views: [capture, NSView(), permission])
            controls.alignment = .centerY
            controls.widthAnchor.constraint(equalToConstant: 508).isActive = true
            views = [
                controls,
                help(settingsText("If macOS asks to allow pasting from other apps, allow access so clipboard history can record copies."))
            ]
        }
        views += [
            checkBox(settingsText("Ignore clipboard entries marked as sensitive"), key: \.skipConcealed),
            checkBox(settingsText("Ignore blank text"), key: \.skipBlank),
            checkBox(settingsText("Ignore copies from Universal Clipboard"), key: \.skipUniversalClipboard),
            checkBox(settingsText("Ignore copies marked as automatically generated"), key: \.skipAutomaticallyGenerated),
            checkBox(settingsText("Save only plain text for Excel HTML over 100 KB"), key: \.savePlainTextForExcelContentOver100K),
            separator(),
            row(settingsText("Excluded app bundle IDs"), pickApp), bundles.scroll,
            help(settingsText("Enter one app bundle ID per line.")),
            row("", apply), exclusionStatus,
            separator(),
            rules
        ]
        return makeScrollablePane(views)
    }

    static func openClipboardPrivacySettings() {
        openPrivacySettings("Privacy_Pasteboard")
    }

    static func openAccessibilityPrivacySettings() {
        openPrivacySettings("Privacy_Accessibility")
    }

    private static func openPrivacySettings(_ anchor: String) {
        if let url = URL(string: "x-apple.systempreferences:com.apple.settings.PrivacySecurity.extension?\(anchor)") {
            NSWorkspace.shared.open(url)
        }
    }

    private func checkBox(_ title: String, key: ReferenceWritableKeyPath<AppPreferences, Bool>,
                          didChange: (() -> Void)? = nil) -> NSButton {
        let prefs = preferences
        let checkbox = NSButton(checkboxWithTitle: title, target: nil, action: nil)
        bind(checkbox) { control in
            prefs[keyPath: key] = (control as? NSButton)?.state == .on
            didChange?()
        }
        refreshActions.append { [weak checkbox] in checkbox?.state = prefs[keyPath: key] ? .on : .off }
        return checkbox
    }

    private func heading(_ title: String) -> NSTextField {
        let label = NSTextField(labelWithString: title)
        label.font = .systemFont(ofSize: NSFont.systemFontSize, weight: .semibold)
        return label
    }

    private func help(_ text: String) -> NSTextField {
        let label = NSTextField(wrappingLabelWithString: text)
        label.font = .systemFont(ofSize: NSFont.smallSystemFontSize)
        label.textColor = .secondaryLabelColor
        label.preferredMaxLayoutWidth = 510
        return label
    }

    private func separator() -> NSBox {
        let separator = NSBox()
        separator.boxType = .separator
        separator.widthAnchor.constraint(equalToConstant: 508).isActive = true
        return separator
    }

    private func row(_ title: String, _ control: NSView) -> NSStackView {
        let label = NSTextField(labelWithString: title)
        control.setAccessibilityLabel(title.isEmpty ? nil : title)
        let space = NSView()
        space.setContentHuggingPriority(.defaultLow, for: .horizontal)
        let line = NSStackView(views: [label, space, control])
        line.alignment = .centerY
        line.spacing = 10
        line.widthAnchor.constraint(equalToConstant: 508).isActive = true
        return line
    }

    private func multilineEditor(height: CGFloat) -> (editor: NSTextView, scroll: NSScrollView) {
        let scroll = NSScrollView()
        scroll.borderType = .bezelBorder
        scroll.hasVerticalScroller = true
        scroll.widthAnchor.constraint(equalToConstant: 508).isActive = true
        scroll.heightAnchor.constraint(equalToConstant: height).isActive = true
        let editor = NSTextView(frame: NSRect(x: 0, y: 0, width: 508, height: height))
        editor.isRichText = false
        editor.isVerticallyResizable = true
        editor.autoresizingMask = .width
        editor.textContainer?.widthTracksTextView = true
        editor.isAutomaticQuoteSubstitutionEnabled = false
        editor.isAutomaticDashSubstitutionEnabled = false
        editor.isAutomaticTextReplacementEnabled = false
        editor.font = .monospacedSystemFont(ofSize: NSFont.smallSystemFontSize, weight: .regular)
        editor.textContainerInset = NSSize(width: 4, height: 4)
        scroll.documentView = editor
        return (editor, scroll)
    }

    private func bind(_ control: NSControl, action: @escaping (NSControl) -> Void) {
        controlActions[ObjectIdentifier(control)] = action
        control.target = self
        control.action = #selector(controlDidChange(_:))
    }

    private func button(_ title: String, action: @escaping (NSControl) -> Void) -> NSButton {
        let button = NSButton(title: title, target: nil, action: nil)
        bind(button, action: action)
        return button
    }

    @objc private func controlDidChange(_ sender: NSControl) {
        controlActions[ObjectIdentifier(sender)]?(sender)
    }

    private func setLoginEnabled(_ enabled: Bool) {
        do {
            try LoginItemControlState.setEnabled(enabled, recoveryState: recovery?.state)
            refreshLoginControl()
        } catch {
            refreshLoginControl()
            loginStatus.stringValue = error.localizedDescription
            loginStatus.isHidden = false
        }
    }

    private func pickBlockedApps() {
        guard let window else { return }
        let panel = NSOpenPanel()
        panel.prompt = settingsText("Exclude")
        panel.allowsMultipleSelection = true
        panel.treatsFilePackagesAsDirectories = false
        panel.allowedContentTypes = [.applicationBundle]
        panel.directoryURL = FileManager.default.urls(for: .applicationDirectory, in: .localDomainMask).first
        panel.beginSheetModal(for: window) { [weak self] response in
            guard let self, response == .OK else { return }
            let identifiers = panel.urls.compactMap { Bundle(url: $0)?.bundleIdentifier }
            let merged = Set(self.lines(self.bundleEditor.string)).union(identifiers)
            self.bundleEditor.string = merged.sorted().joined(separator: "\n")
        }
    }

    private func lines(_ text: String) -> [String] {
        text.components(separatedBy: .newlines)
            .map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }
            .filter { !$0.isEmpty }
    }

    func reflectExcludedApp(_ bundleID: String) {
        guard window?.isVisible == true, !lines(bundleEditor.string).contains(bundleID) else { return }
        if !bundleEditor.string.isEmpty && !bundleEditor.string.hasSuffix("\n") {
            bundleEditor.string += "\n"
        }
        bundleEditor.string += bundleID
    }

    private func applyExclusions() {
        preferences.blockedBundleIDs = Set(lines(bundleEditor.string))
        exclusionStatus.stringValue = settingsText("Exclusions saved.")
    }

    private func shortcut(_ action: ShortcutAction) -> ClipboardShortcut? {
        switch action {
        case .panel: return preferences.panelShortcut
        case .pointer: return preferences.pointerShortcut
        case .quickPaste: return preferences.quickPasteShortcut
        case .pause: return preferences.pauseShortcut
        case .clearClipboard: return preferences.clearClipboardShortcut
        case .clearHistory: return preferences.clearHistoryShortcut
        case .local(let action): return preferences.panelShortcut(for: action)
        }
    }

    private func setShortcut(_ value: ClipboardShortcut?, for action: ShortcutAction) {
        if let value {
            var proposed = [value]
            if case .local(let panelAction) = action, value == panelAction.defaultShortcut, let legacy = panelAction.legacyShortcut {
                proposed.append(legacy)
            }
            if let duplicate = ShortcutAction.allCases.first(where: { other in
                other != action && proposed.contains { usesShortcut($0, for: other) }
            }) {
                showShortcutStatus(settingsText("Already assigned to “%@”.", duplicate.title))
                return
            }
            if case .local = action, value.isReservedInHistoryPanel {
                showShortcutStatus(settingsText("This shortcut is reserved for editing or pasting in history."))
                return
            }
        }
        switch action {
        case .panel: preferences.panelShortcut = value ?? .panelDefault
        case .pointer: preferences.pointerShortcut = value
        case .quickPaste: preferences.quickPasteShortcut = value
        case .pause: preferences.pauseShortcut = value
        case .clearClipboard: preferences.clearClipboardShortcut = value
        case .clearHistory: preferences.clearHistoryShortcut = value
        case .local(let action): preferences.setPanelShortcut(value, for: action)
        }
        endShortcutRecording()
        showShortcutStatus("")
        refreshShortcuts()
    }

    private func usesShortcut(_ value: ClipboardShortcut, for action: ShortcutAction) -> Bool {
        let current = shortcut(action)
        if current == value || (action == .panel && effectivePanelShortcut == value) { return true }
        if case .local(let panelAction) = action, current == panelAction.defaultShortcut {
            return panelAction.legacyShortcut == value
        }
        return false
    }

    private func showShortcutStatus(_ message: String) {
        shortcutStatus.stringValue = message
        shortcutStatusFooter?.isHidden = message.isEmpty
    }

    private func refreshShortcuts() {
        let configuredPanel = preferences.panelShortcut
        for (action, control) in shortcutButtons {
            let assigned = shortcut(action)
            control.title = recordedAction == action ? settingsText("Press keys…") : (assigned?.displayLabel ?? settingsText("Record…"))
        }
        if let active = effectivePanelShortcut, active != configuredPanel {
            shortcutFallback.stringValue = uiText("Using %@ to open history because %@ is in use.",
                                                 active.displayLabel, configuredPanel.displayLabel)
        } else {
            shortcutFallback.stringValue = ""
        }
        shortcutFallback.isHidden = shortcutFallback.stringValue.isEmpty
    }

    private func startShortcutRecording(_ action: ShortcutAction) {
        endShortcutRecording()
        recordedAction = action
        showShortcutStatus("")
        preferences.onShortcutRecordingChange?(true)
        keyMonitor = NSEvent.addLocalMonitorForEvents(
            matching: [.keyDown, .leftMouseDown, .rightMouseDown]
        ) { [weak self] event in
            guard let self, self.window?.isKeyWindow == true, let action = self.recordedAction else { return event }
            if event.type != .keyDown {
                self.endShortcutRecording()
                return event
            }
            if event.keyCode == UInt16(kVK_Escape) {
                self.endShortcutRecording()
            } else if let value = ClipboardShortcut.recorded(from: event) {
                self.setShortcut(value, for: action)
            } else {
                self.showShortcutStatus(settingsText("Use Command, Control, Option, or a function key."))
            }
            return nil
        }
        refreshShortcuts()
    }

    private func endShortcutRecording() {
        guard let keyMonitor else { return }
        NSEvent.removeMonitor(keyMonitor)
        self.keyMonitor = nil
        recordedAction = nil
        preferences.onShortcutRecordingChange?(false)
        refreshShortcuts()
    }
}
