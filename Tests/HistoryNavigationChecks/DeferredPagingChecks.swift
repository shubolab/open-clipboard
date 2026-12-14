import AppKit
import Carbon
@testable import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkDeferredPaging(rows: [ClipSummary]) throws {
        typealias Request = (text: String, offset: Int, limit: Int, fromEnd: Bool,
                             token: HistorySearchCancellation, reply: ([ClipSummary]?) -> Void)
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        let longHistory = (0..<640).map { index in
            let text = "Deferred page \(index)"
            return ClipSummary(id: Int64(20_000 - 3 * index), kind: .text, title: text, hasCustomTitle: false,
                               text: text, sourceApp: nil, sourceBundleID: nil, createdAt: .now,
                               isPinned: false, byteCount: text.utf8.count, isHiddenFromHistory: false)
        }

        for style in [HistoryPanelStyle.compact, .grid] {
            let history = HistoryWindow()
            guard let window = history.window, let root = window.contentView,
                  let search = descendants(root).compactMap({ $0 as? NSSearchField }).first,
                  let table = descendants(root).compactMap({ $0 as? NSTableView }).first(where: { $0.doubleAction != nil }),
                  let grid = descendants(root).compactMap({ $0 as? NSCollectionView }).first,
                  let scroll = (style == .grid ? grid.enclosingScrollView : table.enclosingScrollView) else {
                throw Failure(message: "Missing paging controls")
            }
            defer { history.dismiss() }
            window.alphaValue = 0
            window.ignoresMouseEvents = true
            window.setContentSize(NSSize(width: 400, height: 520))
            var clips = rows
            var reads = 0
            var requests = [Request]()
            var pastes = [[ClipSummary]]()
            history.resolveStyle = { _ in style }
            history.onFilter = { _, _, offset, limit in
                reads += 1
                return Array(clips.dropFirst(offset).prefix(limit))
            }
            history.onEndingPage = { _, _, offset, limit in
                reads += 1
                return Array(clips.reversed().dropFirst(offset).prefix(limit))
            }
            history.onResolveEntry = { id in clips.first { $0.id == id } }
            history.onAction = { action, selection in
                if case .pasteUsingTextFormat = action { pastes.append(selection) }
            }
            func begin(_ fixture: [ClipSummary]? = nil) throws {
                clips = fixture ?? rows
                history.onSearch = nil
                history.present(anchor: .centered, lists: [], startIn: .all)
                root.layoutSubtreeIfNeeded()
                try expect(window.isKeyWindow && history.visibleEntries == Array(clips.prefix(80)),
                           "Start paging with the first 80 clips in \(style)")
                reads = 0
                requests.removeAll()
                pastes.removeAll()
                history.onSearch = { query, offset, limit, fromEnd, token, reply in
                    requests.append((query.text, offset, limit, fromEnd, token, reply))
                }
            }
            func key(_ code: Int, _ text: String, _ flags: NSEvent.ModifierFlags = []) throws {
                let event = NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: flags, timestamp: 0,
                    windowNumber: window.windowNumber, context: nil, characters: text,
                    charactersIgnoringModifiers: text, isARepeat: false, keyCode: UInt16(code))!
                try expect(history.handleKey(event) == nil, "Expected paging key \(code) in \(style)")
                root.layoutSubtreeIfNeeded()
            }
            func pending(_ offset: Int, _ limit: Int, fromEnd: Bool = false, text: String = "") throws -> Request {
                guard requests.count == 1, let request = requests.first,
                      request.offset == offset, request.limit == limit, request.fromEnd == fromEnd,
                      request.text == text, !request.token.isCancelled else {
                    let pages = requests.map { ($0.offset, $0.limit, $0.fromEnd) }
                    throw Failure(message: "Expected one \(style) page at \(offset), limit \(limit), fromEnd \(fromEnd). Got \(pages)")
                }
                try expect(reads == 0 && pastes.isEmpty, "No synchronous read or premature paste in \(style)")
                return requests.removeFirst()
            }
            func deliver(_ request: Request) {
                let source = request.fromEnd ? Array(clips.reversed()) : clips
                request.reply(Array(source.dropFirst(request.offset).prefix(request.limit)))
                root.layoutSubtreeIfNeeded()
            }
            func scrollToEdge(top: Bool) {
                let bottom = scroll.documentView!.bounds.maxY - scroll.contentView.bounds.height
                scroll.contentView.scroll(to: NSPoint(x: 0, y: top ? 15 : bottom - 15))
                scroll.reflectScrolledClipView(scroll.contentView)
            }
            func prefetch(fromEnd: Bool) throws {
                scrollToEdge(top: fromEnd)
                let request = try pending(79, 82, fromEnd: fromEnd)
                guard let before = history.panelSnapshot(), before.firstVisibleID != nil else {
                    throw Failure(message: "Expected a visible clip during prefetch")
                }
                deliver(request)
                let expected = fromEnd ? Array(rows.suffix(160)) : Array(rows.prefix(160))
                guard let after = history.panelSnapshot() else { throw Failure(message: "Lost paging viewport") }
                try expect(history.visibleEntries == expected && before.firstVisibleID == after.firstVisibleID
                           && abs(before.visibleOffset - after.visibleOffset) <= 1 && after.selection == [rows[0].id],
                           "Append or prepend once without moving the viewport or selection in \(style)")
            }

            func checkWindowReversal() throws {
                try begin(longHistory)
                for end in stride(from: 80, through: 400, by: 80) {
                    scrollToEdge(top: false)
                    deliver(try pending(end - 1, 82))
                }
                try expect(history.visibleEntries == Array(longHistory[80..<480])
                           && history.panelSnapshot()?.selection == [longHistory[0].id],
                           "Evict a page without dropping its selection in \(style)")

                // Reverse twice before the first response arrives, then send
                // the cancelled response last to expose stale-window updates.
                scrollToEdge(top: true)
                let obsolete = try pending(0, 81)
                scrollToEdge(top: false)
                let forward = try pending(479, 82)
                deliver(forward)
                deliver(obsolete)
                try expect(obsolete.token.isCancelled && requests.isEmpty
                           && history.visibleEntries == Array(longHistory[160..<560]),
                           "A late reverse prefetch cannot overwrite the current window in \(style)")

                scrollToEdge(top: true)
                let backward = try pending(80, 81)
                try expect(history.selectContextTarget(at: 0), "Select the first loaded clip in \(style)")
                try key(kVK_ANSI_P, "p", .control)
                try key(kVK_Return, "\r")
                try expect(pastes.isEmpty && requests.isEmpty && !backward.token.isCancelled,
                           "A reverse step reuses its pending prefetch and defers Return in \(style)")
                deliver(backward)
                try expect(history.visibleEntries == Array(longHistory[80..<480])
                           && pastes == [[longHistory[159]]] && reads == 0,
                           "Resolve the previous clip exactly once across the evicted edge in \(style)")

                pastes.removeAll()
                clips = Array(longHistory.prefix(12))
                history.refreshAfterStorageChange()
                deliver(try pending(80, 401))
                deliver(try pending(0, 401))
                try key(kVK_Return, "\r")
                try expect(history.visibleEntries == clips && history.pasteContext?.ids == []
                           && pastes.isEmpty && reads == 0 && requests.isEmpty,
                           "Returning to offset zero after pruning must not paste a replacement in \(style)")
            }

            func checkBoundedSelectAll() throws {
                try begin(longHistory)
                try key(kVK_DownArrow, "\u{f701}")
                try key(kVK_End, "\u{f72b}")
                deliver(try pending(0, 81, fromEnd: true))
                let original = history.panelSnapshot()
                var complete: ((HistorySelectionPage?) -> Void)?
                var selection: HistorySelectionPage?
                var fetched = 0
                history.onSelectAll = { _, anchor, maximum, _, reply in
                    complete = reply
                    selection = HistorySelectionPage(ids: clips.map(\.id), anchor: anchor, maximum: maximum) { offset, limit in
                        let rows = Array(clips.dropFirst(offset).prefix(limit))
                        fetched += rows.count
                        return rows
                    }
                }
                defer { history.onSelectAll = nil }
                try key(kVK_ANSI_A, "a", .command)
                try key(kVK_Return, "\r")
                try expect(pastes.isEmpty && requests.isEmpty && reads == 0 && fetched <= HistoryPageWindow.capacity + 2
                           && selection?.first == clips.first && selection?.rows.last == clips.last,
                           "Select All should fetch just the viewport and first summary in \(style)")
                complete?(selection)
                root.layoutSubtreeIfNeeded()
                try expect(pastes == [clips] && history.panelSnapshot()?.firstVisibleID == original?.firstVisibleID,
                           "Select All near the end keeps its anchor and submits the complete order in \(style)")
                let changed = HistorySelectionPage(ids: clips.map(\.id), anchor: nil, maximum: 10_000) { _, count in
                    Array(clips.dropFirst().prefix(count))
                }
                let overflow = HistorySelectionPage(ids: clips.map(\.id), anchor: nil, maximum: 500) { _, _ in
                    fetched += 10_000
                    return nil
                }
                try expect(changed == nil && overflow?.rows.isEmpty == true && fetched < 10_000,
                           "Reject inconsistent selection pages and avoid reading summaries over the limit")
            }

            try checkBoundedSelectAll()
            try checkWindowReversal()
            try begin()
            try key(kVK_DownArrow, "\u{f701}")
            history.setUndoCount(1)
            guard let undo = descendants(root).compactMap({ $0 as? NSButton }).first(where: { $0.title == uiText("Undo ⌘Z") })
            else { throw Failure(message: "Missing Undo shortcut in the results footer") }
            try key(kVK_ANSI_F, "f", .command)
            try expect(undo.title == uiText("Undo"), "Editing the search text gives Command-Z to the field editor")
            history.setUndoCount(0)
            try begin()
            try prefetch(fromEnd: false)
            try key(kVK_End, "\u{f72b}")
            deliver(try pending(0, 81, fromEnd: true))
            try expect(history.visibleEntries == Array(rows.suffix(80)) && history.selectedEntries() == [rows[0]],
                       "End preserves the off-page selection in \(style)")
            try prefetch(fromEnd: true)
            try key(kVK_Home, "\u{f729}")
            try key(kVK_ANSI_2, "2", .command)
            deliver(try pending(0, 81))
            try expect(history.visibleEntries == Array(rows.prefix(80)) && pastes == [[rows[1]]] && reads == 0,
                       "Home and Command-2 wait for the new viewport in \(style)")

            for fromEnd in [false, true] {
                try begin()
                try key(kVK_DownArrow, "\u{f701}") // Move focus from the search field into the results.
                if fromEnd {
                    try key(kVK_End, "\u{f72b}")
                    deliver(try pending(0, 81, fromEnd: true))
                }
                try expect(history.selectContextTarget(at: fromEnd ? 0 : 79), "Select the loaded page boundary")
                for _ in 0..<2 {
                    try key(fromEnd ? kVK_UpArrow : kVK_DownArrow, fromEnd ? "\u{f700}" : "\u{f701}", .shift)
                }
                try key(kVK_Return, "\r")
                deliver(try pending(79, 82, fromEnd: fromEnd))
                let anchor = fromEnd ? rows.count - 80 : 79
                let distance = style == .grid ? 4 : 2
                let range = fromEnd ? (anchor - distance)...anchor : anchor...(anchor + distance)
                try expect(pastes == [Array(rows[range])] && reads == 0,
                           "Replay both Shift-arrow steps before confirming the full range in \(style), fromEnd \(fromEnd)")
            }

            // A copy committed before the main thread received its notification.
            try begin(Array(rows.dropFirst()))
            try expect(history.selectContextTarget(at: 79), "Select the old page boundary")
            try key(kVK_ANSI_N, "n", .control)
            clips = rows
            deliver(try pending(79, 82))
            deliver(try pending(0, 161))
            try expect(history.visibleEntries == Array(rows.prefix(160)) && history.selectedEntries() == [rows[81]],
                       "A shifted overlap reloads both pages and advances from the original clip in \(style)")

            try begin()
            try expect(history.selectContextTarget(at: 79), "Prepare an expiring anchor")
            try key(kVK_ANSI_N, "n", .control)
            try key(kVK_Return, "\r")
            clips.remove(at: 79)
            deliver(try pending(79, 82))
            deliver(try pending(0, 161))
            try expect(history.pasteContext?.ids == [] && pastes.isEmpty,
                       "Expiry must not replay navigation and confirmation against a replacement row")

            try begin()
            try key(kVK_End, "\u{f72b}")
            deliver(try pending(0, 81, fromEnd: true))
            scroll.contentView.scroll(to: NSPoint(x: 0, y: 15))
            scroll.reflectScrolledClipView(scroll.contentView)
            clips.swapAt(clips.count - 81, clips.count - 79)
            deliver(try pending(79, 82, fromEnd: true))
            deliver(try pending(0, 161, fromEnd: true))
            try expect(history.visibleEntries == Array(clips.suffix(160)),
                       "Moving a clip across the boundary must not create duplicate IDs")

            try begin()
            history.onPreviewSelectionChange = { _ in }
            try expect(history.selectContextTarget(at: 79), "Preview the last loaded result")
            try expect(history.moveQuickPreviewSelection(by: 1), "Preview asks for a new page")
            try pending(79, 82).reply(nil)
            try expect(!history.isPagingPreview && history.selectedEntries() == [rows[79]],
                       "A failed preview page keeps the original selection and allows a fresh arrow")
            try expect(history.moveQuickPreviewSelection(by: 1) && history.moveQuickPreviewSelection(by: 1)
                       && history.isPagingPreview && history.confirmQuickPreviewSelection(modifiers: []),
                       "The preview consumes Return while walking past its last available row")
            deliver(try pending(79, 82))
            try expect(!history.isPagingPreview && history.selectedEntries() == [rows[81]] && pastes.isEmpty,
                       "Preview arrows cross the page without confirming the old result")
            try begin()
            try expect(history.selectContextTarget(at: 79) && history.moveQuickPreviewSelection(by: 1),
                       "Wait for a preview page")
            let cancelledPreview = try pending(79, 82)
            history.onPreviewSelectionChange = nil
            deliver(cancelledPreview)
            try expect(cancelledPreview.token.isCancelled && history.selectedEntries() == [rows[79]],
                       "Closing the quick preview cancels its queued steps")

            // Scrolling to a boundary doesn't change which clip Space previews.
            // Navigate relative to that ID, even after its page has been evicted.
            try begin(longHistory)
            try expect(history.selectContextTarget(at: 52), "Select a middle row before End")
            try key(kVK_End, "\u{f72b}")
            deliver(try pending(0, 81, fromEnd: true))
            let tail = history.visibleEntries
            var lookups: [(Int64, Int, HistorySearchCancellation)] = []
            var sendPage: (((offset: Int, rows: [ClipSummary])?) -> Void)?
            history.onAnchoredPage = { _, anchor, limit, token, reply in
                lookups.append((anchor, limit, token))
                sendPage = reply
            }
            history.onPreviewSelectionChange = { _ in }
            try expect(history.moveQuickPreviewSelection(by: -1) && history.isPagingPreview,
                       "Locate the previewed clip instead of moving from the visible tail")
            try expect(history.confirmQuickPreviewSelection(modifiers: []) && pastes.isEmpty,
                       "Do not submit the old selection during a lookup")
            let stalePreviewPage = sendPage
            history.onPreviewSelectionChange = nil
            stalePreviewPage?((12, Array(clips[12...92])))
            try expect(lookups.first?.2.isCancelled == true && history.visibleEntries == tail,
                       "Closing the preview invalidates a late lookup")
            history.onPreviewSelectionChange = { _ in }
            try expect(history.moveQuickPreviewSelection(by: 1), "Try the lookup again")
            sendPage?((0, Array(clips[100...180])))
            try expect(!history.isPagingPreview && history.visibleEntries == tail &&
                       history.pasteContext?.ids == [clips[52].id] && pastes.isEmpty,
                       "A page without the anchor cannot replace the preview selection")
            try expect(history.moveQuickPreviewSelection(by: -1) && history.moveQuickPreviewSelection(by: -1)
                       && history.moveQuickPreviewSelection(by: 1) && history.isPagingPreview,
                       "Buffer preview arrows while locating a clip")
            sendPage?((12, Array(clips[12...92])))
            try expect(lookups.count == 3 && lookups.allSatisfy { $0.0 == clips[52].id && $0.1 == 81 }
                       && !history.isPagingPreview && history.panelSnapshot()?.pageOffset == 12
                       && history.selectedEntries() == [clips[51]] && history.previewRect(for: clips[51].id) != nil
                       && pastes.isEmpty && reads == 0, "Resume next to the preview, even in \(style)")
            try expect(history.confirmQuickPreviewSelection(modifiers: []) && pastes == [[clips[51]]],
                       "Return now submits exactly the newly previewed clip")
            history.onPreviewSelectionChange = nil
            for expired in [false, true] {
                try begin(longHistory)
                try expect(window.makeFirstResponder(style == .grid ? grid : table) && history.selectContextTarget(at: 49),
                           "Focus a range before scrolling it off-page")
                for _ in 0..<2 { try key(kVK_DownArrow, "\u{f701}", .shift) }
                let stride = style == .grid ? 2 : 1
                let lead = 49 + 2 * stride
                for edge in [79, 159, 239, 319, 399] {
                    scrollToEdge(top: false)
                    deliver(try pending(edge, 82))
                }
                try expect(!history.visibleEntries.contains(clips[lead]), "Evict both ends of the range")
                sendPage = nil
                try key(kVK_UpArrow, "\u{f700}", .shift)
                try key(kVK_Return, "\r")
                try expect(sendPage != nil && lookups.last?.0 == clips[lead].id && pastes.isEmpty,
                           "Locate the moving end of the off-page range before shrinking it")
                sendPage?(expired ? (0, []) : (10, Array(clips[10...90])))
                let expected = expired ? [] : [Array(clips[49...(49 + stride)])]
                try expect(pastes == expected && reads == 0,
                           "Never extend a displaced selection from a visible edge in \(style)")
            }
            history.onAnchoredPage = nil

            try begin()
            let preview = ClipPreview(entry: rows[79])
            preview.onNavigate = { [weak history] in history?.moveQuickPreviewSelection(by: $0) == true }
            history.onPreviewSelectionChange = { _ in }
            history.onPreviewKey = preview.handleResultKey
            let savedAction = history.onAction
            history.onAction = { [weak history] action, entries in
                guard case .preview = action, entries.isEmpty else { return }
                history?.onPreviewSelectionChange = nil
                history?.onPreviewKey = nil
                preview.close()
            }
            try expect(window.makeFirstResponder(style == .grid ? grid : table) && history.selectContextTarget(at: 79),
                       "Focus the last clip before a deferred preview step")
            try key(kVK_DownArrow, "\u{f701}")
            let boundary = try pending(79, 82)
            try expect(history.isPagingPreview, "The pending page belongs to the preview, even for a text item")
            try key(kVK_Escape, "\u{1b}")
            deliver(boundary)
            try expect(boundary.token.isCancelled && !history.isPagingPreview && window.isKeyWindow &&
                       history.selectedEntries() == [rows[79]] && history.onPreviewKey == nil && pastes.isEmpty,
                       "Escape closes a text preview and cannot move a row after a late page reply")
            history.onAction = savedAction

            try begin()
            try key(kVK_End, "\u{f72b}")
            try key(kVK_ANSI_2, "2", .command)
            let oldPage = try pending(0, 81, fromEnd: true)
            history.didCapture(1, hasPendingWrites: false)
            let refresh = try pending(0, 82)
            deliver(oldPage)
            refresh.reply(nil)
            try expect(oldPage.token.isCancelled && reads == 0 && pastes.isEmpty,
                       "New captures discard pending page commands without re-reading the page synchronously")
            let bottom = scroll.documentView!.bounds.maxY - scroll.contentView.bounds.height
            scroll.contentView.scroll(to: NSPoint(x: 0, y: bottom - 15))
            scroll.reflectScrolledClipView(scroll.contentView)
            deliver(try pending(0, 161))
            try expect(history.visibleEntries == Array(rows.prefix(160)), "Scrolling retries a failed refresh")

            try begin()
            try key(kVK_DownArrow, "\u{f701}")
            try key(kVK_ANSI_A, "a", .command)
            try key(kVK_Return, "\r")
            deliver(try pending(0, 10_001))
            try expect(pastes == [rows] && reads == 0, "Command-A and Return submit all pages once in \(style)")

            try begin()
            try expect(history.selectContextTarget(at: 3), "Prepare a reverse selection")
            try key(kVK_ANSI_P, "p", [.control, .shift])
            let chosen = [rows[3], rows[2]]
            try expect(history.selectedEntries() == chosen, "Remember selection order before leaving the page")
            try key(kVK_End, "\u{f72b}")
            deliver(try pending(0, 81, fromEnd: true))
            var version = 1
            var loadedIDs = [Int64]()
            var resolve: (([ClipSummary]?) -> Void)?
            var loadToken: HistorySearchCancellation?
            history.clipboardVersion = { version }
            history.onLoadSelection = { ids, token, reply in
                loadedIDs = ids
                loadToken = token
                resolve = reply
            }
            let single = history.onResolveEntry
            history.onResolveEntry = { _ in reads += 1; return nil }
            try key(kVK_Return, "\r")
            try expect(loadedIDs == chosen.map(\.id) && pastes.isEmpty && reads == 0,
                       "Resolve only selected off-page IDs in one request")
            version += 1
            resolve?(chosen)
            try expect(pastes.isEmpty, "A clipboard change invalidates off-page confirmation")
            try key(kVK_Return, "\r")
            guard let pendingPaste = resolve, let pasteToken = loadToken, let context = history.pasteContext,
                  let menu = history.entryMenu(at: 0, option: false) else {
                throw Failure(message: "Missing pending paste or off-page context menu")
            }
            try expect(pasteToken.isCancelled && loadToken?.isCancelled == false && history.pasteContext != context,
                       "A right click cancels the keyboard confirmation and starts a separate menu read in \(style)")
            resolve?(chosen)
            try expect(menu.item(withTitle: uiText("Copy %lld Items", Int64(chosen.count))) != nil,
                       "The context menu still resolves the original batch in \(style)")
            history.menuDidClose(menu)
            pendingPaste(chosen)
            try expect(pastes.isEmpty, "The earlier Return cannot paste after the menu closes in \(style)")
            try key(kVK_Return, "\r")
            resolve?(chosen)
            try expect(pastes == [Array(chosen.reversed())] && reads == 0 && requests.isEmpty,
                       "Confirm in display order without scanning unloaded pages")
            pastes.removeAll()
            try key(kVK_Return, "\r")
            resolve?([chosen[0]])
            try expect(history.pasteContext?.ids == [] && pastes.isEmpty,
                       "Never confirm a partial batch when an off-page clip expired")
            try begin()
            try key(kVK_End, "\u{f72b}")
            deliver(try pending(0, 81, fromEnd: true))
            try key(kVK_Return, "\r")
            try key(kVK_DownArrow, "\u{f701}")
            resolve?([rows[0]])
            try expect(loadToken?.isCancelled == true && pastes.isEmpty, "Moving selection cancels the old off-page paste")

            // The Item and File menus can validate multiple times per event.
            // Only executing a command may request the off-page clip again.
            try begin()
            try key(kVK_End, "\u{f72b}")
            deliver(try pending(0, 81, fromEnd: true))
            let titleItem = HistoryNavigationItem(.item(.editTitle))
            let editItem = HistoryNavigationItem(.item(.editText))
            let openItem = HistoryNavigationItem(.item(.open))
            let saveItem = EditingMenus.file().items[0]
            resolve = nil
            for _ in 0..<2 {
                try expect(history.validateMenuItem(titleItem) && titleItem.title == uiText("Add Title")
                           && history.validateMenuItem(editItem) && history.validateMenuItem(saveItem)
                           && !history.validateMenuItem(openItem), "Validate the original off-page text clip in \(style)")
            }
            try expect(reads == 0 && resolve == nil && requests.isEmpty,
                       "Validating the off-page Item and File menus never reads storage")
            let originalAction = history.onAction
            var actions: [(String, [ClipSummary])] = []
            history.onAction = { action, clips in
                switch action {
                case .rename: actions.append(("t", clips))
                case .edit: actions.append(("e", clips))
                case .saveFile: actions.append(("s", clips))
                default: actions.append(("unexpected", clips))
                }
            }
            for (code, letter) in [(kVK_ANSI_T, "t"), (kVK_ANSI_S, "s"), (kVK_ANSI_E, "e")] {
                resolve = nil
                try key(code, letter, .command)
                guard let reply = resolve, loadToken?.isCancelled == false, loadedIDs == [rows[0].id] else {
                    throw Failure(message: "Command-\(letter) must resolve the original off-page ID in \(style)")
                }
                try expect(actions.isEmpty && reads == 0, "Wait for the actual clip before performing Command-\(letter)")
                reply([rows[0]])
                reply([rows[0]])
                try expect(actions.count == 1 && actions.first?.0 == letter && actions.first?.1 == [rows[0]]
                           && requests.isEmpty && reads == 0, "Dispatch Command-\(letter) once on the original clip")
                actions.removeAll()
            }
            resolve = nil
            history.navigateFromMenu(titleItem)
            guard let rename = resolve, let renameToken = loadToken else {
                throw Failure(message: "The Item menu must resolve the off-page title target")
            }
            try key(kVK_DownArrow, "\u{f701}")
            rename([rows[0]])
            try expect(renameToken.isCancelled && actions.isEmpty && reads == 0,
                       "A later selection revokes an off-page title change")
            try begin()
            try key(kVK_End, "\u{f72b}")
            deliver(try pending(0, 81, fromEnd: true))
            resolve = nil
            history.saveSelection(saveItem)
            guard let save = resolve else { throw Failure(message: "The File menu must resolve the off-page save target") }
            save([])
            try expect(actions.isEmpty && history.pasteContext?.ids == [] && !history.validateMenuItem(saveItem)
                       && reads == 0, "An expired off-page clip cannot save the visible replacement")
            history.onAction = originalAction
            history.onResolveEntry = single
            history.clipboardVersion = nil
            history.onLoadSelection = nil

            try begin()
            try expect(history.selectContextTarget(at: 3), "Prepare a multi-page drag")
            try key(kVK_ANSI_P, "p", [.control, .shift])
            try key(kVK_End, "\u{f72b}")
            deliver(try pending(0, 81, fromEnd: true))
            try key(kVK_UpArrow, "\u{f700}", .shift)
            let dragged = Set(history.pasteContext?.ids ?? [])
            let loaded = style == .grid ? grid.selectionIndexPaths.map(\.item) : Array(table.selectedRowIndexes)
            try expect(dragged.contains(rows[3].id) && dragged.contains(rows[2].id)
                       && !loaded.isEmpty && dragged.count == loaded.count + 2,
                       "The selection must include two off-page rows in \(style)")
            var batches = [[Int64]]()
            history.onDragSelection = { ids in batches.append(ids); return NSPasteboardItem() }
            history.onDrag = { _ in reads += 1; return nil }
            let writers = loaded.sorted(by: >).compactMap { row -> NSPasteboardWriting? in
                if style == .grid {
                    return history.collectionView(grid, pasteboardWriterForItemAt: IndexPath(item: row, section: 0))
                }
                return history.tableView(table, pasteboardWriterForRow: row)
            }
            let expectedIDs = rows.map(\.id).filter { dragged.contains($0) }
            try expect(writers.count == 1 && batches == [expectedIDs] && reads == 0 && requests.isEmpty,
                       "Use one ordered drag for loaded and off-page clips in \(style)")
            history.onDragSelection = nil
            history.onDrag = nil

            try begin()
            try key(kVK_End, "\u{f72b}")
            try key(kVK_ANSI_2, "2", .command)
            try pending(0, 81, fromEnd: true).reply(nil)
            try key(kVK_Return, "\r")
            deliver(try pending(0, 81, fromEnd: true))
            try expect(pastes.isEmpty && reads == 0 && history.visibleEntries == Array(rows.suffix(80)),
                       "Retry only the failed page without also submitting the old candidate")

            func pendingDigit() throws -> Request {
                try begin()
                try key(kVK_End, "\u{f72b}")
                try key(kVK_ANSI_2, "2", .command)
                return try pending(0, 81, fromEnd: true)
            }
            let stale = try pendingDigit()
            search.stringValue = "replacement"
            history.controlTextDidChange(Notification(name: NSControl.textDidChangeNotification, object: search))
            try key(kVK_Return, "\r")
            let fresh = try pending(0, 81, text: "replacement")
            let matches = Array(rows[5...7])
            fresh.reply(matches)
            deliver(stale)
            try expect(stale.token.isCancelled && history.visibleEntries == matches && pastes == [[rows[5]]],
                       "Changing the query abandons the queued digit and the old page in \(style)")
            let blurred = try pendingDigit()
            window.orderOut(nil)
            try expect(!window.isKeyWindow, "Release the paging window's keyboard focus")
            history.reveal()
            deliver(blurred)
            try expect(window.isKeyWindow && pastes.isEmpty, "Restoring focus cannot revive a queued digit in \(style)")
            let closed = try pendingDigit()
            history.dismiss()
            deliver(closed)
            try expect(!history.isPresented && closed.token.isCancelled && pastes.isEmpty,
                       "Dismissing the picker abandons its pending page in \(style)")
        }
        print("PASS deferred paging, viewport and range selection, shifted boundaries, confirmation and cancellation")
        print("PASS bounded Select All, off-page menu anchor, changed rows and over-limit selection")
        print("PASS deferred history window reversal, stale prefetch cancellation and recovery after pruning")
        print("PASS off-page selection ordering, stale reads, partial expiry and explicit page retry")
        print("PASS off-page menu validation, deferred rename, save and edit, selection changes and expiry")
        print("PASS preview across pages, missing anchors and passive refresh recovery")
    }
}
