import AppKit
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkLastLine(_ hit: NSRange, in text: NSTextView, on surface: QuickPreviewSurface) throws {
        surface.layoutSubtreeIfNeeded()
        guard let toolbar = surface.subviews.compactMap({ $0 as? NSVisualEffectView }).first,
              let layout = text.layoutManager, let container = text.textContainer,
              PreviewTextMatches.activeRange(in: text) == hit else {
            throw Failure(message: "Missing the final preview match or its toolbar")
        }
        let glyphs = layout.glyphRange(forCharacterRange: hit, actualCharacterRange: nil)
        let origin = text.textContainerOrigin
        let line = layout.boundingRect(forGlyphRange: glyphs, in: container).offsetBy(dx: origin.x, dy: origin.y)
        let rect = text.convert(line, to: surface)
        try expect(!line.isEmpty && text.visibleRect.contains(line) && toolbar.frame.minY == 0 &&
                   rect.minY >= toolbar.frame.maxY,
                   "The entire last match must clear the visible toolbar: \(rect) vs \(toolbar.frame)")
        let point = surface.convert(NSPoint(x: rect.midX, y: rect.midY), to: surface.superview)
        let target = surface.hitTest(point)
        try expect(text.isSelectable && (target === text || target?.isDescendant(of: text) == true),
                   "Last-line clicks must reach the text view")
        text.setSelectedRange(hit)
        try expect(text.selectedRange() == hit, "The final match must remain selectable")
    }

    static func checkPreviewToolbarClearance() throws {
        let size = NSSize(width: 480, height: 320)
        let surface = QuickPreviewSurface(content: NSView(), size: size, actions: [NSButton()])
        let window = NSWindow(contentRect: surface.bounds, styleMask: .borderless, backing: .buffered, defer: true)
        window.contentView = surface
        defer { window.contentView = nil }
        let term = "last-match"
        let lines = String(repeating: "A line of preview text.\n", count: 260) + term
        func check(_ content: NSView, text: NSTextView) throws {
            surface.installContent(content)
            surface.layoutSubtreeIfNeeded()
            let hit = (text.string as NSString).range(of: term)
            let deadline = Date().addingTimeInterval(3)
            // Wait for the same deferred reveal used by a Space preview. Do
            // not scroll here, as that would mask a missing initial reveal.
            // The caption can already show a fraction of the last line. Let
            // AppKit run the initial scroll before checking the whole glyph.
            var installed = false
            DispatchQueue.main.async { installed = true }
            while (!installed || PreviewTextMatches.visibleMatch(in: text) != hit) && Date() < deadline {
                RunLoop.main.run(until: Date().addingTimeInterval(0.01))
            }
            try expect(PreviewTextMatches.visibleMatch(in: text) == hit, "Reveal the final match before selection")
            let frame = content.frame
            let visible = text.visibleRect
            text.setSelectedRange(hit)
            for type: NSEvent.EventType in [.mouseEntered, .mouseExited, .mouseEntered] {
                guard let event = NSEvent.enterExitEvent(with: type, location: .zero, modifierFlags: [], timestamp: 0,
                    windowNumber: window.windowNumber, context: nil, eventNumber: 0, trackingNumber: 0, userData: nil)
                else { throw Failure(message: "Missing preview tracking event") }
                if type == .mouseEntered { surface.mouseEntered(with: event) }
                else { surface.mouseExited(with: event) }
                surface.layoutSubtreeIfNeeded()
                try expect(content.frame == frame && text.visibleRect == visible && text.selectedRange() == hit,
                           "Hovering must not resize, scroll or deselect preview text")
            }
            surface.isSharing = true
            try checkLastLine(hit, in: text, on: surface)
            surface.isSharing = false
        }
        for rich in [false, true] {
            let scroll = rich ? AdaptiveRichTextView.scrollableTextView() : NSTextView.scrollableTextView()
            guard let text = scroll.documentView as? NSTextView else { throw Failure(message: "Missing preview text") }
            text.textContainerInset = NSSize(width: 14, height: 14)
            text.isEditable = false
            text.isSelectable = true
            if rich {
                guard let formatted = text as? AdaptiveRichTextView else {
                    throw Failure(message: "Missing rich text preview")
                }
                formatted.setPreview(NSAttributedString(string: lines, attributes: [
                    .font: NSFont.monospacedSystemFont(ofSize: 14, weight: .medium), .foregroundColor: NSColor.systemBlue
                ]))
            } else {
                text.font = .systemFont(ofSize: 14)
                text.string = lines
            }
            PreviewTextMatches.apply(term, to: text)
            try check(scroll, text: text)
        }

        // The address and color caption are scroll views nested in another
        // view. Exercise both at the narrow width of a preview beside a panel.
        window.setContentSize(NSSize(width: 280, height: 200))
        let link = "https://example.invalid/" + String(repeating: "a/b/c/", count: 220) + term
        guard let url = URL(string: link) else { throw Failure(message: "Missing long address fixture") }
        for isLink in [true, false] {
            let scroll = NSTextView.scrollableTextView()
            guard let text = scroll.documentView as? NSTextView else { throw Failure(message: "Missing nested text") }
            text.textContainerInset = NSSize(width: 14, height: 14)
            text.isEditable = false
            text.isSelectable = true
            text.font = .monospacedSystemFont(ofSize: 13, weight: .regular)
            text.string = isLink ? link : "#55CC55\n85, 204, 85\nsRGB\n" + term
            let content: NSView
            if isLink {
                let browsers = LinkClipPreview.Browsers(defaultBundleID: nil, safariURL: nil) { _, _ in }
                text.textStorage?.addAttribute(.link, value: url, range: NSRange(location: 0, length: link.utf16.count))
                content = LinkClipPreview(url: url, addressView: scroll, frame: surface.bounds, browsers: browsers)
            } else {
                content = ColorClipPreview(color: .init(red: 85, green: 204, blue: 85),
                                           caption: scroll, frame: surface.bounds)
            }
            PreviewTextMatches.apply(term, to: text)
            try check(content, text: text)
            try expect(scroll.convert(scroll.bounds, to: surface).minY >= 40 && scroll.bounds.height > 50,
                       "The entire nested text viewport stays clear of the toolbar at small heights")
        }
        window.setContentSize(size)

        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = try HistoryStore(url: directory.appendingPathComponent("paged-preview.sqlite"))
        let source = String(repeating: "Previous sections\n", count: 5_000) + lines
        let payload = ClipboardPayload(items: [.init(representations: [
            .init(type: "public.utf8-plain-text", data: Data(source.utf8))
        ])])
        let id = try store.record(.init(kind: .text, title: "Sections", text: source, payload: payload))
        guard let entry = try store.entry(for: id), let page = try store.textPreviewPage(for: entry, query: term),
              page.hasPrevious, !page.hasNext else { throw Failure(message: "Missing last preview section") }
        let paged = PagedTextPreview(frame: surface.bounds, entry: entry, page: page, store: store, query: term)
        defer { paged.close() }
        try check(paged, text: paged.textView)
        let image = NSImageView()
        surface.installContent(image)
        try expect(image.frame == surface.bounds, "Switching from paged text to an image restores the full surface")
        print("PASS final match above quick preview tools, hit testing, stable hover and full-height images")
    }

    static func checkWrappedPreview(store: HistoryStore, parent: NSWindow, anchor: NSRect) throws {
        func fixture(_ value: String, kind: ClipKind, query: String) throws -> ClipPreviewLoader.Content {
            let payload = ClipboardPayload(items: [.init(representations: [
                .init(type: "public.utf8-plain-text", data: Data(value.utf8))
            ])])
            let id = try store.record(.init(kind: kind, title: "Preview", text: value, payload: payload))
            guard let entry = try store.entry(for: id) else { throw Failure(message: "Missing preview fixture") }
            return .init(entry: entry, payload: payload, query: query)
        }
        let address = "https://example.invalid/" + String(repeating: "section/", count: 240) + "target"
        let link = try fixture(address, kind: .link, query: "target")
        let color = try fixture("#55CC55", kind: .color, query: "55")
        let preview = ClipPreview(entry: link.entry, loadsWebPagesAutomatically: false)
        defer { preview.close() }
        preview.update(link)
        preview.present(relativeTo: parent, rect: anchor)
        RunLoop.main.run(until: Date(timeIntervalSinceNow: 0.25))
        guard let surface = preview.popover?.contentViewController?.view as? QuickPreviewSurface,
              let web = surface.content as? LinkClipPreview, let text = web.addressTextView else {
            throw Failure(message: "Missing address in quick preview")
        }
        try expect(web.webView == nil && preview.handleResultFind(.validate), "Find is available on the offline address")
        surface.isSharing = true
        try checkLastLine((address as NSString).range(of: "target"), in: text, on: surface)
        surface.isSharing = false

        preview.update(color)
        RunLoop.main.run(until: Date(timeIntervalSinceNow: 0.10))
        guard let swatch = surface.content as? ColorClipPreview, let caption = swatch.captionTextView else {
            throw Failure(message: "Missing color caption in quick preview")
        }
        try expect(web.superview == nil && PreviewTextMatches.activeRange(in: caption) == NSRange(location: 1, length: 2)
                   && preview.handleResultFind(.move(backwards: false)), "Find moves within the new color caption")
        let last = NSRange(location: 5, length: 2)
        surface.isSharing = true
        try checkLastLine(last, in: caption, on: surface)
        surface.isSharing = false
        preview.pin()
        RunLoop.main.run(until: Date(timeIntervalSinceNow: 0.25))
        guard let pinned = preview.window else { throw Failure(message: "Missing pinned color") }
        try expect(pinned.contentView === swatch && swatch.frame.size == pinned.contentRect(forFrameRect: pinned.frame).size
                   && caption.selectedRange() == last && !preview.handleResultFind(.validate),
                   "Pinning restores the whole viewport, preserves the color selection and releases history Find")
        print("PASS nested link and color matches, toolbar clearance, selection and full-height pinned preview")
    }
}
