import AppKit
import Carbon
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkDeferredSearch() throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let ids = try store.recordBatch((0..<6).map { index in
            let text = "Search fixture \(index)"
            let value = ClipboardRepresentation(type: "public.utf8-plain-text", data: Data(text.utf8))
            return ClipDraft(kind: .text, title: text, text: text,
                             payload: .init(items: [.init(representations: [value])]))
        })
        let rows = try ids.compactMap { try store.entry(for: $0) }
        let old = Array(rows.prefix(2))
        let matches = Array(rows.dropFirst(2))
        let history = HistoryWindow()
        let window = history.window!
        window.alphaValue = 0
        window.ignoresMouseEvents = true
        window.setContentSize(NSSize(width: 360, height: 530))
        defer { history.dismiss() }
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        guard let root = window.contentView,
              let search = descendants(root).compactMap({ $0 as? NSSearchField }).first,
              let table = descendants(root).compactMap({ $0 as? NSTableView }).first(where: { $0.doubleAction != nil }),
              let grid = descendants(root).compactMap({ $0 as? NSCollectionView }).first else {
            throw Failure(message: "Missing search or history results")
        }

        // Hold the completion until the next key has arrived, without relying on a timer or a slow database.
        typealias Request = (filter: HistoryFilter, text: String, limit: Int, fromEnd: Bool,
                             token: HistorySearchCancellation, reply: ([ClipSummary]?) -> Void)
        var requests = [Request]()
        var reads = [String]()
        var pastes = [[ClipSummary]]()
        var previews = [[ClipSummary]]()
        var drags = [ClipSummary]()
        history.resolveStyle = { $0 == .pinned ? .grid : .rich }
        history.onFilter = { _, text, _, _ in reads.append(text); return old }
        history.onSearch = { query, offset, limit, fromEnd, token, reply in
            precondition(offset == 0)
            requests.append((query.filter, query.text, limit, fromEnd, token, reply))
        }
        history.onAction = { action, clips in
            switch action {
            case .pasteUsingTextFormat: pastes.append(clips)
            case .preview: previews.append(clips)
            default: break
            }
        }
        history.onDrag = { entry in drags.append(entry); return NSPasteboardItem() }
        let change = Notification(name: NSControl.textDidChangeNotification, object: search)
        func typeQuery(_ text: String) {
            search.stringValue = text
            history.controlTextDidChange(change)
        }
        func begin(_ text: String, filter: HistoryFilter = .all, waiting: Bool = false) throws {
            history.present(anchor: .centered, lists: [], startIn: filter, waitsForOpeningCapture: waiting)
            root.layoutSubtreeIfNeeded()
            try expect(window.isKeyWindow && search.currentEditor() != nil && (waiting || history.visibleEntries == old),
                       "Start with the picker focused and a previous page of results")
            reads.removeAll()
            requests.removeAll()
            pastes.removeAll()
            previews.removeAll()
            drags.removeAll()
            typeQuery(text)
        }
        func key(_ code: Int, _ text: String, _ flags: NSEvent.ModifierFlags = [], handled: Bool? = true) throws {
            let event = NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: flags, timestamp: 0,
                windowNumber: window.windowNumber, context: nil, characters: text,
                charactersIgnoringModifiers: text, isARepeat: false, keyCode: UInt16(code))!
            let result = history.handleKey(event)
            if let handled {
                try expect(handled ? result == nil : result === event, "Unexpected search handling for key \(code)")
            }
        }
        func down() throws { try key(kVK_DownArrow, "\u{f701}") }
        func confirm() throws { try key(kVK_Return, "\r") }
        func pending(_ text: String, count: Int = 1) throws -> Request {
            guard requests.count == count, let request = requests.last, request.text == text,
                  request.filter == history.filter, !request.token.isCancelled else {
                throw Failure(message: "Expected an immediate, single request for \(text), got \(requests.map(\.text))")
            }
            try expect(reads.isEmpty && pastes.isEmpty && previews.isEmpty,
                       "Waiting for search must not synchronously query or use previous results")
            return request
        }
        func dragFirst() -> NSPasteboardWriting? {
            if history.filter == .pinned {
                return history.collectionView(grid, pasteboardWriterForItemAt: IndexPath(item: 0, section: 0))
            }
            return history.tableView(table, pasteboardWriterForRow: 0)
        }

        history.onEndingPage = { _, text, _, _ in reads.append(text); return old }
        func openPage(fromEnd: Bool, selection: [Int64]? = nil) throws -> Request {
            history.dismiss()
            requests.removeAll()
            reads.removeAll()
            pastes.removeAll()
            let snapshot = HistoryPanelSnapshot(
                filter: .all, query: "restored", selection: selection ?? [matches[1].id],
                firstVisibleID: matches.first?.id, visibleOffset: 0, scrollY: 0,
                requiredRows: 112, loadedFromEnd: fromEnd, keepsUnloadedSelection: false,
                offPageOrder: [], style: .rich, focusesResults: true
            )
            history.present(anchor: .centered, lists: [], resume: snapshot, capturedWhileClosed: 7,
                            loadsInitialPageAsynchronously: true)
            let request = try pending(snapshot.query)
            try expect(history.visibleEntries.isEmpty && history.panelSnapshot() == snapshot
                       && search.stringValue == snapshot.query && window.firstResponder === table
                       && request.fromEnd == fromEnd && request.limit == (fromEnd ? 113 : 120),
                       "Restore focus and the correct edge without reading a provisional first page")
            return request
        }
        let head = try openPage(fromEnd: false)
        try down()
        try confirm()
        _ = try pending("restored")
        head.reply(matches)
        try expect(history.selectedEntries() == [matches[2]] && pastes == [[matches[2]]],
                   "Replay Down and Return only after the previous selection has been restored")
        let tail = try openPage(fromEnd: true)
        try confirm()
        tail.reply(Array(matches.reversed()))
        try expect(history.visibleEntries == matches && pastes == [[matches[1]]] && reads.isEmpty,
                   "Return from a restored tail page uses the selected ID and normal display order")
        let replaced = try openPage(fromEnd: true)
        try confirm()
        typeQuery("replacement")
        try down()
        let replacement = try pending("replacement", count: 2)
        replaced.reply(Array(matches.reversed()))
        replacement.reply(old)
        try expect(replaced.token.isCancelled && !replacement.fromEnd && replacement.limit == 81
                   && history.selectedEntries() == [old[1]] && pastes.isEmpty && reads.isEmpty,
                   "Editing the query cancels the opening viewport, edge and queued Return")
        for previous in [[matches[1].id], [old[1].id, matches[1].id]] {
            for earlyReturn in [true, false] {
                let expired = try openPage(fromEnd: false, selection: previous)
                if earlyReturn { try confirm() }
                expired.reply(old)
                try confirm()
                try expect(history.selectedEntries().isEmpty && pastes.isEmpty,
                           "Return on either side of a refresh cannot paste a replacement or a partial batch")
                try down()
                try confirm()
                try expect(pastes == [[old[0]]], "An explicit new selection restores normal confirmation")
            }
            let numbered = try openPage(fromEnd: false, selection: previous)
            try key(kVK_ANSI_2, "2", .command)
            numbered.reply(old)
            try confirm()
            try expect(pastes == [[old[1]]] && history.selectedEntries().isEmpty,
                       "A digit addresses a fresh slot without reviving an expired selection")
        }
        let moved = try openPage(fromEnd: false)
        try down()
        try confirm()
        moved.reply(old)
        try expect(pastes.isEmpty, "Queued arrows cannot redirect a confirmation after losing their original anchor")

        history.dismiss()
        requests.removeAll()
        history.present(anchor: .centered, lists: [], startIn: .all, loadsInitialPageAsynchronously: true)
        try confirm()
        try pending("").reply(old)
        try expect(pastes == [[old[0]]], "Without a saved selection, Return still chooses the first new clip")
        let interrupted = try openPage(fromEnd: false)
        try confirm()
        history.dismiss()
        interrupted.reply(matches)
        try expect(interrupted.token.isCancelled && !history.isPresented && pastes.isEmpty,
                   "Closing during the first read cannot revive a confirmation")
        print("PASS asynchronous opening, saved search, first and last page restoration, navigation and cancellation")

        try begin("list")
        try expect(dragFirst() == nil && drags.isEmpty, "A debounced list must not export a stale clip")
        try down()
        _ = try pending("list")
        try confirm()
        try pending("list").reply(matches)
        try expect(pastes == [[matches[1]]] && reads.isEmpty && dragFirst() != nil && drags == [matches[0]],
                   "Down and Return use the second fresh result and re-enable dragging")

        try begin("grid", filter: .pinned)
        history.updateCandidateModifiers(.command)
        try key(kVK_ANSI_2, "2", .command)
        let gridRequest = try pending("grid")
        try expect(history.candidateShortcut(at: 0) == nil && dragFirst() == nil && drags.isEmpty,
                   "An unresolved grid cannot show shortcuts or export its old cells")
        history.updateCandidateModifiers([])
        gridRequest.reply(matches)
        try expect(pastes == [[matches[1]]] && reads.isEmpty && dragFirst() != nil && drags == [matches[0]],
                   "Command-2 resolves against the new grid even after Command was released")

        try begin("preview")
        try key(kVK_Space, " ", handled: false)
        try down()
        _ = try pending("preview")
        try key(kVK_Space, " ")
        try pending("preview").reply(matches)
        try expect(previews == [[matches[1]]] && pastes.isEmpty && reads.isEmpty,
                   "Space types in a query but previews the deferred selection after Down")
        print("PASS deferred search navigation, confirmation, digit, preview and drag isolation")

        for filter in [HistoryFilter.all, .pinned] {
            try begin("", filter: filter)
            try key(kVK_Space, " ")
            try expect(previews == [[old[0]]] && history.panelSnapshot()?.focusesResults == true,
                       "Direct Space on a fresh picker hands the keyboard to the first result")
            try begin("preview", filter: filter)
            try down()
            try key(kVK_Space, " ")
            let waiting = try pending("preview")
            try key(kVK_Escape, "\u{1b}")
            waiting.reply(matches)
            try expect(window.isKeyWindow && !waiting.token.isCancelled && previews.isEmpty &&
                       history.selectedEntries() == [matches[1]] && search.stringValue == "preview",
                       "Escape revokes the preview but keeps the search and queued selection")
        }
        print("PASS initial Space focus and Escape while awaiting search results in both layouts")

        try begin("gallery", filter: .pinned)
        try down()
        try key(kVK_Space, " ")
        try down()
        try pending("gallery").reply(matches)
        try expect(previews == [[matches[2]]] && history.selectedEntries() == [matches[2]],
                   "An arrow after a queued preview advances one clip, even before the grid loads")

        try begin("first")
        try confirm()
        let stale = try pending("first")
        typeQuery("second")
        try confirm()
        let fresh = try pending("second", count: 2)
        try expect(stale.token.isCancelled, "A replacement query cancels the first request")
        fresh.reply(matches)
        stale.reply(old)
        try expect(pastes == [[matches[0]]] && history.visibleEntries == matches && reads.isEmpty,
                   "A late reply cannot replace the latest matches or submit another clip")

        try begin("escape")
        try confirm()
        let abandoned = try pending("escape")
        try key(kVK_Escape, "\u{1b}")
        abandoned.reply(matches)
        try expect(search.stringValue.isEmpty && abandoned.token.isCancelled && history.visibleEntries == old
                   && history.selectedEntries() == [old[0]] && pastes.isEmpty && reads.isEmpty,
                   "Escape can immediately return to the unfiltered page without blocking or confirming")

        try begin("switch")
        try confirm()
        let firstList = try pending("switch")
        try key(kVK_Tab, "\t", .control)
        let pins = try pending("switch", count: 2)
        try expect(firstList.token.isCancelled && pins.filter == .pinned, "Changing collections replaces the search")
        pins.reply(matches)
        firstList.reply(old)
        try expect(history.visibleEntries == matches && pastes.isEmpty && reads.isEmpty,
                   "A new collection keeps the terms and discards the old confirmation")
        try key(kVK_ANSI_R, "r", .command)
        let reset = try pending("", count: 3)
        reset.reply(old)
        try expect(history.filter == .all && history.selectedEntries() == [old[0]] && reads.isEmpty,
                   "Reset leaves search asynchronously and selects the first row")

        try begin("")
        try key(kVK_Tab, "\t", .control)
        let blankPins = try pending("")
        try expect(blankPins.filter == .pinned && blankPins.limit == 81 && !blankPins.fromEnd,
                   "Switching a settled, unfiltered page starts one background read")
        try confirm()
        try key(kVK_ANSI_R, "r", .command)
        blankPins.reply(matches)
        try expect(blankPins.token.isCancelled && history.filter == .all && history.visibleEntries == old
                   && history.selectedEntries() == [old[0]] && pastes.isEmpty && reads.isEmpty && requests.count == 1,
                   "Returning to the loaded collection cancels the pending confirmation and reuses its rows")

        try begin("", filter: .pinned)
        try key(kVK_ANSI_R, "r", .command)
        try down()
        // A stale grid may swallow Right, but it must not advance the incoming list.
        try key(kVK_RightArrow, "\u{f703}", handled: nil)
        try confirm()
        let blankAll = try pending("")
        try expect(blankAll.filter == .all, "Reset from an unfiltered grid requests the first collection")
        blankAll.reply(matches)
        try expect(history.visibleEntries == matches && history.selectedEntries() == [matches[1]]
                   && pastes == [[matches[1]]] && reads.isEmpty && requests.count == 1,
                   "Only Down moves the selection when switching from a grid to a list")
        print("PASS unfiltered collection switches, cancellation and deferred list confirmation")

        for filter in HistoryFilter.extraFilters {
            history.setExtraFiltersVisible(true)
            try begin("retained", filter: filter)
            try confirm()
            let obsolete = try pending("retained")
            let menu = history.historyToolsMenu()
            let index = menu.indexOfItem(withTitle: uiText("Show Rich Text, Files and Colors"))
            guard index >= 0 else { throw Failure(message: "Missing extra collection toggle") }
            menu.performActionForItem(at: index)
            let incoming = try pending("retained", count: 2)
            try expect(obsolete.filter == filter && obsolete.token.isCancelled && incoming.filter == .all
                       && !history.showsExtraFilters && search.stringValue == "retained",
                       "Hiding the active type cancels its query and searches All with the same terms")
            obsolete.reply(old)
            if filter == .kind(.richText) {
                incoming.reply(matches)
                try expect(pastes.isEmpty && history.selectedEntries() == [matches[0]],
                           "The previous collection's pending Return must not carry over to All")
                continue
            }
            try down()
            try confirm()
            try pending("retained", count: 2).reply(matches)
            try expect(pastes == [[matches[1]]] && history.selectedEntries() == [matches[1]] && reads.isEmpty,
                       "Down and Return after hiding an active type must use only the new results")
        }
        print("PASS hiding active type collections preserves search and queues navigation without synchronous reads")

        let arrows: [(Int, String, NSEvent.ModifierFlags, [ClipSummary])] = [
            (kVK_LeftArrow, "\u{f702}", [], [matches[0]]),
            (kVK_RightArrow, "\u{f703}", [], [matches[2]]),
            (kVK_RightArrow, "\u{f703}", .shift, [matches[1], matches[2]])
        ]
        for (code, text, flags, expected) in arrows {
            try begin("")
            try key(kVK_Tab, "\t", .control)
            try down()
            try key(code, text, flags)
            try confirm()
            let incoming = try pending("")
            incoming.reply(matches)
            try expect(history.filter == .pinned && window.firstResponder === grid
                       && history.selectedEntries() == expected && pastes == [expected] && reads.isEmpty,
                       "Horizontal arrows follow the incoming grid after Down leaves the search field")
        }
        print("PASS queued grid arrows and range selection use the destination collection's layout")

        try begin("")
        history.vimNavigation = true
        try expect(window.makeFirstResponder(table), "Focus the unfiltered list")
        try key(kVK_ANSI_L, "l")
        let vimGrid = try pending("")
        try key(kVK_RightArrow, "\u{f703}")
        try key(kVK_ANSI_V, "v", .command)
        vimGrid.reply(matches)
        try expect(history.filter == .pinned && window.firstResponder === grid && pastes == [[matches[1]]],
                   "Vim L, Right and Command-V target the second clip in the incoming grid")
        pastes.removeAll()
        try key(kVK_ANSI_H, "h")
        let vimList = try pending("", count: 2)
        vimList.reply(old)
        try expect(window.firstResponder === table && reads.isEmpty && pastes.isEmpty && history.selectedEntries() == [old[0]],
                   "Collection navigation back to a list restores result focus")
        history.vimNavigation = false
        print("PASS result focus and queued Command-V across list and grid changes")

        for (filter, results) in [(HistoryFilter.all, table as NSView), (.pinned, grid as NSView)] {
            try begin("", filter: filter)
            var shares = 0
            history.onPreviewKey = { event in
                guard event.charactersIgnoringModifiers == "k" else { return false }
                shares += 1
                return true
            }
            try key(kVK_ANSI_K, "k", .option, handled: false)
            try expect(shares == 0 && search.currentEditor() != nil, "Keep Option input in the search field")
            try expect(window.makeFirstResponder(results), "Focus the visible results")
            try key(kVK_ANSI_K, "k", .option)
            try expect(shares == 1 && window.firstResponder === results, "Forward Option-K from the results once")
            history.onPreviewKey = nil
            try key(kVK_ANSI_K, "k", .option, handled: nil)
            try expect(shares == 1, "Closing the preview disables its shortcut")
        }
        print("PASS Option-K follows the preview only from list and grid results, preserving search input")

        do {
            let domain = "dev.openclipboard.deferred-layout.\(UUID().uuidString)"
            let defaults = UserDefaults(suiteName: domain)!
            let preferences = AppPreferences(defaults: defaults)
            let originalStyle = history.resolveStyle
            defer {
                history.resolveStyle = originalStyle
                history.onStyleChange = nil
                defaults.removePersistentDomain(forName: domain)
            }
            // Mirror the panel's preference callback. A general preferences
            // notification would run the application's synchronous refresh.
            var notifications = 0
            preferences.onChange = { notifications += 1 }
            history.resolveStyle = preferences.style(for:)
            history.onStyleChange = { [weak history] style in
                if let history { preferences.setStyle(style, for: history.filter) }
            }
            let menu = history.layoutMenu()
            func choose(_ style: HistoryPanelStyle) {
                menu.performActionForItem(at: menu.indexOfItem(withTitle: style.title))
            }
            try begin("layout")
            try down()
            try pending("layout").reply(matches)
            root.layoutSubtreeIfNeeded()
            let snapshot = history.panelSnapshot()
            choose(.rich)
            try expect(history.panelSnapshot() == snapshot && history.selectedEntries() == [matches[1]]
                       && requests.count == 1 && reads.isEmpty, "Reselecting the layout preserves the current page")
            choose(.grid)
            try confirm()
            let gridPage = try pending("layout", count: 2)
            try expect(gridPage.limit == 81 && !gridPage.fromEnd && history.selectedEntries().isEmpty
                       && window.firstResponder === grid, "A new layout clears the previous target and moves result focus")
            gridPage.reply(old)
            try expect(pastes == [[old[0]]] && history.selectedEntries() == [old[0]] && reads.isEmpty,
                       "Return during a layout switch uses the first clip in the new grid")

            pastes.removeAll()
            choose(.compact)
            try confirm()
            let replacedPage = try pending("layout", count: 3)
            choose(.rich)
            let currentPage = try pending("layout", count: 4)
            currentPage.reply(matches)
            replacedPage.reply(old)
            try expect(replacedPage.token.isCancelled && history.visibleEntries == matches && pastes.isEmpty
                       && reads.isEmpty && notifications == 0, "A second layout change cancels the old read and Return")

            preferences.setStyle(.grid, for: .pinned)
            try begin("")
            try key(kVK_Tab, "\t", .control)
            let loadingGrid = try pending("")
            choose(.grid)
            try expect(!loadingGrid.token.isCancelled && requests.count == 1,
                       "Choosing the incoming layout does not restart the collection read")
            try down()
            try key(kVK_RightArrow, "\u{f703}")
            try confirm()
            choose(.rich)
            let loadingList = try pending("", count: 2)
            loadingList.reply(matches)
            loadingGrid.reply(old)
            try expect(loadingGrid.token.isCancelled && pastes.isEmpty && history.selectedEntries() == [matches[0]]
                       && window.firstResponder === table && preferences.style(for: .pinned) == .rich,
                       "Choosing the outgoing layout for a new collection revokes queued grid actions")
        }
        print("PASS asynchronous layout changes, result focus, same-layout selection and cancellation")

        try begin("composition")
        try confirm()
        let composing = try pending("composition")
        guard let editor = search.currentEditor() as? NSTextView else { throw Failure(message: "Missing field editor") }
        editor.moveToEndOfDocument(nil)
        editor.setMarkedText("拼", selectedRange: NSRange(location: 1, length: 0),
                             replacementRange: NSRange(location: NSNotFound, length: 0))
        try key(kVK_Return, "\r", handled: false)
        editor.setMarkedText("", selectedRange: NSRange(location: 0, length: 0),
                             replacementRange: NSRange(location: NSNotFound, length: 0))
        composing.reply(matches)
        try expect(!editor.hasMarkedText() && !composing.token.isCancelled && history.visibleEntries == matches
                   && pastes.isEmpty, "Cancelling composition keeps the query but never revives its pending paste")

        // Some IMEs cancel by deleting the marked range without a control
        // change. When it replaced an old selection, this also edits the query.
        editor.setSelectedRange(NSRange(location: 0, length: 3))
        editor.setMarkedText("pin", selectedRange: NSRange(location: 3, length: 0),
                             replacementRange: NSRange(location: NSNotFound, length: 0))
        editor.setMarkedText("", selectedRange: NSRange(location: 0, length: 0),
                             replacementRange: NSRange(location: NSNotFound, length: 0))
        func settledSearch(_ text: String) throws -> Request {
            let deadline = Date().addingTimeInterval(1)
            while requests.count < 2 && Date() < deadline {
                RunLoop.main.run(until: Date().addingTimeInterval(0.01))
            }
            return try pending(text, count: 2)
        }
        let remainingText = try settledSearch("position")
        remainingText.reply(old)
        try expect(pastes.isEmpty && history.visibleEntries == old && search.stringValue == "position",
                   "Cancelling over a selection only searches the settled remaining text")

        // Hand off the field editor in the same turn as the IME, while the
        // original query and its Return are still pending.
        for commit in [false, true] {
            try begin("composition")
            try confirm()
            let stale = try pending("composition")
            guard let input = search.currentEditor() as? NSTextView else { throw Failure(message: "Missing field editor") }
            input.setSelectedRange(NSRange(location: 0, length: 3))
            input.setMarkedText("拼", selectedRange: NSRange(location: 1, length: 0),
                                replacementRange: NSRange(location: NSNotFound, length: 0))
            if commit { input.unmarkText() }
            else {
                input.setMarkedText("", selectedRange: NSRange(location: 0, length: 0),
                                    replacementRange: NSRange(location: NSNotFound, length: 0))
            }
            window.makeFirstResponder(table)
            stale.reply(old)
            let expected = commit ? "拼position" : "position"
            let settled = try settledSearch(expected)
            settled.reply(matches)
            try expect(stale.token.isCancelled && search.stringValue == expected && window.firstResponder === table
                       && history.visibleEntries == matches && pastes.isEmpty && reads.isEmpty,
                       "Ending composition on focus transfer searches once and revokes the previous Return")
        }
        print("PASS native marked input, cancelled paste and settled search across focus changes")

        try begin("refocus")
        try down()
        try confirm()
        let refocused = try pending("refocus")
        try key(kVK_ANSI_F, "f", .command)
        refocused.reply(matches)
        try expect(search.currentEditor() != nil && pastes.isEmpty, "Command-F keeps focus and cancels queued input")

        try begin("same collection")
        try down()
        try confirm()
        let reselected = try pending("same collection")
        try key(kVK_LeftArrow, "\u{f702}", .command)
        reselected.reply(matches)
        try expect(!reselected.token.isCancelled && history.visibleEntries == matches && pastes.isEmpty
                   && history.selectedEntries() == [matches[0]] && window.firstResponder === table,
                   "Reselecting the first collection keeps the search but discards queued movement and confirmation")
        try confirm()
        try expect(pastes == [[matches[0]]], "A fresh Return uses the first match after reselection")

        try begin("focus")
        try confirm()
        let blurred = try pending("focus")
        window.orderOut(nil)
        try expect(!window.isKeyWindow, "Hide the picker to release keyboard focus")
        history.reveal()
        blurred.reply(matches)
        try expect(window.isKeyWindow && pastes.isEmpty, "Regaining keyboard focus cannot revive an old confirmation")
        try begin("dismiss")
        try confirm()
        let dismissed = try pending("dismiss")
        history.dismiss()
        dismissed.reply(matches)
        try expect(!history.isPresented && dismissed.token.isCancelled && pastes.isEmpty,
                   "A dismissed picker ignores an outstanding reply")
        print("PASS deferred confirmation cancellation on query change, composition, search focus, key loss and dismissal")

        var version = 10
        history.clipboardVersion = { version }
        try begin("clipboard")
        try confirm()
        let beforeCopy = try pending("clipboard")
        version += 1
        beforeCopy.reply(matches)
        try expect(history.visibleEntries == matches && pastes.isEmpty,
                   "A fresh copy while waiting invalidates the old Return without losing results")
        try confirm()
        try expect(pastes == [[matches[0]]], "An explicit confirmation can use the new clipboard version")

        // Use only the test process identity. No keyboard events go to an external app.
        history.invocationTarget = .current
        try begin("destination")
        try expect(history.pasteDestination != nil, "The search starts with a known destination")
        try key(kVK_ANSI_2, "2", .command)
        let beforeTargetLoss = try pending("destination")
        history.invocationTarget = nil
        beforeTargetLoss.reply(matches)
        try expect(history.visibleEntries == matches && pastes.isEmpty,
                   "A queued digit cannot submit after the original destination disappears")
        history.clipboardVersion = nil

        history.hidesStatusBar = true
        try begin("slow")
        try down()
        let slow = try pending("slow")
        guard let scroll = table.enclosingScrollView, let area = scroll.superview,
              let indicator = area.subviews.compactMap({ $0 as? NSTextField }).first else {
            throw Failure(message: "Missing search progress label in the results area")
        }
        try expect(indicator.isHidden, "A fast search should not flash the progress message")
        let deadline = ContinuousClock.now + .seconds(3)
        while indicator.isHidden && ContinuousClock.now < deadline {
            RunLoop.current.run(until: Date(timeIntervalSinceNow: 0.01))
        }
        root.layoutSubtreeIfNeeded()
        try expect(!indicator.isHidden && indicator.stringValue == uiText("Searching…") && scroll.alphaValue == 0
                   && abs(indicator.frame.midX - area.bounds.midX) <= 1 && abs(indicator.frame.midY - area.bounds.midY) <= 1,
                   "Slow search hides stale rows and centers progress even with the status bar off")
        slow.reply(matches)
        try expect(indicator.isHidden && scroll.alphaValue == 1 && history.visibleEntries == matches
                   && history.selectedEntries() == [matches[1]] && reads.isEmpty && requests.count == 1,
                   "Results replace progress and retain navigation without restarting the query")
        history.hidesStatusBar = false
        print("PASS deferred search clipboard and destination changes, slow progress and results with the status bar hidden")

        try begin("live")
        try down()
        try pending("live").reply(matches)
        history.didCapture(1, hasPendingWrites: true)
        try expect(requests.count == 1 && reads.isEmpty, "Coalesce writes before refreshing matches")
        history.didCapture(1, hasPendingWrites: false)
        let live = try pending("live", count: 2)
        try expect(live.limit == 83 && !live.fromEnd, "Include space for displaced rows and the next page marker")
        try down()
        try expect(history.selectedEntries() == [matches[2]], "Allow navigation while refreshing a settled search")
        live.reply(old + matches)
        try expect(reads.isEmpty && history.visibleEntries == old + matches && history.selectedEntries() == [matches[2]],
                   "Refresh without synchronous reads and restore the selection made during the query")
        history.didCapture(1, hasPendingWrites: false)
        let obsolete = try pending("live", count: 3)
        history.didCapture(1, hasPendingWrites: false)
        let latest = try pending("live", count: 4)
        latest.reply(matches)
        obsolete.reply(old)
        try expect(obsolete.token.isCancelled && history.visibleEntries == matches && history.selectedEntries() == [matches[2]],
                   "A replaced background refresh cannot overwrite the newest snapshot")

        try begin("displaced")
        try confirm()
        let beforeCapture = try pending("displaced")
        history.didCapture(1, hasPendingWrites: false)
        let afterCapture = try pending("displaced", count: 2)
        try key(kVK_Escape, "\u{1b}")
        try key(kVK_ANSI_1, "1", .command)
        let resetAfterCapture = try pending("", count: 3)
        beforeCapture.reply(old)
        afterCapture.reply(old)
        try expect(beforeCapture.token.isCancelled && afterCapture.token.isCancelled && pastes.isEmpty,
                   "Escape cannot reuse pre-capture results while the new page is outstanding")
        resetAfterCapture.reply(matches + old)
        try expect(pastes == [[matches[0]]] && reads.isEmpty, "Command-1 uses the first row after capture")
        print("PASS live search refresh, selection changes, coalescing and Escape after a new copy")

        try begin("retry")
        try confirm()
        try pending("retry").reply(nil)
        let message = uiText("Could not search history. Press Return to retry.")
        func showsError() -> Bool {
            descendants(root).compactMap { $0 as? NSTextField }.contains { !$0.isHidden && $0.stringValue == message }
        }
        try expect(showsError() && pastes.isEmpty && dragFirst() == nil, "A failed search cannot confirm old results")
        try confirm()
        try pending("retry", count: 2).reply(matches)
        try expect(!showsError() && history.visibleEntries == matches && pastes.isEmpty && reads.isEmpty,
                   "Return after an error retries without pasting")
        try confirm()
        try expect(pastes == [[matches[0]]] && requests.count == 2, "Only a new confirmation submits the retried result")

        try begin("opening", waiting: true)
        try down()
        try confirm()
        try expect(requests.isEmpty && reads.isEmpty && pastes.isEmpty && history.isWaitingForOpeningCapture,
                   "Search cannot read ahead of an outstanding clipboard write")
        history.finishOpeningCapture(newCaptures: 1, resetsHistory: false, canPaste: false)
        try pending("opening").reply(matches)
        try expect(history.visibleEntries == matches && pastes.isEmpty && reads.isEmpty,
                   "Rejected opening capture blocks deferred search confirmation")

        try begin("opening-abandoned", waiting: true)
        try confirm()
        history.finishOpeningCapture(newCaptures: 1, resetsHistory: false, canPaste: true)
        let oldOpening = try pending("opening-abandoned")
        typeQuery("opening-replacement")
        try down()
        let newOpening = try pending("opening-replacement", count: 2)
        newOpening.reply(matches)
        oldOpening.reply(old)
        try expect(oldOpening.token.isCancelled && history.selectedEntries() == [matches[1]]
                   && pastes.isEmpty && reads.isEmpty, "A new query revokes the confirmation made before capture completed")
        print("PASS search failure, explicit retry, fresh confirmation and opening capture precedence")
    }
}
