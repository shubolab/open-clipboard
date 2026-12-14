import AppKit
import Carbon
import ClipboardCore
import ImageIO
import UniformTypeIdentifiers
@testable import OpenClipboard

// Run with Scripts/check-history.sh --record-demo. Only the real history view
// is recorded. This executable never starts the clipboard service or a hot key.
@MainActor @main
struct RecordDemo {
    static func main() {
        do {
            try record()
        } catch {
            FileHandle.standardError.write(Data("Recording failed: \(error.localizedDescription)\n".utf8))
            exit(1)
        }
    }

    private static func record() throws {
        NSApplication.shared.setActivationPolicy(.prohibited)
        NSApp.appearance = NSAppearance(named: .aqua)
        let directory = Bundle.main.bundleURL.deletingLastPathComponent()
        let domain = "dev.openclipboard.recording.\(UUID().uuidString)"
        guard Bundle.main.bundleIdentifier == "dev.openclipboard.recording",
              let defaults = UserDefaults(suiteName: domain) else { throw CocoaError(.fileReadNoPermission) }
        defer { defaults.removePersistentDomain(forName: domain) }
        let preferences = AppPreferences(defaults: defaults)
        let store = try HistoryStore(url: directory.appendingPathComponent("demo.sqlite"))
        try preferences.installCollections(in: store)
        let ids = try seed(store)
        let codeID = ids[4]
        guard let payload = try store.payload(for: codeID), let code = RichTextPreview.excerpt(payload),
              code.string == ClipPresentation.plainText(payload) else { throw CocoaError(.fileReadCorruptFile) }

        let history = HistoryWindow()
        guard let window = history.window, let view = window.contentView else { throw CocoaError(.featureUnsupported) }
        window.ignoresMouseEvents = true
        window.alphaValue = 0
        window.setContentSize(HistoryPanelPlacement.panelDefaultSize(visibleHeight: 1_050))
        history.resolveStyle = { preferences.style(for: $0) }
        history.onStyleChange = { [weak history] style in
            if let history { preferences.setStyle(style, for: history.filter) }
        }
        history.onFilter = { filter, text, offset, limit in
            AppDelegate.query(filter, search: text, offset: offset, limit: limit, store: store)
        }
        let searchQueue = DispatchQueue(label: "dev.openclipboard.recording.search", qos: .userInitiated)
        history.onSearch = { query, offset, limit, fromEnd, cancellation, completion in
            searchQueue.async {
                let page = AppDelegate.query(query.filter, search: query.text, offset: offset, limit: limit,
                                             fromEnd: fromEnd, store: store, cancellation: cancellation)
                guard !cancellation.isCancelled else { return }
                DispatchQueue.main.async { completion(page) }
            }
        }
        history.onRichTextExcerpt = { $0.id == codeID ? code : nil }
        let decoder = HistoryThumbnailDecoder()
        var thumbnails = [Int64: NSImage]()
        history.onThumbnail = { thumbnails[$0.id] }
        history.onLoadThumbnail = { id in
            let image = await decoder.decode(id, in: store)
            thumbnails[id] = image
            return image
        }
        history.setLists(try store.lists(), layout: preferences.collectionLayout, order: preferences.sidebarOrder)
        history.navigate(.all)
        window.orderBack(nil)
        defer { window.orderOut(nil) }

        let delays = [1.10, 1.10, 1.45, 1.15, 1.10, 1.20, 0.65, 0.95, 0.65, 0.85, 1.10, 1.15, 0.55, 1.10, 0.65,
                      0.30, 0.25, 0.25, 0.25, 1.05, 0.70, 0.85, 1.35, 0.55]
        let url = directory.appendingPathComponent("history-panel.gif")
        guard let gif = CGImageDestinationCreateWithURL(url as CFURL, UTType.gif.identifier as CFString,
                                                       delays.count, nil) else { throw CocoaError(.fileWriteUnknown) }
        CGImageDestinationSetProperties(gif, [kCGImagePropertyGIFDictionary: [kCGImagePropertyGIFLoopCount: 0]] as CFDictionary)
        var frame = 0
        func capture(selection: Int) throws {
            view.layoutSubtreeIfNeeded()
            RunLoop.main.run(until: Date().addingTimeInterval(frame == 0 ? 0.7 : 0.32))
            // In a hidden window a search may not lay out new rows until
            // capture. Give their asynchronous source icons a drawing pass.
            view.layoutSubtreeIfNeeded()
            RunLoop.main.run(until: Date().addingTimeInterval(0.15))
            let selected = history.selectedEntries().first?.id
            guard !window.isKeyWindow, frame < delays.count, selected == ids[selection] else {
                let actual = selected.flatMap { ids.firstIndex(of: $0) }
                throw NSError(domain: "Demo", code: frame, userInfo: [NSLocalizedDescriptionKey:
                    "Frame \(frame) expected example \(selection), got \(actual ?? -1)"])
            }
            try autoreleasepool {
                view.layoutSubtreeIfNeeded()
                guard let bitmap = view.bitmapImageRepForCachingDisplay(in: view.bounds) else {
                    throw CocoaError(.fileWriteUnknown)
                }
                view.cacheDisplay(in: view.bounds, to: bitmap)
                guard let image = bitmap.cgImage else { throw CocoaError(.fileWriteUnknown) }
                if frame == 0 {
                    let still = directory.appendingPathComponent("history-panel.jpg")
                    guard let jpeg = bitmap.representation(using: .jpeg, properties: [.compressionFactor: 0.94])
                    else { throw CocoaError(.fileWriteUnknown) }
                    try jpeg.write(to: still, options: .atomic)
                }
                CGImageDestinationAddImage(gif, image, [kCGImagePropertyGIFDictionary: [
                    kCGImagePropertyGIFDelayTime: delays[frame]
                ]] as CFDictionary)
            }
            frame += 1
        }
        func key(_ code: Int, _ text: String, _ flags: NSEvent.ModifierFlags = []) throws {
            guard let event = NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: flags, timestamp: 0,
                windowNumber: window.windowNumber, context: nil, characters: text, charactersIgnoringModifiers: text,
                isARepeat: false, keyCode: UInt16(code)), history.handleKey(event) == nil
            else { throw CocoaError(.featureUnsupported) }
        }
        func layout(_ style: HistoryPanelStyle) throws {
            let menu = history.layoutMenu()
            let index = menu.indexOfItem(withTitle: style.title)
            guard index >= 0 else { throw CocoaError(.featureUnsupported) }
            menu.performActionForItem(at: index)
        }
        func sidebar(_ visible: Bool) throws {
            let menu = history.historyToolsMenu()
            let index = menu.indexOfItem(withTitle: uiText(visible ? "Show Collections Sidebar" : "Hide Collections Sidebar"))
            guard index >= 0 else { throw CocoaError(.featureUnsupported) }
            menu.performActionForItem(at: index)
            view.layoutSubtreeIfNeeded()
        }
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        let controls = descendants(view)
        guard let search = controls.compactMap({ $0 as? NSSearchField }).first,
              let list = controls.compactMap({ $0 as? NSTableView }).first(where: { $0.doubleAction != nil }),
              let scroll = list.enclosingScrollView else { throw CocoaError(.featureUnsupported) }
        try capture(selection: 0)
        let fullWidth = scroll.bounds.width
        try sidebar(true)
        try capture(selection: 0)
        guard scroll.bounds.width < fullWidth - 100 else { throw CocoaError(.featureUnsupported) }
        search.stringValue = "设计"
        history.controlTextDidChange(Notification(name: NSControl.textDidChangeNotification, object: search))
        history.updateCandidateModifiers(.command)
        try capture(selection: 0)
        guard history.visibleEntries.map(\.id) == [0, 2, 7, 18].map({ ids[$0] }),
              history.candidateShortcut(at: 1) == "⌘ 2" else { throw CocoaError(.fileReadCorruptFile) }
        history.updateCandidateModifiers([])
        try sidebar(false)
        guard scroll.bounds.width == fullWidth else { throw CocoaError(.featureUnsupported) }
        try capture(selection: 0)
        try key(kVK_ANSI_R, "r", .command)
        history.updateCandidateModifiers(.command)
        try capture(selection: 0)
        scroll.contentView.scroll(to: NSPoint(x: 0, y: 60))
        scroll.reflectScrolledClipView(scroll.contentView)
        guard history.candidateShortcut(at: 0) == nil, history.candidateShortcut(at: 1) == "⌘ 1"
        else { throw CocoaError(.featureUnsupported) }
        try capture(selection: 0)
        history.updateCandidateModifiers([])
        try key(kVK_DownArrow, "\u{f701}")
        try capture(selection: 1)
        try key(kVK_Tab, "\t", .control)
        try capture(selection: 1)
        try key(kVK_DownArrow, "\u{f701}")
        try capture(selection: 4)
        try key(kVK_Tab, "\t", .control)
        try capture(selection: 0)
        try key(kVK_Tab, "\t", .control)
        try capture(selection: 0)
        try key(kVK_Tab, "\t", .control)
        try capture(selection: 5)
        guard history.panelSnapshot()?.style == .grid, thumbnails.count == 8 else {
            throw CocoaError(.fileReadCorruptFile)
        }
        // Collection changes keep result focus. Each Down moves a complete
        // two-column row from the first image in the grid.
        try key(kVK_DownArrow, "\u{f701}")
        try capture(selection: 12)
        try key(kVK_DownArrow, "\u{f701}")
        history.updateCandidateModifiers(.command)
        try capture(selection: 14)
        history.updateCandidateModifiers([])
        try key(kVK_ANSI_R, "r", .command)
        try capture(selection: 0)

        for character in "swift" {
            search.stringValue.append(character)
            history.controlTextDidChange(Notification(name: NSControl.textDidChangeNotification, object: search))
            try capture(selection: 1)
        }
        try key(kVK_DownArrow, "\u{f701}")
        try capture(selection: 6)
        try key(kVK_DownArrow, "\u{f701}")
        try capture(selection: 9)
        try layout(.grid)
        try capture(selection: 1)
        try layout(.rich)
        try key(kVK_ANSI_R, "r", .command)
        try capture(selection: 0)
        guard frame == delays.count, CGImageDestinationFinalize(gif),
              let source = CGImageSourceCreateWithURL(url as CFURL, nil),
              CGImageSourceGetCount(source) == delays.count else { throw CocoaError(.fileWriteUnknown) }
        print("Recorded \(frame) frames from the native history window")
    }

    private static func seed(_ store: HistoryStore) throws -> [Int64] {
        let examples: [(String, String, ClipKind)] = [
            ("周五下午两点在咖啡馆碰面，记得把最新的设计稿带上。", "Notes", .text),
            ("https://developer.apple.com/swift/", "Safari", .link),
            ("本周的会议纪要整理好了，已经发到 Slack 的设计频道。", "mail", .text),
            ("#5B50DE", "DigitalColorMeter", .color),
            ("let title = \"Open Clipboard\"\nprint(title)", "TextEdit", .richText),
            ("海上日出", "Preview", .image),
            ("https://www.swift.org/", "Safari", .link),
            ("设计展 · Swiss Style", "Notes", .text),
            ("报销单已收到，谢谢！", "mail", .text),
            ("swift build -j 4", "Terminal", .text),
            ("明天的工作计划", "iCal", .text),
            ("晚霞", "Preview", .image), ("湖畔", "Preview", .image),
            ("云海", "Preview", .image), ("山谷", "Preview", .image),
            ("远山", "Preview", .image), ("沙丘", "Preview", .image),
            ("月光", "Preview", .image),
            ("Swift 速查表.pdf", "finder", .file)
        ]
        let today = Calendar.current.startOfDay(for: Date())
        var imageNumber = 0
        let drafts = try examples.enumerated().map { index, example -> ClipDraft in
            let (text, app, kind) = example
            let seconds = index < 6 ? 46200 - index * 240 : -index * 10800
            if kind == .file {
                let paths = ["会议笔记.txt", text, "设计稿.pdf"].map { "/Demo/资料/" + $0 }
                let items = paths.map { path -> ClipboardItem in
                    let url = URL(fileURLWithPath: path, isDirectory: false)
                    return .init(representations: [.init(type: "public.file-url", data: Data(url.absoluteString.utf8))])
                }
                return ClipDraft(kind: kind, title: "会议笔记.txt 等 3 个文件", text: paths.joined(separator: "\n"),
                                 sourceApp: "Finder", sourceBundleID: "com.apple.finder",
                                 payload: .init(items: items), createdAt: today.addingTimeInterval(Double(seconds)))
            }
            let type = kind == .link ? "public.url" : "public.utf8-plain-text"
            var formats = [ClipboardRepresentation(type: type, data: Data(text.utf8))]
            if kind == .image {
                formats = [.init(type: NSPasteboard.PasteboardType.png.rawValue, data: try landscape(imageNumber))]
                imageNumber += 1
            } else if kind == .richText {
                let html = """
                    <pre style="font-family: Menlo, monospace; font-size: 12pt; background: #10141C; color: #E6ECFF">\
                    <span style="color: #FF80BA; font-weight: bold">let</span><span style="color: #80DAFF"> title</span> = \
                    <span style="color: #FFB477">"Open Clipboard"</span><br>\
                    <span style="color: #67E8D4">print</span>(<span style="color: #80DAFF">title</span>)</pre>
                    """
                formats.insert(.init(type: NSPasteboard.PasteboardType.html.rawValue, data: Data(html.utf8)), at: 0)
            }
            return ClipDraft(kind: kind, title: text, text: kind == .image ? nil : text,
                             sourceApp: app, sourceBundleID: "com.apple.\(app)",
                             payload: .init(items: [.init(representations: formats)]),
                             createdAt: today.addingTimeInterval(Double(seconds)))
        }
        let ids = try store.recordBatch(drafts)
        try store.rename(ids[0], title: "设计评审")
        try store.rename(ids[6], title: "Swift 官网")
        try store.setPinned(true, entryIDs: [ids[1], ids[4]])
        return ids
    }

    // Small, self-contained PNG fixtures. They enter SQLite and the regular
    // thumbnail decoder, with no dependency on photos or the user's desktop.
    private static func landscape(_ index: Int) throws -> Data {
        let hues: [CGFloat] = [0.58, 0.98, 0.45, 0.68, 0.34, 0.54, 0.08, 0.64]
        let hue = hues[index]
        let size = NSSize(width: 220, height: 156)
        let image = NSImage(size: size, flipped: false) { rect in
            let sky = NSColor(calibratedHue: hue, saturation: 0.58, brightness: 0.94, alpha: 1)
            let light = NSColor(calibratedHue: 0.11, saturation: 0.28, brightness: 1, alpha: 1)
            NSGradient(starting: light, ending: sky)?.draw(in: rect, angle: 90)
            light.setFill()
            NSBezierPath(ovalIn: NSRect(x: 30 + index * 47 % 125, y: 77 + index * 13 % 32,
                                        width: 36, height: 36)).fill()
            for layer in 0...2 {
                NSColor(calibratedHue: hue, saturation: 0.52 + CGFloat(layer) * 0.14,
                        brightness: 0.78 - CGFloat(layer) * 0.20, alpha: 1).setFill()
                let ridge = NSBezierPath()
                ridge.move(to: .zero)
                for x in stride(from: 0, through: 220, by: 2) {
                    let phase = CGFloat(x) / 39 + CGFloat(index + 2 * layer)
                    let y = CGFloat(73 - 21 * layer) + 19 * sin(phase) + 6 * sin(2.4 * phase)
                    ridge.line(to: NSPoint(x: CGFloat(x), y: y))
                }
                ridge.line(to: NSPoint(x: rect.width, y: 0))
                ridge.fill()
            }
            return true
        }
        guard let cgImage = image.cgImage(forProposedRect: nil, context: nil, hints: nil),
              let png = NSBitmapImageRep(cgImage: cgImage).representation(using: .png, properties: [:])
        else { throw CocoaError(.fileWriteUnknown) }
        return png
    }
}
