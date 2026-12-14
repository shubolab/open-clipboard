import AppKit
import Carbon
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkOpeningCapture() throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let batchIDs = try store.recordBatch((0..<81).map { index in
            let text = "Example \(index)"
            let value = ClipboardRepresentation(type: "public.utf8-plain-text", data: Data(text.utf8))
            return ClipDraft(kind: .text, title: text, text: text,
                             payload: .init(items: [.init(representations: [value])]))
        })
        let batch = try batchIDs.compactMap { try store.entry(for: $0) }
        let ids = Array(batchIDs.prefix(12))
        let rows = Array(batch.prefix(12))
        let history = HistoryWindow()
        let window = history.window!
        window.alphaValue = 0
        window.ignoresMouseEvents = true
        defer { history.dismiss() }
        history.resolveStyle = { $0 == .pinned ? .grid : .rich }
        history.onFilter = { _, _, _, _ in rows }
        var committed = [[Int64]]()
        var lastFormat: TextPasteFormat?
        var previews = [[Int64]]()
        var copies = [(format: TextPasteFormat, ids: [Int64])]()
        var edits = [(action: String, ids: [Int64])]()
        history.onAction = { action, entries in
            switch action {
            case .pasteUsingTextFormat(let format):
                lastFormat = format
                committed.append(entries.map(\.id))
            case .preview: previews.append(entries.map(\.id))
            case .copyUsingTextFormat(let format): copies.append((format, entries.map(\.id)))
            case .saveFile: edits.append(("save", entries.map(\.id)))
            case .rename: edits.append(("rename", entries.map(\.id)))
            case .edit: edits.append(("edit", entries.map(\.id)))
            default: break
            }
        }
        func start(_ filter: HistoryFilter, waiting: Bool = true) throws {
            history.present(anchor: .centered, lists: [], startIn: filter, waitsForOpeningCapture: waiting)
            window.contentView?.layoutSubtreeIfNeeded()
            try expect(window.isKeyWindow && history.isWaitingForOpeningCapture == waiting,
                       "Run the picker in a transparent panel without using a system clipboard")
        }
        func key(_ code: Int, _ text: String, _ flags: NSEvent.ModifierFlags = [], repeating: Bool = false) throws {
            let event = NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: flags, timestamp: 0,
                windowNumber: window.windowNumber, context: nil, characters: text,
                charactersIgnoringModifiers: text, isARepeat: repeating, keyCode: UInt16(code))!
            try expect(history.handleKey(event) == nil, "Expected key \(code) to be handled")
        }
        func down() throws { try key(kVK_DownArrow, "\u{f701}") }
        func confirm() throws { try key(kVK_Return, "\r") }
        func finish(expected: Int64? = nil, canPaste: Bool = true, reset: Bool = false) -> [Int64]? {
            let before = committed.count
            history.finishOpeningCapture(newCaptures: 1, resetsHistory: reset, canPaste: canPaste,
                                         requiresLatestSelection: expected)
            guard committed.count > before else { return nil }
            defer { committed.removeSubrange(before...) }
            return committed[before...].flatMap { $0 }
        }
        func reverseSelection() throws {
            try down()
            try key(kVK_UpArrow, "\u{f700}", .shift)
            try confirm()
        }

        try start(.all, waiting: false)
        try reverseSelection()
        try expect(committed == [Array(ids.prefix(2))], "A reverse selection is confirmed in list order")
        try start(.all)
        try reverseSelection()
        try expect(committed.count == 1 && finish() == committed.first && finish() == nil,
                   "A deferred selection follows the same order and can be confirmed only once")

        let paste = NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: .command, timestamp: 0,
            windowNumber: window.windowNumber, context: nil, characters: "v", charactersIgnoringModifiers: "v",
            isARepeat: false, keyCode: UInt16(kVK_ANSI_V))!
        let pasteMenu = NSMenuItem(title: "Paste", action: #selector(NSText.paste(_:)), keyEquivalent: "v")
        for filter in [HistoryFilter.all, .pinned] {
            try start(filter)
            try expect(history.handleKey(paste) === paste, "Search keeps system paste while waiting")
            try down()
            try down()
            try expect(!history.validateMenuItem(pasteMenu), "The Edit menu waits for a confirmed single selection")
            try key(kVK_ANSI_V, "v", .command)
            try key(kVK_ANSI_V, "v", .command, repeating: true)
            try expect(committed.count == 1 && finish() == [ids[filter == .all ? 2 : 3]] && finish() == nil,
                       "Command-V confirms once after pending navigation in the list or grid")
            try start(filter)
            try down()
            try key(kVK_DownArrow, "\u{f701}", .shift)
            try key(kVK_ANSI_V, "v", .command)
            try expect(finish() == nil && history.selectedEntries().count > 1,
                       "Queued Command-V cannot submit a multi-selection")
        }
        try start(.all)
        try down()
        try key(kVK_ANSI_V, "v", .command, repeating: true)
        try expect(finish() == nil, "A repeat alone cannot queue a confirmation")
        try start(.all)
        try down()
        try key(kVK_ANSI_V, "v", .command)
        try key(kVK_ANSI_F, "f", .command)
        try expect(finish() == nil && history.handleKey(paste) === paste,
                   "Returning to search cancels queued Command-V and preserves the field editor")
        try start(.all)
        try down()
        try key(kVK_ANSI_V, "v", .command)
        try expect(finish(canPaste: false) == nil, "Queued Command-V must respect a rejected capture")
        try start(.all)
        try down()
        try key(kVK_ANSI_V, "v", .command)
        history.discardQueuedOpeningInput()
        try expect(finish() == nil, "A destination change cancels queued Command-V")
        print("PASS queued Command-V, single selection, repeats, field editor and destination changes")
        for filter in [HistoryFilter.all, .pinned] {
            try start(filter)
            try down()
            try key(kVK_ANSI_V, "v", [.command, .option, .shift])
            try expect(finish() == [ids[1]] && lastFormat == .plainText,
                       "A queued Paste and Match Style must not use the default rich format")
            let plainMenu = NSMenuItem(title: "Paste and Match Style", action: #selector(HistoryWindow.pasteSelectedClipAsPlainText(_:)),
                                       keyEquivalent: "v")
            try expect(history.validateMenuItem(plainMenu), "Enable the plain paste menu when the result is ready")
            history.pasteSelectedClipAsPlainText(plainMenu)
            try expect(committed.last == [ids[1]] && lastFormat == .plainText, "Route the plain menu to the same selection")
            committed.removeLast()
        }
        print("PASS queued plain paste and menu command in rich list and grid")

        let copy = NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: .command, timestamp: 0,
            windowNumber: window.windowNumber, context: nil, characters: "c", charactersIgnoringModifiers: "c",
            isARepeat: false, keyCode: UInt16(kVK_ANSI_C))!
        for filter in [HistoryFilter.all, .pinned] {
            try start(filter)
            try expect(history.handleKey(copy) === copy, "Search keeps its own Copy command while opening")
            try down()
            if filter == .all { try confirm() } else { try key(kVK_ANSI_3, "3", .command) }
            history.defaultTextPasteFormat = .plainText
            try key(kVK_ANSI_C, "c", .command)
            try key(kVK_ANSI_C, "c", .command, repeating: true)
            history.defaultTextPasteFormat = .original
            try expect(copies.isEmpty && finish() == nil && finish() == nil && copies.count == 1 &&
                       copies.first?.format == .plainText && copies.first?.ids == [ids[1]],
                       "Copy replaces queued Return or a digit and uses the navigated row and requested format once")
            copies.removeAll()
        }
        try start(.all)
        try down()
        try key(kVK_ANSI_C, "c", .command)
        try key(kVK_ANSI_3, "3", .command)
        try expect(finish() == [ids[2]] && copies.isEmpty, "A later digit replaces a queued copy")
        try start(.all)
        try down()
        try key(kVK_ANSI_C, "c", .command)
        try expect(finish(canPaste: false) == nil && copies.isEmpty, "A rejected capture cannot overwrite the clipboard")
        for (code, keyName, expected) in [(kVK_ANSI_S, "s", "save"), (kVK_ANSI_T, "t", "rename"), (kVK_ANSI_E, "e", "edit")] {
            try start(.all)
            try down()
            try confirm()
            try key(code, keyName, .command)
            try expect(edits.isEmpty && finish() == nil && edits.count == 1 &&
                       edits.first?.action == expected && edits.first?.ids == [ids[1]],
                       "A later \(expected) command acts on the resolved selection instead of pasting")
            edits.removeAll()
        }
        try start(.all)
        try down()
        try confirm()
        try key(kVK_ANSI_O, "o", .command)
        try expect(finish() == nil, "An unavailable Open command still cancels a pending paste")
        print("PASS opening capture keeps the last copy, paste, save or item command")

        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        guard let root = window.contentView,
              let search = descendants(root).compactMap({ $0 as? NSSearchField }).first else {
            throw Failure(message: "Missing picker search field")
        }
        func clickSearch() throws {
            let center = search.convert(NSPoint(x: search.bounds.midX, y: search.bounds.midY), to: nil)
            let click = NSEvent.mouseEvent(with: .leftMouseDown, location: center, modifierFlags: [], timestamp: 0,
                windowNumber: window.windowNumber, context: nil, eventNumber: 1, clickCount: 1, pressure: 1)!
            try expect(history.handlePanelEvent(click) === click && window.makeFirstResponder(search),
                       "Search clicks continue to the field editor")
        }
        try start(.all)
        try down()
        try confirm()
        try key(kVK_ANSI_F, "f", .command)
        try expect(finish() == nil && search.currentEditor() != nil && history.selectedEntries().first?.id == ids[0],
                   "Command-F cancels the pending Return and navigation before results arrive")
        try start(.pinned)
        try down()
        try key(kVK_ANSI_2, "2", .command)
        try clickSearch()
        try expect(finish() == nil && search.currentEditor() != nil,
                   "Clicking search cancels a queued grid candidate")
        try start(.all)
        try confirm()
        try clickSearch()
        try expect(finish() == nil, "An explicit click also cancels Return when search already has focus")
        history.vimNavigation = true
        for filter in [HistoryFilter.all, .pinned] {
            try start(filter)
            try key(kVK_ANSI_J, "j")
            try confirm()
            try expect(finish() == [ids[1]] && history.panelSnapshot()?.query == "",
                       "Vim J then Return waits for the first page without entering search")
        }
        try start(.all)
        try expect(finish(reset: true) == nil && history.panelSnapshot()?.focusesResults == true,
                   "An opening copy must not change Vim navigation to search")
        try key(kVK_ANSI_L, "l")
        try expect(history.filter == .pinned, "Vim L switches collections immediately after an opening copy")
        try start(.all)
        try key(kVK_ANSI_Slash, "/")
        try expect(finish(reset: true) == nil && search.currentEditor() != nil,
                   "A pending opening copy must respect explicit Vim search focus")
        try start(.all)
        try down()
        try key(kVK_Space, " ")
        try key(kVK_ANSI_Slash, "/")
        try expect(finish() == nil && previews.isEmpty && search.currentEditor() != nil,
                   "Vim slash cancels queued preview and keeps search focus")
        history.vimNavigation = false
        try start(.all)
        try down()
        try confirm()
        let find = NSMenuItem(title: "Find", action: #selector(NSTextView.performFindPanelAction(_:)), keyEquivalent: "f")
        find.tag = Int(NSTextFinder.Action.showFindInterface.rawValue)
        try expect(history.validateMenuItem(find) && NSApp.sendAction(find.action!, to: history, from: find)
                   && finish() == nil && search.currentEditor() != nil,
                   "Edit > Find can return to search while history is still loading")
        try start(.all)
        try confirm()
        try expect(finish() == [ids[0]], "Return directly from search still confirms the first result")
        try start(.all)
        try key(kVK_ANSI_2, "2", .command)
        try expect(finish() == [ids[1]], "A digit directly from search still confirms a visible candidate")
        print("PASS search click, Command-F, Vim slash and Find cancel only previously queued picker actions")

        try start(.pinned)
        try down()
        try down()
        try key(kVK_LeftArrow, "\u{f702}")
        try confirm()
        try expect(finish() == [ids[2]], "The first Down leaves search, the next moves a grid row, then Left moves one")
        try start(.all)
        history.navigate(.pinned)
        try down()
        try down()
        try confirm()
        try expect(finish() == [ids[3]], "The waiting panel honors a newly selected grid layout")
        try start(.pinned)
        try down()
        try down()
        try confirm()
        try expect(finish(reset: true) == [ids[2]], "Apply queued row movement in the final layout after a reset")

        try start(.all)
        try key(kVK_PageDown, "\u{f72d}")
        try confirm()
        try expect(finish(expected: ids[1]) == nil, "Scrolling must not confirm a stale restored clip")
        try start(.all)
        try key(kVK_UpArrow, "\u{f700}")
        try confirm()
        try expect(finish(expected: ids[1]) == nil, "Hitting an edge does not explicitly select a different clip")
        try start(.all)
        try down()
        try confirm()
        try expect(finish(expected: ids[0]) == [ids[1]], "Deliberate navigation overrides the restored selection")

        func reopen(_ selection: [Int64], offPage: Bool = false) {
            history.dismiss()
            let previous = HistoryPanelSnapshot(
                filter: .all, query: "", selection: selection, firstVisibleID: ids[0],
                visibleOffset: 0, scrollY: 0, requiredRows: 80, loadedFromEnd: false,
                keepsUnloadedSelection: offPage, offPageOrder: offPage ? selection : [],
                style: .rich, focusesResults: true
            )
            history.present(anchor: .centered, lists: [], resume: previous, waitsForOpeningCapture: true)
            window.contentView?.layoutSubtreeIfNeeded()
        }
        let missing = batchIDs[rows.count]
        for (selection, offPage) in [([missing], false), ([ids[2], missing], false), ([ids[2], missing], true)] {
            reopen(selection, offPage: offPage)
            try confirm()
            var suppressed = false
            let before = committed.count
            history.finishOpeningCapture(newCaptures: 1, resetsHistory: false, canPaste: true,
                                         onSuppressedPaste: { suppressed = true })
            try expect(committed.count == before && suppressed && history.pasteContext?.ids == [],
                       "An expired saved selection cannot confirm the first row or a partial batch")
        }
        reopen([ids[2], missing])
        try key(kVK_ANSI_C, "c", .command)
        try expect(finish() == nil && copies.isEmpty && history.selectedEntries().isEmpty,
                   "An incomplete restored batch cannot overwrite the clipboard with a partial copy")
        reopen([missing])
        try key(kVK_ANSI_2, "2", .command)
        try expect(finish() == [ids[1]], "An explicit digit still targets the new viewport after expiry")
        reopen([ids[4], ids[2]])
        try confirm()
        try expect(finish() == [ids[2], ids[4]], "A complete restored batch still confirms in display order")
        history.onResolveEntry = { id in batch.first { $0.id == id } }
        reopen([batchIDs[13]], offPage: true)
        try confirm()
        try expect(finish() == [batchIDs[13]], "A clip outside the visible page is valid if it still resolves")
        history.onResolveEntry = nil
        reopen([missing])
        try confirm()
        try expect(finish(reset: true) == [ids[0]], "Reset after a copy intentionally selects the new first row")
        reopen([missing])
        history.navigate(.pinned)
        try confirm()
        try expect(finish() == [ids[0]], "Changing collection abandons the old selection before confirmation")
        print("PASS capture restoration, expired selections, explicit digits and fresh views")

        try start(.all)
        try confirm()
        history.discardQueuedOpeningInput()
        try expect(finish() == nil, "Changing the paste destination cancels the pending confirmation")
        try start(.all)
        try down()
        try confirm()
        try expect(finish(canPaste: false) == nil, "A rejected capture cannot submit a previous entry")
        try start(.all)
        try down()
        try key(kVK_Space, " ")
        try expect(finish() == nil && previews == [[ids[1]]], "Space previews the queued selection without submitting")

        committed.removeAll()
        try key(kVK_Return, "\r", repeating: true)
        try confirm()
        try key(kVK_Return, "\r", repeating: true)
        try key(kVK_ANSI_KeypadEnter, "\u{3}")
        try key(kVK_ANSI_KeypadEnter, "\u{3}", repeating: true)
        try key(kVK_ANSI_3, "3", .command)
        try key(kVK_ANSI_3, "3", .command, repeating: true)
        try key(kVK_ANSI_3, "3", .command)
        try expect(committed == [[ids[1]], [ids[1]], [ids[2]], [ids[2]]],
                   "A held confirmation key submits only once, a second deliberate press still works")
        print("PASS delayed capture, grid navigation, selection order, stale confirmation and key repeats")

        previews.removeAll()
        for filter in [HistoryFilter.all, .pinned] {
            try start(filter)
            try key(kVK_Space, " ")
            try key(kVK_Escape, "\u{1b}")
            try key(kVK_Escape, "\u{1b}", repeating: true)
            try expect(window.isKeyWindow && history.isWaitingForOpeningCapture && finish() == nil && previews.isEmpty,
                       "Escape cancels the queued preview, keeping the picker open for the incoming copy")
            try start(filter)
            try key(kVK_Space, " ")
            try expect(finish() == nil && previews == [[ids[0]]] && history.panelSnapshot()?.focusesResults == true,
                       "Space in empty search previews the first incoming item and moves focus to results")
            previews.removeAll()
        }
        print("PASS preview of the first record from empty search and cancellation during capture in list and grid")

        typealias Page = (offset: Int, limit: Int, fromEnd: Bool, token: HistorySearchCancellation,
                          reply: ([ClipSummary]?) -> Void)
        var requests = [Page]()
        var version = 1
        var synchronousReads = 0
        committed.removeAll()
        history.clipboardVersion = { version }
        history.onFilter = { _, _, _, _ in synchronousReads += 1; return [] }
        history.onEndingPage = { _, _, _, _ in synchronousReads += 1; return [] }
        history.onSearch = { _, offset, limit, fromEnd, token, reply in
            requests.append((offset, limit, fromEnd, token, reply))
        }
        func page(_ limit: Int, fromEnd: Bool = false) throws -> Page {
            guard requests.count == 1, let request = requests.popLast(), request.offset == 0,
                  request.limit == limit, request.fromEnd == fromEnd, !request.token.isCancelled else {
                throw Failure(message: "Expected one deferred capture page, limit \(limit), fromEnd \(fromEnd)")
            }
            try expect(synchronousReads == 0 && committed.isEmpty && copies.isEmpty,
                       "No inline database read or clipboard submission while an opening page is pending")
            return request
        }
        func firstPage(expected: Int64? = nil, canPaste: Bool = true, limit: Int = 81) throws -> Page {
            // AppKit may prefetch the preceding page as it lays out the tail.
            // Reopening must revoke that read before waiting on the new copy.
            if requests.count == 1, let prefetch = requests.first,
               prefetch.fromEnd, prefetch.offset == 79, prefetch.limit == 82, prefetch.token.isCancelled {
                requests.removeAll()
                prefetch.reply(Array(batch.prefix(2).reversed()))
                try expect(history.visibleEntries.isEmpty, "A cancelled tail prefetch cannot populate a new picker")
            }
            try expect(requests.isEmpty && history.isWaitingForOpeningCapture,
                       "Do not start the first page before capture completes")
            history.finishOpeningCapture(newCaptures: 1, resetsHistory: false, canPaste: canPaste,
                                         requiresLatestSelection: expected)
            return try page(limit)
        }
        history.invocationTarget = .current
        try start(.all)
        try confirm()
        let priorVersion = try firstPage()
        version += 1
        priorVersion.reply(rows)
        try expect(committed.isEmpty && history.visibleEntries == rows,
                   "A newer clipboard owner revokes Return while the first page is loading")
        try start(.all)
        try key(kVK_ANSI_2, "2", .command)
        let priorTarget = try firstPage()
        history.invocationTarget = nil
        priorTarget.reply(rows)
        try expect(committed.isEmpty, "A digit cannot follow a lost paste destination during the first read")
        history.invocationTarget = .current
        reopen([missing])
        try confirm()
        try firstPage(limit: 82).reply(rows)
        try expect(committed.isEmpty && history.pasteContext?.ids == [],
                   "A missing restored selection cannot become the first result")
        reopen([missing])
        try key(kVK_ANSI_2, "2", .command)
        try firstPage(limit: 82).reply(rows)
        try expect(committed == [[ids[1]]], "An explicit digit selects a fresh visible result after expiry")
        committed.removeAll()
        reopen([ids[2]])
        try confirm()
        try firstPage(expected: ids[0], limit: 82).reply(rows)
        try expect(committed.isEmpty && history.selectedEntries() == [rows[2]],
                   "An unchanged restored selection must match the newly captured ID")
        reopen([ids[2]])
        try down()
        let navigated = try firstPage(expected: ids[0], limit: 82)
        try confirm()
        navigated.reply(rows)
        try expect(committed == [[ids[3]]], "Navigate from the restored row and confirm while its page is loading")
        committed.removeAll()
        print("PASS deferred capture reads, version and destination changes, restored IDs and explicit digits")

        // End moves the viewport without changing the selection. With 81
        // records, the original first clip is just outside the last page.
        var resolution: (ids: [Int64], reply: ([ClipSummary]?) -> Void)?
        history.onLoadSelection = { ids, _, reply in resolution = (ids, reply) }
        history.onResolveEntry = { _ in synchronousReads += 1; return nil }
        func endAndConfirm(expected: Int64? = nil) throws {
            try start(.all)
            try key(kVK_End, "\u{f72b}")
            try confirm()
            try firstPage(expected: expected).reply(batch)
            try page(81, fromEnd: true).reply(Array(batch.reversed()))
            try expect(history.visibleEntries == Array(batch.suffix(80)) && committed.isEmpty && synchronousReads == 0,
                       "End waits for the last page without redirecting Return to the last row")
        }
        try endAndConfirm()
        try expect(resolution?.ids == [ids[0]], "Resolve the original clip after it leaves the visible page")
        resolution?.reply([batch[0]])
        try expect(committed == [[ids[0]]], "End and Return submit the original off-page selection once")
        resolution = nil
        committed.removeAll()
        try endAndConfirm(expected: ids[1])
        resolution?.reply([batch[0]])
        try expect(committed.isEmpty, "Scrolling to the end cannot bypass the latest captured ID check")
        for (code, text) in [(kVK_Space, " "), (kVK_Escape, "\u{1b}")] {
            try start(.all)
            try key(kVK_End, "\u{f72b}")
            try firstPage().reply(batch)
            try page(81, fromEnd: true).reply(Array(batch.reversed()))
            resolution = nil
            try key(kVK_Space, " ")
            guard let pending = resolution, pending.ids == [ids[0]] else {
                throw Failure(message: "Expected a read of the selected off-page clip")
            }
            resolution = nil
            try key(code, text)
            pending.reply([batch[0]])
            try expect(window.isKeyWindow && resolution == nil && previews.isEmpty &&
                       history.panelSnapshot()?.selection == [ids[0]] && synchronousReads == 0,
                       "Cancelling an off-page preview cannot request it twice, close the picker or move selection")
        }
        print("PASS Space and Escape cancel off-page preview lookup without starting a second read")
        try start(.all)
        try key(kVK_DownArrow, "\u{f701}", .shift)
        try key(kVK_End, "\u{f72b}")
        try firstPage().reply(batch)
        try page(81, fromEnd: true).reply(Array(batch.reversed()))
        try key(kVK_Space, " ")
        try expect(resolution?.ids == [ids[0]], "Only request the first selected summary for a preview")
        resolution?.reply([batch[0]])
        try expect(previews == [[ids[0]]] && history.panelSnapshot()?.selection == Array(ids.prefix(2)),
                   "Previewing the first off-page clip preserves the entire selection")
        try confirm()
        try expect(resolution?.ids == Array(ids.prefix(2)), "Return still validates both records after previewing")
        resolution?.reply(Array(batch.prefix(2)))
        try expect(committed == [Array(ids.prefix(2))], "Return keeps both records in display order")
        print("PASS first-only preview read and all-or-nothing multi-selection confirmation across pages")
        history.onLoadSelection = nil
        history.onResolveEntry = nil
        print("PASS opening capture followed by End, deferred selection lookup and Return")

        func pendingSelectAll(copy: Bool = false, canPaste: Bool = true) throws -> Page {
            committed.removeAll()
            copies.removeAll()
            history.invocationTarget = .current
            try start(.all)
            try down()
            try key(kVK_ANSI_A, "a", .command)
            if copy { try key(kVK_ANSI_C, "c", .command) } else { try confirm() }
            try firstPage(canPaste: canPaste).reply(batch)
            return try page(10_001)
        }
        let pasteAll = try pendingSelectAll()
        pasteAll.reply(batch)
        pasteAll.reply(batch)
        try expect(committed == [batchIDs] && copies.isEmpty, "Return submits all pages exactly once")
        let copyAll = try pendingSelectAll(copy: true)
        copyAll.reply(batch)
        try expect(committed.isEmpty && copies.count == 1 && copies[0].ids.count == batch.count &&
                   Set(copies[0].ids) == Set(batchIDs), "Command-C copies every selected clip without a paste")
        let stale = try pendingSelectAll(copy: true)
        version += 1
        stale.reply(batch)
        try expect(committed.isEmpty && copies.isEmpty, "A new clipboard owner cancels the pending batch copy")
        let redirected = try pendingSelectAll()
        history.invocationTarget = nil
        redirected.reply(batch)
        try expect(committed.isEmpty && copies.isEmpty, "A vanished destination cancels the pending batch paste")
        let rejected = try pendingSelectAll(canPaste: false)
        rejected.reply(batch)
        try expect(committed.isEmpty && copies.isEmpty, "A rejected capture cannot submit after the second read")
        let cancelled = try pendingSelectAll()
        try key(kVK_ANSI_F, "f", .command)
        cancelled.reply(batch)
        try expect(cancelled.token.isCancelled && committed.isEmpty && copies.isEmpty,
                   "Refocusing search revokes the pending Select All confirmation")
        print("PASS Select All and confirm across opening capture and a deferred page read")
    }
}
