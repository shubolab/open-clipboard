import AppKit
import Carbon
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkLinkPreviewBrowsers() throws {
        let link = URL(string: "https://example.invalid/page?q=one#two")!
        let safari = URL(fileURLWithPath: "/Applications/Fixture-Safari.app", isDirectory: true)
        var requests: [(URL, URL?)] = []
        func make(_ url: URL, defaultID: String, safariURL: URL?) -> LinkClipPreview {
            let browsers = LinkClipPreview.Browsers(defaultBundleID: defaultID, safariURL: safariURL) { url, app in
                requests.append((url, app))
            }
            return LinkClipPreview(url: url, addressView: NSView(), frame: NSRect(x: 0, y: 0, width: 600, height: 320),
                                   browsers: browsers)
        }
        func controls(_ preview: LinkClipPreview) throws -> (NSStackView, NSControl) {
            guard let header = preview.subviews.compactMap({ $0 as? NSStackView }).first,
                  let toolbar = header.arrangedSubviews.first as? NSStackView,
                  let browser = toolbar.arrangedSubviews.last as? NSControl,
                  browser.action == #selector(LinkClipPreview.openInBrowser) else {
                throw Failure(message: "Missing browser control in the link preview")
            }
            return (toolbar, browser)
        }

        let preview = make(link, defaultID: "dev.example.browser", safariURL: safari)
        let (toolbar, browser) = try controls(preview)
        guard let split = browser as? NSComboButton, split.style == .split, let menu = browser.menu else {
            throw Failure(message: "Safari should be available alongside the default browser")
        }
        func labels(_ control: NSAccessibilityProtocol) -> [String] {
            let children = (control.accessibilityChildren() ?? []).compactMap { $0 as? NSAccessibilityProtocol }
            if children.isEmpty { return [control.accessibilityLabel()].compactMap { $0 } }
            return children.flatMap(labels)
        }
        try expect(menu.items.map(\.title) == [uiText("Open in Safari")]
                   && labels(split) == [uiText("Open in Browser"), uiText("Open in Safari")],
                   "The default action and Safari alternative have distinct accessible names")
        let narrow = toolbar.arrangedSubviews.map { $0.intrinsicContentSize.width }.max()! + 30
        preview.setFrameSize(NSSize(width: narrow, height: 320))
        preview.layoutSubtreeIfNeeded()
        try expect(toolbar.orientation == .vertical, "The browser menu stays available in a narrow preview")
        preview.setFrameSize(NSSize(width: 600, height: 320))
        preview.layoutSubtreeIfNeeded()
        try expect(toolbar.orientation == .horizontal && requests.isEmpty && preview.webView == nil
                   && labels(split) == [uiText("Open in Browser"), uiText("Open in Safari")],
                   "Opening and resizing a preview must not launch or load the link")
        try expect(browser.sendAction(browser.action, to: browser.target), "Dispatch the default browser action")
        menu.performActionForItem(at: 0)
        try expect(requests.count == 2 && requests[0].0 == link && requests[0].1 == nil
                   && requests[1].0 == link && requests[1].1 == safari,
                   "Both user actions preserve the full URL and only the menu chooses Safari")
        preview.close()
        preview.openInBrowser()
        menu.performActionForItem(at: 0)
        try expect(requests.count == 2, "Stale preview actions cannot launch a browser")

        let http = URL(string: "http://example.invalid/")!
        for (defaultID, installed) in [("com.apple.Safari", true), ("dev.example.browser", false)] {
            let single = make(http, defaultID: defaultID, safariURL: installed ? safari : nil)
            let (_, control) = try controls(single)
            try expect(control is NSButton && control.sendAction(control.action, to: control.target)
                       && requests.last?.0 == http && requests.last?.1 == nil,
                       "Use only the default action when Safari is the default or unavailable")
            single.close()
        }
        for text in ["file:///tmp/a", "javascript:alert(1)", "mailto:a@example.invalid", "https:missing-host"] {
            try expect(LinkClipPreview.pageURL(from: text) == nil, "Only web URLs with hosts support link previews")
            guard let url = URL(string: text) else { continue }
            let invalid = make(url, defaultID: "dev.example.browser", safariURL: safari)
            let (_, control) = try controls(invalid)
            invalid.openInBrowser()
            control.menu?.performActionForItem(at: 0)
            try expect(!control.isEnabled && requests.count == 4,
                       "Both browser destinations reject non-web or hostless URLs")
            invalid.close()
        }
        print("PASS link preview default and Safari actions, narrow layout, accessibility and URL validation")
    }

    static func mixedTextFixture() -> (payload: ClipboardPayload, body: String) {
        let middle = String(repeating: "body", count: 1_500)
        let payload = ClipboardPayload(items: [
            .init(representations: [.init(type: "public.utf8-plain-text", data: Data("First".utf8))]),
            .init(representations: [.init(type: "public.html", data: Data("<p>\(middle)</p>".utf8))]),
            .init(representations: [.init(type: "public.html", data: Data("<b>Last</b>".utf8))])
        ])
        return (payload, "First\n\(middle)\nLast")
    }

    static func checkPreviewLoader() async throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        guard let canvas = CGContext(data: nil, width: 1920, height: 480, bitsPerComponent: 8, bytesPerRow: 7680,
                                     space: CGColorSpaceCreateDeviceRGB(),
                                     bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue),
              let image = canvas.makeImage(),
              let png = NSBitmapImageRep(cgImage: image).representation(using: .png, properties: [:]) else {
            throw Failure(message: "Missing test bitmap")
        }
        let draft = ClipDraft(kind: .image, title: "Wide image", payload: .init(items: [
            .init(representations: [.init(type: NSPasteboard.PasteboardType.png.rawValue, data: png)])
        ]))
        let id = try store.record(draft)
        let loader = ClipPreviewLoader()
        guard let loaded = try await loader.load(id, in: store), let thumbnail = loaded.image else {
            throw Failure(message: "Could not load the preview bitmap")
        }
        try expect(thumbnail.size == NSSize(width: 1600, height: 400) && loaded.payload.items.isEmpty,
                   "Send only a bounded preview to the UI, releasing the original bitmap")
        let pinned = ClipPreview(entry: loaded.entry, pinned: true)
        pinned.update(loaded)
        try expect(pinned.canUseContent && pinned.isPinned, "A pinned preview accepts the prepared image")
        pinned.present(relativeTo: nil)
        defer { pinned.close() }
        guard let imageView = pinned.window?.contentView?.subviews.compactMap({ $0 as? NSImageView }).first,
              let bitmap = imageView.image else {
            throw Failure(message: "Missing single-image preview")
        }
        let source = try HistoryStore(url: directory.appendingPathComponent("source.sqlite"))
        let sourceID = try source.record(draft)
        try source.rename(sourceID, title: "Imported panorama")
        let archive = directory.appendingPathComponent("title.ocarchive")
        try source.exportArchive(to: archive)
        let version = pinned.contentVersion
        try store.importArchive(from: archive)
        let writer = DispatchQueue(label: "test.preview-import")
        pinned.refreshTitleAfterImport(in: store, on: writer)
        await withCheckedContinuation { continuation in
            writer.async { DispatchQueue.main.async { continuation.resume() } }
        }
        try expect(pinned.entryID == id && pinned.title == "Imported panorama" && pinned.window?.title == pinned.title
                   && imageView.accessibilityLabel() == pinned.title && pinned.contentVersion == version && imageView.image === bitmap,
                   "An imported title updates an open preview without decoding or replacing the original bitmap")
        let renamed = try renamePreview(loaded.entry, to: "Wide panorama", in: store)
        pinned.applyRename(renamed)
        try expect(pinned.window?.title == renamed.title && imageView.accessibilityLabel() == renamed.title
                   && imageView.image === bitmap && imageView.window === pinned.window,
                   "Rename a pinned image and update its accessible name without replacing the bitmap")
        pinned.close()
        try store.delete(id)
        let removed = try await loader.load(id, in: store)
        try expect(removed == nil && !pinned.canUseContent, "A removed preview cannot be reloaded or copied")
        print("PASS background image preview sizing, payload release and removed item handling")
        try await checkFilePreviewRename(loader, store: store, directory: directory)
        try await checkPagedPreview(loader, store: store)
    }

    private static func renamePreview(_ entry: ClipSummary, to title: String, in store: HistoryStore) throws -> ClipSummary {
        try store.rename(entry.id, title: title)
        guard let renamed = try store.entry(for: entry.id) else { throw Failure(message: "Missing renamed clip") }
        return renamed
    }

    private static func checkFilePreviewRename(_ loader: ClipPreviewLoader, store: HistoryStore, directory: URL) async throws {
        let items = (1...51).map { index -> ClipboardItem in
            let url = directory.appendingPathComponent("fixture-\(index).txt", isDirectory: false)
            return .init(representations: [.init(type: "public.file-url", data: Data(url.absoluteString.utf8))])
        }
        let id = try store.record(.init(kind: .file, title: "Group", payload: .init(items: items)))
        let query = "fixture-50"
        guard let snapshot = try await loader.load(id, in: store, query: query) else {
            throw Failure(message: "Missing grouped preview snapshot")
        }
        let preview = ClipPreview(entry: snapshot.entry, pinned: true)
        defer { preview.close() }
        // Return a pre-rename snapshot deterministically, after both title writes.
        preview.load(snapshot.entry, in: store, using: loader, query: query) { controller, _ in
            controller.update(snapshot)
        }
        preview.applyRename(try renamePreview(snapshot.entry, to: "Early title", in: store))
        let latest = try renamePreview(snapshot.entry, to: "Latest title", in: store)
        preview.applyRename(latest)
        for _ in 0..<150 where preview.isLoading { try await Task.sleep(for: .milliseconds(10)) }
        preview.present(relativeTo: nil)
        guard let panel = preview.window, let view = panel.contentView as? FileClipPreview else {
            throw Failure(message: "Missing pinned group after renaming")
        }
        try expect(preview.entry == latest && panel.title == latest.title && preview.selectedFileIndex == 49,
                   "A late file read keeps the latest title and the original search hit")
        let version = preview.contentVersion
        try expect(view.moveSelection(by: 1) && preview.selectedFileIndex == 50, "Move to the second file page")
        let changed = try renamePreview(latest, to: "Last page", in: store)
        preview.applyRename(changed)
        try expect(panel.contentView === view && panel.title == changed.title && preview.selectedFileIndex == 50
                   && preview.contentVersion == version && preview.matches(latest, query: query)
                   && preview.matches(changed, query: query) && !preview.matches(changed, query: "fixture-1"),
                   "Neither a title write nor a stale row resets the selected file. A new query still reloads")
        print("PASS preview title updates, delayed snapshot, grouped file page and search changes")
    }

    private static func checkPagedPreview(_ loader: ClipPreviewLoader, store: HistoryStore) async throws {
        func wait(_ message: String, until ready: () -> Bool) async throws {
            for _ in 0..<180 {
                if ready() { return }
                try await Task.sleep(for: .milliseconds(15))
            }
            throw Failure(message: message)
        }
        func item(_ text: String) -> ClipboardItem {
            .init(representations: [.init(type: "public.utf8-plain-text", data: Data(text.utf8))])
        }
        let repeatPart = String(repeating: "z", count: 33_000)
        let repeatID = try store.record(.init(kind: .text, title: "Repeated",
            text: repeatPart + "\n" + repeatPart, payload: .init(items: [item(repeatPart), item(repeatPart)])))
        let repeated = try await loader.load(repeatID, in: store)
        try expect(repeated?.textPage?.count == 2, "Shared plist objects still need multiple preview sections")

        let first = "one\n" + String(repeating: "无匹配\n", count: 110_000)
        let tail = "two\n" + String(repeating: "three\n", count: 160)
        let payload = ClipboardPayload(items: [item(first), item(tail)])
        let id = try store.record(.init(kind: .text, title: "Sections", text: first + "\n" + tail, payload: payload))
        let query = "one two three"
        guard let content = try await loader.load(id, in: store, query: query),
              let page = content.textPage, page.index == 0, content.combinedText == nil, content.payload.items.isEmpty else {
            throw Failure(message: "Multi-item loader retained or flattened a large text")
        }
        let preview = ClipPreview(entry: content.entry, pinned: true)
        defer { preview.close() }
        preview.update(content)
        preview.present(relativeTo: nil)
        guard let panel = preview.window, let view = panel.contentView as? PagedTextPreview else {
            throw Failure(message: "No paged content in the pinned window")
        }
        func matchKey(_ backwards: Bool) throws {
            guard let event = NSEvent.keyEvent(with: .keyDown, location: .zero,
                 modifierFlags: backwards ? [.command, .shift] : .command, timestamp: ProcessInfo.processInfo.systemUptime,
                 windowNumber: panel.windowNumber, context: nil, characters: backwards ? "G" : "g",
                 charactersIgnoringModifiers: "g", isARepeat: false, keyCode: UInt16(kVK_ANSI_G)),
                  panel.performKeyEquivalent(with: event) else { throw Failure(message: "Pinned find key was ignored") }
        }
        func current(_ term: String, last: Bool = false) -> Bool {
            let body = view.textView.string as NSString
            let expected = body.range(of: term, options: last ? .backwards : [])
            return expected.location != NSNotFound && PreviewTextMatches.activeRange(in: view.textView) == expected
        }
        try store.touch(id)
        try store.setPinned(true, id: id)
        preview.applyRename(try renamePreview(content.entry, to: "Renamed", in: store))
        try matchKey(true)
        try await wait("Reverse wrap must reach a late hit beyond the highlight limit") {
            view.page.hasPrevious && current("three", last: true)
        }
        try expect(PreviewTextMatches.moveIfCached(in: view.textView, backwards: true) && !current("three", last: true)
                   && PreviewTextMatches.moveIfCached(in: view.textView, backwards: false) && current("three", last: true),
                   "A dense section should keep neighboring hits cached around the actual match")
        try matchKey(false)
        try matchKey(false)
        try await wait("Rapid find commands must return to the first hit of the last section") { current("two") }
        view.textView.setSelectedRange(NSRange(location: 0, length: 1))
        preview.applyRename(try renamePreview(content.entry, to: "Renamed again", in: store))
        try expect(panel.title == "Renamed again" && panel.contentView === view && current("two"),
                   "Renaming preserves the current text page and active match")
        try matchKey(false)
        try await wait("Local next match") { current("three") }
        try expect(view.textView.selectedRange() == NSRange(location: 0, length: 1), "The user's selection changed")
        let before = view.page.index
        try matchKey(true)
        try matchKey(true)
        view.move(by: -1)
        try await wait("Manual paging must supersede pending find requests") {
            view.page.index == before - 1 && !view.textView.string.isEmpty
        }
        try matchKey(false)
        preview.close()
        try await Task.sleep(for: .milliseconds(100))
        try expect(view.textView.string.isEmpty && !view.textView.isSelectable, "A late read repopulated the closed preview")
        let original = try store.payload(for: id)
        try expect(original == payload, "Navigating or renaming modified the original multi-item payload")
        print("PASS pinned multi-item preview, metadata changes, dense matches, repeat keys, paging and close cancellation")
    }

    private static func checkTextExport() throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = try HistoryStore(url: directory.appendingPathComponent("export.sqlite"))
        let mixed = mixedTextFixture()
        let id = try store.record(.init(kind: .richText, title: "Mixed", text: mixed.body, payload: mixed.payload))
        guard let mixedEntry = try store.entry(for: id) else { throw Failure(message: "Missing export fixture") }
        let share = try PreviewShareItem.prepare(entry: mixedEntry, payload: mixed.payload, keeping: [],
                                                stagingRoot: directory.appendingPathComponent("share"))
        defer { share.discardStagedFile() }
        try expect(share.urls.count == 1, "Multiple text items share one combined document")
        let shared = try String(contentsOf: share.urls[0], encoding: .utf8)
        try expect(shared == mixed.body, "Share every text item in clipboard order")
        let incomplete = ClipboardPayload(items: [mixed.payload.items[0], .init(representations: [])])
        let destination = directory.appendingPathComponent("snapshot.txt")
        try EditableClipText.saveText(mixed.payload, kind: mixedEntry.kind, to: destination)
        let exported = try String(contentsOf: destination, encoding: .utf8)
        try expect(exported == mixed.body, "Save Text exports the full body of a mixed selection")
        do {
            try EditableClipText.saveText(incomplete, kind: mixedEntry.kind, to: destination)
            throw Failure(message: "Incomplete text must not overwrite the destination")
        } catch ClipEditError.incompleteText {}
        let afterFailure = try String(contentsOf: destination, encoding: .utf8)
        try expect(afterFailure == mixed.body, "On failed conversion the previous text file is unchanged")
        do {
            let partial = try PreviewShareItem.prepare(entry: mixedEntry, payload: incomplete, keeping: [],
                                                       stagingRoot: directory.appendingPathComponent("share"))
            partial.discardStagedFile()
            throw Failure(message: "The share sheet must not export just the readable items")
        } catch PreviewShareError.unavailable {}
        print("PASS mixed plain text and HTML file export, share and refusal to overwrite with partial text")
    }

    static func checkQuickPreview() throws {
        try checkTextExport()
        try checkPreviewToolbarClearance()
        let large = NSSize(width: 2000, height: 1000)
        try expect(QuickPreviewSize.fitted(to: large) == NSSize(width: 800, height: 600),
                   "Default quick preview uses 40% by 60%")
        try expect(QuickPreviewSize.fitted(to: large, image: NSSize(width: 3000, height: 1500))
                    == NSSize(width: 1000, height: 500), "Large images fit without distortion")
        try expect(QuickPreviewSize.fitted(to: large, saved: NSSize(width: 2600, height: 1600))
                    == NSSize(width: 1800, height: 900), "Bound large saved sizes on another screen")
        try expect(QuickPreviewSize.fitted(to: NSSize(width: 640, height: 420), availableWidth: 300)
                    == NSSize(width: 300, height: 378), "Small screens override the minimum size")
        let name = "dev.openclipboard.preview-checks.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: name)!
        defer { defaults.removePersistentDomain(forName: name) }
        let settings = AppPreferences(defaults: defaults)
        settings.pinnedPreviewContentSize = large
        settings.quickPreviewContentSize = NSSize(width: 740, height: 480)
        let restored = AppPreferences(defaults: defaults)
        try expect(restored.pinnedPreviewContentSize == large && restored.quickPreviewContentSize?.height == 480,
                   "Quick and detached previews remember separate sizes")
        restored.quickPreviewContentSize = nil
        try expect(settings.quickPreviewContentSize == nil && settings.pinnedPreviewContentSize == large,
                   "Reset does not affect a pinned window")
        let first = NSView()
        let pin = NSButton(), copy = NSButton(), share = NSButton()
        let actions = [pin, copy, share]
        let surface = QuickPreviewSurface(content: first, size: large, actions: actions)
        func checkActions() throws {
            try expect(actions.allSatisfy { $0.refusesFirstResponder && $0.frame.size == NSSize(width: 32, height: 32) },
                       "Preview actions preserve keyboard focus and use 32-point targets")
            try expect(copy.frame.minX - pin.frame.maxX == 15 && share.frame.minX - copy.frame.maxX == 15 &&
                       share.convert(share.bounds, to: surface).maxX == surface.bounds.maxX - 20,
                       "Pin, Copy and Share stay right aligned with 15-point gaps")
        }
        surface.layoutSubtreeIfNeeded()
        try checkActions()
        try expect(first.frame == surface.bounds && surface.subviews.filter { $0.toolTip != nil }.count == 4,
                   "Quick preview covers its surface with four draggable edges")
        let second = NSView()
        surface.installContent(second)
        surface.setFrameSize(NSSize(width: 720, height: 415))
        surface.layoutSubtreeIfNeeded()
        try checkActions()
        try expect(first.superview == nil && second.frame == surface.bounds,
                   "Changing selection removes the old preview and resizes its replacement")
        surface.isSharing = true
        try expect(share.convert(share.bounds, to: surface).minY == 4,
                   "Keyboard sharing exposes the anchor before the system picker reads its position")
        print("PASS quick preview sizing, edge controls, independent preferences and content reuse")
        if ProcessInfo.processInfo.environment["OPEN_CLIPBOARD_CHECK_POPOVER"] == "1" {
            try checkPreviewPresentation()
        }
    }

    // A real popover needs a visible AppKit parent. Run only on an idle desktop.
    private static func checkPreviewPresentation() throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        for value in ["First fixture", "Second fixture", "Third fixture"] {
            _ = try store.record(ClipDraft(kind: .text, title: value, text: value,
                payload: .init(items: [.init(representations: [.init(type: "public.utf8-plain-text", data: Data(value.utf8))])])))
        }
        let entries = try store.entries()
        let mixed = mixedTextFixture()
        let mixedID = try store.record(.init(kind: .richText, title: "Mixed", text: mixed.body, payload: mixed.payload))
        guard let mixedEntry = try store.entry(for: mixedID) else { throw Failure(message: "Missing mixed text clip") }
        try expect(mixedEntry.text != mixed.body, "Exercise a multi-item body longer than its list excerpt")
        let history = HistoryWindow()
        let parent = history.window!
        history.onFilter = { _, _, _, _ in entries }
        history.navigate(.all)
        parent.setContentSize(NSSize(width: 360, height: 560))
        parent.center()
        parent.orderFront(nil)
        defer { parent.orderOut(nil) }
        parent.contentView?.layoutSubtreeIfNeeded()
        let anchor = history.previewRect(for: entries[0].id)!
        let next = history.previewRect(for: entries[1].id)!
        try expect(anchor != next && anchor.height == 80, "Anchor comes from the active card")
        func makePreview() throws -> ClipPreview {
            ClipPreview(entry: entries[0], payload: try store.payload(for: entries[0].id)!, loadsWebPagesAutomatically: false)
        }
        func settle() { RunLoop.main.run(until: Date(timeIntervalSinceNow: 0.25)) }
        var changes: [NSSize?] = []
        var pins = 0
        var closes = 0
        // AppKit temporarily retains delegates during action dispatch. Drain this event's
        // autoreleased references before asserting that our controller has no lasting owner.
        let released = try autoreleasepool { () throws -> () -> Bool in
            var preview: ClipPreview? = try makePreview()
            let released = { [weak preview] in preview == nil }
            preview?.onSaveQuickContentSize = { changes.append($0) }
            preview?.onClose = { _ in closes += 1 }
            preview?.onPin = { _ in pins += 1 }
            preview?.present(relativeTo: parent, rect: anchor)
            settle()
            guard let pop = preview?.popover, pop.isShown, let body = pop.contentViewController?.view as? QuickPreviewSurface,
                  let sourceWindow = body.window else { throw Failure(message: "Popover not shown") }
            try expect(pop.positioningRect == anchor && sourceWindow !== parent && preview?.window === sourceWindow,
                       "AppKit presents a popover anchored to the selected card")
            var navigated = 0
            var confirmed = 0
            preview?.onNavigate = { navigated += $0; return true }
            preview?.onConfirmSelection = { _ in confirmed += 1; return true }
            @MainActor func key(_ code: Int, _ text: String = "", modifiers: NSEvent.ModifierFlags = [],
                                repeating: Bool = false, characters: String? = nil) -> NSEvent {
                NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: modifiers, timestamp: 0,
                    windowNumber: sourceWindow.windowNumber, context: nil, characters: characters ?? text,
                    charactersIgnoringModifiers: text, isARepeat: repeating, keyCode: UInt16(code))!
            }
            try expect(preview?.handlePreviewKey(key(kVK_DownArrow)) == true && navigated == 1 &&
                       preview?.handlePreviewKey(key(kVK_Return)) == true && confirmed == 1, "Preview forwards navigation and Return")
            try expect(preview?.handlePreviewKey(key(kVK_Return, repeating: true)) == true && confirmed == 1,
                       "Holding Return never submits the preview twice")
            var shares = 0
            var anchorX: CGFloat?
            preview?.onShareClip = { _, anchor in
                shares += 1
                if let button = anchor as? NSButton { anchorX = button.convert(button.bounds, to: body).maxX }
            }
            // Option-K may be a dead key even though its unmodified character is K.
            let shareKey = key(kVK_ANSI_K, "k", modifiers: .option, characters: "")
            try expect(preview?.handlePreviewKey(shareKey) == true && shares == 1 && anchorX == body.bounds.maxX - 20,
                       "Option-K shares once from the rightmost toolbar button")
            _ = preview?.handlePreviewKey(key(kVK_ANSI_K, "k", modifiers: .option, repeating: true))
            preview?.isCurrentSelection = { _ in false }
            _ = preview?.handlePreviewKey(shareKey)
            preview?.isCurrentSelection = nil
            try expect(shares == 1, "Key repeats and stale selections cannot share a clip")
            let j = key(kVK_ANSI_J, "j"), k = key(kVK_ANSI_K, "k")
            preview?.isVimNavigationEnabled = { [weak history] in history?.vimNavigation == true }
            try expect(preview?.handlePreviewKey(j) == false && navigated == 1,
                       "Preview letters keep their native behavior by default")
            history.vimNavigation = true
            try expect(preview?.handlePreviewKey(j) == true && navigated == 2 &&
                       preview?.handlePreviewKey(k) == true && navigated == 1 &&
                       preview?.handlePreviewKey(key(kVK_ANSI_H, "h")) == false,
                       "J and K navigate a read-only preview while H stays available outside image groups")
            for modifier: NSEvent.ModifierFlags in [.command, .option, .control, .shift] {
                try expect(preview?.handlePreviewKey(key(kVK_ANSI_J, "j", modifiers: modifier)) == false && navigated == 1,
                           "Modified letters keep their native shortcuts")
            }
            let field = NSTextField(string: "")
            body.addSubview(field)
            try expect(sourceWindow.makeFirstResponder(field) && preview?.handlePreviewKey(j) == false && navigated == 1 &&
                       preview?.handlePreviewKey(shareKey) == false && shares == 1,
                       "Editing controls retain letter input")
            preview?.onShareClip = nil
            sourceWindow.makeFirstResponder(nil)
            field.removeFromSuperview()
            let old = body.content
            preview?.update(entry: entries[1], payload: try store.payload(for: entries[1].id)!)
            preview?.reposition(at: next)
            try expect(pop.positioningRect == next && body.content !== old && old.superview == nil && preview?.entryID == entries[1].id,
                       "Arrow navigation retargets the same popover")
            let changed = NSSize(width: 670, height: 470)
            preview?.resizeQuick(to: changed, finished: false)
            try expect(changes.isEmpty, "Live resize does not write preferences")
            preview?.resizeQuick(to: changed, finished: true)
            try expect(changes.count == 1 && changes[0] == pop.contentSize, "Persist the size on mouse up")
            preview?.resetQuickSize()
            try expect(changes.count == 2 && changes[1] == nil, "Reset removes the override")
            let limit = ClipPreviewLoader.Content.textPreviewLimit
            let largeText = ClipboardItem(representations: [
                .init(type: "public.utf8-plain-text", data: Data(repeating: 65, count: limit + 32))
            ])
            let large = ClipPreviewLoader.Content(entry: mixedEntry, payload: .init(items: [mixed.payload.items[0], largeText]))
            try expect(large.payload.items.isEmpty && large.combinedText?.utf8.count == limit + 1,
                       "Keep only the preview text and its truncation marker")
            preview?.update(large)
            let capped = (body.content as? NSScrollView)?.documentView as? NSTextView
            try expect(capped?.string.hasSuffix(NSLocalizedString("Preview truncated.", comment: "")) == true,
                       "An oversized preview clearly indicates truncation")
            preview?.update(.init(entry: mixedEntry, payload: mixed.payload, query: "Last"))
            settle()
            let text = (body.content as? NSScrollView)?.documentView as? NSTextView
            try expect(text?.string == mixed.body, "Quick preview includes every plain and HTML-only item")
            let finalHit = (mixed.body as NSString).range(of: "Last")
            guard let text else { throw Failure(message: "Missing text in live quick preview") }
            body.isSharing = true
            try checkLastLine(finalHit, in: text, on: body)
            body.isSharing = false
            let moved = body.content
            preview?.pin()
            settle()
            try expect(pins == 1 && !pop.isShown && preview?.isPinned == true && preview?.window?.isVisible == true
                       && preview?.window?.contentView === moved && text.string == mixed.body,
                       "Move the complete text into the pinned window")
            guard let pinned = preview?.window else { throw Failure(message: "Missing pinned preview") }
            try expect(moved.frame.size == pinned.contentRect(forFrameRect: pinned.frame).size &&
                       text.selectedRange() == finalHit, "Pinning restores the full viewport and keeps the selection")
            try expect(preview?.isVimNavigationEnabled == nil && preview?.handlePreviewKey(j) == false && navigated == 1,
                       "Pinning disconnects keyboard navigation from the history selection")
            preview?.close()
            preview?.close()
            preview = nil
            settle()
            return released
        }
        settle()
        try expect(closes == 1, "The close callback must run exactly once (received \(closes))")
        try expect(released(), "Closing releases the controller and event monitor exactly once")
        let dismissed = try makePreview()
        dismissed.onClose = { _ in closes += 1 }
        dismissed.present(relativeTo: parent, rect: anchor)
        settle()
        try expect(dismissed.popover?.isShown == true, "A new preview opens after pinning its predecessor")
        dismissed.popover?.performClose(nil)
        let deadline = Date.now.addingTimeInterval(2)
        while dismissed.popover != nil && Date.now < deadline { settle() }
        try expect(dismissed.popover == nil && dismissed.window == nil && closes == 2,
                   "AppKit-driven dismissal releases the preview (closed \(closes), shown \(dismissed.popover?.isShown == true))")
        print("PASS live preview anchoring, selection, keyboard, resize, pinning, close and deallocation")
        try checkWrappedPreview(store: store, parent: parent, anchor: anchor)
        try checkGridPreviewKeys(store: store, rows: entries)
        try checkPreviewFindMenu(store: store)
    }

    private static func checkPreviewFindMenu(store: HistoryStore) throws {
        let value = "one hit, another hit"
        let payload = ClipboardPayload(items: [.init(representations: [
            .init(type: "public.utf8-plain-text", data: Data(value.utf8))
        ])])
        let id = try store.record(.init(kind: .text, title: value, text: value, payload: payload))
        guard let entry = try store.entry(for: id) else { throw Failure(message: "Missing Find fixture") }
        let history = HistoryWindow()
        let window = history.window!
        window.alphaValue = 0
        window.ignoresMouseEvents = true
        history.onFilter = { _, _, _, _ in [entry] }
        history.present(anchor: .centered, lists: [], startIn: .all)
        defer { history.dismiss() }
        history.navigate(.all, search: "hit")
        let down = NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: [], timestamp: 0,
            windowNumber: window.windowNumber, context: nil, characters: "\u{f701}",
            charactersIgnoringModifiers: "\u{f701}", isARepeat: false, keyCode: UInt16(kVK_DownArrow))!
        _ = history.handleKey(down)
        let preview = ClipPreview(entry: entry)
        defer { preview.close() }
        history.onPreviewFind = { [weak preview] in preview?.handleResultFind($0) == true }
        let find = EditingMenus.edit().items.compactMap(\.submenu)[0]
        let show = find.items[0], replace = find.items[1], next = find.items[2], previous = find.items[3]
        func send(_ item: NSMenuItem) -> Bool { NSApp.sendAction(item.action!, to: nil, from: item) }
        preview.update(.init(entry: entry, payload: payload, query: history.previewQuery(for: entry)))
        find.update()
        try expect(!next.isEnabled && !previous.isEnabled, "An unpresented preview cannot claim Find")

        preview.present(relativeTo: window, rect: history.previewRect(for: id))
        RunLoop.main.run(until: Date(timeIntervalSinceNow: 0.25))
        guard let surface = preview.popover?.contentViewController?.view as? QuickPreviewSurface,
              let text = (surface.content as? NSScrollView)?.documentView as? NSTextView else {
            throw Failure(message: "Missing Find popover text")
        }
        let first = (value as NSString).range(of: "hit")
        let last = (value as NSString).range(of: "hit", options: .backwards)
        find.update()
        try expect(window.firstResponder is NSTableView && next.isEnabled && previous.isEnabled && !replace.isEnabled
                   && PreviewTextMatches.activeRange(in: text) == first, "Validating Find never advances the preview")
        try expect(send(next) && PreviewTextMatches.activeRange(in: text) == last && send(previous)
                   && PreviewTextMatches.activeRange(in: text) == first && window.firstResponder is NSTableView,
                   "Native Find commands move preview matches without leaving the results")
        preview.isCurrentSelection = { _ in false }
        find.update()
        try expect(!next.isEnabled && !previous.isEnabled && send(next) && PreviewTextMatches.activeRange(in: text) == first,
                   "Late Find actions cannot move a stale preview")
        preview.isCurrentSelection = nil
        try expect(send(show) && window.firstResponder is NSTextView && !history.validateMenuItem(next),
                   "Find focuses search and hands subsequent commands to the field editor")
        _ = history.handleKey(down)
        preview.update(.init(entry: entry, payload: payload, query: "title-only"))
        find.update()
        try expect(!previous.isEnabled && !next.isEnabled, "A short body with no matching text disables result Find")
        preview.close()
        try expect(!history.validateMenuItem(next), "A closed preview cannot claim result Find")
        print("PASS native Find menu navigation, validation, stale selection and search focus in a live popover")
    }

    private static func checkGridPreviewKeys(store: HistoryStore, rows: [ClipSummary]) throws {
        let payload = ClipboardPayload(items: try [36, 48, 64].map {
            ClipboardItem(representations: [try bitmap(width: $0, height: 32)])
        })
        let id = try store.record(.init(kind: .image, title: "Gallery", payload: payload))
        guard let first = try store.entry(for: id) else { throw Failure(message: "Missing gallery") }
        let history = HistoryWindow()
        let window = history.window!
        window.alphaValue = 0
        window.ignoresMouseEvents = true
        window.setContentSize(NSSize(width: 360, height: 560))
        history.resolveStyle = { _ in .grid }
        history.onFilter = { _, _, _, _ in [first] + rows }
        history.present(anchor: .centered, lists: [], startIn: .all)
        defer { history.dismiss() }
        let preview = ClipPreview(entry: first, payload: payload)
        defer { preview.close() }
        let textPayload = try store.payload(for: rows[0].id)!
        preview.isVimNavigationEnabled = { [weak history] in history?.vimNavigation == true }
        preview.onNavigate = { [weak history] step in history?.moveQuickPreviewSelection(by: step) ?? false }
        history.onAction = { [weak history] action, entries in
            guard case .preview = action, let history else { return }
            if entries.isEmpty {
                preview.close()
                history.onPreviewKey = nil
                history.onPreviewSelectionChange = nil
            } else {
                history.onPreviewSelectionChange = { [weak preview] entry in
                    guard let entry, preview?.entryID != entry.id else { return }
                    preview?.update(entry: entry, payload: entry.id == id ? payload : textPayload)
                }
                history.onPreviewKey = preview.handleResultKey
                preview.present(relativeTo: window, rect: history.previewRect(for: id))
            }
        }
        func press(_ code: Int, _ text: String, _ flags: NSEvent.ModifierFlags = []) throws {
            let event = NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: flags, timestamp: 0,
                windowNumber: window.windowNumber, context: nil, characters: text, charactersIgnoringModifiers: text,
                isARepeat: false, keyCode: UInt16(code))!
            try expect(history.handlePanelEvent(event) == nil, "Missing grid key \(code)")
        }
        try press(kVK_Space, " ")
        RunLoop.main.run(until: Date(timeIntervalSinceNow: 0.25))
        try expect(preview.popover?.isShown == true && window.firstResponder is NSCollectionView,
                   "The grid retains keyboard focus after previewing from empty search")
        try press(kVK_RightArrow, "\u{f703}")
        try expect(preview.selectedImagePage?.index == 1 && history.selectedEntries() == [first],
                   "Right moves one image, not one card")
        let renamed = try renamePreview(first, to: "Edited gallery title", in: store)
        let version = preview.contentVersion
        preview.applyRename(renamed)
        preview.applyRename(rows[0])
        try expect(preview.entry == renamed && preview.contentVersion == version && preview.matches(first, query: nil)
                   && preview.matches(renamed, query: nil) && !preview.matches(rows[0], query: nil)
                   && preview.selectedImagePage?.index == 1, "Quick gallery keeps its page across a title change")
        preview.isCurrentSelection = { _ in false }
        try press(kVK_RightArrow, "\u{f703}")
        try expect(preview.selectedImagePage?.index == 1 && history.selectedEntries() == [first],
                   "A stale preview cannot change pages or redirect the grid")
        preview.isCurrentSelection = nil
        try press(kVK_LeftArrow, "\u{f702}")
        try press(kVK_LeftArrow, "\u{f702}")
        try expect(preview.selectedImagePage?.index == 0 && history.selectedEntries() == [first],
                   "Image navigation stops at the beginning of the group")
        try press(kVK_DownArrow, "\u{f701}")
        try expect(history.selectedEntries() == [rows[0]], "Down advances one record while browsing the gallery")
        RunLoop.main.run(until: Date(timeIntervalSinceNow: 0.1))
        try expect(preview.entryID == rows[0].id && preview.selectedImagePage == nil,
                   "The next item replaces the image group with a text preview")
        try press(kVK_UpArrow, "\u{f700}")
        try expect(history.selectedEntries() == [first], "Up returns to the gallery after the text finishes loading")
        RunLoop.main.run(until: Date(timeIntervalSinceNow: 0.1))
        history.vimNavigation = true
        try press(kVK_ANSI_L, "l")
        try expect(preview.selectedImagePage?.index == 1 && history.filter == .all,
                   "Vim L pages the visible group while results have focus")
        preview.isCurrentSelection = { _ in false }
        try press(kVK_ANSI_H, "h")
        try expect(preview.selectedImagePage?.index == 1 && history.filter == .all,
                   "A stale group cannot redirect H into collection navigation")
        preview.isCurrentSelection = nil
        try press(kVK_ANSI_H, "h")
        try expect(preview.selectedImagePage?.index == 0, "H returns to the first image")
        history.vimNavigation = false
        try press(kVK_Escape, "\u{1b}")
        try expect(window.isKeyWindow && preview.window == nil && history.selectedEntries() == [first],
                   "Escape returns to the selected grid item")
        try press(kVK_RightArrow, "\u{f703}", .shift)
        try expect(history.selectedEntries() == [first, rows[0]], "Shift-Right extends the grid selection again")
        try press(kVK_Escape, "\u{1b}")
        try expect(!window.isVisible, "A second Escape dismisses the floating picker")
        print("PASS first grid preview, horizontal image paging, vertical clip navigation and two-stage Escape")
    }

    static func checkGroupedPreviewShare() throws {
        let manager = FileManager.default
        let root = manager.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        defer { try? manager.removeItem(at: root) }
        let store = try HistoryStore(url: root.appendingPathComponent("history.sqlite"))
        let staging = root.appendingPathComponent("share", isDirectory: true)
        func entry(_ kind: ClipKind, _ items: [ClipboardItem]) throws -> ClipSummary {
            let id = try store.record(.init(kind: kind, title: "../Album:Fixture", payload: .init(items: items)))
            guard let summary = try store.entry(for: id) else { throw Failure(message: "Missing share fixture") }
            return summary
        }
        func prepare(_ summary: ClipSummary, _ items: [ClipboardItem]) throws -> PreviewShareItem {
            try PreviewShareItem.prepare(entry: summary, payload: .init(items: items), keeping: [], stagingRoot: staging)
        }
        func reference(_ file: URL) -> ClipboardRepresentation {
            .init(type: NSPasteboard.PasteboardType.fileURL.rawValue, data: Data(file.absoluteString.utf8))
        }
        let first = root.appendingPathComponent("first.txt")
        let second = root.appendingPathComponent("second.txt")
        let lost = root.appendingPathComponent("lost.png")
        try Data("first".utf8).write(to: first)
        try Data("second".utf8).write(to: second)
        let paths = try PropertyListSerialization.data(fromPropertyList: [second.path, first.path],
                                                       format: .binary, options: 0)
        let legacy = ClipboardItem(representations: [.init(type: ClipPresentation.legacyFileType, data: paths)])
        let fileEntry = try entry(.file, [legacy])
        let originals = try prepare(fileEntry, [legacy])
        try expect(originals.urls == [second, first] && originals.stagingDirectory == nil,
                   "A legacy file list shares each original URL in order without staging")

        let jpeg = ClipboardRepresentation(type: "public.jpeg", data: Data([0xff, 0xd8, 1, 0xff, 0xd9]))
        let png = ClipboardRepresentation(type: "public.png", data: Data([0x89, 0x50, 0x4e, 0x47]))
        let pdf = ClipboardRepresentation(type: "com.adobe.pdf", data: Data("%PDF-1.7".utf8))
        let images = [ClipboardItem(representations: [jpeg]), .init(representations: [jpeg, png]),
                      .init(representations: [pdf]), .init(representations: [png])]
        let imageEntry = try entry(.image, images)
        let album = try prepare(imageEntry, images)
        let bytes = try album.urls.map { try Data(contentsOf: $0) }
        try expect(bytes == [jpeg.data, png.data, pdf.data, png.data] && album.urls[2].pathExtension == "pdf",
                   "Each item contributes one preferred representation in clipboard order, including PDFs")
        try expect(Set(album.urls).count == images.count && album.urls.allSatisfy {
            $0.deletingLastPathComponent() == album.stagingDirectory
        }, "All attachments have distinct names inside one private directory")
        album.discardStagedFile()

        let mixed = try prepare(fileEntry, [
            .init(representations: [reference(lost), png]),
            .init(representations: [reference(first), jpeg]),
            .init(representations: [reference(root.appendingPathComponent("lost.jpg")), jpeg]),
            legacy
        ])
        let mixedData = try mixed.urls.map { try Data(contentsOf: $0) }
        try expect(mixedData == [png.data, Data("first".utf8), jpeg.data, Data("second".utf8), Data("first".utf8)]
                   && mixed.urls[1] == first, "Missing files use only their own snapshots and existing originals win")
        mixed.discardStagedFile()
        try expect(manager.fileExists(atPath: first.path) && manager.fileExists(atPath: second.path),
                   "Share cleanup preserves all originals")
        let unavailable = ClipboardItem(representations: [reference(lost)])
        let missingPath = try PropertyListSerialization.data(fromPropertyList: [second.path, lost.path],
                                                             format: .binary, options: 0)
        let ambiguous = ClipboardItem(representations: [
            .init(type: ClipPresentation.legacyFileType, data: missingPath), png
        ])
        for items in [[images[0], unavailable, legacy], [images[0], ClipboardItem(representations: [])], [ambiguous]] {
            do {
                let partial = try prepare(fileEntry, items)
                partial.discardStagedFile()
                throw Failure(message: "A missing file or unsupported attachment must cancel the entire share")
            } catch PreviewShareError.incomplete {}
        }
        let block = Data(repeating: 1, count: PreviewShareItem.maximumBytes / 256 + 1)
        let repeated = ClipboardItem(representations: [.init(type: "public.png", data: block)])
        do {
            let oversized = try prepare(imageEntry, Array(repeating: repeated, count: 256))
            oversized.discardStagedFile()
            throw Failure(message: "The 32 MB limit applies to the entire group")
        } catch PreviewShareError.tooLarge {}
        try checkSelectiveSharing(store: store, root: root, staging: staging, legacy: legacy,
                                  ambiguous: ambiguous, png: png, pdf: pdf)
        let leftovers = try manager.contentsOfDirectory(atPath: staging.path)
        try expect(leftovers.isEmpty, "Successful and failed sharing leave no staged directories after cleanup")
        print("PASS grouped files, image and PDF sharing, snapshot matching, completeness, size limits and cleanup")
    }

    private static func checkSelectiveSharing(store: HistoryStore, root: URL, staging: URL,
                                              legacy: ClipboardItem, ambiguous: ClipboardItem,
                                              png: ClipboardRepresentation, pdf: ClipboardRepresentation) throws {
        func share(_ id: Int64) throws -> PreviewShareItem {
            try PreviewShareItem.prepare(entryID: id, in: store, keeping: [], stagingRoot: staging)
        }
        func record(_ kind: ClipKind, _ items: [ClipboardItem]) throws -> Int64 {
            try store.record(.init(kind: kind, title: "References", payload: .init(items: items)))
        }
        func file(_ url: URL, _ image: ClipboardRepresentation) -> ClipboardItem {
            .init(representations: [.init(type: "public.file-url", data: Data(url.absoluteString.utf8)), image])
        }

        // Reuse one input buffer. The streamed SQLite fixture stores each copy
        // separately, so the complete payload is larger than the sharing limit.
        let copies = 32
        let alternate = ClipboardRepresentation(type: "public.tiff",
            data: Data(repeating: 9, count: PreviewShareItem.maximumBytes / copies + 1))
        let addresses = (1...copies).map { "https://example.invalid/\($0)" }
        let links: [ClipboardItem] = addresses.map { address in
            .init(representations: [.init(type: "public.url", data: Data(address.utf8)), alternate])
        }
        let linkID = try record(.link, links)
        let size = try store.entry(for: linkID)?.byteCount ?? 0
        let bookmarks = try share(linkID)
        try expect(size > PreviewShareItem.maximumBytes && bookmarks.urls.map(\.absoluteString) == addresses
                   && bookmarks.sharingItems as? [String] == [addresses.joined(separator: "\n")]
                   && bookmarks.stagingDirectory == nil,
                   "A large browser icon must not prevent sharing a small group of URLs")

        let original = root.appendingPathComponent("original.tiff")
        try Data([1]).write(to: original)
        let missing = root.appendingPathComponent("missing.png")
        let files = Array(repeating: file(original, alternate), count: copies)
            + [file(missing, png), legacy, ClipboardItem(representations: [pdf])]
        let fileID = try record(.file, files)
        let group = try share(fileID)
        let groupData = try group.urls.suffix(4).map { try Data(contentsOf: $0) }
        try expect(group.urls.count == copies + 4 && group.urls.prefix(copies).allSatisfy { $0 == original }
                   && groupData == [png.data, Data("second".utf8), Data("first".utf8), pdf.data],
                   "Only missing images and image-only items need bytes, in their original group positions")
        group.discardStagedFile()

        try FileManager.default.removeItem(at: original)
        do {
            let oversized = try share(fileID)
            oversized.discardStagedFile()
            throw Failure(message: "When the originals vanish their snapshots must fit the total byte budget")
        } catch PreviewShareError.tooLarge {}
        let broken = try record(.file, [file(missing, png), ambiguous])
        do {
            let partial = try share(broken)
            partial.discardStagedFile()
            throw Failure(message: "Never pair one legacy image with multiple paths")
        } catch PreviewShareError.incomplete {}
        print("PASS selective sharing skips large alternatives and counts only required file snapshots")
    }
}
