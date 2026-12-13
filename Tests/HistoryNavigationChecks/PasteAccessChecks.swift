import AppKit
import Carbon
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkPinnedPasteDestination() throws {
        // Application handles are used only as identities. No event is posted to them.
        let candidates = NSWorkspace.shared.runningApplications.filter {
            $0.processIdentifier > 0 && $0.processIdentifier != getpid() && !$0.isTerminated
        }.prefix(2)
        guard let first = candidates.first, let second = candidates.last, first != second else {
            throw Failure(message: "Need two running application identities for the destination check")
        }
        let panel = HistoryWindow()
        let window = panel.window!
        try expect(window.collectionBehavior.contains(.canJoinAllSpaces) && window.level == .popUpMenu &&
                   !window.isMovableByWindowBackground, "The unpinned picker opens at menu level across Spaces")
        panel.invocationTarget = first
        var current: NSRunningApplication? = second
        panel.currentPasteTarget = { current }
        panel.pastesSelection = false
        try expect(panel.pasteTarget == first, "Manual paste still prepares formats for the original app")
        func pin() throws {
            let menu = panel.historyToolsMenu()
            let index = menu.indexOfItem(withTitle: uiText("Keep Window Open"))
            try expect(index >= 0, "The picker has a pin command")
            menu.performActionForItem(at: index)
        }
        try pin()
        try expect(panel.isPinnedPanel && panel.pasteTarget == second && window.level == .floating,
                   "A pinned picker follows the current application")
        try pin()
        current = first
        try expect(!panel.isPinnedPanel && panel.pasteTarget == second && window.level == .modalPanel,
                   "Unpinning freezes the current target instead of restoring the stale invocation")
        try pin()
        current = nil
        try pin()
        try expect(panel.invocationTarget == nil && panel.pasteTarget == nil, "An absent destination clears the old app")
        panel.invocationTarget = .current
        try expect(panel.pasteTarget == nil, "The picker cannot paste into its own process")
        let separate = HistoryWindow(mode: .standalone)
        separate.invocationTarget = second
        try expect(separate.pasteTarget == nil, "A standalone window never has a paste target")
        window.alphaValue = 0
        window.ignoresMouseEvents = true
        window.orderFront(nil)
        defer { window.orderOut(nil) }
        try pin()
        panel.finishPasteConfirmation(manual: false)
        try expect(panel.isPresented && panel.isPinnedPanel, "Automatic confirmation keeps the picker open")
        panel.finishPasteConfirmation(manual: true)
        try expect(panel.isPresented && panel.isPinnedPanel, "Manual confirmation keeps the picker open")
        try pin()
        panel.togglePresentedPanelFromShortcut()
        try expect(!panel.isPresented, "The global shortcut closes an unpinned panel")
        window.orderFront(nil)
        panel.finishPasteConfirmation(manual: true)
        try expect(!panel.isPresented, "Manual confirmation dismisses an unpinned panel")
        print("PASS manual paste destination, window levels and target changes when unpinning")
    }

    static func checkPasteAccess() throws {
        let domain = "dev.openclipboard.paste-introduction.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: domain)!
        defer { defaults.removePersistentDomain(forName: domain) }
        let preferences = AppPreferences(defaults: defaults)
        try expect(!preferences.hasOfferedPasteAccess, "A new installation introduces paste access once")
        preferences.hasOfferedPasteAccess = true
        let relaunched = AppPreferences(defaults: UserDefaults(suiteName: domain)!)
        try expect(relaunched.hasOfferedPasteAccess && relaunched.pasteImmediately,
                   "Remember the introduction after relaunch without changing paste preferences")
        let alert = PasteAccessGuide.permissionAlert()
        try expect(alert.messageText.contains(PasteAccessGuide.paneName) && alert.informativeText.contains("⌘V")
                   && alert.buttons.count == 2 && alert.buttons.last?.keyEquivalent == "\u{1b}",
                   "Permission prompt allows manual paste and cancellation")
        let size = NSSize(width: 430, height: 132)
        let screen = NSRect(x: -1600, y: 80, width: 1600, height: 940)
        for settings in [NSRect(x: -1270, y: 290, width: 720, height: 570),
                         NSRect(x: -1400, y: 90, width: 640, height: 750),
                         NSRect(x: -820, y: 100, width: 680, height: 750)] {
            let origin = PasteAccessGuide.origin(size: size, visible: screen, settings: settings)
            let guide = NSRect(origin: origin, size: size)
            try expect(screen.contains(guide) && !settings.intersects(guide),
                       "The guide can sit below or beside System Settings on an external display")
        }
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("Fixture.app")
        let guide = PasteAccessGuide(applicationURL: url)
        let root = guide.window!.contentView!
        root.layoutSubtreeIfNeeded()
        let icon = root.subviews.compactMap { $0 as? PasteAccessIcon }.first
        try expect(icon?.applicationURL == url && icon?.isHidden == false && !guide.window!.isVisible,
                   "The guide uses the actual application bundle without presenting or accessing System Settings")
        var grants = 0
        var closes = 0
        guide.onGrant = { grants += 1 }
        guide.onClose = { closes += 1 }
        guide.update(granted: false)
        try expect(grants == 0 && !guide.granted, "A denied check never reports success")
        guide.update(granted: true)
        guide.update(granted: true)
        try expect(grants == 1 && guide.granted && icon?.isHidden == true, "Grant updates once and removes the draggable icon")
        guide.close()
        try expect(closes == 1, "The guide releases its owner on close")
        print("PASS automatic paste guide, manual fallback, positioning, permission and close state")
    }

    static func checkCandidateInteraction() throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        try store.recordBatch((0..<24).map { index in
            let value = "Item \(index)"
            return ClipDraft(kind: .text, title: value, text: value, payload: .init(items: [
                .init(representations: [.init(type: "public.utf8-plain-text", data: Data(value.utf8))])
            ]))
        })
        let rows = try store.entries()
        try checkCandidateActivation(rows: rows)
        for style in HistoryPanelStyle.allCases {
            let history = HistoryWindow()
            let window = history.window!
            window.setContentSize(NSSize(width: 400, height: 1050))
            history.resolveStyle = { _ in style }
            history.onFilter = { _, _, _, _ in rows }
            history.navigate(.all)
            window.contentView?.layoutSubtreeIfNeeded()
            try expect(history.candidateShortcut(at: 0) == nil, "Row hints are hidden until the modifier is held")
            history.updateCandidateModifiers(.command)
            try expect(history.candidateShortcut(at: 0) == "⌘ 1" && history.candidateShortcut(at: 10) == nil,
                       "The first ten visible clips have direct shortcuts in \(style)")
            if style != .grid {
                try expect(history.candidateShortcut(at: 9) == "⌘ 0", "The tenth shortcut uses zero")
            }
            history.updateCandidateModifiers([])
            try expect(history.candidateShortcut(at: 0) == nil, "Releasing the modifier hides hints")
            history.updateCandidateModifiers([.command, .shift])
            try expect(history.candidateShortcut(at: 0) == nil, "The default panel opener is not a digit shortcut")
            history.updateCandidateModifiers([.command, .option, .capsLock])
            try expect(history.candidateShortcut(at: 0) == "⌘ 1", "The format modifier still allows number shortcuts")
            history.candidatePasteModifier = .control
            history.updateCandidateModifiers(.command)
            try expect(history.candidateShortcut(at: 0) == nil, "Ignore a nonmatching modifier")
            history.updateCandidateModifiers(.control)
            try expect(history.candidateShortcut(at: 1) == "⌃ 2", "Honor customized digit modifier")
            history.updateCandidateModifiers([])

            func key(_ code: Int, _ text: String, _ flags: NSEvent.ModifierFlags) -> NSEvent {
                NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: flags, timestamp: 0,
                    windowNumber: window.windowNumber, context: nil, characters: text,
                    charactersIgnoringModifiers: text, isARepeat: false, keyCode: UInt16(code))!
            }
            try expect(history.selectContextTarget(at: 2) && history.selectedEntries() == [rows[2]],
                       "Context click replaces a single selection")
            if style == .grid {
                _ = history.handleKey(key(kVK_LeftArrow, "\u{f702}", .shift))
            } else {
                _ = history.handleKey(key(kVK_UpArrow, "\u{f700}", .shift))
            }
            let selection = history.selectedEntries()
            try expect(selection == [rows[2], rows[1]] && history.selectContextTarget(at: 4) && history.selectedEntries() == selection,
                       "Context click outside a multiple selection preserves reverse selection order")
            var submitted: [[ClipSummary]] = []
            history.onAction = { _, clips in submitted.append(clips) }
            // The confirmation requires a visible window. Keep it transparent and noninteractive.
            window.alphaValue = 0
            window.ignoresMouseEvents = true
            window.orderFront(nil)
            defer { window.orderOut(nil) }
            history.updateCandidateModifiers(.control)
            var deleted = false
            history.requestDeletionConfirmation(for: selection) { _ in deleted = true }
            try expect(history.candidateShortcut(at: 0) == nil, "Opening the confirmation clears held number hints")
            history.updateCandidateModifiers(.control)
            let result = history.handleKey(key(kVK_ANSI_1, "1", .control))
            try expect(result == nil && !deleted && submitted.isEmpty && history.candidateShortcut(at: 0) == nil,
                       "A digit cannot paste during delete confirmation")
            _ = history.handleKey(key(kVK_Escape, "\u{1b}", []))
            try expect(!deleted && history.selectedEntries() == selection, "Escape cancels deletion and preserves selection")
            let point = try candidatePoint(history, id: rows[1].id)
            try clickCandidate(history, at: point, count: 1)
            try clickCandidate(history, at: point, count: 2)
            history.activateCandidate(at: 1)
            _ = history.handleKey(key(kVK_Return, "\r", []))
            let ordered = Array(rows[1...2])
            try expect(submitted == [ordered, ordered], "Double click and Return use the whole selection in display order")
            history.activateCandidate(at: -1)
            try expect(submitted.count == 2, "Empty space cannot activate a previous selection")
            submitted.removeAll()
            _ = history.handleKey(key(kVK_ANSI_C, "c", .command))
            guard let menu = history.entryMenu(at: 1, option: false),
                  let copy = menu.item(withTitle: uiText("Copy %lld Items", Int64(selection.count))) else {
                throw Failure(message: "Missing Copy action for the reverse selection")
            }
            menu.performActionForItem(at: menu.indexOfItem(withTitle: copy.title))
            try expect(submitted == [ordered, ordered] && history.selectedEntries() == selection,
                       "Command-C and context Copy use display order without reordering the selection in \(style)")
            _ = history.handleKey(key(kVK_Space, " ", []))
            try expect(submitted.last == [rows[2]], "Preview still starts on the first selected clip")
            _ = history.handleKey(key(kVK_ANSI_3, "3", .control))
            try expect(submitted.count == 4 && submitted.last == [rows[2]], "Digit selection works with no hint animation in flight")
        }
        print("PASS held digit modifiers, right-click selection and ordered double-click activation in all three layouts")
    }
}
