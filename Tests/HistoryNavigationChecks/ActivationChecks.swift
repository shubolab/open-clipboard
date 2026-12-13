import AppKit
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func candidatePoint(_ history: HistoryWindow, id: Int64) throws -> NSPoint {
        guard let root = history.window?.contentView else { throw Failure(message: "Missing history window") }
        root.layoutSubtreeIfNeeded()
        guard let rect = history.previewRect(for: id), rect.height > 1 else {
            throw Failure(message: "Missing visible candidate \(id)")
        }
        return root.convert(NSPoint(x: rect.midX, y: rect.midY), to: nil)
    }

    // Exercise the panel's event monitor and shared double-action handler
    // without posting mouse events to the desktop.
    static func clickCandidate(_ history: HistoryWindow, at point: NSPoint, count: Int,
                               modifiers: NSEvent.ModifierFlags = []) throws {
        guard let window = history.window else { throw Failure(message: "Missing candidate window") }
        for type in [NSEvent.EventType.leftMouseDown, .leftMouseUp] {
            guard let event = NSEvent.mouseEvent(with: type, location: point, modifierFlags: modifiers,
                timestamp: 0, windowNumber: window.windowNumber, context: nil, eventNumber: count,
                clickCount: count, pressure: type == .leftMouseDown ? 1 : 0) else {
                throw Failure(message: "Cannot construct candidate click")
            }
            try expect(history.handlePanelEvent(event) === event, "AppKit receives both clicks")
        }
    }

    static func checkCandidateActivation(rows: [ClipSummary]) throws {
        for style in HistoryPanelStyle.allCases {
            let history = HistoryWindow()
            let window = history.window!
            window.animationBehavior = .none
            window.ignoresMouseEvents = true
            window.alphaValue = 0
            var page = Array(rows.prefix(5))
            history.resolveStyle = { _ in style }
            history.onFilter = { _, _, _, _ in page }
            history.present(anchor: .centered, lists: [], startIn: .all)
            defer { history.dismiss() }
            let point = try candidatePoint(history, id: rows[1].id)
            var submissions: [[Int64]] = []
            var formats: [TextPasteFormat] = []
            history.onAction = { action, entries in
                submissions.append(entries.map(\.id))
                if case .pasteUsingTextFormat(let format) = action { formats.append(format) }
            }
            func click(_ count: Int, modifiers: NSEvent.ModifierFlags = []) throws {
                try clickCandidate(history, at: point, count: count, modifiers: modifiers)
            }
            func refresh() {
                history.refresh()
                window.contentView?.layoutSubtreeIfNeeded()
            }

            try click(1)
            page.insert(rows[5], at: 0)
            refresh()
            try click(2)
            history.activateCandidate(at: 1)
            try expect(submissions.isEmpty, "An insert between clicks cannot paste a replacement in \(style)")

            try click(1)
            try click(2)
            page.removeFirst()
            refresh()
            history.activateCandidate(at: 1)
            try expect(submissions.isEmpty, "Recheck identity when the double action fires in \(style)")

            try click(1)
            history.navigate(.today)
            window.contentView?.layoutSubtreeIfNeeded()
            try click(2)
            history.activateCandidate(at: 1)
            try expect(submissions.isEmpty, "The same ID in another collection needs a new click in \(style)")

            try click(1)
            history.beginClipDrag(at: 1, sequence: 1)
            history.endClipDrag(sequence: 1)
            try click(2)
            history.activateCandidate(at: 1)
            try clickCandidate(history, at: NSPoint(x: -12, y: -12), count: 1)
            try click(2)
            history.activateCandidate(at: 1)
            try expect(submissions.isEmpty, "A drag or blank click cannot begin an activation in \(style)")

            try click(1)
            page.append(rows[6])
            refresh()
            try click(2, modifiers: .option)
            history.activateCandidate(at: 1)
            history.activateCandidate(at: 1)
            try expect(submissions == [[rows[1].id]] && formats == [.plainText],
                       "Stable clips retain the format modifier and activate once in \(style)")

            // Exercise NSTableView.doubleAction and the grid's mouseDown as
            // well as the shared handler. AppKit may track a mouse-down in
            // a nested event loop, so enqueue its release before dispatch.
            func nativeClick(_ count: Int, at location: NSPoint) throws {
                let start = ProcessInfo.processInfo.systemUptime
                func event(_ type: NSEvent.EventType) throws -> NSEvent {
                    guard let event = NSEvent.mouseEvent(with: type, location: location, modifierFlags: [],
                        timestamp: start + (type == .leftMouseUp ? 0.01 : 0), windowNumber: window.windowNumber,
                        context: nil, eventNumber: count, clickCount: count, pressure: 1) else {
                        throw Failure(message: "Cannot construct native click")
                    }
                    return event
                }
                let down = try event(.leftMouseDown)
                NSApp.postEvent(try event(.leftMouseUp), atStart: true)
                NSApp.sendEvent(down)
                if let up = NSApp.nextEvent(matching: .leftMouseUp, until: .distantPast, inMode: .default, dequeue: true) {
                    NSApp.sendEvent(up)
                }
                RunLoop.main.run(until: Date(timeIntervalSinceNow: 0.06))
            }
            submissions.removeAll()
            let other = try candidatePoint(history, id: rows[2].id)
            for (position, id) in [(point, rows[1].id), (other, rows[2].id)] {
                try nativeClick(1, at: position)
                try nativeClick(2, at: position)
                try expect(submissions == [[id]], "A native double-click activates the intended clip once in \(style)")
                submissions.removeAll()
            }
            try nativeClick(1, at: point)
            page.insert(rows[5], at: 0)
            refresh()
            try nativeClick(2, at: point)
            try expect(submissions.isEmpty, "AppKit cannot activate a replacement in \(style)")
        }
        print("PASS double-click identity across capture, delayed dispatch, collection changes and drags")
    }
}
