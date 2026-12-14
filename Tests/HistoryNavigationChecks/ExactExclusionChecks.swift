import AppKit
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkExactExclusions() throws {
        try checkRuleContextMenu()
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        typealias Rule = ClipboardExclusionRule
        typealias Format = ClipboardRepresentation
        typealias Example = (entry: ClipSummary, draft: ClipDraft)
        func record(_ kind: ClipKind, _ formats: [[Format]], text: String? = nil) throws -> Example {
            let payload = ClipboardPayload(items: formats.map { .init(representations: $0) })
            let draft = ClipDraft(kind: kind, title: "Edited title", text: text, payload: payload)
            let id = try store.record(draft)
            guard let entry = try store.entry(for: id) else { throw Failure(message: "Missing exclusion fixture") }
            return (entry, draft)
        }
        func check(_ example: Example, _ pattern: String, _ action: Rule.Suggestion = .exactMatch) throws {
            guard let rule = try Rule.suggestion(action, for: example.entry, in: store),
                  let original = Rule.suggestion(action, for: example.entry, payload: example.draft.payload) else {
                throw Failure(message: "Missing exclusion suggestion for \(example.entry.kind) / \(action)")
            }
            try expect(rule.pattern == pattern && rule.hasSameCondition(as: original),
                       "Projected suggestions must preserve the original condition")
            try expect(ClipboardExclusionMatcher([rule]).excludes(example.draft),
                       "A suggestion must match a subsequent copy of the same data")
        }
        func reject(_ example: Example) throws {
            let rule = try Rule.suggestion(.exactMatch, for: example.entry, in: store)
            try expect(rule == nil, "Never offer a partial or stale exact match")
        }
        func string(_ text: String, _ type: String = "public.utf8-plain-text") -> Format {
            .init(type: type, data: Data(text.utf8))
        }

        let large = Data(repeating: 0x61, count: 1_048_577)
        let picture = Format(type: "public.tiff", data: large)
        let boundary = String(repeating: "剪", count: 341) + "!"
        try check(record(.richText, [[.init(type: "public.html", data: large), string(boundary), picture]],
                         text: boundary), boundary)
        try reject(record(.text, [[string(boundary + "!")]]))
        try reject(record(.text, [[string("first")], [.init(type: "public.utf8-plain-text", data: large),
                                                     string("<b>short</b>", "public.html")]]))
        try reject(record(.richText, [[string("first")], [.init(type: "public.html", data: large)]]))
        try reject(record(.richText, [[.init(type: "public.rtf", data: large), string("<b>short</b>", "public.html")]]))
        try reject(record(.richText, Array(repeating: [string("<p>item</p>", "public.html")], count: 17)))
        try reject(record(.richText, [[string("first")], [picture]]))
        try check(record(.richText, [[string("first")], [string("<p>第二项</p>", "public.html")], [string("")]],
                         text: "first\n第二项\n"), "first\n第二项\n")
        try check(record(.richText, [[string(#"{\rtf1\ansi hello}"#, "public.rtf")]], text: "hello"), "hello")

        let red = NSColor(srgbRed: 1, green: 0, blue: 0, alpha: 1)
        let bytes = try NSKeyedArchiver.archivedData(withRootObject: red, requiringSecureCoding: true)
        let color = Format(type: NSPasteboard.PasteboardType.color.rawValue, data: bytes)
        try check(record(.color, [[color, string("red")]], text: "#FF0000"), "#FF0000")
        try check(record(.text, [[color, string("red label")]], text: "red label"), "red label")

        let image = try record(.image, [[picture], [string("png", "public.png")]])
        try check(image, "public.png")
        try check(image, "public.image", .allImages)
        try check(record(.other, [[string("metadata", "org.example.private")]]), "org.example.private")
        let file = try record(.file, [[picture, string("file:///tmp/Folder/Report.csv", "public.file-url")],
                                      [string("file:///tmp/Other.json", "public.file-url")]])
        try check(file, "Report.csv")
        try check(file, ".csv", .fileExtension)
        try check(file, "/tmp/Folder/", .parentFolder)

        let one = "https://example.invalid/one", two = "https://example.invalid/two"
        let first = string(one, "public.url"), last = string(two, "public.url")
        try check(record(.link, [[first, string("label")]], text: "label\n\(one)"), one)
        let group = "A\n\(one)\nB\n\(two)"
        try check(record(.link, [[first, string("A"), picture], [last, string("B")]], text: group), group)
        let longName = String(repeating: "n", count: 9_000)
        let described = try record(.link, [[first, string(longName)], [last]], text: "Older excerpt")
        try reject(described)
        let preview = try ClipReference.readLinkForPreview(described.entry, in: store)
        try expect(preview.flatMap(LinkTitles.linkGroup(in:))?.links?.count == 2,
                   "A long description cannot prevent browsing the link group")
        try check(record(.link, [[first, string(longName), picture]], text: "\(longName)\n\(one)"), one)
        try reject(record(.link, [[first], [string("broken", "public.url")]]))
        try store.rename(image.entry.id, title: "Changed")
        try reject(image)
        let stale = try Rule.suggestion(.allImages, for: image.entry, in: store)
        try expect(stale == nil, "Check the current selection before suggesting a generic image rule")
        print("PASS bounded exact exclusions for plain, rich, image, color, file and grouped link records")
    }

    private static func checkRuleContextMenu() throws {
        let domain = "OpenClipboard.RuleMenu." + UUID().uuidString
        let defaults = UserDefaults(suiteName: domain)!
        defer { defaults.removePersistentDomain(forName: domain) }
        let preferences = AppPreferences(defaults: defaults)
        let rules = ["first", "second", "third"].map {
            ClipboardExclusionRule(field: .text, operation: .contains, pattern: $0)
        }
        try preferences.setContentExclusionRules(rules)
        let controller = ContentExclusionRulesWindowController(preferences: preferences)
        controller.refreshRules()
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        guard let window = controller.window, let root = window.contentView,
              let table = descendants(root).compactMap({ $0 as? NSTableView }).first else {
            throw Failure(message: "Missing content rules table")
        }
        window.ignoresMouseEvents = true
        window.alphaValue = 0
        window.orderBack(nil)
        defer { controller.window?.orderOut(nil) }
        root.layoutSubtreeIfNeeded()
        func click(_ point: NSPoint) throws -> NSMenu? {
            guard let event = NSEvent.mouseEvent(with: .rightMouseDown, location: table.convert(point, to: nil),
                modifierFlags: [], timestamp: 0, windowNumber: window.windowNumber, context: nil,
                eventNumber: 1, clickCount: 1, pressure: 1) else {
                throw Failure(message: "Missing rule context click")
            }
            return table.menu(for: event)
        }
        func menu(_ row: Int) throws -> NSMenu {
            let rect = table.rect(ofRow: row)
            guard let menu = try click(NSPoint(x: rect.midX, y: rect.midY)) else {
                throw Failure(message: "Missing rule context menu")
            }
            return menu
        }
        func perform(_ title: String, in menu: NSMenu) throws {
            let index = menu.indexOfItem(withTitle: settingsText(title))
            try expect(index >= 0, "Missing rule command " + title)
            menu.performActionForItem(at: index)
        }

        let first = try menu(0)
        let second = try menu(1)
        try expect(table.selectedRow == 1 && second.item(withTitle: settingsText("Edit Rule…"))?.action != nil,
                   "Right click selects a different rule and offers editing")
        try perform("Remove Rule", in: first)
        try perform("Disable Rule", in: second)
        var disabled = rules
        disabled[1].isEnabled = false
        try expect(preferences.contentExclusionRules == disabled && table.selectedRow == 1,
                   "Only the latest menu can toggle its own rule")

        if #available(macOS 15.0, *) {
            let anchor = (table as? NSViewContentSelectionInfo)?.selectionAnchorRect
            try expect(anchor == table.rect(ofRow: 1), "System keyboard menu anchors to the selected rule")
        }
        guard let key = NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: .control, timestamp: 0,
            windowNumber: window.windowNumber, context: nil, characters: "\r", charactersIgnoringModifiers: "\r",
            isARepeat: false, keyCode: 36), let keyboard = table.menu(for: key) else {
            throw Failure(message: "Missing keyboard rule menu")
        }
        try perform("Enable Rule", in: keyboard)
        try expect(preferences.contentExclusionRules == rules, "Keyboard menu re-enables the selected rule")
        let obsolete = try menu(1)
        let last = table.rect(ofRow: 2)
        let blank = try click(NSPoint(x: last.midX, y: last.maxY + 10))
        try perform("Remove Rule", in: obsolete)
        try expect(blank == nil && preferences.contentExclusionRules == rules && table.selectedRow == 1,
                   "Empty space cannot target a previously selected rule")
        let changedSelection = try menu(1)
        table.selectRowIndexes(IndexSet(integer: 0), byExtendingSelection: false)
        try perform("Remove Rule", in: changedSelection)
        try expect(preferences.contentExclusionRules == rules, "A menu cannot follow the selection to another rule")
        let reloaded = try menu(1)
        controller.refreshRules()
        try perform("Remove Rule", in: reloaded)
        try expect(preferences.contentExclusionRules == rules, "Reloading invalidates an open rule menu")
        let replaced = try menu(1)
        var imported = rules
        imported[0].pattern = "replacement"
        try preferences.setContentExclusionRules(imported)
        try perform("Disable Rule", in: replaced)
        try expect(preferences.contentExclusionRules == imported, "A stale menu must not overwrite an import")
        try perform("Remove Rule", in: menu(1))
        try expect(preferences.contentExclusionRules == [imported[0], imported[2]] && table.selectedRow == 1,
                   "Remove selects the following rule as the toolbar button does")
        table.deselectAll(nil)
        try expect(table.menu(for: key) == nil, "No keyboard menu without a selection")
        print("PASS content rule mouse and keyboard menus, stale actions and adjacent selection")
    }
}
