import AppKit
import Carbon
import ClipboardCore
@testable import OpenClipboard

// Stand in for embedded preview content that consumes arrows instead of
// forwarding them up the responder chain to the panel.
private final class FilePreviewKeyReceiver: NSTextView {
    private(set) var received: [UInt16] = []

    override func keyDown(with event: NSEvent) {
        received.append(event.keyCode)
    }
}

extension HistoryNavigationChecks {
    static func checkFilePreviewPicker(in directory: URL) async throws {
        let urls = (0..<123).map { i in
            directory.appendingPathComponent("duplicate-name-\(i)/note.txt", isDirectory: false)
        }
        let items = urls.map {
            ClipboardItem(representations: [.init(type: "public.file-url", data: Data($0.absoluteString.utf8))])
        }
        let frame = NSRect(x: 0, y: 0, width: 320, height: 200)
        guard let files = FilePreviewGroup(payload: .init(items: items), query: "duplicate-name-100") else {
            throw Failure(message: "Missing paged file group")
        }
        let browser = FileClipPreview(frame: frame, files: files)
        defer { browser.close() }
        browser.layoutSubtreeIfNeeded()
        guard let picker = browser.subviews.compactMap({ $0 as? NSPopUpButton }).first,
              let controls = browser.subviews.compactMap({ $0 as? NSStackView }).first,
              let position = controls.arrangedSubviews.compactMap({ $0 as? NSTextField }).first else {
            throw Failure(message: "Missing file picker controls")
        }
        func button(_ key: String) throws -> NSButton {
            guard let button = controls.arrangedSubviews.compactMap({ $0 as? NSButton }).first(where: {
                $0.toolTip == uiText(key)
            }) else { throw Failure(message: "Missing \(key) control") }
            return button
        }
        let first = try button("First File"), last = try button("Last File")
        let previous = try button("Previous Page"), next = try button("Next Page")
        func check(_ index: Int) throws {
            let start = index / 50 * 50
            try expect(browser.selectedIndex == index && picker.selectedItem?.tag == index &&
                       picker.indexOfSelectedItem == index - start && picker.toolTip == urls[index].path &&
                       picker.itemArray.map(\.tag) == Array(start..<min(start + 50, urls.count)) &&
                       picker.selectedItem?.title.contains("duplicate-name-\(index)") == true &&
                       position.stringValue == "\(index + 1) / \(urls.count)",
                       "File menu, path, position and absolute index must track the same page")
        }
        try check(100)
        try checkFileDestinations(files, urls: urls)
        try expect(picker.frame.width > 60 && picker.frame.maxX < controls.frame.minX && controls.frame.maxX <= frame.width &&
                   picker.focusRingType == .exterior && first.focusRingType == .exterior,
                   "Keep the file picker and focusable controls separate at minimum width")
        try expect(!next.isEnabled && previous.isEnabled && last.isEnabled && picker.numberOfItems == 23,
                   "Start on the search match, materializing only its final partial page")
        try expect(browser.moveSelection(by: -1), "Left across a file page")
        try check(99)
        let middle = picker.item(at: 3)
        picker.selectItem(at: 3)
        picker.sendAction(picker.action, to: picker.target)
        try check(53)
        try expect(middle === picker.item(at: 3) && browser.moveSelection(by: 1),
                   "Selecting another file on the same page must reuse the menu")
        try check(54)
        previous.performClick(nil)
        try check(0)
        try expect(!first.isEnabled && !previous.isEnabled && browser.moveSelection(by: -1), "Stop at first file")
        try check(0)
        next.performClick(nil)
        try check(50)
        last.performClick(nil)
        try check(122)
        try expect(!last.isEnabled && browser.moveSelection(by: 1), "Stop at last file")
        try check(122)
        first.performClick(nil)
        try check(0)
        picker.selectItem(at: 49)
        picker.sendAction(picker.action, to: picker.target)
        try expect(browser.moveSelection(by: 1), "Right across a file page")
        try check(50)
        browser.close()
        last.performClick(nil)
        try check(50)
        guard let short = FilePreviewGroup(payload: .init(items: Array(items.prefix(2)))) else {
            throw Failure(message: "Missing duplicate file names")
        }
        let small = FileClipPreview(frame: frame, files: short)
        defer { small.close() }
        let compact = small.subviews.compactMap { $0 as? NSPopUpButton }.first
        try expect(compact?.itemTitles == urls.prefix(2).map(\.path), "Small groups disambiguate identical file names")
        print("PASS paged file menu, duplicate names, search position, arrow boundaries and first/last controls")
        try await checkDeferredFilePreview(in: directory)
    }

    private static func checkFileDestinations(_ files: FilePreviewGroup, urls: [URL]) throws {
        guard let menu = HistoryDestinationMenu(files: files, preferredIndex: nil),
              let earlier = menu.items.first?.submenu else { throw Failure(message: "Missing file pages") }
        try expect(menu.preferredItem?.tag == 100 && menu.preferredItem?.toolTip == urls[100].path &&
                   menu.numberOfItems == 24 && earlier.numberOfItems == 0,
                   "Open at the search match without constructing unrelated menu pages")
        menu.menuNeedsUpdate(earlier)
        guard let previous = earlier.items.last?.submenu else { throw Failure(message: "Missing previous file page") }
        menu.menuNeedsUpdate(previous)
        menu.menuNeedsUpdate(previous)
        try expect(earlier.numberOfItems == 2 && previous.items.map(\.tag) == Array(50..<100),
                   "Create page rows only once, in original order")
        previous.performActionForItem(at: 49)
        try expect(menu.selectedURL == urls[99], "Submenus must return the original path for duplicate names")
        let explicit = HistoryDestinationMenu(files: files, preferredIndex: 52)
        try expect(explicit?.preferredItem?.tag == 52 && explicit?.numberOfItems == 52,
                   "A changed preview position takes precedence over the initial search hit")
        let huge = "/" + String(repeating: "x", count: 4_096)
        let repeated = try PropertyListSerialization.data(fromPropertyList: Array(repeating: huge, count: 1_200),
                                                           format: .binary, options: 0)
        let legacy = ClipboardItem(representations: [.init(type: "NSFilenamesPboardType", data: repeated)])
        let payload = ClipboardPayload(items: [legacy])
        try expect(repeated.count < 100_000 && FilePreviewGroup(payload: payload) == nil,
                   "Avoid showing a partial file group when shared plist strings expand beyond the path budget")
        print("PASS file menus lazily expand later pages, preserve exact URLs and reject oversized legacy lists")
    }

    private static func checkDeferredFilePreview(in directory: URL) async throws {
        let store = try HistoryStore(url: directory.appendingPathComponent("file-snapshots.sqlite"))
        let first = try bitmap(width: 91, height: 160)
        let target = try bitmap(width: 180, height: 79)
        let alternate = ClipboardRepresentation(type: "public.tiff", data: Data(repeating: 7, count: 4_194_305))
        func missing(_ name: String, _ formats: [ClipboardRepresentation]) -> ClipboardItem {
            let path = directory.appendingPathComponent(name, isDirectory: false).absoluteString
            return .init(representations: [.init(type: "public.file-url", data: Data(path.utf8))] + formats)
        }
        let items = [missing("first.png", [first]), missing("Café４２.png", [alternate, target]), missing("third.png", [])]
        let id = try store.record(.init(kind: .file, title: "File snapshots", payload: .init(items: items)))
        guard let loaded = try await ClipPreviewLoader.shared.load(id, in: store, query: "cafe42"),
              let files = loaded.files else { throw Failure(message: "Missing deferred file group") }
        try expect(files.initialIndex == 1 && files.entries.map(\.hasSnapshot) == [true, true, false] &&
                   files.entries.allSatisfy { $0.retainedImage == nil } && loaded.payload.items.isEmpty,
                   "File previews must not hold the attachments of a large record in memory")
        let selected = try files.entries[1].readSnapshot()
        try expect(selected == target, "Read the search hit's snapshot, skipping its oversized TIFF and sibling")
        let cancelled = Task { @MainActor in try files.entries[0].readSnapshot() }
        cancelled.cancel()
        do {
            _ = try await cancelled.value
            throw Failure(message: "A cancelled request must not read any snapshot")
        } catch is CancellationError {}

        let preview = ClipPreview(entry: loaded.entry, pinned: true)
        defer { preview.close() }
        preview.update(loaded)
        preview.present(relativeTo: nil)
        guard let panel = preview.window, let view = panel.contentView as? FileClipPreview else {
            throw Failure(message: "Missing pinned file preview")
        }
        func arrow(_ code: Int, _ modifiers: NSEvent.ModifierFlags = []) -> NSEvent {
            let value = code == kVK_LeftArrow ? "\u{f702}" : "\u{f703}"
            return NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: modifiers.union([.numericPad, .function]),
                timestamp: ProcessInfo.processInfo.systemUptime, windowNumber: panel.windowNumber, context: nil,
                characters: value, charactersIgnoringModifiers: value, isARepeat: false, keyCode: UInt16(code))!
        }
        func children(_ root: NSView) -> [NSView] { root.subviews.flatMap { [$0] + children($0) } }
        func wait(_ label: String, for condition: ([NSView]) -> Bool) async throws {
            for _ in 0..<200 {
                if condition(children(view)) { return }
                try await Task.sleep(for: .milliseconds(10))
            }
            throw Failure(message: "Missing \(label) in pinned file preview")
        }
        func sizes(_ views: [NSView]) -> [NSSize] { views.compactMap { ($0 as? NSImageView)?.image?.size } }
        try await wait("search-selected snapshot") { sizes($0) == [NSSize(width: 180, height: 79)] }
        let receiver = FilePreviewKeyReceiver(frame: NSRect(x: 0, y: 0, width: 32, height: 24))
        view.addSubview(receiver)
        receiver.isEditable = true
        try expect(panel.makeFirstResponder(receiver), "Cannot focus the pinned preview's editor")
        panel.sendEvent(arrow(kVK_LeftArrow))
        try expect(receiver.received == [UInt16(kVK_LeftArrow)] && view.selectedIndex == 1,
                   "An editable first responder must keep plain arrow keys")
        receiver.isEditable = false
        receiver.isSelectable = true
        try expect(panel.makeFirstResponder(receiver), "Cannot focus the embedded file preview")
        for modifier: NSEvent.ModifierFlags in [.shift, .option, .control, .command] {
            let prior = receiver.received.count
            panel.sendEvent(arrow(kVK_LeftArrow, modifier))
            try expect(receiver.received.count == prior + 1 && view.selectedIndex == 1,
                       "A modified arrow must reach the first responder once")
        }
        let prior = receiver.received.count
        for (code, index) in [(kVK_LeftArrow, 0), (kVK_RightArrow, 1), (kVK_LeftArrow, 0)] {
            panel.sendEvent(arrow(code))
            try expect(view.selectedIndex == index && receiver.received.count == prior,
                       "Each pinned arrow must advance exactly once before the focused view consumes it")
        }
        receiver.removeFromSuperview()
        try await wait("first snapshot after cancellation") { sizes($0) == [NSSize(width: 91, height: 160)] }
        panel.sendEvent(arrow(kVK_RightArrow))
        try expect(view.selectedIndex == 1, "A right arrow must not skip the middle file")
        panel.sendEvent(arrow(kVK_RightArrow))
        try expect(view.selectedIndex == 2,
                   "Reach a file with no snapshot while the previous request is pending")
        try await wait("third file path") { views in
            sizes(views).isEmpty && views.contains { ($0 as? NSTextView)?.string.hasSuffix("/third.png") == true }
        }
        try store.delete(id)
        let expired = try files.entries[1].readSnapshot()
        panel.sendEvent(arrow(kVK_LeftArrow))
        try expect(expired == nil && view.selectedIndex == 1,
                   "A stale file reference must not recover deleted image bytes")
        try await wait("the deleted snapshot's path") { views in
            sizes(views).isEmpty && views.contains { ($0 as? NSTextView)?.string.hasSuffix("/Café４２.png") == true }
        }
        preview.update(entry: loaded.entry, payload: .init(items: [items[2]]))
        try expect(!panel.performKeyEquivalent(with: arrow(kVK_LeftArrow)) &&
                   !panel.performKeyEquivalent(with: arrow(kVK_RightArrow)), "One pinned file leaves arrows to AppKit")
        print("PASS deferred Finder snapshots, missing files, pinned arrows, cancellation and deletion")
    }
}
