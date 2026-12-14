import AppKit
import ClipboardCore
import ObjectiveC

/// Keep search decorations out of text storage, including the RTF copied from a preview.
@MainActor
enum PreviewTextMatches {
    private static var key: UInt8 = 0
    private static let highlight = NSColor(srgbRed: 1, green: 0.85, blue: 0.32, alpha: 1)
    private static let current = NSColor(srgbRed: 1, green: 0.59, blue: 0.17, alpha: 1)

    // Layout and Find must target the same text, including wrapped previews.
    // A link keeps the address around while a web page is displayed. Its
    // frame stays reserved, but Find only operates on an attached text view.
    static func textView(in content: NSView?) -> NSTextView? {
        switch content {
        case let scroll as NSScrollView: return scroll.documentView as? NSTextView
        case let page as PagedTextPreview: return page.textView
        case let link as LinkClipPreview: return link.addressTextView
        case let color as ColorClipPreview: return color.captionTextView
        default: return nil
        }
    }

    private final class State {
        let terms: [String]
        var hits: [NSRange] = []
        var index = 0
        var complete = false
        var task: Task<Void, Never>?

        init(_ terms: [String]) { self.terms = terms }
        deinit { task?.cancel() }
    }

    private static func state(in view: NSTextView) -> State? {
        objc_getAssociatedObject(view, &key) as? State
    }

    static func apply(_ query: String?, to view: NSTextView, reveal: Bool = true, focusedOn hit: NSRange? = nil) {
        if let previous = state(in: view) {
            previous.task?.cancel()
            clear(previous, in: view)
            objc_setAssociatedObject(view, &key, nil, .OBJC_ASSOCIATION_RETAIN_NONATOMIC)
        }
        guard let query, !query.isEmpty else { return }
        let terms = HistoryStore.searchTerms(query).prefix(16).map(String.init)
        guard !terms.isEmpty else { return }
        let state = State(terms)
        objc_setAssociatedObject(view, &key, state, .OBJC_ASSOCIATION_RETAIN_NONATOMIC)
        load(state, in: view, from: 0, backwards: false, reveal: reveal, focusedOn: hit)
    }

    static func preparation(in view: NSTextView) -> Task<Void, Never>? {
        state(in: view)?.task
    }

    static func activeRange(in view: NSTextView) -> NSRange? {
        guard let state = state(in: view), state.hits.indices.contains(state.index) else { return nil }
        return state.hits[state.index]
    }

    /// Only an in-memory neighbor is safe here. Wrapping must consider
    /// the remainder of the original text, including hits across page cuts.
    static func moveIfCached(in view: NSTextView, backwards: Bool) -> Bool {
        guard let state = state(in: view), state.task == nil,
              state.hits.indices.contains(state.index + (backwards ? -1 : 1)) else { return false }
        return move(in: view, backwards: backwards)
    }

    @discardableResult
    static func move(in view: NSTextView, backwards: Bool) -> Bool {
        guard let state = state(in: view) else { return false }
        if state.task != nil { return true }
        guard !state.hits.isEmpty else { return false }
        let old = state.hits[state.index]
        let next = state.index + (backwards ? -1 : 1)
        if !state.complete && !state.hits.indices.contains(next) {
            load(state, in: view, from: backwards ? old.location : NSMaxRange(old),
                 backwards: backwards, reveal: true)
            return true
        }
        state.index = (next + state.hits.count) % state.hits.count
        paint(old, in: view, active: false)
        let hit = state.hits[state.index]
        paint(hit, in: view, active: true)
        view.scrollRangeToVisible(hit)
        return true
    }

    static func refresh(in view: NSTextView) {
        guard let state = state(in: view) else { return }
        for (index, hit) in state.hits.enumerated() {
            paint(hit, in: view, active: index == state.index)
        }
    }

    static func visibleMatch(in view: NSTextView) -> NSRange? {
        guard let state = state(in: view), state.hits.indices.contains(state.index),
              let layout = view.layoutManager, let container = view.textContainer else { return nil }
        let hit = state.hits[state.index]
        let glyphs = layout.glyphRange(forCharacterRange: hit, actualCharacterRange: nil)
        let origin = view.textContainerOrigin
        let rect = layout.boundingRect(forGlyphRange: glyphs, in: container).offsetBy(dx: origin.x, dy: origin.y)
        return view.visibleRect.intersects(rect) ? hit : nil
    }

    private static func paint(_ hit: NSRange, in view: NSTextView, active: Bool) {
        view.layoutManager?.addTemporaryAttributes([.backgroundColor: active ? current : highlight,
                                                      .foregroundColor: NSColor.black], forCharacterRange: hit)
    }

    private static func clear(_ state: State, in view: NSTextView) {
        guard !state.hits.isEmpty, let layout = view.layoutManager else { return }
        let length = view.textStorage?.length ?? 0
        for hit in state.hits where NSMaxRange(hit) <= length {
            layout.removeTemporaryAttribute(.foregroundColor, forCharacterRange: hit)
            layout.removeTemporaryAttribute(.backgroundColor, forCharacterRange: hit)
        }
    }

    private static func load(_ state: State, in view: NSTextView, from start: Int, backwards: Bool,
                             reveal: Bool, focusedOn target: NSRange? = nil) {
        let text = view.string
        let terms = state.terms
        let finish: @MainActor ([NSRange]) -> Void = { [weak state, weak view] hits in
            guard let state, let view, Self.state(in: view) === state else { return }
            state.task = nil
            Self.clear(state, in: view)
            state.hits = hits
            state.complete = target == nil && !backwards && start == 0 && hits.count < limit
            guard !hits.isEmpty else { return }
            state.index = target.flatMap { hits.firstIndex(of: $0) } ?? (backwards ? hits.count - 1 : 0)
            Self.refresh(in: view)
            // The initial preview may still be waiting for its scroll view to be installed.
            if reveal {
                DispatchQueue.main.async { [weak view, weak state] in
                    guard let view, let state, Self.state(in: view) === state, !state.hits.isEmpty else { return }
                    view.scrollRangeToVisible(state.hits[state.index])
                }
            }
        }
        let search: @Sendable () -> [NSRange] = {
            guard let target, NSMaxRange(target) <= text.utf16.count else {
                return matches(text, terms: terms, from: start, backwards: backwards)
            }
            // Center the bounded cache on the actual hit. Repeated find keys
            // near the end of a dense section should not reopen SQLite.
            let left = matches(text, terms: terms, from: target.location, backwards: true,
                               maximum: limit / 2, wrap: false)
            let right = matches(text, terms: terms, from: NSMaxRange(target), backwards: false,
                                maximum: limit - left.count - 1, wrap: false)
            return left + [target] + right
        }
        if text.utf16.count * terms.count <= 16_384 {
            finish(search())
        } else {
            state.task = Task.detached(priority: .userInitiated) {
                let hits = search()
                if !Task.isCancelled { await finish(hits) }
            }
        }
    }

    // Limit both temporary layout attributes and the cost of a very common query.
    // Navigation loads the next window of hits only when it reaches this one's edge.
    nonisolated private static let limit = 128

    nonisolated private static func matches(_ text: String, terms: [String], from start: Int,
                                            backwards: Bool, maximum: Int = limit, wrap: Bool = true) -> [NSRange] {
        let source = text as NSString
        let locale = Locale(identifier: "en_US_POSIX")
        var options: NSString.CompareOptions = [.caseInsensitive, .diacriticInsensitive, .widthInsensitive]
        if backwards { options.insert(.backwards) }
        var edge = start
        var hits: [NSRange] = []
        // Keep one pending hit per term so a rare term is only scanned for once.
        var pending = [NSRange?](repeating: nil, count: terms.count)
        while hits.count < maximum {
            let scope = backwards ? NSRange(location: 0, length: edge)
                : NSRange(location: edge, length: source.length - edge)
            var best: NSRange?
            for i in terms.indices {
                if Task.isCancelled { return [] }
                if pending[i] == nil {
                    let hit = source.range(of: terms[i], options: options, range: scope, locale: locale)
                    pending[i] = hit.length > 0 ? source.rangeOfComposedCharacterSequences(for: hit) : hit
                }
                guard let hit = pending[i], hit.length > 0 else { continue }
                let distance = backwards ? edge - NSMaxRange(hit) : hit.location - edge
                let bestDistance = best.map { backwards ? edge - NSMaxRange($0) : $0.location - edge }
                if distance < (bestDistance ?? Int.max) || (distance == bestDistance && hit.length > (best?.length ?? 0)) {
                    best = hit
                }
            }
            guard let best else {
                let beginning = backwards ? source.length : 0
                guard wrap, hits.isEmpty, start != beginning else { break }
                return matches(text, terms: terms, from: beginning, backwards: backwards)
            }
            hits.append(best)
            edge = backwards ? best.location : NSMaxRange(best)
            for i in pending.indices {
                guard let hit = pending[i], hit.length > 0 else { continue }
                if backwards ? NSMaxRange(hit) > edge : hit.location < edge { pending[i] = nil }
            }
        }
        if backwards { hits.reverse() }
        return hits
    }
}
