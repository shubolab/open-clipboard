import AppKit
import Carbon
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkQuickPreview() throws {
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
        let surface = QuickPreviewSurface(content: first, size: large, actions: [])
        surface.layoutSubtreeIfNeeded()
        try expect(first.frame == surface.bounds && surface.subviews.filter { $0.toolTip != nil }.count == 4,
                   "Quick preview covers its surface with four draggable edges")
        let second = NSView()
        surface.installContent(second)
        surface.setFrameSize(NSSize(width: 720, height: 415))
        surface.layoutSubtreeIfNeeded()
        try expect(first.superview == nil && second.frame == surface.bounds,
                   "Changing selection removes the old preview and resizes its replacement")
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
            @MainActor func key(_ code: Int) -> NSEvent {
                NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: [], timestamp: 0,
                    windowNumber: sourceWindow.windowNumber, context: nil, characters: "", charactersIgnoringModifiers: "",
                    isARepeat: false, keyCode: UInt16(code))!
            }
            try expect(preview?.handlePreviewKey(key(kVK_DownArrow)) == true && navigated == 1 &&
                       preview?.handlePreviewKey(key(kVK_Return)) == true && confirmed == 1, "Preview forwards navigation and Return")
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
            let moved = body.content
            preview?.pin()
            settle()
            try expect(pins == 1 && !pop.isShown && preview?.isPinned == true && preview?.window?.isVisible == true
                       && preview?.window?.contentView === moved, "Move the existing view into the pinned window")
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
    }
}
