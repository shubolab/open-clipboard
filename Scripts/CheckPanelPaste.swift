import AppKit
import Carbon
@testable import ClipboardCore
@testable import OpenClipboard

/// Route the application's actual shortcut handlers without taking any hot
/// keys away from other apps or the running clipboard service.
@MainActor
private final class PanelKeys: HotKeyRegistering {
    private(set) var handlers = [ClipboardShortcut: () -> Void]()
    func register(_ shortcut: ClipboardShortcut, handler: @escaping () -> Void) throws {
        guard handlers[shortcut] == nil else { throw HotKey.RegistrationError.conflict }
        handlers[shortcut] = handler
    }
    func unregister(_ shortcut: ClipboardShortcut) { handlers[shortcut] = nil }
    func removeAll() { handlers.removeAll() }
}

/// Exercise the focus changes between two real processes without permission to
/// post system events. Only the child reads the private pasteboard and receives
/// the recorded keys. It has no route to post them to the user's desktop.
@MainActor
private final class PanelEvents: PasteEvents {
    enum Mode { case allowed, denied, lostFocus }
    var mode = Mode.allowed
    var receiver: pid_t = -1
    var sent: [(pid_t, CGEvent, CGEvent)] = []
    var permissionChecks = 0

    var foregroundPID: pid_t? {
        if mode == .lostFocus { return -1 }
        return NSWorkspace.shared.frontmostApplication?.processIdentifier
    }
    var canPost: Bool {
        permissionChecks += 1
        return mode == .allowed
    }
    func activate(_ target: NSRunningApplication) {
        guard target.processIdentifier == receiver else { return }
        NSApp.yieldActivation(to: target)
        target.activate()
    }
    func waitForActivation() async throws { try await Task.sleep(for: .milliseconds(20)) }
    func send(_ down: CGEvent, _ up: CGEvent, to pid: pid_t) { sent.append((pid, down, up)) }
}

private final class TestEditor: NSTextView {
    var board: NSPasteboard?
    private(set) var pastes = 0
    override func validateMenuItem(_ menuItem: NSMenuItem) -> Bool {
        // AppKit otherwise validates Paste against the system pasteboard,
        // even though this editor actually reads only the named board.
        guard menuItem.action == #selector(NSText.paste(_:)) else { return super.validateMenuItem(menuItem) }
        guard let board, board.name != .general else { return false }
        return isEditable && board.availableType(from: [.string]) != nil
    }

    override func paste(_ sender: Any?) {
        guard let board, board.name != .general, readSelection(from: board) else { return }
        pastes += 1
    }
}

@MainActor @main
struct CheckPanelPaste {
    private struct Failure: Error { let reason: String }
    private static let example = "第二条 🌱"
    private static func check(_ value: @autoclosure () -> Bool, _ reason: String) throws {
        if !value() { throw Failure(reason: reason) }
    }
    private static func wait(_ reason: String, until ready: () -> Bool) async throws {
        for _ in 0..<150 {
            if ready() { return }
            try await Task.sleep(for: .milliseconds(20))
        }
        throw Failure(reason: reason)
    }

    static func main() {
        let app = NSApplication.shared
        let arguments = Array(CommandLine.arguments.dropFirst())
        if arguments.count == 2, arguments.first == "--editor" {
            // A real paste destination is a foreground app. Two accessory
            // processes may own key panels while another app stays frontmost.
            app.setActivationPolicy(.regular)
            Task {
                do { try await receive(boardName: arguments[1]); exit(0) }
                catch { fputs("Editor failed: \(error)\n", stderr); exit(1) }
            }
            app.run()
            return
        }
        app.setActivationPolicy(.accessory)
        guard arguments.count == 3, arguments.prefix(2) == ["--test-mode", "--data-directory"] else { exit(2) }
        let events = PanelEvents()
        let keys = PanelKeys()
        let delegate = AppDelegate(testPasteEvents: events, testHotKeys: keys)
        app.delegate = delegate
        Task {
            do {
                try await run(delegate, events, keys)
                print("Completed panel paste checks")
                app.terminate(nil)
            }
            catch { fputs("Panel check failed: \(error)\n", stderr); exit(1) }
        }
        app.run()
    }

    private static func receive(boardName: String) async throws {
        let board = NSPasteboard(name: .init(boardName))
        guard board.name != .general else { throw Failure(reason: "Expected an isolated pasteboard") }
        let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 310, height: 80),
                              styleMask: [.titled], backing: .buffered, defer: false)
        window.title = "Open Clipboard · Paste test"
        let editor = TestEditor(frame: window.contentView!.bounds)
        editor.board = board
        editor.isRichText = false
        editor.string = "before[replace]after"
        editor.setSelectedRange(NSRange(location: 7, length: 7))
        window.contentView = editor
        let menu = NSMenu()
        let edit = menu.addItem(withTitle: "Edit", action: nil, keyEquivalent: "")
        edit.submenu = NSMenu(title: "Edit")
        edit.submenu?.addItem(withTitle: "Paste", action: #selector(NSText.paste(_:)), keyEquivalent: "v")
        NSApp.mainMenu = menu
        window.center()
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
        defer { window.orderOut(nil) }
        try check(window.makeFirstResponder(editor), "Could not focus test editor")
        try await wait("Editor never became active") { NSApp.isActive && window.isKeyWindow }
        let bytes = await Task.detached { FileHandle.standardInput.readDataToEndOfFile() }.value
        guard let packet = try PropertyListSerialization.propertyList(from: bytes, format: nil) as? [Data],
              packet.count == 2, let key = KeyboardLayout.current?.commandVKeyCode,
              let down = CGEvent(withDataAllocator: nil, data: packet[0] as CFData),
              let up = CGEvent(withDataAllocator: nil, data: packet[1] as CFData),
              down.type == .keyDown, up.type == .keyUp, let press = NSEvent(cgEvent: down) else {
            throw Failure(reason: "Missing paste event pair")
        }
        for event in [down, up] {
            try check(event.flags == .maskCommand && event.getIntegerValueField(.keyboardEventKeycode) == Int64(key),
                      "Unexpected paste shortcut")
        }
        try await wait("Focus was not returned to the editor") {
            NSApp.isActive && window.isKeyWindow && window.firstResponder === editor
        }
        try check(menu.performKeyEquivalent(with: press), "The receiver did not recognize Command-V")
        try check(editor.pastes == 1 && editor.string == "before[" + example + "]after", "Incorrect editor replacement")
    }

    // Queue input only inside this test application, including shortcut recording.
    private static func keyEvent(_ keyCode: Int, _ text: String, _ flags: NSEvent.ModifierFlags = [],
                                 in window: NSWindow) throws -> NSEvent {
        guard let event = NSEvent.keyEvent(with: .keyDown, location: .zero,
            modifierFlags: flags, timestamp: ProcessInfo.processInfo.systemUptime, windowNumber: window.windowNumber,
            context: nil, characters: text, charactersIgnoringModifiers: text, isARepeat: false,
            keyCode: UInt16(keyCode)) else { throw Failure(reason: "Could not create the test key event") }
        return event
    }

    private static func key(_ keyCode: Int, _ text: String, _ flags: NSEvent.ModifierFlags = [], in window: NSWindow) throws {
        try check(window.isKeyWindow, "Test window has no keyboard focus")
        NSApp.postEvent(try keyEvent(keyCode, text, flags, in: window), atStart: false)
    }

    private static func run(_ delegate: AppDelegate, _ events: PanelEvents, _ keys: PanelKeys) async throws {
        try await wait("Missing isolated test session") { delegate.panelTestSession != nil }
        guard let (store, writer, preferences, button) = delegate.panelTestSession else {
            throw Failure(reason: "Missing clipboard")
        }
        let board = writer.inspectionPasteboard
        defer { board.releaseGlobally() }
        try check(preferences.quickPasteSource == .latest, "Fresh quick paste should target the newest clip")
        preferences.quickPasteSource = .firstResult
        try await checkWelcome(delegate, preferences: preferences, board: board, keys: keys, button: button)
        let digit = ClipboardShortcut(keyCode: UInt16(kVK_ANSI_1), modifiers: NSEvent.ModifierFlags.command.rawValue)
        preferences.clearClipboardShortcut = digit
        try check(keys.handlers[digit] == nil && preferences.clearClipboardShortcut == digit
                  && button.toolTip?.contains(digit.displayLabel) == true, "Digit must take priority over Clear Clipboard")
        preferences.candidatePasteModifier = .control
        try check(keys.handlers[digit] != nil, "Clear Clipboard failed to recover after moving candidate selection")
        preferences.candidatePasteModifier = .command
        try check(keys.handlers[digit] == nil, "Restoring candidate selection must release its number")
        let receiver = Process(), pipe = Pipe()
        receiver.executableURL = URL(fileURLWithPath: CommandLine.arguments[0])
        receiver.arguments = ["--editor", board.name.rawValue]
        receiver.standardInput = pipe
        try receiver.run()
        defer {
            try? pipe.fileHandleForWriting.close()
            if receiver.isRunning { receiver.terminate() }
        }
        events.receiver = receiver.processIdentifier
        try await wait("Receiver did not activate") { events.foregroundPID == receiver.processIdentifier }
        let examples = ["第一条", example, "第三条"] + (4...32).map { "第\($0)条" }
        let paging = (33...175).map { "Paging sample \($0)" }
        let start = Date()
        try store.recordBatch((examples + paging).enumerated().map { index, text in
            let data = ClipboardRepresentation(type: NSPasteboard.PasteboardType.string.rawValue, data: Data(text.utf8))
            return ClipDraft(kind: .text, title: text, text: text,
                             payload: .init(items: [.init(representations: [data])]),
                             createdAt: start.addingTimeInterval(-Double(index)))
        })

        // Simulate a slow write without racing a real large image. The main
        // thread must present the picker and accept input before we unlock it.
        let releaseStore = DispatchSemaphore(value: 0)
        let gaveUp = DispatchSemaphore(value: 0)
        defer { releaseStore.signal() }
        var introductions = 0
        var cancellations = 0
        delegate.onTestPasteAccessAlert = { alert in
            introductions += 1
            // Run the application's own modal, clicking only its Cancel button.
            let timer = Timer(timeInterval: 0.15, repeats: false) { _ in
                MainActor.assumeIsolated {
                    guard NSApp.modalWindow === alert.window,
                          let cancel = alert.buttons.last, cancel.keyEquivalent == "\u{1b}" else {
                        NSApp.abortModal()
                        return
                    }
                    cancellations += 1
                    cancel.performClick(nil)
                }
            }
            RunLoop.main.add(timer, forMode: .modalPanel)
        }
        defer { delegate.onTestPasteAccessAlert = nil }
        for (round, mode) in [PanelEvents.Mode.denied, .lostFocus, .allowed, .denied, .allowed].enumerated() {
            events.mode = mode
            preferences.pasteImmediately = round != 2
            try check(NSWorkspace.shared.frontmostApplication?.processIdentifier == receiver.processIdentifier,
                      "External focus changed before opening")
            if round == 0 {
                await withCheckedContinuation { ready in
                    DispatchQueue.global(qos: .utility).async {
                        store.synchronized {
                            ready.resume()
                            if releaseStore.wait(timeout: .now() + 2) == .timedOut { gaveUp.signal() }
                        }
                    }
                }
                board.declareTypes([.string], owner: nil)
            }
            if round == 1 || round == 2 {
                guard let show = keys.handlers[.panelDefault] else { throw Failure(reason: "History shortcut missing") }
                if round == 1 {
                    // No incoming copy to take the separate capture-wait path.
                    // Hold both the collection metadata and first-page reads.
                    let version = board.changeCount
                    let listID = try store.createList(name: "Opening fixture")
                    try check(!writer.needsCapture(version), "Expected an idle clipboard before the shortcut")
                    try await withLockedStore(store) {
                        show()
                        try await wait("Ordinary shortcut waited for the history store") {
                            NSApp.keyWindow?.windowController is HistoryWindow
                        }
                        guard let panel = NSApp.keyWindow, let picker = panel.windowController as? HistoryWindow else {
                            throw Failure(reason: "Missing locked picker")
                        }
                        try check(!picker.isWaitingForOpeningCapture && picker.visibleEntries.isEmpty,
                                  "An ordinary opening must wait for its own page without exposing stale rows")
                        try key(kVK_DownArrow, "\u{f701}", in: panel)
                        try await wait("The locked picker could not take keyboard input") {
                            panel.firstResponder is NSTableView
                        }
                        try check(board.changeCount == version && picker.visibleEntries.isEmpty,
                                  "Opening navigation must not use the previous selection")
                    }
                    try await wait("The ordinary opening missed the updated collections or first page") {
                        guard let picker = NSApp.keyWindow?.windowController as? HistoryWindow else { return false }
                        return picker.sections.contains { $0.filter == .list(listID) } && !picker.visibleEntries.isEmpty
                    }
                } else { show() }
            } else {
                button.performClick(nil)
            }
            if round == 0 {
                try check(gaveUp.wait(timeout: .now()) == .timedOut, "Opening the picker blocked on the history writer")
            }
            try await wait("Menu bar button did not open a picker") { NSApp.keyWindow?.windowController is HistoryWindow }
            guard var panel = NSApp.keyWindow, let history = panel.windowController as? HistoryWindow else {
                throw Failure(reason: "Picker is missing")
            }
            if round == 4 {
                history.onSwitchMode?()
                try await wait("The standalone window did not activate") {
                    history.mode == .standalone && history.window?.isKeyWindow == true &&
                        writer.currentTarget()?.processIdentifier == getpid()
                }
                history.onSwitchMode?()
                try await wait("No floating picker after switching back") {
                    history.mode == .panel && history.window?.isKeyWindow == true &&
                        NSWorkspace.shared.frontmostApplication?.processIdentifier == receiver.processIdentifier
                }
                guard let replacement = history.window else { throw Failure(reason: "Missing floating picker") }
                panel = replacement
            }
            try check(history.pasteTarget?.processIdentifier == receiver.processIdentifier, "Incorrect paste destination")
            if round == 1 || round == 3 {
                guard let host = button.window, let screen = host.screen else {
                    throw Failure(reason: "Status item has no screen")
                }
                let icon = host.convertToScreen(button.convert(button.bounds, to: nil))
                let area = screen.visibleFrame.insetBy(dx: 8, dy: 8)
                let valid = HistoryPanelPlacement.containsMenuBarButton(icon, screen: screen.frame,
                                                                        menuBarHeight: NSStatusBar.system.thickness)
                if valid {
                    let x = min(max(icon.minX, area.minX), area.maxX - panel.frame.width)
                    try check(abs(panel.frame.minX - x) <= 1 && panel.frame.maxY <= icon.minY,
                              "Menu click and shortcut should open under the status item in round \(round): \(icon), \(panel.frame)")
                }
            }
            if round == 1 {
                try await checkLockedPaging(delegate, store: store, history: history, panel: panel, board: board)
            }
            history.navigate(.all, search: "条")
            var owner = board.changeCount
            var synchronousOpeningRead = false
            var backgroundOpeningRead = false
            if round == 0 {
                guard let query = history.onSearch, let filter = history.onFilter else {
                    throw Failure(reason: "Missing history readers")
                }
                history.onFilter = { group, text, offset, limit in
                    synchronousOpeningRead = true
                    return filter(group, text, offset, limit)
                }
                history.onSearch = { terms, offset, limit, fromEnd, cancellation, completion in
                    backgroundOpeningRead = true
                    query(terms, offset, limit, fromEnd, cancellation, completion)
                }
                let incoming = "A pending copy at picker launch"
                try check(history.isWaitingForOpeningCapture, "Expected the pending copy to delay picker results")
                try key(kVK_DownArrow, "\u{f701}", in: panel)
                try key(kVK_ANSI_V, "v", .command, in: panel)
                try await Task.sleep(for: .milliseconds(40))
                releaseStore.signal()
                try check(gaveUp.wait(timeout: .now()) == .timedOut, "Keyboard input blocked on the history writer")
                try check(history.isWaitingForOpeningCapture && board.changeCount == owner &&
                          board.setString(incoming, forType: .string), "Early Command-V lost the pending copy")
                try await wait("Missing capture before Command-V confirmation") {
                    (try? store.entries(search: incoming).first?.title) == incoming
                }
            } else {
                try await wait("First search result missing") { history.selectedEntries().first?.title == "第一条" }
            }
            if round == 1 {
                try await checkPreviewLoading(delegate, store: store, history: history, panel: panel, board: board)
                try await checkSearchLoading(store, history: history, panel: panel, board: board,
                                             destination: receiver.processIdentifier)
            } else if !preferences.pasteImmediately {
                try await checkQuickPasteFocusLoss(delegate, store: store, history: history, panel: panel,
                                                   board: board, destination: receiver.processIdentifier)
                func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
                guard let root = panel.contentView,
                      let list = descendants(root).compactMap({ $0 as? NSTableView }).first(where: { $0.doubleAction != nil }),
                      let scroll = list.enclosingScrollView else { throw Failure(reason: "Missing candidate list") }
                history.updateCandidateModifiers(.command)
                scroll.contentView.scroll(to: NSPoint(x: 0, y: 60))
                scroll.reflectScrolledClipView(scroll.contentView)
                try check(history.candidateShortcut(at: 1) == "⌘ 1", "Expected the second clip to be numbered first")
                try key(kVK_ANSI_1, "1", .command, in: panel)
            } else if round != 0 {
                try key(kVK_DownArrow, "\u{f701}", in: panel)
                try await wait("Down did not select the next clip") { history.selectedEntries().first?.title == example }
                try await checkLockedSinglePaste(delegate, store: store, history: history, panel: panel,
                                                 board: board, events: events, cancel: round == 4)
                if round == 4 {
                    // The source publishes its string after the user confirms a different clip.
                    let incoming = "A copy still being published"
                    owner = board.declareTypes([.string], owner: nil)
                    try key(kVK_Return, "\r", in: panel)
                    try await Task.sleep(for: .milliseconds(40))
                    try check(board.changeCount == owner && board.setString(incoming, forType: .string),
                              "Confirmation overwrote a pending incoming copy")
                    try await wait("The incoming copy was lost before writing the selection") {
                        (try? store.entries(search: incoming).first?.title) == incoming
                    }
                }
            }
            try await wait("Confirmation did not close the panel and write the selection in round \(round + 1)") {
                !panel.isVisible && board.changeCount != owner && board.string(forType: .string) == example
            }
            try await wait("Statistics did not update") {
                guard let stats = try? store.usageStatistics() else { return false }
                return stats.copies + stats.pastes >= round + 1
            }
            let stats = try store.usageStatistics()
            if round == 0 {
                try check(backgroundOpeningRead && !synchronousOpeningRead,
                          "Resolving a pending copy must read the first search page in the background")
                try await wait("Cancel did not return focus to the editor") {
                    cancellations == 1 && NSApp.modalWindow == nil && events.foregroundPID == receiver.processIdentifier
                }
            }
            let successes = round == 4 ? 1 : 0
            let checks = (round >= 3 ? 2 : 1) + successes
            try check(stats.pastes == successes && stats.copies == round + 1 - successes
                      && events.sent.count == successes && events.permissionChecks == checks,
                      "Wrong event or reuse count in round \(round + 1)")
            try check(introductions == 1 && preferences.hasOfferedPasteAccess && preferences.pasteImmediately == (round != 2),
                      "An automatic paste attempt must explain access once without disabling future automatic pastes")
        }
        let (pid, down, up) = events.sent[0]
        guard pid == receiver.processIdentifier, let press = down.data, let release = up.data else {
            throw Failure(reason: "Unexpected paste destination")
        }
        let packet = try PropertyListSerialization.data(fromPropertyList: [press as Data, release as Data],
                                                        format: .binary, options: 0)
        try pipe.fileHandleForWriting.write(contentsOf: packet)
        try pipe.fileHandleForWriting.close()
        try await wait("Receiver did not finish") { !receiver.isRunning }
        try check(receiver.terminationStatus == 0, "Receiver failed to paste")
        print("PASS menu bar picker, search, Down, Return, scroll, Command-1, target PID, recorded key pair and receiver Edit > Paste")
        print("PASS denied permission, loss of focus, manual copy and one recorded paste counted once each")
        print("PASS permission prompt cancellation, focus restoration, no repeated modal and later authorized paste")
        print("PASS return from standalone history to the floating picker restores the external destination")
        print("PASS delayed incoming copy saved while the receiver gets the confirmed selection")
        print("PASS menu bar picker queues Down and Command-V before the source publishes its text")
        print("PASS first picker presentation and keyboard input while another thread holds the history store")
        print("PASS ordinary shortcut, keyboard input and collection refresh while the history store is locked")
        print("PASS a locked short paste resumes after unlock unless Find or a selection round trip cancels it")
        print("PASS typing, Down and Return during a locked search, cancellation on retyping and correct paste destination")
        print("PASS history shortcut dispatch, competing Clear Clipboard action suspended and restored after modifier change")
        try await checkRapidReopen(delegate, preferences: preferences, keys: keys, button: button, board: board)

        let title = "Editor fixture"
        func openEditor(creating: Bool) async throws -> (ClipboardDialog, NSTextView) {
            button.performClick(nil)
            try await wait("Menu bar did not reopen") { NSApp.keyWindow?.windowController is HistoryWindow }
            guard let panel = NSApp.keyWindow, let picker = panel.windowController as? HistoryWindow else {
                throw Failure(reason: "Missing editor launcher")
            }
            picker.navigate(.all, search: creating ? "" : title)
            if !creating {
                try await wait("Missing the two text editor candidates") {
                    picker.visibleEntries.map(\.title) == [title + " alternate", title] &&
                        picker.pasteContext?.ids == [picker.visibleEntries[0].id]
                }
                let target = picker.visibleEntries[1].id
                try await withLockedStore(store) {
                    try key(kVK_ANSI_E, "e", .command, in: panel)
                    try await wait("Command-E did not start a background read") { delegate.isLoadingEditorForTesting }
                    try key(kVK_DownArrow, "\u{f701}", in: panel)
                    try await wait("A pending editor blocked changing the selection") { picker.pasteContext?.ids == [target] }
                }
                try await wait("The superseded editor request did not finish") { !delegate.isLoadingEditorForTesting }
                try check(panel.isKeyWindow && picker.pasteContext?.ids == [target],
                          "The old row opened an editor after selecting a different clip")
            }
            try key(creating ? kVK_ANSI_N : kVK_ANSI_E, creating ? "n" : "e", .command, in: panel)
            try await wait("Editor did not become key") { NSApp.keyWindow?.windowController is ClipboardDialog }
            guard let window = NSApp.keyWindow, let dialog = window.windowController as? ClipboardDialog,
                  let field = window.firstResponder as? NSTextView, window.sheetParent == nil, !panel.isVisible
            else { throw Failure(reason: "Expected a focused standalone editor") }
            return (dialog, field)
        }
        let version = board.changeCount
        let (new, field) = try await openEditor(creating: true)
        field.string = title
        let buttons = new.window?.toolbar?.items.compactMap(\.view).flatMap(\.subviews).compactMap { $0 as? NSButton }
        guard let mode = buttons?.first(where: { $0.title == settingsText("Use Rich Text") }) else {
            throw Failure(reason: "Missing rich text toolbar control")
        }
        mode.performClick(nil)
        field.textStorage?.addAttribute(.font, value: NSFont.boldSystemFont(ofSize: 19),
                                        range: NSRange(location: 0, length: 6))
        let clip = try await checkLockedEditorSave(delegate, store: store, dialog: new, field: field)
        let other = try store.record(AppDelegate.textDraft(title + " alternate",
                                                          createdAt: clip.createdAt.addingTimeInterval(1)))
        let (existing, rich) = try await openEditor(creating: false)
        let font = rich.attributedString().attribute(.font, at: 0, effectiveRange: nil) as? NSFont
        try check(rich.string == title && rich.isRichText && font?.pointSize == 19, "Missing style on reopen")
        rich.string = "Updated editor fixture"
        let (concurrent, newer) = try await openEditor(creating: false)
        try store.delete(other)
        try check(newer !== rich && newer.string == title, "Two windows must hold independent drafts")
        newer.string = "Other change"
        concurrent.primaryButton.performClick(nil)
        try await wait("Second editor did not finish saving") { concurrent.window?.isVisible == false }
        existing.window?.makeKeyAndOrderFront(nil)
        try await wait("First editor did not recover focus") { existing.window?.isKeyWindow == true }
        existing.primaryButton.performClick(nil)
        let conflict = ClipEditError.changedClip.localizedDescription
        func showsConflict(_ view: NSView) -> Bool {
            guard !view.isHidden else { return false }
            if let label = view as? NSTextField, label.stringValue == conflict { return true }
            return view.subviews.contains(where: showsConflict)
        }
        try await wait("A conflicting save did not report its error and restore editing") {
            guard let window = existing.window, window.firstResponder === rich, rich.isEditable else { return false }
            return window.contentView.map(showsConflict) == true
        }
        let current = try store.entry(for: clip.id)
        try check(existing.window?.isVisible == true && existing.window?.firstResponder === rich &&
                  current?.text == "Other change" && rich.string == "Updated editor fixture",
                  "A conflicting save must keep the draft and the competing change")
        existing.finish()
        try check(board.changeCount == version, "Editing a clip must not write to the clipboard")
        print("PASS picker Command-N, rich save, Command-E, concurrent edit conflict and clipboard isolation")
        print("PASS locked editor load cancels on a new selection, Command-S waits for one write before closing")

        let listID = try store.createList(name: "Drop target")
        let filenames = ["A.txt", "skip.tmp", "我的文件.txt"]
        let urls = filenames.map { store.url.deletingLastPathComponent().appendingPathComponent($0) }
        let drop = NSPasteboard.withUniqueName()
        defer { drop.releaseGlobally() }
        try check(drop.writeObjects(urls.map { $0 as NSURL }), "Missing file drag fixture")
        try preferences.setContentExclusionRules([.init(field: .filename, operation: .endsWith, pattern: ".tmp")])
        preferences.splitCopiedFiles = true
        button.performClick(nil)
        try await wait("Menu bar did not reopen for drag checks") { NSApp.keyWindow?.windowController is HistoryWindow }
        guard let picker = NSApp.keyWindow?.windowController as? HistoryWindow else {
            throw Failure(reason: "Missing drag source")
        }
        try await checkNativeDrops(delegate, picker: picker, store: store, preferences: preferences,
                                   listID: listID, board: board)
        try check(picker.onDrop?(drop, .list(listID), -1) == true, "The picker rejected a valid file batch")
        try await wait("Allowed files missing from the list or out of order") {
            (try? store.entries(listID: listID).map(\.title)) == [filenames[0], filenames[2]]
        }
        let isolated = try store.entries(kind: .file)
        try check(isolated.count == 2, "An excluded file was stored in history")
        preferences.splitCopiedFiles = false
        try check(picker.onDrop?(drop, .pinned, -1) == false, "An excluded item in a merged clip must block the drop")
        try preferences.setContentExclusionRules([])
        try check(picker.onDrop?(drop, .pinned, -1) == true, "The merged batch was rejected")
        // The rows can already be visible in SQLite before the main queue
        // receives the drop completion and schedules its maintenance pass.
        await delegate.waitForPanelWritesForTesting()
        picker.navigate(.pinned, search: "")
        try await wait("A merged clip was not pinned as one card") {
            picker.visibleEntries.count == 1 && picker.visibleEntries.first?.kind == .file
        }
        // The drop also schedules maintenance. A drag intentionally fails
        // fast when the writer is busy, which is tested separately.
        await delegate.waitForPanelWritesForTesting()
        guard let card = picker.visibleEntries.first else { throw Failure(reason: "Merged clip disappeared") }
        guard let group = picker.onDrag?(card) else {
            let available = store.ifAvailable { true } == true
            let count = try store.payload(for: card.id, maximumEncodedBytes: card.byteCount)?.items.count
            throw Failure(reason: "Missing merged drag writer, store available: \(available), items: \(count ?? 0)")
        }
        let expanded = HistoryDragGroup.expand([NSDraggingItem(pasteboardWriter: group)])
        drop.clearContents()
        try check(drop.writeObjects(expanded.compactMap { $0.item as? NSPasteboardWriting })
                  && drop.pasteboardItems?.compactMap { $0.string(forType: .fileURL) } == urls.map(\.absoluteString)
                  && HistoryWindow.draggedEntryIDs(in: drop) == [card.id] && board.changeCount == version,
                  "Grouped drag must keep all URLs, one internal clip ID and a separate clipboard")
        print("PASS menu bar file drops, per-file exclusion, list and pin destinations and grouped drag back out")
        let manual = try store.createList(name: "Manual destination", sortMode: .manual)
        try store.setMembership(true, entryID: card.id, listID: manual)
        try store.setPinnedSortMode(.manual)
        let selection = isolated.reversed().map(\.id)
        guard let batch = picker.onDragSelection?(selection) else { throw Failure(reason: "Missing selection writer") }
        drop.clearContents()
        let native = HistoryDragGroup.expand([NSDraggingItem(pasteboardWriter: batch)])
        try check(drop.writeObjects(native.compactMap { $0.item as? NSPasteboardWriting })
                  && HistoryWindow.draggedEntryIDs(in: drop) == selection
                  && picker.onAddEntriesToList?(selection, .list(manual)) == true
                  && picker.onAddEntriesToList?(selection, .pinned) == true, "Missing manual collection drop")
        let listOrder = try store.entries(listID: manual).map(\.id)
        let pinOrder = try store.entries(pinnedOnly: true).map(\.id)
        try check(listOrder == selection + [card.id] && pinOrder == listOrder, "Do not reverse newly added members")
        try check(picker.onMoveEntries?(.list(manual), selection, nil, card.id) == true
                  && picker.onMoveEntries?(.pinned, selection, nil, card.id) == true, "Missing manual reorder")
        let moved = try store.entries(listID: manual).map(\.id)
        let movedPins = try store.entries(pinnedOnly: true).map(\.id)
        try check(moved == [card.id] + selection && movedPins == moved && board.changeCount == version,
                  "Moving a block must keep display order and leave the clipboard alone")
        print("PASS manual group and pin drops and multi-row reordering preserve display order")
        picker.dismiss()
        try await wait("The picker did not close before quick paste") { !picker.isPresented }
        try await checkClosedQuickPaste(delegate, store: store, preferences: preferences, board: board, listID: listID)

        let (local, input) = try await openEditor(creating: true)
        let eventCount = events.sent.count, permissionChecks = events.permissionChecks
        let prior = try store.usageStatistics()
        input.string = "before[replace]after"
        input.setSelectedRange(NSRange(location: 7, length: 7))
        try await wait("The editor was not identified as the local target") {
            writer.currentTarget()?.processIdentifier == getpid() && ClipEditorPaste.current != nil
        }
        button.performClick(nil)
        try await wait("The editor did not open the picker") { NSApp.keyWindow?.windowController is HistoryWindow }
        guard let window = NSApp.keyWindow, let history = window.windowController as? HistoryWindow else {
            throw Failure(reason: "Missing editor picker")
        }
        try check(history.pasteTarget == nil && history.pasteEditor?.isCurrent == true,
                  "A local editor must never target an external application")
        history.navigate(.all, search: example)
        try await wait("Editor picker did not select its result") { history.selectedEntries().first?.title == example }
        try key(kVK_Return, "\r", in: window)
        try await wait("Did not insert into the selected editor range") {
            local.window?.isKeyWindow == true && input.string == "before[" + example + "]after"
        }
        input.undoManager?.undo()
        try check(input.string == "before[replace]after", "Local paste should undo as a single edit")
        input.setSelectedRange(NSRange(location: 7, length: 7))
        delegate.quickPaste()
        try await wait("Quick paste missed the local editor") { input.string == "before[" + example + "]after" }
        try await wait("Local paste accounting missing") {
            (try? store.usageStatistics().pastes) == prior.pastes + 2
        }
        preferences.pasteImmediately = false
        let last = board.changeCount
        input.selectAll(nil)
        delegate.quickPaste()
        try await wait("Manual local paste failed to copy") { board.changeCount != last }
        try check(input.string == "before[" + example + "]after" && events.sent.count == eventCount
                  && events.permissionChecks == permissionChecks, "A local paste posted keys or checked external permissions")
        local.finish()
        print("PASS local editor destination, selection replacement, undo, quick paste and manual mode without system events")
        try await checkDatabaseReset(delegate, store: store, writer: writer, preferences: preferences, keys: keys,
                                     button: button, listID: listID)
        try await checkManualCaptureMenu(delegate, store: store, writer: writer, preferences: preferences)
        try await checkQuickPasteSource(delegate, store: store, board: board, preferences: preferences, keys: keys)
        try await checkBookmarkGroup(store, writer: writer, button: button)
        try await checkSelectionFormats(delegate, store: store, preferences: preferences, board: board, button: button)
        try await checkLongSearch(delegate, store: store, writer: writer, button: button)
        try await checkGroupedImageEditing(delegate, store: store, writer: writer, button: button)
        try await checkMixedGridPreview(delegate, store: store, board: board, button: button)
        try await checkExclusionMenus(delegate, store: store, preferences: preferences, board: board, button: button)
        try await checkDelayedReorder(delegate, store: store, preferences: preferences, board: board, button: button)
        try await checkQuickPasteScan(delegate, store: store, preferences: preferences, board: board, button: button)
        try await checkMembershipWrites(delegate, store: store, board: board, button: button)
        try await checkSearchDuringReorder(delegate, store: store, preferences: preferences, board: board, button: button)
        try await checkInspectorMenu(delegate, writer: writer)
        try await checkRecoveryReturn()
    }

    private static func checkRapidReopen(_ delegate: AppDelegate, preferences: AppPreferences,
                                         keys: PanelKeys, button: NSStatusBarButton, board: NSPasteboard) async throws {
        guard let toggle = keys.handlers[.panelDefault] else { throw Failure(reason: "Missing history shortcut") }
        let version = board.changeCount
        let oldMode = preferences.historyReopenMode
        let oldStyle = preferences.panelStyle
        defer {
            preferences.historyReopenMode = oldMode
            preferences.panelStyle = oldStyle
            delegate.handleMemoryPressure(.normal)
        }
        preferences.historyReopenMode = .restore
        func open(_ show: () -> Void) async throws -> HistoryWindow {
            show()
            try await wait("Shortcut did not populate a panel") {
                (NSApp.keyWindow?.windowController as? HistoryWindow)?.selectedEntries().isEmpty == false
            }
            guard let picker = NSApp.keyWindow?.windowController as? HistoryWindow else {
                throw Failure(reason: "Expected a visible candidate panel")
            }
            return picker
        }
        let first = try await open(toggle)
        let marker = "Paging sample 174"
        first.navigate(.all, search: marker)
        try await wait("No matching candidate") { first.selectedEntries().first?.title == marker }
        guard let root = first.window?.contentView else { throw Failure(reason: "Missing history content") }
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        let fields = descendants(root).compactMap { $0 as? NSTextField }
        try check(fields.contains { $0.stringValue == marker }, "The picker must actually contain the search text")
        toggle()
        try await wait("Closed panel retained its loaded page") { !first.isPresented && first.visibleEntries.isEmpty }
        try check(first.selectedEntries().isEmpty && first.pasteContext == nil && first.invocationTarget == nil &&
                  first.invocationEditor == nil && fields.allSatisfy { !$0.stringValue.contains(marker) },
                  "A reusable view must release the old target, search and card text")
        preferences.panelStyle = .grid
        let second = try await open { button.performClick(nil) }
        try check(second === first && second.quickPasteQuery?.text == marker &&
                  second.selectedEntries().first?.title == marker &&
                  descendants(root).contains { $0 is NSCollectionView && !$0.isHiddenOrHasHiddenAncestor },
                  "Menu-bar reopen should reuse the controls but resolve current preferences and selection")
        second.dismiss()
        try await wait("Closed grid retained its records") { second.visibleEntries.isEmpty }
        delegate.handleMemoryPressure(.warning)
        delegate.handleMemoryPressure(.normal)
        preferences.historyReopenMode = .reset
        let third = try await open(toggle)
        try check(third !== second && third.quickPasteQuery?.text == "" &&
                  third.selectedEntries().first?.title != marker && board.changeCount == version,
                  "Pressure should release the previous hierarchy, and reset must not restore its query")
        third.dismiss()
        try await wait("Panel did not retire") { third.visibleEntries.isEmpty }
        try await Task.sleep(for: .milliseconds(3250))
        let fourth = try await open(toggle)
        try check(fourth !== third && board.changeCount == version, "Reopening after expiry must build a new panel")
        fourth.dismiss()
        print("PASS rapid menu and shortcut reopening, old content cleared, new layout, pressure and expiry")
    }

    private static func checkNativeDrops(_ delegate: AppDelegate, picker: HistoryWindow, store: HistoryStore,
                                         preferences: AppPreferences, listID: Int64, board: NSPasteboard) async throws {
        let drop = NSPasteboard.withUniqueName()
        defer { drop.releaseGlobally() }
        let version = board.changeCount
        let existing = try store.countEntries()
        let destination = HistoryFilter.list(listID)
        let jpegType = NSPasteboard.PasteboardType("public.jpeg")
        guard let image = try ExampleClips.drafts().first(where: { $0.kind == .image }),
              let png = image.payload.items.first?.representations.first?.data,
              let jpeg = NSBitmapImageRep(data: png)?.representation(using: .jpeg, properties: [:]) else {
            throw Failure(reason: "Missing JPEG drag sample")
        }
        func supply(_ type: NSPasteboard.PasteboardType, _ data: Data) throws {
            drop.clearContents()
            let item = NSPasteboardItem()
            try check(item.setData(data, forType: type) && drop.writeObjects([item]),
                      "Could not create a single-format drag: \(type.rawValue)")
        }
        try supply(jpegType, jpeg)
        let rules = preferences.contentExclusionRules
        try preferences.setContentExclusionRules([.init(field: .pasteboardType, operation: .isExactly, pattern: "public.image")])
        try check(picker.onDrop?(drop, destination, -1) == false, "Image exclusions must reject a JPEG-only drag")
        try preferences.setContentExclusionRules(rules)
        await delegate.waitForPanelWritesForTesting()
        let texts = (1...7).map { "Queued single-format drop \($0)" }
        try await withLockedStore(store) {
            try check(picker.onDrop?(drop, destination, -1) == true, "Missing JPEG-only drop")
            for text in texts {
                try supply(.string, Data(text.utf8))
                try check(picker.onDrop?(drop, destination, -1) == true, "Missing queued text drop")
            }
            try supply(.string, Data("Do not save a ninth batch".utf8))
            try check(picker.onDrop?(drop, destination, -1) == false, "Reject a ninth pending drop")
            drop.clearContents()
        }
        await delegate.waitForPanelWritesForTesting()
        let queued = try store.entries(listID: listID)
        try check(queued.count == 8 && Set(queued.compactMap(\.text)) == Set(texts),
                  "Each queued drop must use the original pasteboard snapshot")

        let page = NSView(frame: NSRect(x: 0, y: 0, width: 48, height: 36))
        let pdf = page.dataWithPDF(inside: page.bounds)
        let red = NSColor(srgbRed: 1, green: 0, blue: 0, alpha: 1)
        let color = try NSKeyedArchiver.archivedData(withRootObject: red, requiringSecureCoding: true)
        let text = NSAttributedString(string: "Formatted drop", attributes: [.foregroundColor: red])
        let rtfd = try text.data(from: NSRange(location: 0, length: text.length),
                                 documentAttributes: [.documentType: NSAttributedString.DocumentType.rtfd])
        let formats: [(NSPasteboard.PasteboardType, Data, ClipKind)] = [
            (jpegType, jpeg, .image), (.pdf, pdf, .image), (.color, color, .color), (.rtfd, rtfd, .richText)
        ]
        for (type, bytes, _) in formats.dropFirst() {
            try supply(type, bytes)
            try check(picker.onDrop?(drop, destination, -1) == true, "Drop queue did not recover for \(type.rawValue)")
        }
        drop.clearContents()
        await delegate.waitForPanelWritesForTesting()
        let saved = try store.entries(listID: listID)
        try check(saved.count == 11 && saved.contains { $0.kind == .color && $0.text == "#FF0000" },
                  "Keep the native color and every accepted item in the chosen list")
        for (type, data, kind) in formats {
            let payloads = try saved.filter { $0.kind == kind }.compactMap { try store.payload(for: $0.id) }
            try check(payloads.contains { payload in
                payload.items.first?.representations.contains { $0.type == type.rawValue && $0.data == data } == true
            }, "Missing original \(type.rawValue) bytes in the target list")
        }
        for entry in saved { try store.delete(entry.id) }
        let restored = try store.countEntries()
        try check(restored == existing && board.changeCount == version, "Native drop isolation")
        print("PASS JPEG, PDF, native color and RTFD drops, image exclusions and bounded writes while storage is locked")
    }

    private static func checkRecoveryReturn() async throws {
        NSApp.activate(ignoringOtherApps: true)
        try await wait("Recovery prompt did not get keyboard focus") { NSApp.isActive }
        let notice = RecoveryNotice.interrupted
        let alert = notice.alert()
        let key = Timer(timeInterval: 0.2, repeats: false) { _ in
            MainActor.assumeIsolated {
                guard NSApp.modalWindow === alert.window, alert.window.isKeyWindow,
                      let event = try? keyEvent(kVK_Return, "\r", in: alert.window) else { return }
                NSApp.postEvent(event, atStart: true)
            }
        }
        let timeout = Timer(timeInterval: 3, repeats: false) { _ in
            MainActor.assumeIsolated {
                if NSApp.modalWindow === alert.window { NSApp.abortModal() }
            }
        }
        for timer in [key, timeout] { RunLoop.main.add(timer, forMode: .modalPanel) }
        defer { key.invalidate(); timeout.invalidate() }
        let response = alert.runModal()
        try check(response == .alertSecondButtonReturn && notice.action(for: response, suppress: false) == .dismiss,
                  "Return must dismiss the recovery offer without registering a service")
        print("PASS native Return dismissed the recovery suggestion without enabling a login item")
    }

    private static func checkInspectorMenu(_ delegate: AppDelegate, writer: MacClipboard) async throws {
        let board = writer.inspectionPasteboard
        try check(board.name != .general, "Inspector needs a private board")
        writer.stop()
        defer { writer.start() }
        guard let sample = try ExampleClips.drafts().first(where: { $0.kind == .image }),
              let png = sample.payload.items.first?.representations.first(where: { $0.type == "public.png" }) else {
            throw Failure(reason: "Missing sample picture")
        }
        board.clearContents()
        try check(board.setData(png.data, forType: .png), "Supply a private image")
        let version = board.changeCount
        func invoke(_ menu: NSMenu) throws {
            let index = menu.indexOfItem(withTitle: uiText("Pasteboard Viewer"))
            try check(index >= 0, "Missing pasteboard viewer action")
            menu.performActionForItem(at: index)
        }
        try invoke(delegate.makeActionsMenu())
        try await wait("Inspector did not become key") { NSApp.keyWindow?.windowController is PasteboardInspector }
        guard let window = NSApp.keyWindow, let viewer = window.windowController as? PasteboardInspector else {
            throw Failure(reason: "Missing inspector window")
        }
        defer { if window.isVisible { window.close() } }
        try check(viewer.preview == nil && viewer.inspection == nil && viewer.table.selectedRow == 0,
                  "Opening the viewer must stop at the list of formats")
        try key(kVK_Return, "\r", in: window)
        try await wait("Return did not inspect the selected image") { viewer.preview?.artwork != nil }
        // The Dock transition from the previous standalone history can
        // deactivate the new key window after it first accepted Return.
        try await Task.sleep(for: .milliseconds(180))
        try check(window.isKeyWindow && NSApp.isActive, "Leaving the Dock took focus from the inspector")
        try invoke(delegate.makeActionsMenu(historyTools: NSMenu(title: "History")))
        try check(NSApp.keyWindow === window && viewer.preview?.byteCount == png.data.count && board.changeCount == version,
                  "Reopening through the picker gear must preserve the selected image and source")
        window.close()
        try await wait("Closing the inspector did not restore menu bar mode") { NSApp.activationPolicy() == .accessory }
        print("PASS menu bar inspector, keyboard image inspection and reopening from picker actions")
    }

    private static func showsStatus(_ title: String) -> Bool {
        func containsLabel(_ view: NSView) -> Bool {
            (view as? NSTextField)?.stringValue == title || view.subviews.contains(where: containsLabel)
        }
        return NSApp.windows.contains { $0.isVisible && $0.ignoresMouseEvents
            && $0.contentView.map(containsLabel) == true }
    }

    private static func checkExclusionMenus(_ delegate: AppDelegate, store: HistoryStore, preferences: AppPreferences,
                                            board: NSPasteboard, button: NSStatusBarButton) async throws {
        let tag = "exclusionRequestFixture"
        let keyword = "Exclude this keyword"
        let text = keyword + "\n" + String(repeating: "剪", count: 25_000)
        let first = try store.record(AppDelegate.textDraft(tag + " earlier"))
        let second = try store.record(.init(kind: .richText, title: tag, text: text, payload: .init(items: [
            .init(representations: [.init(type: "public.utf8-plain-text", data: Data(text.utf8)),
                                    .init(type: "public.tiff", data: Data(repeating: 7, count: 128 * 1024))])
        ])))
        let owner = board.changeCount, saved = preferences.contentExclusionRules
        func openHistory() async throws -> (HistoryWindow, NSWindow) {
            button.performClick(nil)
            try await wait("Missing exclusion picker") { NSApp.keyWindow?.windowController is HistoryWindow }
            guard let window = NSApp.keyWindow, let history = window.windowController as? HistoryWindow else {
                throw Failure(reason: "Missing exclusion history")
            }
            window.center()
            history.navigate(.all, search: tag)
            try await wait("Expected two rows for exclusion actions") { history.visibleEntries.map(\.id) == [second, first] }
            return (history, window)
        }
        func menuAction(_ history: HistoryWindow, row: Int = 0, exact: Bool) throws -> (NSMenu, Int) {
            guard let menu = history.entryMenu(at: row, option: exact) else { throw Failure(reason: "Missing menu") }
            let target = exact ? menu.item(withTitle: uiText("Exclusions"))?.submenu : menu
            let title = exact ? uiText("Exclude Matching Content…") : uiText("Add Exclusion Rule…")
            guard let target, target.indexOfItem(withTitle: title) >= 0 else { throw Failure(reason: "Missing \(title)") }
            history.menuDidClose(menu)
            return (target, target.indexOfItem(withTitle: title))
        }
        let (history, window) = try await openHistory()
        for exact in [false, true] {
            let (menu, index) = try menuAction(history, exact: exact)
            try await withLockedStore(store) {
                menu.performActionForItem(at: index)
                try await wait("The exclusion action must yield before reading the store") {
                    delegate.isLoadingEditorForTesting
                }
                try check(history.selectContextTarget(at: 1) && history.selectContextTarget(at: 0),
                          "Selection should stay responsive during a pending rule request")
            }
            try await wait("Obsolete rule request remained active") { !delegate.isLoadingEditorForTesting }
            try check(window.isKeyWindow, "Revisiting an entry must not revive a stale rule dialog")
        }
        let (exact, match) = try menuAction(history, exact: true)
        exact.performActionForItem(at: match)
        try await wait("An oversized exact rule needs a visible explanation") {
            showsStatus(uiText("Exact match needs the full value within %lld bytes. Try a keyword rule.",
                               Int64(ClipboardExclusionRule.maximumPatternBytes)))
        }
        try check(window.isKeyWindow && preferences.contentExclusionRules == saved,
                  "An oversized exact rule should leave the picker active")
        let (ordinary, index) = try menuAction(history, exact: false)
        ordinary.performActionForItem(at: index)
        try await wait("The add-rule window did not appear") { NSApp.keyWindow?.windowController is ClipboardDialog }
        guard let dialog = NSApp.keyWindow?.windowController as? ClipboardDialog, let root = dialog.window?.contentView
        else { throw Failure(reason: "Missing rule form") }
        func containsKeyword(_ view: NSView) -> Bool {
            if let field = view as? NSTextField, field.isEditable, field.isEnabled, field.stringValue == keyword { return true }
            return view.subviews.contains(where: containsKeyword)
        }
        try check(!window.isVisible && dialog.window?.sheetParent == nil &&
                  containsKeyword(root) && dialog.primaryButton.isEnabled,
                  "The transient panel must not cover the editable first line")
        dialog.finish()

        let (shortHistory, shortWindow) = try await openHistory()
        let (valid, create) = try menuAction(shortHistory, row: 1, exact: true)
        valid.performActionForItem(at: create)
        func rulesWindow() -> NSWindow? {
            NSApp.windows.first { $0.isVisible && $0.windowController is ContentExclusionRulesWindowController }
        }
        try await wait("Missing exact-match editor") { rulesWindow()?.attachedSheet != nil }
        guard let rules = rulesWindow(), let sheet = rules.attachedSheet else { throw Failure(reason: "Missing rule sheet") }
        try check(!shortWindow.isVisible, "The transient panel must not cover the exact-match editor")
        rules.endSheet(sheet, returnCode: .cancel)
        try await wait("Rule sheet did not close") { rules.attachedSheet == nil }
        rules.close()

        let (pinned, parent) = try await openHistory()
        defer { pinned.dismiss() }
        let tools = pinned.historyToolsMenu()
        let pin = tools.indexOfItem(withTitle: uiText("Keep Window Open"))
        try check(pin >= 0 && !pinned.isPinnedPanel, "Expected a transient panel before pinning")
        tools.performActionForItem(at: pin)
        let (add, action) = try menuAction(pinned, exact: false)
        add.performActionForItem(at: action)
        try await wait("The pinned panel must host the rule form") { parent.attachedSheet?.isVisible == true }
        guard let form = parent.attachedSheet?.windowController as? ClipboardDialog else {
            throw Failure(reason: "Missing attached rule form")
        }
        try check(parent.isVisible && pinned.isPinnedPanel, "The rule form must preserve the pinned panel")
        form.finish()
        try await wait("Cancelling a rule should return to pinned history") {
            parent.attachedSheet == nil && parent.isVisible && pinned.pasteContext?.ids == [second]
        }
        // The next check may reopen this controller before deferred cleanup.
        tools.performActionForItem(at: pin)
        try check(!pinned.isPinnedPanel, "Unable to restore the transient picker")
        try check(board.changeCount == owner && preferences.contentExclusionRules == saved,
                  "Cancelling a suggestion must preserve the clipboard and preferences")
        print("PASS right-click and Option exclusion menus, responsive reselection, bounded keyword and cancellation")
        print("PASS centered picker dismissal for both rule editors and attached rule sheet on pinned history")
    }

    private static func checkQuickPasteScan(_ delegate: AppDelegate, store: HistoryStore, preferences: AppPreferences,
                                            board: NSPasteboard, button: NSStatusBarButton) async throws {
        let source = preferences.quickPasteSource, manual = preferences.pasteImmediately
        preferences.quickPasteSource = .firstResult
        preferences.pasteImmediately = false
        let release = DispatchSemaphore(value: 0)
        defer {
            release.signal()
            delegate.onTestQuickPasteScan = nil
            preferences.quickPasteSource = source
            preferences.pasteImmediately = manual
        }
        let tag = "rareScanResult"
        let id = try store.record(AppDelegate.textDraft(tag, createdAt: Date(timeIntervalSinceNow: -5_000)))
        try store.recordBatch((0..<180).map { AppDelegate.textDraft("Unrelated scan row \($0)") })
        button.performClick(nil)
        try await wait("Missing scan picker") { NSApp.keyWindow?.windowController is HistoryWindow }
        guard let window = NSApp.keyWindow, let history = window.windowController as? HistoryWindow else {
            throw Failure(reason: "Missing quick paste history")
        }
        defer { history.dismiss() }
        history.navigate(.all, search: tag)
        try await wait("Quick paste query did not settle") { history.visibleEntries.map(\.id) == [id] }
        let once = DispatchSemaphore(value: 0), scanning = DispatchSemaphore(value: 0)
        let cancelled = DispatchSemaphore(value: 0), written = DispatchSemaphore(value: 0)
        once.signal()
        delegate.onTestQuickPasteScan = { cancellation in
            guard once.wait(timeout: .now()) == .success else { return }
            scanning.signal()
            if release.wait(timeout: .now() + 4) == .success && cancellation.isCancelled { cancelled.signal() }
        }
        let version = board.changeCount
        delegate.quickPaste()
        try await wait("Quick paste did not use a cancellable scan") { scanning.wait(timeout: .now()) == .success }
        let fresh = AppDelegate.textDraft("Fresh clip while finding first result")
        delegate.enqueuePanelWriteForTesting {
            if (try? store.record(fresh)) != nil { written.signal() }
        }
        try await wait("Quick paste search held the capture writer") { written.wait(timeout: .now()) == .success }
        try key(kVK_ANSI_F, "f", .command, in: window)
        try await wait("Search focus did not cancel quick paste") { window.firstResponder is NSTextView }
        try await Task.sleep(for: .milliseconds(50))
        release.signal()
        try await wait("SQLite did not receive quick paste cancellation") { cancelled.wait(timeout: .now()) == .success }
        try check(board.changeCount == version, "The abandoned query overwrote the pasteboard")
        print("PASS capture writes proceed during quick paste search and Command-F cancels its SQLite scan")
    }

    private static func checkDelayedReorder(_ delegate: AppDelegate, store: HistoryStore, preferences: AppPreferences,
                                            board: NSPasteboard, button: NSStatusBarButton) async throws {
        if let picker = NSApp.keyWindow?.windowController as? HistoryWindow { picker.dismiss() }
        let oldMode = preferences.historyReopenMode, oldMove = preferences.movePastedToTop
        let oldStyle = preferences.style(for: .all)
        defer {
            preferences.historyReopenMode = oldMode
            preferences.movePastedToTop = oldMove
            preferences.setStyle(oldStyle, for: .all)
        }
        preferences.historyReopenMode = .restore
        preferences.movePastedToTop = true
        preferences.setStyle(.rich, for: .all)
        let query = "reorderFixture"
        let texts = (0..<4).map { query + String($0) }
        let now = Date()
        let ids = try store.recordBatch(texts.enumerated().map { index, text in
            AppDelegate.textDraft(text, createdAt: now.addingTimeInterval(-Double(index + 2)))
        })
        button.performClick(nil)
        try await wait("Missing reuse picker") { NSApp.keyWindow?.windowController is HistoryWindow }
        guard let panel = NSApp.keyWindow, let history = panel.windowController as? HistoryWindow,
              let filter = history.onFilter else { throw Failure(reason: "Missing history readers") }
        history.navigate(.all, search: query)
        try await wait("Missing reuse rows") { history.visibleEntries.map(\.id) == ids }
        try key(kVK_DownArrow, "\u{f701}", in: panel)
        try key(kVK_DownArrow, "\u{f701}", in: panel)
        try key(kVK_UpArrow, "\u{f700}", .shift, in: panel)
        try await wait("Expected a reverse selection") { history.pasteContext?.ids == [ids[2], ids[1]] }
        var syncReads = 0
        history.onFilter = { group, text, offset, limit in
            syncReads += 1
            return filter(group, text, offset, limit)
        }
        // Block the serial writer without locking SQLite: a stale read would
        // succeed here. No dispatch to the user's general pasteboard.
        let release = DispatchSemaphore(value: 0), timedOut = DispatchSemaphore(value: 0)
        defer { release.signal() }
        delegate.enqueuePanelWriteForTesting {
            if release.wait(timeout: .now() + 3) == .timedOut { timedOut.signal() }
        }
        // Reopen in the dismissal turn, before the deferred controller cleanup.
        // The old write must not cancel a command queued for the new presentation.
        let dismiss = history.onDismiss
        var reopenedImmediately = false
        history.onDismiss = { [weak history] state in
            history?.onDismiss = dismiss
            dismiss?(state)
            guard history?.isPresented == false else { return }
            button.performClick(nil)
            reopenedImmediately = true
        }
        let before = board.changeCount
        try key(kVK_Return, "\r", in: panel)
        try await wait("Reuse delayed confirmation or reversed the pasted text") {
            reopenedImmediately && board.changeCount != before && board.string(forType: .string) == texts[1] + "\n" + texts[2]
        }
        let pending = try store.entries(search: query, pinnedFirst: false)
        try check(syncReads == 0 && pending.map(\.id) == ids, "Reuse queried or reordered history synchronously")
        let version = board.changeCount
        try await wait("Reopening blocked on the queued reorder") { NSApp.keyWindow?.windowController is HistoryWindow }
        guard let reopened = NSApp.keyWindow, let next = reopened.windowController as? HistoryWindow, next === history else {
            throw Failure(reason: "Expected the same picker to reopen immediately")
        }
        try key(kVK_ANSI_1, "1", .command, in: reopened)
        try await Task.sleep(for: .milliseconds(120))
        try check(next.visibleEntries.isEmpty && board.changeCount == version && timedOut.wait(timeout: .now()) == .timedOut,
                  "A quick pick after reopening used the previous display order")
        release.signal()
        try await wait("The first numbered slot missed the newly reused row") {
            !reopened.isVisible && board.changeCount != version && board.string(forType: .string) == texts[1]
        }
        await delegate.waitForPanelWritesForTesting()
        let order = try store.entries(search: query, pinnedFirst: false).map(\.id)
        try check(order == [ids[1], ids[2], ids[0], ids[3]], "Unexpected order after rapid reopen")
        print("PASS reverse multi-selection, delayed background reuse, immediate reopen and Command-1")
    }

    private static func checkSearchDuringReorder(_ delegate: AppDelegate, store: HistoryStore, preferences: AppPreferences,
                                                 board: NSPasteboard, button: NSStatusBarButton) async throws {
        let oldMove = preferences.movePastedToTop, oldPaste = preferences.pasteImmediately
        let oldStyle = preferences.style(for: .all)
        defer {
            preferences.movePastedToTop = oldMove
            preferences.pasteImmediately = oldPaste
            preferences.setStyle(oldStyle, for: .all)
        }
        preferences.movePastedToTop = true
        preferences.pasteImmediately = false
        preferences.setStyle(.rich, for: .all)
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        for standalone in [false, true] {
            let tag = standalone ? "standaloneReorder" : "pinnedReorder"
            let filtered = tag + "Target"
            let texts = [filtered + "A", tag + "Source", filtered + "B"]
            let now = Date()
            let ids = try store.recordBatch(texts.enumerated().map { index, text in
                AppDelegate.textDraft(text, createdAt: now.addingTimeInterval(-Double(index + 2)))
            })
            button.performClick(nil)
            try await wait("Missing picker for \(tag)") { NSApp.keyWindow?.windowController is HistoryWindow }
            guard let history = NSApp.keyWindow?.windowController as? HistoryWindow else {
                throw Failure(reason: "Missing controller for \(tag)")
            }
            defer { history.dismiss() }
            if standalone {
                history.onSwitchMode?()
                try await wait("Missing standalone picker") { history.mode == .standalone && history.window?.isKeyWindow == true }
            } else {
                let tools = history.historyToolsMenu()
                let pin = tools.indexOfItem(withTitle: uiText("Keep Window Open"))
                try check(pin >= 0, "No pin command")
                if !history.isPinnedPanel { tools.performActionForItem(at: pin) }
                try check(history.isPinnedPanel, "Missing pinned picker")
            }
            history.navigate(.all, search: tag)
            try await wait("Missing rows for \(tag)") { history.visibleEntries.map(\.id) == ids }
            guard let window = history.window, let root = window.contentView,
                  let search = descendants(root).compactMap({ $0 as? NSSearchField }).first,
                  let list = descendants(root).compactMap({ $0 as? NSTableView }).first(where: { $0.doubleAction != nil }),
                  let read = history.onSearch, let filter = history.onFilter, window.makeFirstResponder(list) else {
                throw Failure(reason: "Missing controls for \(tag)")
            }
            try key(kVK_DownArrow, "\u{f701}", in: window)
            try await wait("Missing selection for \(tag)") { history.pasteContext?.ids == [ids[1]] }
            var requested = false, syncRead = false
            history.onSearch = { terms, offset, limit, fromEnd, cancellation, completion in
                if terms.text == filtered { requested = true }
                read(terms, offset, limit, fromEnd, cancellation, completion)
            }
            history.onFilter = { group, text, offset, limit in
                syncRead = true
                return filter(group, text, offset, limit)
            }
            defer { history.onSearch = read; history.onFilter = filter }
            let release = DispatchSemaphore(value: 0), timedOut = DispatchSemaphore(value: 0)
            defer { release.signal() }
            delegate.enqueuePanelWriteForTesting {
                if release.wait(timeout: .now() + 3) == .timedOut { timedOut.signal() }
            }
            let before = board.changeCount
            try key(kVK_ANSI_C, "c", .command, in: window)
            try await wait("Copy did not finish before \(tag)") {
                board.changeCount != before && board.string(forType: .string) == texts[1]
            }
            let version = board.changeCount
            guard window.makeFirstResponder(search), let editor = search.currentEditor() as? NSTextView else {
                throw Failure(reason: "Missing search focus during \(tag)")
            }
            editor.insertText(filtered, replacementRange: NSRange(location: 0, length: editor.string.utf16.count))
            try key(kVK_ANSI_2, "2", .command, in: window)
            try await wait("Search did not start during \(tag)") { requested }
            try await Task.sleep(for: .milliseconds(80))
            try check(board.changeCount == version && timedOut.wait(timeout: .now()) == .timedOut,
                      "Command-2 used stale results or blocked on \(tag)")
            release.signal()
            try await wait("Background refresh lost Command-2 during \(tag)") {
                board.changeCount != version && board.string(forType: .string) == texts[2]
            }
            try await wait("The next ordinary reorder failed for \(tag)") {
                window.isVisible && history.visibleEntries.map(\.id) == [ids[2], ids[0]]
            }
            try check(!syncRead, "A queued reorder read history synchronously in \(tag)")
        }
        print("PASS pinned and standalone copy, immediate search, Command-2 and subsequent reorder")
    }

    private static func checkMembershipWrites(_ delegate: AppDelegate, store: HistoryStore,
                                              board: NSPasteboard, button: NSStatusBarButton) async throws {
        let version = board.changeCount
        let listID = try store.createList(name: "Queued membership", sortMode: .manual)
        let query = "membershipFixture"
        let now = Date()
        _ = try store.recordBatch((0..<3).map {
            AppDelegate.textDraft(query + String($0), createdAt: now.addingTimeInterval(-Double($0 + 1)))
        })
        button.performClick(nil)
        try await wait("Missing initial picker") { NSApp.keyWindow?.windowController is HistoryWindow }
        guard let standalone = NSApp.keyWindow?.windowController as? HistoryWindow else {
            throw Failure(reason: "Missing membership test window")
        }
        standalone.onSwitchMode?()
        try await wait("Missing foreground standalone window") {
            standalone.mode == .standalone && standalone.window?.isKeyWindow == true && NSApp.isActive
        }
        // No intervening run-loop turn: opening the new panel initiates
        // the Dock handoff while that panel already owns the keyboard.
        standalone.dismiss()
        button.performClick(nil)
        try await wait("Missing membership picker") {
            (NSApp.keyWindow?.windowController as? HistoryWindow)?.sections.contains { $0.filter == .list(listID) } == true
        }
        guard let panel = NSApp.keyWindow, let history = panel.windowController as? HistoryWindow,
              let read = history.onMemberships, let action = history.onAction, let filter = history.onFilter else {
            throw Failure(reason: "Missing menu callbacks")
        }
        defer { history.dismiss() }
        try await Task.sleep(for: .milliseconds(180))
        try check(history.mode == .panel && panel.isKeyWindow && panel.isVisible,
                  "Leaving the Dock dismissed the newly opened picker")
        print("PASS immediate status click after standalone dismissal keeps keyboard focus")
        history.navigate(.all, search: query)
        let rows = history.visibleEntries
        try check(rows.count == 3, "Missing membership fixtures")
        let ids = rows.map(\.id)
        var syncReads = 0
        history.onFilter = { group, text, offset, limit in
            syncReads += 1
            return filter(group, text, offset, limit)
        }
        defer { history.onFilter = filter }

        // Leave SQLite free so a menu read that races the queued edit would
        // immediately return an empty set. Drain the independent reader to
        // prove the second menu is waiting for the writer.
        let release = DispatchSemaphore(value: 0), timeout = DispatchSemaphore(value: 0)
        defer { release.signal() }
        delegate.enqueuePanelWriteForTesting {
            if release.wait(timeout: .now() + 5) == .timedOut { timeout.signal() }
        }
        action(.addToList(listID), Array(rows.reversed()))
        try check(history.selectContextTarget(at: 1), "Could not select another row during the queued edit")
        var counts: [Int64: Int]?, drained = false, cancelledReply = false
        let cancelled = HistorySearchCancellation()
        read(ids, cancelled) { _ in cancelledReply = true }
        cancelled.cancel()
        read(ids, HistorySearchCancellation()) { counts = $0 }
        HistoryMenuLoader(store: store).memberships(ids, cancellation: HistorySearchCancellation()) { _ in drained = true }
        try await wait("The independent menu reader blocked on the writer") { drained }
        let before = try store.entries(listID: listID)
        try check(before.isEmpty && counts == nil && syncReads == 0, "Editing blocked or a second menu received stale counts")
        release.signal()
        try await wait("The menu did not observe the committed membership") { counts?[listID] == ids.count }
        let added = try store.entries(listID: listID).map(\.id)
        try check(added == ids && history.pasteContext?.ids == [ids[1]] && !cancelledReply &&
                  timeout.wait(timeout: .now()) == .timedOut,
                  "Adding a reversed batch lost display order, replaced a new selection or revived a cancelled read")

        try store.setPinned(true, entryIDs: ids)
        try await withLockedStore(store) {
            action(.removeFromList(listID), [rows[1]])
            action(.clearMemberships, [rows[0], rows[2]])
            action(.addToList(listID), [rows[2]])
            history.dismiss()
        }
        await delegate.waitForPanelWritesForTesting()
        let remaining = try store.entries(listID: listID).map(\.id)
        let pinned = try store.entries(search: query, pinnedOnly: true).map(\.id)
        try check(remaining == [ids[2]] && pinned == [ids[1]] && syncReads == 0 &&
                  !panel.isVisible && board.changeCount == version,
                  "Closing the panel should keep accepted edits in order without refreshing or changing the clipboard")
        print("PASS deferred membership counts, manual display order, queued remove, clear and re-add after closing")
    }

    private static func checkExampleClips(_ history: HistoryWindow, store: HistoryStore,
                                          board: NSPasteboard) async throws {
        let changeCount = board.changeCount
        func views(_ v: NSView) -> [NSView] { [v] + v.subviews.flatMap(views) }
        guard let window = history.window, let root = window.contentView else { throw Failure(reason: "No history view") }
        let buttons = views(root).compactMap { $0 as? NSButton }
        guard let create = buttons.first(where: { $0.title == uiText("Create Example Clips") }) else {
            throw Failure(reason: "No example button")
        }
        try await wait("New installations must start empty and offer examples") {
            !create.isHiddenOrHasHiddenAncestor && history.visibleEntries.isEmpty
        }
        let initial = try store.countEntries()
        try check(initial == 0 && board.name != .general, "An example cannot be inserted during launch")
        let stale = history.addMenu()
        let index = stale.indexOfItem(withTitle: uiText("Create Example Clips"))
        try check(index >= 0, "Missing + command for examples")
        try await withLockedStore(store) {
            create.performClick(nil)
            stale.performActionForItem(at: index)
            try check(history.exampleState.busy && window.isKeyWindow && create.isHidden,
                      "Creating examples must not wait for a database lock or accept double clicks")
        }
        try await wait("Five examples must be available in the original panel") {
            history.visibleEntries.count == 5 && history.exampleState.count == 5
        }
        let rows = history.visibleEntries
        try check(rows.map(\.kind) == [.text, .link, .image, .color, .richText] && board.changeCount == changeCount,
                  "The example set must be ordered, local and leave the clipboard alone")
        guard let data = try store.payload(for: rows[2].id)?.items.first?.representations.first?.data,
              NSImage(data: data)?.isValid == true, let rich = try store.payload(for: rows[4].id),
              RichTextPreview.excerpt(rich)?.string == ClipPresentation.plainText(rich),
              let undo = buttons.first(where: { $0.toolTip == uiText("Remove unchanged example clips") }) else {
            throw Failure(reason: "Missing image, styled text, or undo for example clips")
        }
        try check(!undo.isHiddenOrHasHiddenAncestor, "Example undo must be reachable from the footer")
        try await withLockedStore(store) {
            undo.performClick(nil)
            try check(history.exampleState.busy && window.isKeyWindow, "Undo should not block the panel")
        }
        try await wait("Undo did not restore empty history") {
            history.visibleEntries.isEmpty && !create.isHidden && history.exampleState == ExampleClipState()
        }
        let stalePrompt = uiText("History is ready. Choose a clip again.")
        let text = views(root).compactMap { $0 as? NSTextField }
        try check(!text.contains(where: { !$0.isHiddenOrHasHiddenAncestor && $0.stringValue == stalePrompt }),
                  "An empty history has no clip to reselect")
        let addAgain = history.addMenu()
        addAgain.performActionForItem(at: addAgain.indexOfItem(withTitle: uiText("Create Example Clips")))
        try await wait("Recreating examples must select the first visible clip") {
            history.visibleEntries.count == 5 && history.pasteContext?.ids == [history.visibleEntries[0].id]
        }
        try key(kVK_DownArrow, "\u{f701}", in: window)
        try await wait("Results did not get focus after adding examples") {
            window.firstResponder is NSTableView
        }
        try key(kVK_ANSI_Z, "z", .command, in: window)
        try await wait("Command-Z must remove the new example batch from results") {
            history.visibleEntries.isEmpty && !create.isHidden && history.exampleState == ExampleClipState()
        }
        let remaining = try store.countEntries()
        try check(remaining == 0 && board.changeCount == changeCount, "Undo affected the clipboard or left examples")
        print("PASS opt-in native examples, locked creation and undo, original pasteboard untouched")
    }

    private static func checkWelcome(_ delegate: AppDelegate, preferences: AppPreferences, board: NSPasteboard,
                                     keys: PanelKeys, button: NSStatusBarButton) async throws {
        try check(board.name != .general, "Expected an isolated welcome session")
        let change = board.changeCount
        func open(_ menu: NSMenu?) async throws -> NSWindow {
            guard let menu, let item = menu.item(withTitle: uiText("Welcome to Open Clipboard")) else {
                throw Failure(reason: "Missing welcome menu item")
            }
            menu.performActionForItem(at: menu.index(of: item))
            try await wait("Welcome did not take focus") { NSApp.keyWindow?.windowController is WelcomeWindowController }
            return NSApp.keyWindow!
        }
        let window = try await open(delegate.makeActionsMenu())
        let reopened = try await open(NSApp.helpMenu)
        try check(window === reopened, "Help and the status menu must share one welcome window")
        let previous = preferences.candidatePasteModifier
        preferences.candidatePasteModifier = .control
        func containsShortcut(_ view: NSView) -> Bool {
            (view as? NSTextField)?.stringValue.contains("⌃1") == true || view.subviews.contains(where: containsShortcut)
        }
        try check(containsShortcut(window.contentView!), "Welcome did not refresh the live digit shortcut")
        preferences.candidatePasteModifier = previous
        try key(kVK_Escape, "\u{1b}", in: window)
        try await wait("Escape did not close welcome") { !window.isVisible }
        try check(!NSApp.windows.contains { $0.isVisible && $0.windowController is HistoryWindow },
                  "Cancelling welcome opened history")
        let second = try await open(delegate.makeActionsMenu(historyTools: NSMenu(title: "History")))
        try key(kVK_Return, "\r", in: second)
        try await wait("Return did not switch from welcome to history") {
            !second.isVisible && NSApp.keyWindow?.windowController is HistoryWindow
        }
        guard let history = NSApp.keyWindow?.windowController as? HistoryWindow,
              let shortcut = keys.handlers[.panelDefault] else { throw Failure(reason: "No picker or shortcut") }
        guard let (store, _, _, _) = delegate.panelTestSession else { throw Failure(reason: "Missing local store") }
        try await checkExampleClips(history, store: store, board: board)
        let tools = history.historyToolsMenu()
        let pin = tools.indexOfItem(withTitle: uiText("Keep Window Open"))
        try check(pin >= 0 && !history.isPinnedPanel, "Missing pin action")
        tools.performActionForItem(at: pin)
        let overPanel = try await open(delegate.makeActionsMenu())
        shortcut()
        try await wait("Shortcut did not restore the pinned panel") {
            !overPanel.isVisible && history.isPinnedPanel && history.window?.isKeyWindow == true
        }
        tools.performActionForItem(at: pin)
        history.onSwitchMode?()
        try await wait("Missing standalone history") { history.mode == .standalone && history.window?.isKeyWindow == true }
        let overStandalone = try await open(NSApp.helpMenu)
        button.performClick(nil)
        try await wait("Status click hid standalone history while welcome was open") {
            !overStandalone.isVisible && history.mode == .standalone && history.window?.isKeyWindow == true
        }
        try await checkSuspendedHistory(history, store: store, button: button, reopen: shortcut)
        history.dismiss()
        try check(board.changeCount == change, "Reading welcome changed the clipboard")
        print("PASS welcome via status, Help and gear menus, live shortcuts, Escape and Return to history")
        print("PASS shortcut and status clicks return from welcome to pinned and standalone history")
    }

    private static func checkSuspendedHistory(_ history: HistoryWindow, store: HistoryStore,
                                              button: NSStatusBarButton, reopen: () -> Void) async throws {
        let samples = try ExampleClips.drafts(now: Date().addingTimeInterval(-10))
        let ids = try store.recordBatch(samples.filter { $0.kind == .image || $0.kind == .richText })
        guard ids.count == 2, let image = try store.entry(for: ids[0]), let rich = try store.entry(for: ids[1]),
              image.kind == .image, rich.kind == .richText else {
            throw Failure(reason: "Missing preview fixtures for standalone history")
        }
        func previewsReady() -> Bool {
            history.onThumbnail?(image) != nil && history.onRichTextExcerpt?(rich) != nil
        }
        history.navigate(.all)
        try await wait("Standalone previews did not load") { previewsReady() }
        try check(history.selectContextTarget(at: 1), "Could not select the styled clip")
        button.performClick(nil)
        try await wait("Status button did not suspend standalone history") {
            history.isHistorySuspended && history.window?.isVisible == false
        }
        try check(history.onThumbnail?(image) == nil && history.onRichTextExcerpt?(rich) == nil,
                  "Hidden standalone history kept the app's thumbnail or rich-text cache")
        let newest = try store.record(samples[0])
        history.didCapture(1, hasPendingWrites: false)
        let hiddenImage = await history.onLoadThumbnail?(image.id)
        let hiddenExcerpt = await history.onLoadRichTextExcerpt?(rich)
        try check(hiddenImage == nil && hiddenExcerpt == nil && history.visibleEntries.isEmpty,
                  "A hidden window decoded new previews or loaded a page")
        reopen()
        try await wait("Restoring standalone history lost a capture, selection or preview") {
            history.window?.isKeyWindow == true && !history.isHistorySuspended
                && history.visibleEntries.first?.id == newest && history.pasteContext?.ids == [rich.id] && previewsReady()
        }
        for id in ids + [newest] { try store.delete(id) }
        history.navigate(.all)
        try await wait("Could not clear standalone fixtures") { history.visibleEntries.isEmpty }
        print("PASS standalone status hide releases both preview caches and shortcut reloads the latest page")
    }

    private static func checkLockedEditorSave(_ delegate: AppDelegate, store: HistoryStore, dialog: ClipboardDialog,
                                              field: NSTextView) async throws -> ClipSummary {
        guard let window = dialog.window, window.firstResponder === field, field.isEditable else {
            throw Failure(reason: "The new editor did not have editing focus")
        }
        let title = field.string
        // Repeating an identical save updates the first row's timestamp. Counting
        // rows in history alone would miss a second submission of the same draft.
        try store.synchronized {
            try store.connection.execute("""
                CREATE TEMP TABLE editor_writes(id INTEGER);
                CREATE TEMP TRIGGER editor_insert AFTER INSERT ON main.clips
                    BEGIN INSERT INTO editor_writes VALUES (new.id); END;
                CREATE TEMP TRIGGER editor_repeat AFTER UPDATE OF created_at ON main.clips
                    BEGIN INSERT INTO editor_writes VALUES (new.id); END;
                """)
        }
        defer {
            try? store.synchronized {
                try store.connection.execute("""
                    DROP TRIGGER temp.editor_insert;
                    DROP TRIGGER temp.editor_repeat;
                    DROP TABLE temp.editor_writes;
                    """)
            }
        }
        try await withLockedStore(store) {
            try key(kVK_ANSI_S, "s", .command, in: window)
            try await wait("Saving did not suspend editing while waiting for the writer") {
                window.firstResponder !== field || !field.isEditable
            }
            dialog.primaryButton.performClick(nil)
            try check(window.isVisible && field.string == title, "Saving closed or cleared the draft before committing")
        }
        try await wait("New clip was not saved") { !window.isVisible }
        await delegate.waitForPanelWritesForTesting()
        let matches = try store.entries(search: title)
        guard matches.count == 1, let clip = matches.first, clip.kind == .richText else {
            throw Failure(reason: "Expected exactly one new rich text clip")
        }
        let writes = try store.synchronized {
            try store.connection.scalar("SELECT COUNT(*) FROM temp.editor_writes WHERE id = ?", [.integer(clip.id)])
        }
        try check(writes == 1, "A second save submitted the same draft while the first write was pending")
        return clip
    }

    private static func checkGroupedImageEditing(_ delegate: AppDelegate, store: HistoryStore,
                                                 writer: MacClipboard, button: NSStatusBarButton) async throws {
        let board = writer.inspectionPasteboard
        try check(board.name != .general, "Image editing requires the isolated clipboard")
        let version = board.changeCount
        func bitmap(_ width: Int) throws -> ClipboardRepresentation {
            guard let canvas = CGContext(data: nil, width: width, height: 36, bitsPerComponent: 8,
                                         bytesPerRow: width * 4, space: CGColorSpaceCreateDeviceRGB(),
                                         bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue),
                  let image = canvas.makeImage(),
                  let data = NSBitmapImageRep(cgImage: image).tiffRepresentation(using: .none, factor: 1) else {
                throw Failure(reason: "Cannot generate the image group")
            }
            return .init(type: NSPasteboard.PasteboardType.tiff.rawValue, data: data)
        }
        let first = try bitmap(48), middle = try bitmap(64), last = try bitmap(80), edited = try bitmap(96)
        func payload(_ center: ClipboardRepresentation) -> ClipboardPayload {
            .init(items: [first, center, last].map { ClipboardItem(representations: [$0]) })
        }
        let id = try store.record(.init(kind: .image, title: "Image group", payload: payload(middle)))
        var opened: [Data] = []
        delegate.onTestImageMarkup = { input, complete in
            opened.append((try? Data(contentsOf: input.url)) ?? Data())
            complete(.success(nil))
        }
        defer { delegate.onTestImageMarkup = nil }

        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        func openGroup() async throws -> NSWindow {
            button.performClick(nil)
            try await wait("No picker for grouped images") { NSApp.keyWindow?.windowController is HistoryWindow }
            guard let panel = NSApp.keyWindow, let history = panel.windowController as? HistoryWindow,
                  let root = panel.contentView else { throw Failure(reason: "Missing image history panel") }
            history.navigate(.all, search: ClipLink.idQuery(for: id))
            try await wait("Image group was not selected") { history.pasteContext?.ids == [id] }
            guard let list = descendants(root).compactMap({ $0 as? NSTableView }).first(where: { $0.doubleAction != nil }),
                  panel.makeFirstResponder(list) else { throw Failure(reason: "Missing image list") }
            return panel
        }
        let listPanel = try await openGroup()
        try key(kVK_ANSI_E, "e", .command, in: listPanel)
        try await wait("Command-E did not offer a page picker") { NSApp.keyWindow?.windowController is ImageEditPicker }
        guard let picker = NSApp.keyWindow, let root = picker.contentView,
              let pages = descendants(root).compactMap({ $0 as? ImageGroupPreview }).first else {
            throw Failure(reason: "Missing page picker")
        }
        try key(kVK_RightArrow, "\u{f703}", in: picker)
        try await wait("Second image in the picker failed to load") { pages.selectedIndex == 1 && pages.canEditCurrentImage }
        try key(kVK_Return, "\r", in: picker)
        try await wait("Returning without changes left the picker open") {
            !delegate.isEditingImageForTesting && !picker.isVisible
        }
        let original = try store.payload(for: id)
        try check(opened == [middle.data], "The picker did not send just the second page")
        try check(original == payload(middle), "Cancelled Markup modified the clip")
        try check(board.changeCount == version, "Opening the picker modified the clipboard")
        opened.removeAll()
        print("PASS list Command-E, arrow and Return choose one grouped image, cancelling Markup preserves history")

        delegate.onTestImageMarkup = { input, complete in
            opened.append((try? Data(contentsOf: input.url)) ?? Data())
            complete(.success(edited))
        }
        let panel = try await openGroup()
        defer { (panel.windowController as? HistoryWindow)?.dismiss() }
        try key(kVK_Space, " ", in: panel)
        func quickPage() -> ImageGroupPreview? {
            let surface = delegate.panelTestPreview?.popover?.contentViewController?.view as? QuickPreviewSurface
            return surface?.content as? ImageGroupPreview
        }
        try await wait("Space did not load the first image") {
            guard let preview = delegate.panelTestPreview, preview.entryID == id, preview.canUseContent,
                  let page = quickPage() else { return false }
            return preview.window?.isVisible == true && page.selectedIndex == 0 && page.canEditCurrentImage
        }
        guard let preview = delegate.panelTestPreview, let quick = preview.window, let page = quickPage() else {
            throw Failure(reason: "Missing image preview")
        }
        defer { preview.close() }
        try key(kVK_RightArrow, "\u{f703}", in: panel)
        try await wait("Right from results did not advance within the preview") {
            page.selectedIndex == 1 && page.canEditCurrentImage
        }
        try key(kVK_LeftArrow, "\u{f702}", in: panel)
        try await wait("Left from results did not restore the first image") {
            page.selectedIndex == 0 && page.canEditCurrentImage
        }
        try check(panel.isKeyWindow && preview.entryID == id && board.changeCount == version,
                  "Browsing pages from the list must not move focus or copy the clip")
        print("PASS Left and Right browse the image group directly from the focused history results")
        try await withLockedStore(store) {
            let edit = try keyEvent(kVK_ANSI_E, "e", .command, in: quick)
            try check(preview.handlePreviewKey(edit) && delegate.isEditingImageForTesting,
                      "Command-E did not queue a quick preview edit")
            let next = try keyEvent(kVK_RightArrow, "\u{f703}", in: quick)
            try check(preview.handlePreviewKey(next) && page.selectedIndex == 1,
                      "Could not change image while the edit was queued")
        }
        try await wait("The previous page's pending edit was not discarded") {
            !delegate.isEditingImageForTesting && page.canEditCurrentImage
        }
        try check(opened.isEmpty, "Markup opened for an image that was no longer displayed")

        preview.pin()
        guard let pinned = preview.window, preview.isPinned, pinned.contentView === page, page.selectedIndex == 1 else {
            throw Failure(reason: "Pinning lost the selected image")
        }
        let edit = try keyEvent(kVK_ANSI_E, "e", .command, in: pinned)
        try check(pinned.performKeyEquivalent(with: edit), "Pinned preview missed Command-E")
        try await wait("Pinned preview did not refresh the edited page in place") {
            guard !delegate.isEditingImageForTesting, preview.isPinned, preview.window === pinned,
                  pinned.isVisible, preview.canUseContent, let refreshed = pinned.contentView as? ImageGroupPreview,
                  refreshed !== page else { return false }
            return refreshed.selectedIndex == 1 && refreshed.canEditCurrentImage
        }
        let saved = try store.payload(for: id)
        let displayed = try preview.selectedImagePage?.group.representation(at: 1)
        try check(opened == [middle.data] && saved == payload(edited) && displayed == edited,
                  "Markup did not read, replace and redisplay only the middle image")
        try check(board.changeCount == version, "Editing changed the clipboard")
        print("PASS grouped image Command-E, stale edit cancellation, single-page save and pinned preview refresh")
    }

    private static func checkMixedGridPreview(_ delegate: AppDelegate, store: HistoryStore, board: NSPasteboard,
                                              button: NSStatusBarButton) async throws {
        try check(board.name != .general, "Expected an isolated preview clipboard")
        let version = board.changeCount
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        let items = ["First", "Second"].map { folder -> ClipboardItem in
            let url = root.appendingPathComponent(folder).appendingPathComponent("note.txt")
            return .init(representations: [.init(type: "public.file-url", data: Data(url.absoluteString.utf8))])
        }
        let query = "mixedgridfixture", now = Date()
        let files = try store.record(.init(kind: .file, title: query, payload: .init(items: items), createdAt: now))
        let text = try store.record(.init(kind: .text, title: query, text: query,
            payload: .init(items: [.init(representations: [.init(type: "public.utf8-plain-text", data: Data(query.utf8))])]),
            createdAt: now.addingTimeInterval(-1)))
        button.performClick(nil)
        try await wait("No picker for file group") { NSApp.keyWindow?.windowController is HistoryWindow }
        guard let panel = NSApp.keyWindow, let history = panel.windowController as? HistoryWindow else {
            throw Failure(reason: "Missing file group history")
        }
        defer { history.dismiss() }
        history.navigate(.all, search: query)
        let layout = history.layoutMenu()
        let index = layout.indexOfItem(withTitle: HistoryPanelStyle.grid.title)
        try check(index >= 0, "Missing grid style")
        layout.performActionForItem(at: index)
        try await wait("Missing file and text candidates") {
            history.visibleEntries.map(\.id) == [files, text] && history.shareAnchor(for: files) != nil
        }
        guard let grid = history.shareAnchor(for: files)?.enclosingScrollView?.documentView as? NSCollectionView,
              panel.makeFirstResponder(grid) else { throw Failure(reason: "Cannot focus mixed grid") }
        history.vimNavigation = true
        try await withLockedStore(store) {
            try key(kVK_Space, " ", in: panel)
            try await wait("Missing pending preview") { delegate.panelTestPreview?.loadingEntry?.id == files }
            try key(kVK_DownArrow, "\u{f701}", in: panel)
            try await wait("Down before the popover appeared skipped the next clip") {
                delegate.panelTestPreview?.loadingEntry?.id == text
            }
        }
        try await wait("Text preview did not open") {
            delegate.panelTestPreview?.entryID == text && delegate.panelTestPreview?.canUseContent == true
        }
        try key(kVK_UpArrow, "\u{f700}", in: panel)
        func filePicker() -> NSPopUpButton? {
            let surface = delegate.panelTestPreview?.popover?.contentViewController?.view as? QuickPreviewSurface
            return surface?.content.subviews.compactMap { $0 as? NSPopUpButton }.first
        }
        try await wait("Up after loading text failed to restore the file group") {
            filePicker()?.indexOfSelectedItem == 0 && history.pasteContext?.ids == [files]
        }
        try key(kVK_RightArrow, "\u{f703}", in: panel)
        try await wait("Right did not update the file picker") {
            filePicker()?.indexOfSelectedItem == 1 && filePicker()?.toolTip?.hasSuffix("Second/note.txt") == true
        }
        try key(kVK_ANSI_H, "h", in: panel)
        try await wait("Vim H did not select the previous file") { filePicker()?.indexOfSelectedItem == 0 }
        try key(kVK_Escape, "\u{1b}", in: panel)
        try await wait("Escape did not close mixed preview") { delegate.panelTestPreview == nil }
        try key(kVK_RightArrow, "\u{f703}", in: panel)
        try await wait("Right did not resume grid navigation") { history.pasteContext?.ids == [text] }
        try check(board.changeCount == version && history.filter == .all && panel.firstResponder === grid,
                  "Preview navigation changed the clipboard, switched collections or lost focus")
        print("PASS delayed mixed grid preview, file group paging, Vim, Escape and normal grid navigation")

        let folder = String(repeating: "Example/", count: 18)
        let names = (0..<28).map { folder + "note-\($0).txt" } + ["Desktop/Café４２.txt"]
        let urls = names.map { root.appendingPathComponent($0, isDirectory: false) }
        let payload = ClipboardPayload(items: urls.map {
            .init(representations: [.init(type: "public.file-url", data: Data($0.absoluteString.utf8))])
        })
        let id = try store.record(.init(kind: .file, title: "Notes", text: urls.map(\.path).joined(separator: "\n"),
                                        payload: payload))
        history.navigate(.all, search: "cafe42 txt")
        try await wait("Search did not highlight the file beyond the stored excerpt") {
            guard let card = history.shareAnchor(for: id) else { return false }
            return card.subviews.compactMap { $0 as? NSTextField }.contains { field in
                let label = field.attributedStringValue
                let range = (label.string as NSString).range(of: "Café４２")
                return range.location != NSNotFound && label.attribute(.backgroundColor, at: range.location,
                                                                      effectiveRange: nil) != nil
            }
        }
        try check(panel.makeFirstResponder(grid), "Cannot focus file search result")
        try key(kVK_Space, " ", in: panel)
        try await wait("Search preview did not select the last matching file") {
            filePicker()?.indexOfSelectedItem == urls.count - 1 && filePicker()?.toolTip == urls.last?.path
        }
        try key(kVK_LeftArrow, "\u{f702}", in: panel)
        try await wait("Previous file after a search did not preserve original order") {
            filePicker()?.indexOfSelectedItem == urls.count - 2
        }
        func cancelOpenMenu(expected: Int) async throws {
            let tracked = MenuSelection()
            let observer = NotificationCenter.default.addObserver(forName: NSMenu.didBeginTrackingNotification,
                                                                   object: nil, queue: .main) { note in
                MainActor.assumeIsolated {
                    guard let menu = note.object as? HistoryDestinationMenu else { return }
                    // Tracking can start before AppKit exposes the initial
                    // highlight. Keep checking the first highlighted item.
                    let deadline = Date().addingTimeInterval(1)
                    let timer = Timer(timeInterval: 0.05, repeats: true) { timer in
                        MainActor.assumeIsolated {
                            guard menu.highlightedItem != nil || Date() >= deadline else { return }
                            timer.invalidate()
                            tracked.menu = menu
                            tracked.highlight = menu.highlightedItem?.tag
                            menu.cancelTrackingWithoutAnimation()
                        }
                    }
                    RunLoop.main.add(timer, forMode: .eventTracking)
                }
            }
            defer { NotificationCenter.default.removeObserver(observer) }
            try key(kVK_ANSI_O, "o", .command, in: panel)
            try await wait("Command-O did not present the file menu") { tracked.menu != nil && history.pasteContext != nil }
            try check(tracked.highlight == expected && tracked.menu?.preferredItem?.toolTip == urls[expected].path &&
                      tracked.menu?.selectedURL == nil && history.pasteContext?.ids == [id] && board.changeCount == version,
                      "File menu cancelled at \(expected), preferred \(tracked.menu?.preferredItem?.tag ?? -1), " +
                      "highlighted \(tracked.highlight ?? -1), selected \(tracked.menu?.selectedURL != nil), " +
                      "same clip \(history.pasteContext?.ids == [id]), same pasteboard \(board.changeCount == version)")
        }
        try await cancelOpenMenu(expected: urls.count - 2)
        try check(filePicker()?.indexOfSelectedItem == urls.count - 2, "Closing the file menu lost the current preview")
        try key(kVK_Escape, "\u{1b}", in: panel)
        try await wait("Search preview did not close") { delegate.panelTestPreview == nil }
        try await cancelOpenMenu(expected: urls.count - 1)
        let stored = try store.payload(for: id)
        try check(board.changeCount == version && stored == payload && history.pasteContext?.ids == [id],
                  "File search must not change a file group, selection or pasteboard")
        print("PASS matching file after 4 KiB, Unicode highlight, preview start and unchanged file order")
        print("PASS Command-O prioritizes preview selection over file search and cancels without changes")
    }

    private static func checkLongSearch(_ delegate: AppDelegate, store: HistoryStore, writer: MacClipboard,
                                        button: NSStatusBarButton) async throws {
        let board = writer.inspectionPasteboard
        try check(board.name != .general, "Search checks require a private pasteboard")
        let body = String(repeating: "周报 📆\n", count: 16_000) + "项目笔记 Café４２ 完成\n确认 CAFE42\n"
            + String(repeating: "归档 📁\n", count: 15_000) + "终稿 Cafe\u{301}４2"
        board.clearContents()
        try check(board.setString(body, forType: .string), "Cannot write the long fixture")
        let version = board.changeCount
        button.performClick(nil)
        try await wait("No history window after copying a large text") {
            NSApp.keyWindow?.windowController is HistoryWindow
        }
        guard let panel = NSApp.keyWindow, let history = panel.windowController as? HistoryWindow,
              let root = panel.contentView else { throw Failure(reason: "Missing search panel") }
        defer { history.dismiss() }
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        try await wait("Long text was not recorded") {
            !history.isWaitingForOpeningCapture && history.visibleEntries.first?.title == "周报 📆"
        }
        try await withLockedStore(store) {
            try key(kVK_Tab, "\t", .control, in: panel)
            try await wait("Cannot switch an unfiltered list during writes") { history.filter == .pinned }
        }
        try await wait("Pinned selection did not finish loading") { history.visibleEntries.isEmpty }
        try key(kVK_ANSI_R, "r", .command, in: panel)
        try await wait("Cannot reset history after a collection change") {
            history.filter == .all && history.selectedEntries().first?.title == "周报 📆"
        }
        guard let search = descendants(root).compactMap({ $0 as? NSSearchField }).first,
              panel.makeFirstResponder(search), let editor = search.currentEditor() as? NSTextView else {
            throw Failure(reason: "No search editor")
        }
        editor.insertText("cafe42", replacementRange: NSRange(location: 0, length: editor.string.utf16.count))
        func showsMatch() -> Bool {
            let cells = descendants(root).filter { ($0 is HistoryCell || $0 is HistoryGridView) && !$0.isHiddenOrHasHiddenAncestor }
            return cells.flatMap(descendants).compactMap { $0 as? NSTextField }.contains { field in
                let text = field.attributedStringValue
                let range = (text.string as NSString).range(of: "Café４２")
                return range.location != NSNotFound && text.attribute(.backgroundColor, at: range.location,
                                                                    effectiveRange: nil) != nil
            }
        }
        try await wait("No original match in long search results") { history.visibleEntries.count == 1 && showsMatch() }
        for style in [HistoryPanelStyle.grid, .compact, .rich] {
            try await withLockedStore(store) {
                let menu = history.layoutMenu()
                let index = menu.indexOfItem(withTitle: style.title)
                try check(index >= 0, "Missing layout")
                menu.performActionForItem(at: index)
                try check(panel.isKeyWindow && history.visibleEntries.isEmpty && board.changeCount == version,
                          "Selecting a new layout waited for a database transaction or exposed stale rows")
            }
            try await wait("Lost match after changing layout") { history.visibleEntries.count == 1 && showsMatch() }
        }
        guard let id = history.selectedEntries().first?.id,
              let list = history.shareAnchor(for: id)?.enclosingScrollView?.documentView as? NSTableView,
              panel.makeFirstResponder(list) else { throw Failure(reason: "Cannot focus long search result") }
        func preview() -> PagedTextPreview? {
            guard let preview = delegate.panelTestPreview, preview.entryID == id, preview.popover?.isShown == true,
                  let surface = preview.popover?.contentViewController?.view as? QuickPreviewSurface else { return nil }
            return surface.content as? PagedTextPreview
        }
        func showsOriginalHit() -> Bool {
            guard let content = preview(), content.page.count > 1, content.page.index > 0,
                  content.page.text.contains("Café４２") else { return false }
            let view = content.textView
            let hit = (view.string as NSString).range(of: "Café４２")
            guard hit.location != NSNotFound, let layout = view.layoutManager, let container = view.textContainer,
                  layout.temporaryAttribute(.backgroundColor, atCharacterIndex: hit.location,
                                            effectiveRange: nil) != nil else { return false }
            let glyphs = layout.glyphRange(forCharacterRange: hit, actualCharacterRange: nil)
            let origin = view.textContainerOrigin
            let rect = layout.boundingRect(forGlyphRange: glyphs, in: container).offsetBy(dx: origin.x, dy: origin.y)
            return view.visibleRect.intersects(rect)
        }
        try key(kVK_Space, " ", in: panel)
        try await wait("Space did not reveal and highlight the original match on a later text page", until: showsOriginalHit)
        delegate.panelTestPreview?.resizeQuick(to: NSSize(width: 600, height: 400), finished: false)
        await Task.yield()
        try await wait("Resizing hid the original match", until: showsOriginalHit)
        guard let index = preview()?.page.index else { throw Failure(reason: "Long preview closed early") }
        try check(panel.firstResponder === list, "Space moved focus away from long search results")
        func marker(_ term: String) -> NSColor? {
            guard let text = preview()?.textView else { return nil }
            let range = (text.string as NSString).range(of: term)
            guard range.location != NSNotFound else { return nil }
            return text.layoutManager?.temporaryAttribute(.backgroundColor, atCharacterIndex: range.location,
                                                          effectiveRange: nil) as? NSColor
        }
        guard let active = marker("Café４２"), let other = marker("CAFE42"), active != other else {
            throw Failure(reason: "Expected separate current and additional matches")
        }
        try key(kVK_ANSI_G, "g", .command, in: panel)
        try await wait("Command-G missed the next match") { marker("CAFE42") == active }
        try key(kVK_ANSI_G, "g", .command, in: panel)
        try await wait("Command-G failed to skip empty text sections") {
            marker("Cafe\u{301}４2") == active && (preview()?.page.index ?? 0) > index + 1
        }
        try key(kVK_ANSI_G, "g", .command, in: panel)
        try await wait("Command-G failed to wrap to the first section with a match", until: showsOriginalHit)
        try key(kVK_ANSI_G, "G", [.command, .shift], in: panel)
        try await wait("Previous match failed to wrap to the last section") { marker("Cafe\u{301}４2") == active }
        try key(kVK_ANSI_G, "G", [.command, .shift], in: panel)
        try await wait("Previous match did not select the final hit in the earlier section") {
            marker("CAFE42") == active && marker("Café４２") == other
        }
        try key(kVK_ANSI_G, "G", [.command, .shift], in: panel)
        try await wait("Shift-Command-G missed the previous match") { marker("Café４２") == active }
        try key(kVK_LeftArrow, "\u{f702}", in: panel)
        try await wait("Left did not show the previous text page") {
            guard let content = preview() else { return false }
            return content.page.index == index - 1 && content.textView.string == content.page.text
                && content.page.text.contains("周报 📆") && !content.page.text.contains("Café４２")
        }
        try key(kVK_ANSI_G, "g", .command, in: panel)
        try await wait("A match key on a section with no hits did not search the remaining text", until: showsOriginalHit)
        try key(kVK_LeftArrow, "\u{f702}", in: panel)
        try await wait("Cannot revisit the empty section") { preview()?.page.index == index - 1 }
        try key(kVK_RightArrow, "\u{f703}", in: panel)
        try await wait("Right did not return to the matching text page") {
            guard let content = preview() else { return false }
            return content.page.index == index && content.textView.string.contains("Café４２")
        }
        try key(kVK_Escape, "\u{1b}", in: panel)
        try await wait("Escape did not close the text preview") { delegate.panelTestPreview == nil }
        try check(panel.isKeyWindow && panel.firstResponder === list && history.pasteContext?.ids == [id]
                  && board.changeCount == version, "Paging changed focus, selection or clipboard")
        try key(kVK_ANSI_C, "c", .command, in: panel)
        try await wait("Copying a search result returned an excerpt") {
            board.changeCount != version && board.string(forType: .string)?.utf8.elementsEqual(body.utf8) == true
        }
        let copied = board.changeCount
        try await wait("Copy lost the long search result") {
            panel.isKeyWindow && history.selectedEntries().first?.id == id && showsMatch()
        }
        try key(kVK_Space, " ", in: panel)
        try await wait("Reopening the long preview lost the search match", until: showsOriginalHit)
        try key(kVK_Return, "\r", in: panel)
        try await wait("Return from a later preview page did not deliver the complete original text") {
            !panel.isVisible && board.changeCount != copied
                && board.string(forType: .string)?.utf8.elementsEqual(body.utf8) == true
        }
        print("PASS layout switching, long search, cross-section match keys, manual paging, full copy and Return")
    }

    private static func checkQuickPasteSource(_ delegate: AppDelegate, store: HistoryStore, board: NSPasteboard,
                                              preferences: AppPreferences, keys: PanelKeys) async throws {
        try check(board.name != .general && !preferences.pasteImmediately, "Expected isolated manual paste")
        if let history = NSApp.keyWindow?.windowController as? HistoryWindow { history.dismiss() }
        let shortcut = preferences.quickPasteShortcut, source = preferences.quickPasteSource
        let order = preferences.sidebarOrder, mode = preferences.historyReopenMode
        let combo = ClipboardShortcut(keyCode: UInt16(kVK_ANSI_V), modifiers: NSEvent.ModifierFlags([.option, .command]).rawValue)
        let list = try store.createList(name: "Quick paste fixture")
        defer {
            preferences.quickPasteShortcut = shortcut
            preferences.quickPasteSource = source
            preferences.sidebarOrder = order
            preferences.historyReopenMode = mode
            try? store.deleteList(list)
        }
        let older = "First in list", latest = "Latest in history"
        let id = try store.record(AppDelegate.textDraft(older, createdAt: Date(timeIntervalSinceNow: -2)))
        try store.setMembership(true, entryID: id, listID: list)
        let rich = ClipboardRepresentation(type: "public.html", data: Data("<b>Latest in history</b>".utf8))
        try store.record(AppDelegate.textDraft(latest, formatted: rich))
        preferences.historyReopenMode = .reset
        preferences.sidebarOrder = [HistoryFilter.list(list).preferenceKey, "all"]
        preferences.quickPasteShortcut = combo
        guard let press = keys.handlers[combo] else { throw Failure(reason: "Quick paste key was not installed") }
        let version = board.changeCount
        preferences.quickPasteSource = .latest
        press()
        try await wait("Quick paste did not bypass the custom list") {
            board.changeCount != version && board.string(forType: .string) == latest
        }
        try check(board.data(forType: .html) == nil, "Quick paste retained the HTML alternate")
        let after = board.changeCount
        preferences.quickPasteSource = .firstResult
        press()
        try await wait("Quick paste did not honor the custom list") {
            board.changeCount != after && board.string(forType: .string) == older
        }
        print("PASS quick paste switches between latest history and custom first collection, stripping HTML")
    }

    private static func checkSelectionFormats(_ delegate: AppDelegate, store: HistoryStore, preferences: AppPreferences,
                                              board: NSPasteboard, button: NSStatusBarButton) async throws {
        try check(board.name != .general, "Format actions require a private pasteboard")
        if let history = NSApp.keyWindow?.windowController as? HistoryWindow { history.dismiss() }
        let move = preferences.movePastedToTop, automatic = preferences.pasteImmediately
        defer {
            preferences.movePastedToTop = move
            preferences.pasteImmediately = automatic
        }
        preferences.movePastedToTop = false
        preferences.pasteImmediately = false
        let query = "listFormatFixture"
        let now = Date()
        let ids = try store.recordBatch([
            AppDelegate.textDraft(query + " A\r\n第二行\r\n", createdAt: now),
            AppDelegate.textDraft(query + " B", createdAt: now.addingTimeInterval(-2))
        ])
        button.performClick(nil)
        try await wait("Missing copy-only picker") { NSApp.keyWindow?.windowController is HistoryWindow }
        guard let panel = NSApp.keyWindow, let history = panel.windowController as? HistoryWindow else {
            throw Failure(reason: "Missing text selection picker")
        }
        defer { history.dismiss() }
        history.navigate(.all, search: query)
        try await wait("Missing text fixtures") { history.visibleEntries.map(\.id) == ids }
        try key(kVK_DownArrow, "\u{f701}", in: panel)
        try key(kVK_UpArrow, "\u{f700}", .shift, in: panel)
        try await wait("Missing bottom-to-top selection") { history.pasteContext?.ids == Array(ids.reversed()) }
        let menu = NSMenu()
        history.populateEntryMenu(menu, selected: history.selectedEntries(), target: nil, option: false)
        guard let formats = menu.item(withTitle: uiText("Copy As"))?.submenu else {
            throw Failure(reason: "Missing Copy As for multiple rows")
        }
        history.menuNeedsUpdate(formats)
        let numbering = uiText("Plain Text with Numbering")
        try await wait("Missing asynchronous numbering action") { formats.item(withTitle: numbering) != nil }
        formats.performActionForItem(at: formats.indexOfItem(withTitle: numbering))
        let numbered = "1. \(query) A\n2. 第二行\n3. \(query) B\n"
        try await wait("List numbering did not follow the visible rows") { board.string(forType: .string) == numbered }
        try check(board.pasteboardItems?.count == 1, "A list must paste as one plain text item")
        func item(_ type: String, _ value: String, _ title: String? = nil) -> ClipboardItem {
            var formats = [ClipboardRepresentation(type: type, data: Data(value.utf8))]
            if let title { formats.append(.init(type: LinkTitles.urlName, data: Data(title.utf8))) }
            return .init(representations: formats)
        }
        func record(_ kind: ClipKind, _ items: [ClipboardItem]) throws -> ClipSummary {
            let id = try store.record(.init(kind: kind, title: "Batch", payload: .init(items: items)))
            guard let clip = try store.entry(for: id) else { throw Failure(reason: "Missing format fixture") }
            return clip
        }
        let urlType = NSPasteboard.PasteboardType.URL.rawValue
        let fileType = NSPasteboard.PasteboardType.fileURL.rawValue
        let first = item(urlType, "https://example.invalid/one", "One")
        let second = item(urlType, "https://example.invalid/two", "二")
        let links = try record(.link, [first, second])
        history.onAction?(.copyMarkdown, [links])
        try await wait("One record lost a link or name") {
            board.string(forType: .string) == "[One](https://example.invalid/one)\n[二](https://example.invalid/two)"
        }
        history.navigate(.kind(.link), search: "invalid/two")
        try await wait("Missing the second indexed URL") { history.selectedEntries().first?.id == links.id }
        let owner = board.changeCount
        try key(kVK_Space, " ", in: panel)
        let linkText = "One\nhttps://example.invalid/one\n二\nhttps://example.invalid/two"
        try await wait("Space did not show both labels and URLs with an active match") {
            guard let surface = delegate.panelTestPreview?.popover?.contentViewController?.view as? QuickPreviewSurface,
                  let textView = (surface.content as? NSScrollView)?.documentView as? NSTextView else { return false }
            return textView.string == linkText && PreviewTextMatches.visibleMatch(in: textView) != nil
        }
        try key(kVK_Escape, "\u{1b}", in: panel)
        try await wait("Space preview did not dismiss") { delegate.panelTestPreview == nil }
        let tracked = MenuSelection()
        let observer = NotificationCenter.default.addObserver(forName: NSMenu.didBeginTrackingNotification,
                                                               object: nil, queue: .main) { note in
            MainActor.assumeIsolated {
                guard let menu = note.object as? HistoryDestinationMenu else { return }
                tracked.menu = menu
                let timer = Timer(timeInterval: 0.1, repeats: false) { _ in
                    MainActor.assumeIsolated {
                        tracked.highlight = menu.highlightedItem?.tag
                        if let confirm = try? keyEvent(kVK_Return, "\r", in: panel) {
                            NSApp.postEvent(confirm, atStart: true)
                        }
                    }
                }
                let timeout = Timer(timeInterval: 0.85, repeats: false) { _ in
                    MainActor.assumeIsolated { menu.cancelTrackingWithoutAnimation() }
                }
                RunLoop.main.add(timer, forMode: .eventTracking)
                RunLoop.main.add(timeout, forMode: .eventTracking)
            }
        }
        defer { NotificationCenter.default.removeObserver(observer) }
        try key(kVK_ANSI_O, "o", .command, in: panel)
        try await wait("Missing link chooser for the multi-item URL record") {
            tracked.menu != nil && history.pasteContext != nil
        }
        try check(tracked.menu?.preferredItem?.tag == 1 &&
                  tracked.menu?.selectedURL?.absoluteString == "https://example.invalid/two",
                  "Return missed second link, preferred \(tracked.menu?.preferredItem?.tag ?? -1), highlighted \(tracked.highlight ?? -1), selected \(tracked.menu?.selectedURL?.absoluteString ?? "none")")
        try check(board.changeCount == owner, "Previewing or choosing a link must not rewrite the clipboard")
        try key(kVK_ANSI_C, "c", [.option, .command], in: panel)
        try await wait("Copy as plain text did not preserve both URLs") { board.string(forType: .string) == linkText }
        print("PASS native multi-URL search, Space highlight, Command-O, Return on second link and complete alternate copy")
        let path = item(fileType, "file:///fixture/A%20B")
        let files = try record(.file, [path, path])
        history.onAction?(.copyPath, [files])
        try await wait("Duplicate paths were lost") { board.string(forType: .string) == "/fixture/A B\n/fixture/A B" }
        let version = board.changeCount
        let badFile = try record(.file, [path, item(fileType, "https://example.invalid/not-a-file")])
        let badLink = try record(.link, [first, item(urlType, "invalid link")])
        for (action, entries) in [(ClipAction.copyPath, [files, badFile]), (.copyMarkdown, [links, badLink])] {
            history.onAction?(action, entries)
            try await wait("Format action did not settle") { !delegate.isLoadingPasteForTesting }
            try check(board.changeCount == version, "A partial conversion overwrote the previous clipboard")
        }
        print("PASS private board, reverse selection Copy As with continuous numbering, complete paths and per-item Markdown")
    }

    private static func checkBookmarkGroup(_ store: HistoryStore, writer: MacClipboard,
                                           button: NSStatusBarButton) async throws {
        let board = writer.inspectionPasteboard
        try check(board.name != .general, "Link actions require an isolated board")
        if let history = NSApp.keyWindow?.windowController as? HistoryWindow { history.dismiss() }
        let first = "https://example.invalid/reports", second = "https://example.invalid/other-report"
        let bytes = try PropertyListSerialization.data(fromPropertyList: [[first, second], ["Reports", "Reports"]],
                                                        format: .binary, options: 0)
        let type = NSPasteboard.PasteboardType(LinkTitles.webURLsWithTitles[1])
        let item = NSPasteboardItem()
        board.clearContents()
        try check(item.setData(bytes, forType: type) && board.writeObjects([item]), "Write bookmark group")
        let version = board.changeCount
        button.performClick(nil)
        try await wait("Missing bookmark picker") { NSApp.keyWindow?.windowController is HistoryWindow }
        guard let panel = NSApp.keyWindow, let history = panel.windowController as? HistoryWindow else {
            throw Failure(reason: "Missing bookmark picker")
        }
        defer { history.dismiss() }
        history.navigate(.kind(.link), search: "other-report")
        try await wait("Cannot find the second link by typing its URL") {
            history.selectedEntries().first?.title == "Reports"
        }
        // Drive just this test process's AppKit menu. The delegate will
        // never launch a browser or post a system event.
        let tracked = MenuSelection()
        let observer = NotificationCenter.default.addObserver(forName: NSMenu.didBeginTrackingNotification,
                                                               object: nil, queue: .main) { note in
            MainActor.assumeIsolated {
                guard let menu = note.object as? HistoryDestinationMenu else { return }
                let timer = Timer(timeInterval: 0.06, repeats: false) { _ in
                    MainActor.assumeIsolated {
                        if menu.numberOfItems == 2 {
                            menu.performActionForItem(at: 1)
                            tracked.url = menu.selectedURL
                        }
                        menu.cancelTrackingWithoutAnimation()
                    }
                }
                RunLoop.main.add(timer, forMode: .eventTracking)
            }
        }
        defer { NotificationCenter.default.removeObserver(observer) }
        try key(kVK_ANSI_O, "o", .command, in: panel)
        try await wait("Command-O did not open the native link picker") { tracked.url?.absoluteString == second }
        try check(board.changeCount == version, "Choosing a link must not touch the clipboard")
        history.onAction?(.copyMarkdown, history.selectedEntries())
        try await wait("The Markdown action dropped or changed a link") {
            board.string(forType: .string) == "[Reports](\(first))\n[Reports](\(second))"
        }
        let extra = "https://example.invalid/third"
        let url = ClipboardRepresentation(type: NSPasteboard.PasteboardType.URL.rawValue, data: Data(extra.utf8))
        let hidden = ClipboardRepresentation(type: MacClipboard.concealedType.rawValue, data: Data())
        let image = ClipboardRepresentation(type: "public.tiff", data: Data(repeating: 42, count: 700_000))
        let id = try store.record(.init(kind: .link, title: "Third", text: extra,
                                        payload: .init(items: [.init(representations: [image, url, hidden])])))
        guard let third = try store.entry(for: id), let group = try store.entries(search: "other-report").first else {
            throw Failure(reason: "Missing links for Markdown conversion")
        }
        let expected = "[Third](\(extra))\n[Reports](\(first))\n[Reports](\(second))"
        history.onAction?(.copyMarkdown, [third, group])
        try await wait("Multi-link Markdown lost a group, changed order or dropped the private marker") {
            board.string(forType: .string) == expected && board.data(forType: MacClipboard.concealedType) != nil
                && board.data(forType: .tiff) == nil
        }
        print("PASS multi-link Markdown preserves display order, grouped titles and concealment without images")
        print("PASS native menu bar picker, grouped link search, Command-O link selection and Markdown copy")
    }

    @MainActor private final class MenuSelection {
        var url: URL?
        var menu: HistoryDestinationMenu?
        var highlight: Int?
    }

    private static func checkManualCaptureMenu(_ delegate: AppDelegate, store: HistoryStore,
                                               writer: MacClipboard, preferences: AppPreferences) async throws {
        let board = writer.inspectionPasteboard
        try check(board.name != .general, "Expected the isolated clipboard for manual capture")
        func prepare(_ text: String) throws {
            writer.stop()
            defer { writer.start() }
            board.clearContents()
            try check(board.setString(text, forType: .string), "Could not seed the startup clipboard")
        }
        func save(from menu: NSMenu) throws {
            let index = menu.indexOfItem(withTitle: uiText("Save Current Clipboard"))
            try check(index >= 0, "Missing manual capture command")
            menu.performActionForItem(at: index)
        }
        let before = try store.usageStatistics()
        let title = "Manual capture fixture"
        try prepare(title)
        let version = board.changeCount
        try await withLockedStore(store) {
            try save(from: delegate.makeActionsMenu())
            try await Task.sleep(for: .milliseconds(90))
            try check(!showsStatus(uiText("Saved to clipboard history")), "Reported success before the write completed")
            try save(from: delegate.makeActionsMenu(historyTools: NSMenu(title: "History")))
        }
        try await wait("Manual save was not confirmed") { showsStatus(uiText("Saved to clipboard history")) }
        let entry = try store.entries(search: title).first
        try check(entry?.title == title && entry?.sourceBundleID == nil && board.changeCount == version,
                  "Explicit save must preserve the board and leave the old source unattributed")
        // The reset check left an active text exclusion for this fixture.
        try prepare("blocked")
        try save(from: delegate.makeActionsMenu(historyTools: NSMenu(title: "History")))
        try await wait("A filtered write was reported as saved") { showsStatus(uiText("No new clipboard content to save")) }
        let after = try store.usageStatistics()
        let excluded = try store.entries(search: "blocked")
        try check(after.newClips == before.newClips + 1 && excluded.isEmpty,
                  "The two menus must share one write and observe text exclusions")
        print("PASS manual capture from both menus, completion feedback, deduplication and exclusions")

        let previousBudget = preferences.historyStorageMB, previousMaximum = preferences.maxClipMB
        defer {
            preferences.historyStorageMB = previousBudget
            preferences.maxClipMB = previousMaximum
        }
        preferences.historyStorageMB = 1
        preferences.maxClipMB = 0
        try prepare("Oversized fixture\n" + String(repeating: "a", count: 1_048_576))
        let largeVersion = board.changeCount
        try save(from: delegate.makeActionsMenu())
        try await wait("Manual capture claimed success for a clip with no room in history") {
            showsStatus(uiText("Clip exceeds available history space"))
        }
        let prior = try store.entries(search: title).first
        let oversized = try store.entries(search: "Oversized fixture")
        try check(prior == entry && oversized.isEmpty && board.changeCount == largeVersion,
                  "An oversized capture displaced retainable history or changed clipboard ownership")
        print("PASS zero capture limit, capacity warning and previous history preserved")
    }

    private static func withLockedStore(_ store: HistoryStore, line: Int = #line,
                                        _ exercise: () async throws -> Void) async throws {
        let resume = DispatchSemaphore(value: 0), timedOut = DispatchSemaphore(value: 0)
        defer { resume.signal() }
        await withCheckedContinuation { ready in
            DispatchQueue.global(qos: .utility).async {
                store.synchronized {
                    ready.resume()
                    if resume.wait(timeout: .now() + 2) == .timedOut { timedOut.signal() }
                }
            }
        }
        try await exercise()
        try check(timedOut.wait(timeout: .now()) == .timedOut, "Picker input blocked waiting for storage at line \(line)")
    }

    private static func checkLockedSinglePaste(_ delegate: AppDelegate, store: HistoryStore, history: HistoryWindow,
                                               panel: NSWindow, board: NSPasteboard, events: PanelEvents,
                                               cancel: Bool) async throws {
        guard let list = panel.firstResponder as? NSTableView, let original = history.pasteContext,
              history.visibleEntries.count >= 3, original.ids == [history.visibleEntries[1].id],
              history.visibleEntries[1].kind == .text, history.visibleEntries[1].byteCount < 4_096 else {
            throw Failure(reason: "Expected a single loaded short text in the focused list")
        }
        let next = history.visibleEntries[2].id
        let version = board.changeCount, sent = events.sent.count, checks = events.permissionChecks
        func queueReturn() async throws {
            try check(!delegate.isLoadingPasteForTesting, "A previous paste was still pending")
            try key(kVK_Return, "\r", in: panel)
            try await wait("Return on a short clip did not yield while storage was busy") { delegate.isLoadingPasteForTesting }
            try check(panel.isKeyWindow && board.changeCount == version, "Return delivered before the store unlocked")
        }
        if !cancel {
            // The ordinary confirmation checks in the caller verify the exact clip and reuse count.
            try await withLockedStore(store) { try await queueReturn() }
            return
        }
        for find in [false, true] {
            try await withLockedStore(store) {
                try await queueReturn()
                if !find {
                    try await wait("A slow single selection never showed progress") { history.showsPasteProgress }
                }
                if find {
                    try key(kVK_ANSI_F, "f", .command, in: panel)
                    try await wait("Find could not take focus during a single paste") { panel.firstResponder is NSTextView }
                } else {
                    try key(kVK_DownArrow, "\u{f701}", in: panel)
                    try await wait("Could not move away from a pending paste") { history.pasteContext?.ids == [next] }
                    try key(kVK_UpArrow, "\u{f700}", in: panel)
                    try await wait("Could not return to the original row") { history.pasteContext?.ids == original.ids }
                }
                try check(history.pasteContext?.query == original.query && history.pasteContext?.ids == original.ids,
                          "Cancelling a single paste changed its query or final selection")
                try check(!delegate.isLoadingPasteForTesting && !history.showsPasteProgress,
                          "The abandoned read must cancel even before the writer unlocks")
            }
            try await wait("Cancelled single paste did not finish") { !delegate.isLoadingPasteForTesting }
            try check(panel.isKeyWindow && board.changeCount == version && events.sent.count == sent &&
                      events.permissionChecks == checks, "A cancelled single paste wrote or sent a paste event")
        }
        try check(panel.makeFirstResponder(list), "Could not return to the list after Find")
    }

    private static func checkPreferenceRefresh(_ delegate: AppDelegate, history: HistoryWindow) async throws {
        guard let (store, writer, preferences, _) = delegate.panelTestSession,
              let read = history.onSearch, let context = history.pasteContext,
              context.query.filter == .all, !context.ids.isEmpty else {
            throw Failure(reason: "Missing a settled All page for preference changes")
        }
        let capturing = preferences.monitorEnabled
        let vim = preferences.vimNavigation
        let layout = preferences.panelStyle
        let alternate: HistoryPanelStyle = layout == .compact ? .rich : .compact
        var reads = 0
        history.onSearch = { terms, offset, limit, fromEnd, cancellation, completion in
            reads += 1
            read(terms, offset, limit, fromEnd, cancellation, completion)
        }
        defer {
            history.onSearch = read
            preferences.monitorEnabled = capturing
            preferences.vimNavigation = vim
            preferences.panelStyle = layout
        }
        try await withLockedStore(store) {
            delegate.setCaptureEnabled(!capturing)
            preferences.vimNavigation = !vim
            try check(writer.isPaused == capturing && history.vimNavigation != vim,
                      "Monitoring and keyboard settings must take effect while the store is busy")
            delegate.setCaptureEnabled(capturing)
            preferences.vimNavigation = vim
            try check(reads == 0 && history.pasteContext == context,
                      "Unrelated settings must preserve the selection and skip history reads")
            preferences.panelStyle = alternate
            try check(reads == 1 && history.panelSnapshot()?.style == layout,
                      "A layout change should request one background page and keep the old page usable")
        }
        try await wait("The changed layout was not applied") { history.panelSnapshot()?.style == alternate }
        preferences.panelStyle = layout
        try await wait("The original layout was not restored") { history.panelSnapshot()?.style == layout }
        try check(history.pasteContext?.ids == context.ids, "Layout refresh changed the selected clip")
    }

    private static func checkLockedPaging(_ delegate: AppDelegate, store: HistoryStore, history: HistoryWindow, panel: NSWindow,
                                          board: NSPasteboard) async throws {
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        let rows = try store.entries(pinnedFirst: false, limit: 256, excludingHiddenFromHistory: true)
        let version = board.changeCount
        history.navigate(.all)
        try await wait("First unfiltered page did not load") { history.visibleEntries.elementsEqual(rows.prefix(80)) }
        try await checkPreferenceRefresh(delegate, history: history)
        guard rows.count > 160, let root = panel.contentView,
              let list = descendants(root).compactMap({ $0 as? NSTableView }).first(where: { $0.doubleAction != nil }),
              let scroll = list.enclosingScrollView, panel.makeFirstResponder(list),
              let query = history.onSearch, let selectAll = history.onSelectAll,
              let selection = history.pasteContext?.ids, !selection.isEmpty else {
            throw Failure(reason: "Missing history pages or initial selection")
        }
        var requested = false
        history.onSearch = { terms, offset, limit, fromEnd, cancellation, completion in
            requested = true
            query(terms, offset, limit, fromEnd, cancellation, completion)
        }
        var selectionLimit: Int?
        history.onSelectAll = { terms, anchor, maximum, token, completion in
            requested = true
            selectionLimit = maximum
            selectAll(terms, anchor, maximum, token, completion)
        }
        defer { history.onSearch = query; history.onSelectAll = selectAll }

        func locked(_ name: String, _ action: () throws -> Void) async throws {
            requested = false
            try await withLockedStore(store) {
                try action()
                try await wait("\(name) did not request a background page") { requested }
                try check(panel.isKeyWindow && board.changeCount == version, "\(name) interrupted picker input")
            }
        }
        func scrollTo(_ y: CGFloat) {
            scroll.contentView.scroll(to: NSPoint(x: 0, y: y))
            scroll.reflectScrolledClipView(scroll.contentView)
        }
        func expectPage(_ expected: ArraySlice<ClipSummary>, after action: String) async throws {
            try await wait("Wrong page or selection after \(action)") {
                history.visibleEntries.elementsEqual(expected) && history.pasteContext?.ids == selection
            }
        }
        guard let search = descendants(root).compactMap({ $0 as? NSSearchField }).first,
              search.stringValue.isEmpty, panel.makeFirstResponder(search) else {
            throw Failure(reason: "Expected an empty search field for the first preview")
        }
        try key(kVK_Space, " ", in: panel)
        try await wait("Direct Space should open the first preview with results focused") {
            panel.isKeyWindow && panel.firstResponder === list && delegate.panelTestPreview?.entryID == selection.first &&
                delegate.panelTestPreview?.popover?.isShown == true
        }
        try key(kVK_Escape, "\u{1b}", in: panel)
        try await wait("Escape did not dismiss only the first preview") { delegate.panelTestPreview == nil }
        try check(panel.isKeyWindow && panel.firstResponder === list && history.pasteContext?.ids == selection,
                  "Escape must keep the current result and window")
        try key(kVK_Space, " ", in: panel)
        try await wait("Cannot reopen the first preview") { delegate.panelTestPreview?.popover?.isShown == true }
        try await withLockedStore(store) {
            requested = false
            try key(kVK_End, "\u{f72b}", in: panel)
            try await wait("End did not request a background page") { requested }
            try key(kVK_Space, " ", in: panel)
            try await wait("Space waited for the database to dismiss the preview") { delegate.panelTestPreview == nil }
            try check(panel.isKeyWindow && board.changeCount == version, "End interrupted picker input")
        }
        try await expectPage(rows.suffix(80), after: "End")
        try check(delegate.panelTestPreview == nil && history.onPreviewKey == nil,
                  "Finishing the page read reopened a cancelled preview")
        print("PASS first Space from search, Escape back to results and closing a preview during a locked End read")
        do {
            guard let load = history.onLoadSelection, let action = history.onAction else {
                throw Failure(reason: "Missing off-page selection handlers")
            }
            var resolved: [[Int64]] = []
            history.onLoadSelection = { ids, cancellation, reply in
                requested = true
                load(ids, cancellation, reply)
            }
            // Capture the actual action and keep the receiver and test board untouched.
            history.onAction = { action, items in
                if action.isPaste { resolved.append(items.map(\.id)) }
            }
            defer { history.onLoadSelection = load; history.onAction = action }
            try await locked("Off-page confirmation") { try key(kVK_Return, "\r", in: panel) }
            try await wait("Return lost the original off-page selection") { resolved == [selection] }
        }
        try await locked("Scrolling up") { scrollTo(0) }
        try await expectPage(rows.suffix(160), after: "scrolling up")
        try await locked("Home") { try key(kVK_Home, "\u{f729}", in: panel) }
        try await expectPage(rows.prefix(80), after: "Home")
        try await locked("Scrolling down") { scrollTo(list.bounds.maxY - scroll.contentView.bounds.height) }
        try await expectPage(rows.prefix(160), after: "scrolling down")
        try await locked("Select All") { try key(kVK_ANSI_A, "a", .command, in: panel) }
        try check(selectionLimit == HistoryWindow.maximumBatchSelection, "Select All must use the bounded ID query")
        try await wait("Select All omitted or reordered records on the last page") {
            history.pasteContext?.ids == rows.map(\.id)
        }
        // The selection now exceeds the synchronous payload limit. Returning
        // to search must revoke the pending paste even without a text change.
        let original = history.pasteContext
        try await withLockedStore(store) {
            try key(kVK_Return, "\r", in: panel)
            try await wait("Return did not start loading the selection") { delegate.isLoadingPasteForTesting }
            try key(kVK_ANSI_F, "f", .command, in: panel)
            try await wait("Find did not invalidate the pending paste with the selection unchanged") {
                history.pasteContext?.ids == original?.ids && history.pasteContext?.focus != original?.focus
            }
        }
        try await wait("Pending batch read did not finish") { !delegate.isLoadingPasteForTesting }
        try check(panel.isKeyWindow && board.changeCount == version, "Paging wrote to the private clipboard")
        print("PASS Command-F cancels a pending batch paste without changing the query or selection")
        print("PASS locked history during End, reverse scrolling, Home, forward scrolling and Select All")

        history.navigate(.all)
        guard let index = history.visibleEntries.firstIndex(where: { $0.title.hasPrefix("Paging sample ") }),
              history.selectContextTarget(at: index), panel.makeFirstResponder(list) else {
            throw Failure(reason: "Missing title editing fixture")
        }
        let originalClip = history.visibleEntries[index]
        try key(kVK_End, "\u{f72b}", in: panel)
        try await wait("End moved the selection or did not unload its card") {
            history.pasteContext?.ids == [originalClip.id] && history.panelSnapshot()?.keepsUnloadedSelection == true
        }
        let tail = history.visibleEntries.last?.id
        for save in [false, true] {
            try await withLockedStore(store) {
                try key(kVK_ANSI_T, "t", .command, in: panel)
                try await Task.sleep(for: .milliseconds(60))
                try check(panel.attachedSheet == nil && board.changeCount == version,
                          "Off-page title editing must wait for a fresh summary")
            }
            try await wait("Off-page title editor did not take focus") {
                panel.attachedSheet?.firstResponder is NSTextView
            }
            guard let sheet = panel.attachedSheet, let editor = sheet.firstResponder as? NSTextView,
                  editor.string == originalClip.title else {
                throw Failure(reason: "Edited the wrong title after End")
            }
            try await Task.sleep(for: .milliseconds(300))
            editor.selectAll(nil)
            editor.insertText("New off-page title", replacementRange: editor.selectedRange())
            try key(save ? kVK_Return : kVK_Escape, save ? "\r" : "\u{1b}", in: sheet)
            try await wait("Title sheet did not return to the original page (save=\(save))") {
                panel.attachedSheet == nil && panel.isKeyWindow && history.visibleEntries.last?.id == tail &&
                    history.pasteContext?.ids == [originalClip.id]
            }
            let command = HistoryNavigationItem(.item(.editTitle))
            try await wait("Title menu did not reflect the saved title") {
                history.validateMenuItem(command) && command.title == uiText(save ? "Edit Title" : "Add Title")
            }
            let updated = try store.entry(for: originalClip.id)
            try check(updated?.title == (save ? "New off-page title" : originalClip.title) && board.changeCount == version,
                      "Off-page rename did not honor cancellation or edited the wrong entry")
        }
        print("PASS off-page Command-T, original title, Escape and Return with the tail page preserved")
    }

    private static func checkClosedQuickPaste(_ delegate: AppDelegate, store: HistoryStore, preferences: AppPreferences,
                                              board: NSPasteboard, listID: Int64) async throws {
        let mode = preferences.historyReopenMode, order = preferences.sidebarOrder
        defer {
            preferences.sidebarOrder = order
            preferences.historyReopenMode = mode
        }
        // A custom first collection needs a database lookup even when the picker is closed.
        preferences.historyReopenMode = .reset
        preferences.sidebarOrder = [HistoryFilter.list(listID).preferenceKey, "all"]
        let version = board.changeCount
        var pending: Task<Void, Never>?
        try await withLockedStore(store) {
            delegate.quickPaste()
            try await Task.sleep(for: .milliseconds(70))
            guard let task = delegate.pendingQuickPasteForTesting, !task.isCancelled else {
                throw Failure(reason: "Closed quick paste did not wait for the first custom collection")
            }
            pending = task
            task.cancel()
            try check(board.changeCount == version, "Closed quick paste wrote while the store was locked")
        }
        await pending?.value
        try check(board.changeCount == version, "Cancelled closed quick paste wrote after the store unlocked")
        print("PASS quick paste with a closed picker resolves a custom first collection without blocking input")
    }

    private static func checkQuickPasteFocusLoss(_ delegate: AppDelegate, store: HistoryStore, history: HistoryWindow,
                                                panel: NSWindow, board: NSPasteboard, destination: pid_t) async throws {
        let menu = history.historyToolsMenu()
        let pin = menu.indexOfItem(withTitle: uiText("Keep Window Open"))
        guard pin >= 0, panel.isKeyWindow, !history.isPinnedPanel, let query = history.quickPasteQuery else {
            throw Failure(reason: "Expected a focused floating picker before quick paste")
        }
        menu.performActionForItem(at: pin)
        defer {
            if !panel.isKeyWindow { history.reveal() }
            if history.isPinnedPanel { menu.performActionForItem(at: pin) }
        }
        try check(history.isPinnedPanel && history.pasteTarget?.processIdentifier == destination,
                  "Pinning changed the quick paste destination")
        let version = board.changeCount
        var pending: Task<Void, Never>?
        try await withLockedStore(store) {
            delegate.quickPaste()
            await Task.yield()
            pending = delegate.pendingQuickPasteForTesting
            // Return the keyboard to the same receiver without closing the picker or changing its query.
            history.relinquishKeyboardForManualPaste()
            try await wait("Pinned picker did not relinquish keyboard focus") { panel.isVisible && !panel.isKeyWindow }
        }
        guard let pending else { throw Failure(reason: "Quick paste was not pending during focus loss") }
        await pending.value
        try check(panel.isVisible && !panel.isKeyWindow && history.isPinnedPanel && history.quickPasteQuery == query
                  && history.pasteTarget?.processIdentifier == destination && board.changeCount == version,
                  "A pending quick paste must leave the clipboard alone when the pinned picker loses focus")
        history.reveal()
        try await wait("Pinned picker did not regain keyboard focus") { panel.isKeyWindow }
        print("PASS losing focus during quick paste preserves the clipboard and pinned picker")
    }

    private static func checkSearchLoading(_ store: HistoryStore, history: HistoryWindow, panel: NSWindow,
                                           board: NSPasteboard, destination: pid_t) async throws {
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        let views = panel.contentView.map(descendants) ?? []
        guard let search = views.compactMap({ $0 as? NSSearchField }).first,
              let list = views.compactMap({ $0 as? NSTableView }).first(where: { $0.doubleAction != nil }),
              let query = history.onSearch, let perform = history.onAction,
              !history.isWaitingForOpeningCapture, history.visibleEntries.count >= 2,
              history.visibleEntries[1].title == example else { throw Failure(reason: "Missing search fixtures") }
        let expected = history.visibleEntries[1].id
        let version = board.changeCount
        var requested = ""
        var submissions: [([Int64], pid_t?)] = []
        // Observe the real query and paste paths. Never read the locked store from the main actor.
        history.onSearch = { terms, offset, limit, fromEnd, cancellation, completion in
            requested = terms.text
            query(terms, offset, limit, fromEnd, cancellation, completion)
        }
        history.onAction = { [weak history] action, entries in
            if action.isPaste { submissions.append((entries.map(\.id), history?.pasteTarget?.processIdentifier)) }
            perform(action, entries)
        }
        defer { history.onSearch = query; history.onAction = perform }

        func type(_ text: String) throws {
            guard panel.makeFirstResponder(search), let editor = search.currentEditor() as? NSTextView else {
                throw Failure(reason: "Could not focus the picker search field")
            }
            editor.insertText(text, replacementRange: NSRange(location: 0, length: editor.string.utf16.count))
            try check(search.stringValue == text, "The search field did not accept the keyword")
        }
        func queuePaste(_ text: String) async throws {
            try type(text)
            try key(kVK_DownArrow, "\u{f701}", in: panel)
            try key(kVK_Return, "\r", in: panel)
            try await wait("Search did not start or Down failed to focus the list while locked") {
                requested == text && panel.firstResponder === list
            }
            // Give the queued Return a turn even if Down started the search immediately.
            try await Task.sleep(for: .milliseconds(40))
            try check(panel.isKeyWindow && submissions.isEmpty && board.changeCount == version,
                      "Return submitted a stale result before the search finished")
        }

        try await withLockedStore(store) {
            try await queuePaste("第")
            try type("第三条")
            try await wait("Retyping could not replace the blocked search") { requested == "第三条" }
        }
        try await wait("Replacement search did not select its result") {
            history.visibleEntries.count == 1 && history.selectedEntries().first?.title == "第三条"
        }
        try check(panel.isKeyWindow && submissions.isEmpty && board.changeCount == version,
                  "A cancelled Return pasted into the replacement search")
        try await withLockedStore(store) { try await queuePaste("条") }
        try await wait("Return was lost when search finished") { !submissions.isEmpty }
        try check(submissions.count == 1 && submissions[0].0 == [expected] && submissions[0].1 == destination,
                  "Queued Down and Return submitted the wrong clip or target")
    }

    private static func checkPreviewLoading(_ delegate: AppDelegate, store: HistoryStore, history: HistoryWindow,
                                            panel: NSWindow, board: NSPasteboard) async throws {
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        guard let root = panel.contentView,
              let list = descendants(root).compactMap({ $0 as? NSTableView }).first(where: { $0.doubleAction != nil }),
              panel.makeFirstResponder(list), let first = history.selectedEntries().first,
              history.visibleEntries.count >= 3 else { throw Failure(reason: "Missing preview candidates") }
        let second = history.visibleEntries[1]
        let version = board.changeCount
        func key(_ code: Int, _ text: String, _ flags: NSEvent.ModifierFlags = []) throws {
            guard let event = NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: flags,
                timestamp: ProcessInfo.processInfo.systemUptime, windowNumber: panel.windowNumber, context: nil,
                characters: text, charactersIgnoringModifiers: text, isARepeat: false, keyCode: UInt16(code)),
                history.handleKey(event) == nil else { throw Failure(reason: "Preview key \(code) was not consumed") }
        }
        try await withLockedStore(store) {
            try key(kVK_Space, " ")
            try await wait("Space did not queue preview") { delegate.panelTestPreview?.isLoading == true }
            try key(kVK_DownArrow, "\u{f701}")
            try await wait("Preview did not follow the selection while reading") {
                delegate.panelTestPreview?.loadingEntry?.id == second.id
            }
            try key(kVK_Space, " ")
            try check(delegate.panelTestPreview == nil, "Space did not cancel a pending preview")
        }
        try await Task.sleep(for: .milliseconds(80))
        try check(delegate.panelTestPreview == nil, "A cancelled preview appeared after the lock was released")
        try key(kVK_Space, " ")
        try await wait("Preview did not open for the second candidate") {
            guard let preview = delegate.panelTestPreview else { return false }
            return preview.canUseContent && preview.entryID == second.id && preview.window?.isVisible == true
        }
        guard let preview = delegate.panelTestPreview else { throw Failure(reason: "Preview closed early") }
        try check(panel.firstResponder === list, "Opening a preview moved the keyboard away from the results")
        var shares = [Int64]()
        preview.onShareClip = { showing, _ in shares.append(showing.entryID) }
        try key(kVK_ANSI_K, "k", .option)
        try check(shares == [second.id], "Option-K from the list must target the visible preview")
        try await withLockedStore(store) {
            try key(kVK_DownArrow, "\u{f701}")
            try key(kVK_ANSI_K, "k", .option)
            try await wait("Preview did not start reloading") { preview.isLoading }
            try key(kVK_ANSI_K, "k", .option)
            preview.pin()
            try check(!preview.isPinned && !preview.canUseContent && shares == [second.id],
                      "A previous clip cannot be pinned or shared while switching selections")
            try key(kVK_UpArrow, "\u{f700}")
            try key(kVK_UpArrow, "\u{f700}")
            try await wait("Preview missed the final selection") { preview.loadingEntry?.id == first.id }
        }
        try await wait("The last selection did not win") {
            preview.entryID == first.id && preview.canUseContent && preview.window?.isVisible == true
        }
        try key(kVK_ANSI_K, "k", .option)
        try check(shares == [second.id, first.id], "Option-K did not follow the loaded candidate")
        try key(kVK_Escape, "\u{1b}")
        try check(delegate.panelTestPreview == nil && history.onPreviewKey == nil && board.changeCount == version,
                  "Closing a preview must keep the user's clipboard unchanged")
        try check(panel.isKeyWindow && panel.firstResponder === list && history.selectedEntries() == [first],
                  "Escape must preserve the focused list and original selection")
        try await withLockedStore(store) {
            try key(kVK_Space, " ")
            try await wait("Space did not reopen the preview") { delegate.panelTestPreview?.isLoading == true }
            try key(kVK_Escape, "\u{1b}")
            try check(delegate.panelTestPreview == nil && panel.isKeyWindow && panel.firstResponder === list,
                      "Escape should cancel a pending preview without dismissing the panel")
        }
        print("PASS Space, arrows and Option-K from the list, cancellation and stale preview protection")
    }

    private static func checkSettingsPanes(_ delegate: AppDelegate, settings: NSWindow, tabs: NSTabViewController,
                                           preferences: AppPreferences, board: NSPasteboard) async throws {
        guard board.name != .general else { throw Failure(reason: "A private pasteboard is required") }
        let version = board.changeCount
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        func button(_ view: NSView, _ title: String) throws -> NSButton {
            guard let control = descendants(view).compactMap({ $0 as? NSButton }).first(where: {
                $0.title == settingsText(title)
            }) else { throw Failure(reason: "Missing button \(title)") }
            return control
        }
        let top = settings.frame.maxY
        tabs.tabView.selectTabViewItem(withIdentifier: PreferencesPage.general.rawValue)
        guard let general = tabs.tabView.selectedTabViewItem?.view else { throw Failure(reason: "Missing general pane") }
        let capture = try button(general, "Record clipboard changes")
        let previous = preferences.monitorEnabled
        delegate.setCaptureEnabled(!previous)
        try check(capture.state == (previous ? .off : .on), "Capture change not reflected in the open settings window")
        delegate.setCaptureEnabled(previous)
        tabs.tabView.selectTabViewItem(withIdentifier: PreferencesPage.exclusions.rawValue)
        guard let pane = tabs.tabView.selectedTabViewItem?.view as? ExclusionPreferencesView else {
            throw Failure(reason: "Missing exclusions pane")
        }
        pane.page = .apps
        let old = preferences.blockedBundleIDs
        try button(pane, "Add Identifiers…").performClick(nil)
        try await wait("Manual bundle entry must attach to Settings") { settings.attachedSheet?.isKeyWindow == true }
        guard let form = settings.attachedSheet?.contentView,
              let editor = descendants(form).compactMap({ $0 as? NSTextView }).first(where: { !$0.isFieldEditor }),
              let appList = descendants(pane).compactMap({ $0 as? ExcludedApplicationsView }).first else {
            throw Failure(reason: "Missing bundle ID editor or app list")
        }
        editor.string = "dev.example.excluded\n  dev.example.excluded \ndev.example.second"
        try button(form, "Exclude").performClick(nil)
        try await wait("Missing immediate app exclusions") {
            settings.attachedSheet == nil && preferences.blockedBundleIDs == old.union(["dev.example.excluded", "dev.example.second"])
        }
        try check(appList.table.numberOfSelectedRows == 2, "Select the additions")
        settings.makeFirstResponder(appList.table)
        try key(kVK_Delete, "\u{7f}", in: settings)
        try await wait("Delete must remove selected apps") { preferences.blockedBundleIDs == old }
        try button(pane, "Undo").performClick(nil)
        try check(preferences.blockedBundleIDs.count == old.count + 2, "Undo app removal with the native button")
        appList.removeSelected()
        try check(preferences.blockedBundleIDs == old, "Restore the test exclusions")
        pane.page = .content
        let before = preferences.contentExclusionRules
        try button(pane, "Add Rule…").performClick(nil)
        try await wait("Embedded content rule editor not attached to Settings") { settings.attachedSheet != nil }
        guard let sheet = settings.attachedSheet else { throw Failure(reason: "Missing rule sheet") }
        settings.endSheet(sheet, returnCode: .cancel)
        try await wait("Embedded rule sheet did not close") { settings.attachedSheet == nil }
        try check(before == preferences.contentExclusionRules, "Cancel must leave content rules unchanged")
        print("PASS monitor synchronization, app exclusion sheet, Delete, Undo and embedded rule editor cancellation")
        tabs.tabView.selectTabViewItem(withIdentifier: PreferencesPage.about.rawValue)
        try await wait("Embedded About must load statistics only while visible") {
            guard let about = tabs.tabView.selectedTabViewItem?.view else { return false }
            return descendants(about).compactMap { $0 as? NSTextField }.contains { $0.stringValue == uiText("Clipboard Usage") }
        }
        try check(settings.contentLayoutRect.width == 770 && abs(settings.frame.maxY - top) < 1
                  && board.changeCount == version, "Page switches preserve the toolbar position and clipboard")
        print("PASS Settings statistics, native toolbar top edge and pasteboard isolation")
    }

    private static func checkDatabaseReset(_ delegate: AppDelegate, store: HistoryStore, writer: MacClipboard,
                                           preferences: AppPreferences, keys: PanelKeys, button: NSStatusBarButton, listID: Int64) async throws {
        let board = writer.inspectionPasteboard
        let directory = URL(fileURLWithPath: CommandLine.arguments.last!, isDirectory: true)
        guard board.name != .general, directory.lastPathComponent == "history",
              directory.deletingLastPathComponent().lastPathComponent.hasPrefix("open-clipboard-navigation."),
              store.url.deletingLastPathComponent().standardizedFileURL.path == directory.standardizedFileURL.path else {
            throw Failure(reason: "Expected the disposable panel test database")
        }
        let rule = ClipboardExclusionRule(field: .text, operation: .isExactly, pattern: "blocked")
        try preferences.setContentExclusionRules([rule])
        let oldID = HistoryFilter.list(listID).preferenceKey
        preferences.lastHistoryFilterKey = oldID
        preferences.sidebarOrder = [oldID, "all"]
        preferences.setStyle(.grid, for: .list(listID))
        let menu = delegate.makeActionsMenu()
        let index = menu.indexOfItem(withTitle: uiText("Settings…"))
        try check(index >= 0, "Settings missing from status menu")
        menu.performActionForItem(at: index)
        try await wait("Settings did not open") { NSApp.keyWindow?.windowController is PreferencesWindowController }
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        guard let settings = NSApp.keyWindow, let tabs = settings.contentViewController as? NSTabViewController,
              let history = tabs.tabViewItems.first(where: { $0.label == settingsText("Advanced") }),
              let pane = history.viewController?.view,
              let reset = descendants(pane).compactMap({ $0 as? NSButton }).first(where: {
                  $0.title == settingsText("Reset Database…")
              }) else { throw Failure(reason: "Missing database reset control") }
        tabs.transitionOptions = []
        try await checkSettingsPanes(delegate, settings: settings, tabs: tabs, preferences: preferences, board: board)
        guard let shortcuts = tabs.tabViewItems.first(where: { $0.label == settingsText("Shortcuts") }),
              let shortcutPane = shortcuts.viewController?.view, let digit = preferences.clearClipboardShortcut else {
            throw Failure(reason: "Missing Shortcuts preferences")
        }
        tabs.tabView.selectTabViewItem(shortcuts)
        let views = descendants(shortcutPane)
        let paused = settingsText("%@ (paused)", digit.displayLabel)
        guard let shortcut = views.compactMap({ $0 as? NSButton }).first(where: { $0.title == paused }),
              let warning = views.compactMap({ $0 as? NSTextField }).first(where: {
                  !$0.isHidden && $0.stringValue.contains(digit.displayLabel)
              }) else { throw Failure(reason: "Global shortcut suspension not visible in Settings") }
        preferences.candidatePasteModifier = .control
        try check(warning.isHidden && shortcut.title == digit.displayLabel && keys.handlers[digit] != nil,
                  "Clearing a conflict must update the shortcut row and resume the action")
        preferences.candidatePasteModifier = .command
        try check(!warning.isHidden && shortcut.title == paused && keys.handlers[digit] == nil,
                  "Restoring a conflict must update the settings row and stop the action")
        print("PASS paused shortcut row and warning in Settings update as bindings change")

        let version = board.changeCount
        shortcut.performClick(nil)
        try check(keys.handlers.isEmpty, "Capture must temporarily suspend registered shortcuts")
        tabs.tabView.selectTabViewItem(history)
        try await wait("Changing Settings panes must release the recorder") {
            shortcut.title == paused && keys.handlers[.panelDefault] != nil
        }
        tabs.tabView.selectTabViewItem(shortcuts)
        try check(!warning.isHidden && preferences.clearClipboardShortcut == digit
                  && keys.handlers[digit] == nil && board.changeCount == version,
                  "Switching panes leaves conflicts intact, without triggering a clipboard action")
        print("PASS changing panes stops recording and restores non-conflicting global shortcuts")
        let duplicate = settingsText("Already assigned to “%@”.", settingsText("Show clipboard history"))
        shortcut.performClick(nil)
        try check(shortcut.title == settingsText("Press keys…") && keys.handlers.isEmpty,
                  "The recorder must release active shortcuts before reading input")
        try key(kVK_ANSI_V, "V", [.command, .shift], in: settings)
        func recordingError() -> NSTextField? {
            descendants(shortcutPane).compactMap { $0 as? NSTextField }.first { $0.stringValue == duplicate }
        }
        try await wait("The recorder did not report a duplicate history shortcut") { recordingError() != nil }
        guard let error = recordingError(), let footer = error.superview, !footer.isHidden else {
            throw Failure(reason: "The recording error is not visible")
        }
        try key(kVK_Escape, "\u{1b}", in: settings)
        try await wait("Escape did not resume the original shortcuts") {
            shortcut.title == paused && keys.handlers[.panelDefault] != nil
        }
        try check(error.stringValue.isEmpty && footer.isHidden && !warning.isHidden
                  && preferences.clearClipboardShortcut == digit && keys.handlers[digit] == nil,
                  "Escape must clear the recording error and keep the saved conflict")

        let replacement = ClipboardShortcut(keyCode: UInt16(kVK_ANSI_1), modifiers: NSEvent.ModifierFlags.control.rawValue)
        shortcut.performClick(nil)
        try check(keys.handlers.isEmpty, "Recording a replacement must suspend the test bindings")
        try key(kVK_ANSI_1, "1", .control, in: settings)
        try await wait("A new recording did not restore the paused action") {
            preferences.clearClipboardShortcut == replacement && keys.handlers[replacement] != nil
        }
        try check(shortcut.title == replacement.displayLabel && warning.isHidden && footer.isHidden
                  && keys.handlers[digit] == nil && keys.handlers[.panelDefault] != nil && board.changeCount == version,
                  "Reassignment must remove the conflict without invoking the clipboard action")
        print("PASS shortcut recorder duplicate error, Escape, retained suspension and valid reassignment")

        let oldDigit = ClipboardShortcut(keyCode: digit.keyCode, modifiers: digit.modifiers | NSEvent.ModifierFlags.capsLock.rawValue)
        preferences.pauseShortcut = oldDigit
        let duplicatePause = settingsText("Already assigned to “%@”.", settingsText("Pause or resume recording"))
        shortcut.performClick(nil)
        try key(kVK_ANSI_1, "1", .command, in: settings)
        try await wait("The recorder did not recognize the suspended legacy shortcut") {
            error.stringValue == duplicatePause && !footer.isHidden
        }
        try key(kVK_Escape, "\u{1b}", in: settings)
        try await wait("Cancelling duplicate recording did not restore the active binding") {
            keys.handlers[replacement] != nil && footer.isHidden
        }
        preferences.candidatePasteModifier = .control
        try check(keys.handlers[digit] != nil && keys.handlers[replacement] == nil
                  && preferences.pauseShortcut?.modifiers == oldDigit.modifiers && board.changeCount == version,
                  "Only the newly released binding should resume, without rewriting the legacy preference")
        preferences.candidatePasteModifier = .command
        preferences.pauseShortcut = nil
        print("PASS suspended legacy digit rejection and independent recovery after switching candidate modifiers")

        // Send keys only to the test recorder, with no registered system hotkeys.
        guard let pasteKey = KeyboardLayout.current?.commandVKeyCode else {
            throw Failure(reason: "Missing Paste key for shortcut recording")
        }
        let paste = ClipboardShortcut(keyCode: pasteKey, modifiers: NSEvent.ModifierFlags.command.rawValue)
        let reserved = settingsText("“%@” is a standard macOS shortcut. Choose another shortcut.", paste.displayLabel)
        let suspended = uiText("Paused %@ to keep standard macOS shortcuts available. Choose different shortcuts to resume.",
                               paste.displayLabel)
        let matchStyle = ClipboardShortcut(keyCode: pasteKey,
                                          modifiers: NSEvent.ModifierFlags([.command, .option, .shift]).rawValue)
        let matchReserved = settingsText("“%@” is a standard macOS shortcut. Choose another shortcut.", matchStyle.displayLabel)
        let matchSuspended = uiText("Paused %@ to keep standard macOS shortcuts available. Choose different shortcuts to resume.",
                                    matchStyle.displayLabel)
        shortcut.performClick(nil)
        try check(keys.handlers.isEmpty && shortcut.title == settingsText("Press keys…"),
                  "Only the isolated recorder should receive Command-V")
        try key(Int(pasteKey), "v", .command, in: settings)
        try await wait("The recorder did not reject the current layout's Paste key") {
            error.stringValue == reserved && !footer.isHidden
        }
        try key(Int(pasteKey), "V", matchStyle.bindingFlags, in: settings)
        try await wait("The recorder did not reject Paste and Match Style") {
            error.stringValue == matchReserved && !footer.isHidden
        }
        try check(preferences.clearClipboardShortcut == replacement && keys.handlers.isEmpty,
                  "A protected key cannot overwrite the saved assignment or register during recording")
        try key(kVK_Escape, "\u{1b}", in: settings)
        try await wait("Cancelled menu conflict did not restore the previous binding") {
            footer.isHidden && keys.handlers[replacement] != nil
        }
        preferences.clearClipboardShortcut = paste
        try check(!warning.isHidden && warning.stringValue == suspended && keys.handlers[paste] == nil
                  && shortcut.title == settingsText("%@ (paused)", paste.displayLabel),
                  "A previously saved menu command stays visible but cannot clear the clipboard")
        let legacy = ClipboardShortcut(keyCode: pasteKey, modifiers: paste.modifiers | NSEvent.ModifierFlags.capsLock.rawValue)
        preferences.clearClipboardShortcut = nil
        preferences.clearClipboardShortcut = legacy
        try check(preferences.clearClipboardShortcut?.modifiers == legacy.modifiers && !warning.isHidden && warning.stringValue == suspended
                  && keys.handlers[legacy] == nil && shortcut.title == settingsText("%@ (paused)", paste.displayLabel),
                  "An incidental Caps Lock flag in stored settings must never register Command-V")
        preferences.clearClipboardShortcut = matchStyle
        try check(preferences.clearClipboardShortcut == matchStyle && !warning.isHidden && warning.stringValue == matchSuspended
                  && keys.handlers[matchStyle] == nil && shortcut.title == settingsText("%@ (paused)", matchStyle.displayLabel),
                  "Keep a saved Paste and Match Style binding visible and suspended")
        shortcut.performClick(nil)
        try key(kVK_ANSI_1, "1", .control, in: settings)
        try await wait("Changing the protected assignment did not resume its action") {
            warning.isHidden && keys.handlers[replacement] != nil && keys.handlers[paste] == nil && keys.handlers[matchStyle] == nil
        }
        preferences.clearClipboardShortcut = nil
        preferences.panelShortcut = paste
        try check(preferences.panelShortcut == paste && delegate.effectivePanelShortcut == .panelDefault
                  && keys.handlers[paste] == nil && keys.handlers[.panelDefault] != nil && warning.stringValue == suspended,
                  "An old protected history key keeps its saved value and uses the default fallback")
        preferences.panelShortcut = .panelDefault
        let previousJump = preferences.panelShortcut(for: .jumpToCollection)
        preferences.setPanelShortcut(paste, for: .jumpToCollection)
        guard let local = descendants(shortcutPane).compactMap({ $0 as? NSButton }).first(where: {
            $0.title == settingsText("%@ (paused)", paste.displayLabel)
        }) else { throw Failure(reason: "The old local Paste assignment was not marked as paused") }
        try check(!warning.isHidden && warning.stringValue == suspended, "Explain a panel-only conflict")
        local.performClick(nil)
        try check(keys.handlers.isEmpty && local.title == settingsText("Press keys…"), "Start panel shortcut recording")
        try key(Int(pasteKey), "v", .command, in: settings)
        try await wait("The local recorder did not reject Command-V") { error.stringValue == reserved && !footer.isHidden }
        try key(Int(pasteKey), "V", matchStyle.bindingFlags, in: settings)
        try await wait("The local recorder did not reject Paste and Match Style") {
            error.stringValue == matchReserved && !footer.isHidden && preferences.panelShortcut(for: .jumpToCollection) == paste
        }
        try key(kVK_ANSI_1, "1", [.control, .option, .shift], in: settings)
        try await wait("A new panel shortcut did not clear the warning") {
            warning.isHidden && footer.isHidden && preferences.panelShortcut(for: .jumpToCollection) != paste
        }
        preferences.setPanelShortcut(previousJump, for: .jumpToCollection)
        try check(keys.handlers[paste] == nil && keys.handlers[.panelDefault] != nil && board.changeCount == version,
                  "Changing protected commands must leave the private clipboard untouched")
        print("PASS standard menu conflict rejection, retained global and local shortcuts, fallback and reassignment")
        guard let general = tabs.tabViewItems.first(where: { $0.label == settingsText("General") }),
              let controls = general.viewController?.view,
              let sound = descendants(controls).compactMap({ $0 as? NSButton }).first(where: {
                  $0.title == settingsText("Play a sound after saving a clip")
              }) else { throw Failure(reason: "Missing manual capture sound control") }
        tabs.tabView.selectTabViewItem(general)
        try check(!preferences.playCaptureSound && sound.state == .off, "Save sounds should start disabled")
        sound.performClick(nil)
        try check(preferences.playCaptureSound && sound.state == .on, "The sound control did not enable feedback")
        sound.performClick(nil)
        try check(!preferences.playCaptureSound && sound.state == .off, "The sound control did not silence feedback")
        print("PASS save sound defaults to off and follows the manual switch")
        tabs.tabView.selectTabViewItem(history)
        func choose(_ confirmed: Bool) async throws {
            reset.performClick(nil)
            try await wait("No reset warning") { settings.attachedSheet != nil }
            guard let sheet = settings.attachedSheet, let root = sheet.contentView else {
                throw Failure(reason: "Reset warning was not attached to Settings")
            }
            let choices = descendants(root).compactMap { $0 as? NSButton }
            guard let cancel = choices.first(where: { $0.title == uiText("Cancel") }),
                  let erase = choices.first(where: { $0.title == uiText("Reset Database") }) else {
                throw Failure(reason: "Missing database reset choices")
            }
            try check(sheet.defaultButtonCell === cancel.cell && erase.keyEquivalent.isEmpty && erase.hasDestructiveAction,
                      "Return must default to Cancel")
            (confirmed ? erase : cancel).performClick(nil)
            try await wait("Reset warning did not close") { settings.attachedSheet == nil }
        }
        let before = try store.countEntries()
        try await choose(false)
        let afterCancel = try store.countEntries()
        try check(before > 0 && afterCancel == before && preferences.lastHistoryFilterKey == oldID,
                  "Cancelling reset changed clips or list preferences")
        let pending = board.declareTypes([.string], owner: nil)
        writer.refreshIfChanged()
        try await choose(true)
        try await wait("Database reset did not finish") { reset.isEnabled && preferences.lastHistoryFilterKey == nil }
        let lists = try store.lists()
        let stats = try store.usageStatistics()
        let saved = try store.countEntries()
        try check(saved == 0 && stats == HistoryUsageStatistics() && lists.count == DefaultSmartList.allCases.count
                  && !lists.contains(where: { $0.id == listID }) && preferences.defaultListIDs.count == lists.count
                  && preferences.sidebarOrder.isEmpty && preferences.contentExclusionRules == [rule]
                  && !preferences.splitCopiedFiles && !preferences.pasteImmediately && board.changeCount == pending
                  && !writer.needsCapture(pending), "Reset did not preserve the clipboard or user preferences")
        let wasReleased = { [weak controller = settings.windowController] in controller == nil }
        settings.close()
        try await wait("Closing Settings retained the controller", until: wasReleased)
        let newMenu = delegate.makeActionsMenu()
        let openSettings = newMenu.indexOfItem(withTitle: uiText("Settings…"))
        try check(openSettings >= 0, "Missing Settings on reopen")
        newMenu.performActionForItem(at: openSettings)
        try await wait("Settings did not return to the previous pane") {
            (NSApp.keyWindow?.windowController as? PreferencesWindowController)?.selectedPage == .advanced
        }
        NSApp.keyWindow?.close()
        print("PASS closed settings controller released, returning to the previous pane")
        board.clearContents()
        board.setString("after reset", forType: .string)
        writer.refreshIfChanged()
        try await wait("New copies were not recorded") { (try? store.entries().map(\.title)) == ["after reset"] }
        button.performClick(nil)
        try await wait("Picker retained a stale search or list after reset") {
            guard let history = NSApp.keyWindow?.windowController as? HistoryWindow else { return false }
            return history.filter == .all && history.visibleEntries.map(\.title) == ["after reset"]
        }
        print("PASS isolated reset warning, cancel, records, defaults, exclusions, clipboard boundary and new copy")
    }
}
