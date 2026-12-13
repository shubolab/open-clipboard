import AppKit
@testable import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkSourcePicker() throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = try HistoryStore(url: directory.appendingPathComponent("sources.sqlite"))
        for (name, id) in [("Notes", "com.apple.Notes"), ("Notes", "org.example.notes"), ("文稿", "org.example.docs")] {
            let data = ClipboardRepresentation(type: "public.utf8-plain-text", data: Data(id.utf8))
            try store.record(ClipDraft(kind: .text, title: id, text: id, sourceApp: name, sourceBundleID: id,
                                       payload: .init(items: [.init(representations: [data])])))
        }
        let previous = SmartListRule(matchMode: .all, conditions: [.sourceApps(["org.example.removed"])])
        let editor = SmartListEditor(rule: previous, store: store)
        let window = NSPanel(contentRect: NSRect(x: 0, y: 0, width: 536, height: 280), styleMask: .titled,
                             backing: .buffered, defer: false)
        window.alphaValue = 0
        window.ignoresMouseEvents = true
        window.contentView = editor
        window.orderBack(nil)
        defer {
            if let sheet = window.attachedSheet { window.endSheet(sheet) }
            window.orderOut(nil)
        }
        func views(_ root: NSView) -> [NSView] { [root] + root.subviews.flatMap(views) }
        func button(_ title: String, in root: NSView) throws -> NSButton {
            guard let button = views(root).compactMap({ $0 as? NSButton }).first(where: { $0.title == settingsText(title) })
            else { throw Failure(message: "Missing source picker button \(title)") }
            return button
        }
        func waitFor(_ message: String, _ condition: () -> Bool) throws {
            let end = Date().addingTimeInterval(3)
            while !condition() && Date() < end { RunLoop.current.run(until: Date().addingTimeInterval(0.01)) }
            try expect(condition(), message)
        }
        let choose = try button("Choose Apps…", in: editor)
        func openPicker() throws -> (NSView, NSSearchField, NSTableView) {
            choose.sendAction(choose.action, to: choose.target)
            guard let sheet = window.attachedSheet, let root = sheet.contentView,
                  let search = views(root).compactMap({ $0 as? NSSearchField }).first,
                  let table = views(root).compactMap({ $0 as? NSTableView }).first
            else { throw Failure(message: "Source picker sheet did not open") }
            sheet.alphaValue = 0
            sheet.ignoresMouseEvents = true
            return (root, search, table)
        }
        let ready = DispatchSemaphore(value: 0), resume = DispatchSemaphore(value: 0)
        DispatchQueue.global(qos: .utility).async {
            store.synchronized {
                ready.signal()
                _ = resume.wait(timeout: .now() + 4)
            }
        }
        defer { resume.signal() }
        try expect(ready.wait(timeout: .now() + 2) == .success, "Lock the source picker fixture")
        let start = Date()
        let (root, search, table) = try openPicker()
        try expect(Date().timeIntervalSince(start) < 2 && table.numberOfRows == 1,
                   "A blocked reader must not delay the sheet or lose a manually entered ID")
        func filter(_ value: String) {
            search.stringValue = value
            search.delegate?.controlTextDidChange?(Notification(name: NSControl.textDidChangeNotification, object: search))
            root.layoutSubtreeIfNeeded()
        }
        func check(_ row: Int) throws -> NSButton {
            guard let cell = table.view(atColumn: 0, row: row, makeIfNecessary: true),
                  let check = views(cell).compactMap({ $0 as? NSButton }).first
            else { throw Failure(message: "Missing source app checkbox") }
            return check
        }
        let save = try button("Choose", in: root)
        try check(0).performClick(nil)
        try expect(!save.isEnabled, "A source condition needs at least one selected app")
        try check(0).performClick(nil)
        try expect(save.isEnabled, "Restoring a manual ID enables saving before the query returns")
        filter("NOTES")
        resume.signal()
        try waitFor("Keep typed search and distinguish two identically named apps") { table.numberOfRows == 2 }
        filter("org.example.no")
        try expect(table.numberOfRows == 1, "Find an app by partial bundle identifier")
        try check(0).performClick(nil)
        filter("文稿")
        try expect(table.numberOfRows == 1, "Find an app by localized name")
        guard let key = NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: [], timestamp: 1,
                windowNumber: table.window?.windowNumber ?? 0, context: nil, characters: " ",
                charactersIgnoringModifiers: " ", isARepeat: false, keyCode: 49)
        else { throw Failure(message: "Create space event") }
        table.selectRowIndexes([0], byExtendingSelection: false)
        table.keyDown(with: key)
        let checked = try check(0)
        try expect(checked.state == .on, "Toggle an application with Space")
        filter("missing query")
        try expect(table.numberOfRows == 0, "Empty search results have no stale rows")
        filter("")
        let states = try (0..<table.numberOfRows).map { try check($0).state }
        try expect(states.count == 4 && states.filter { $0 == .on }.count == 3, "Selections survive changes of filter")
        save.performClick(nil)
        try waitFor("Complete the source selection") { window.attachedSheet == nil }
        let saved = try editor.makeRule()
        try expect(saved.sourceBundleIDs == ["org.example.docs", "org.example.notes", "org.example.removed"],
                   "Save only checked IDs and retain the unavailable app")
        let list = try store.createList(name: "Sources", rule: saved)
        let rows = try store.entries(listID: list)
        try expect(Set(rows.compactMap(\.sourceBundleID)) == ["org.example.docs", "org.example.notes"],
                   "The smart list matches the chosen IDs, independent of display names")
        let (again, _, _) = try openPicker()
        try button("Cancel", in: again).performClick(nil)
        try waitFor("Cancel a source selection") { window.attachedSheet == nil }
        let afterCancel = try editor.makeRule()
        try expect(afterCancel == saved, "Cancel keeps the previous selection")
        print("PASS source application sheet, delayed metadata, search, multi-selection and smart list filtering")
    }
}
