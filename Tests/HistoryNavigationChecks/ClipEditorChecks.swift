import AppKit
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkClipEditor() throws {
        let limit = 1_048_576
        let temp = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: temp) }
        let store = try HistoryStore(url: temp.appendingPathComponent("fixture.sqlite"))
        let listID = try store.createList(name: "Edited")
        var saved: [Int64] = []
        func open(_ dialog: ClipboardDialog, active: Bool = false) -> ClipboardDialog {
            let window = dialog.window!
            window.alphaValue = 0
            window.ignoresMouseEvents = true
            window.animationBehavior = .none
            window.setFrameOrigin(NSPoint(x: -20_000, y: -20_000))
            if active { dialog.present(parent: nil) } else { window.orderBack(nil) }
            window.makeFirstResponder(window.initialFirstResponder)
            window.contentView?.layoutSubtreeIfNeeded()
            return dialog
        }
        func make(_ start: String = "", data: ClipboardRepresentation? = nil, max: Int? = nil,
                  original: ClipboardPayload? = nil) -> ClipboardDialog {
            let payload = original ?? data.map { ClipboardPayload(items: [.init(representations: [$0])]) }
            let source = EditableClipText(payload: payload, maximumBytes: limit, allowsHTMLFormatting: true)
            let dialog = HistoryDialogs.makeTextDialog(title: "Fixture", initial: start, source: source,
                                                        isExistingClip: payload != nil, maximumBytes: max ?? limit) { text, rich in
                let draft = AppDelegate.textDraft(text, formatted: rich, recognizesHexColors: true)
                saved += try store.recordCaptured([draft], listID: listID)
            }
            return open(dialog)
        }
        func descendants(_ view: NSView) -> [NSView] { [view] + view.subviews.flatMap(descendants) }
        func button(_ dialog: ClipboardDialog, _ key: String) throws -> NSButton {
            let controls = dialog.window?.toolbar?.items.compactMap(\.view).flatMap(descendants) ?? []
            guard let button = controls.compactMap({ $0 as? NSButton }).first(where: { $0.title == settingsText(key) })
            else { throw Failure(message: "Missing toolbar button \(key)") }
            return button
        }
        let fresh = make()
        let editor = fresh.window!.initialFirstResponder as! NSTextView
        let convert = try button(fresh, "Use Rich Text")
        let save = try button(fresh, "Save")
        try expect(fresh.window?.styleMask.contains(.resizable) == true && !editor.isRichText,
                   "Native resizable editor starts in plain text")
        editor.string = "#ABCDEF"
        editor.setSelectedRange(NSRange(location: 1, length: 3))
        convert.performClick(nil)
        try expect(editor.isRichText && editor.importsGraphics && convert.title == settingsText("Use Plain Text") &&
                   editor.selectedRange() == NSRange(location: 1, length: 3), "Switch to rich and keep selection")
        let fonts = try button(fresh, "Fonts…")
        try expect(!fonts.isHidden, "Rich mode exposes system fonts")
        fresh.window!.setContentSize(fresh.window!.contentMinSize)
        fresh.window!.contentView?.superview?.layoutSubtreeIfNeeded()
        let visible = fresh.window?.toolbar?.visibleItems?.compactMap(\.view).flatMap(descendants) ?? []
        try expect(visible.contains(save) && visible.contains(convert), "The narrowest editor shows both actions")
        editor.textStorage?.addAttributes([.font: NSFont.boldSystemFont(ofSize: 17), .foregroundColor: NSColor.red],
                                          range: editor.selectedRange())
        save.performClick(nil)
        guard saved.count == 1, let payload = try store.payload(for: saved[0]),
              let styled = EditableClipText(payload: payload, maximumBytes: limit).formattedText,
              let font = styled.attribute(.font, at: 1, effectiveRange: nil) as? NSFont,
              let color = styled.attribute(.foregroundColor, at: 1, effectiveRange: nil) as? NSColor
        else { throw Failure(message: "New rich clip did not persist") }
        let stored = try store.entries(listID: listID)
        try expect(stored.count == 1 && stored[0].kind == .richText && font.pointSize == 17 &&
                   NSFontManager.shared.traits(of: font).contains(.boldFontMask) &&
                   color.usingColorSpace(.deviceRGB)?.redComponent ?? 0 > 0.95 &&
                   ClipPresentation.plainText(payload) == "#ABCDEF", "Preserve rich format, plain fallback and group")

        let rich = NSMutableAttributedString(string: "🍎a", attributes: [.font: NSFont.boldSystemFont(ofSize: 18)])
        let file = FileWrapper(regularFileWithContents: Data("fixture".utf8))
        file.preferredFilename = "fixture.txt"
        rich.append(NSAttributedString(attachment: NSTextAttachment(fileWrapper: file)))
        rich.append(NSAttributedString(string: "b"))
        guard let source = EditableClipText.encode(rich) else { throw Failure(message: "Missing RTFD fixture") }
        let existing = make("🍎ab", data: source)
        let field = existing.window!.initialFirstResponder as! NSTextView
        field.setSelectedRange(NSRange(location: 4, length: 1))
        let toPlain = try button(existing, "Use Plain Text")
        field.undoManager?.removeAllActions()
        toPlain.performClick(nil)
        try expect(!field.isRichText && field.string == "🍎ab" && field.selectedRange() == NSRange(location: 3, length: 1)
                   && existing.confirmDiscard?() == true, "Remove attachment without moving the selected text")
        field.undoManager?.undo()
        try expect(field.isRichText && field.selectedRange() == NSRange(location: 4, length: 1) &&
                   field.attributedString().attribute(.attachment, at: 3, effectiveRange: nil) != nil &&
                   existing.confirmDiscard?() == false, "Undo recovers the rich clip with its attachment")
        field.undoManager?.redo()
        try expect(!field.isRichText && field.string == "🍎ab", "Redo conversion")
        existing.primaryButton.performClick(nil)
        let converted = try saved.last.flatMap { try store.payload(for: $0) }
        try expect(saved.count == 2 && converted?.items.first?.representations.map(\.type) ==
                   [NSPasteboard.PasteboardType.string.rawValue], "Plain conversion omits old formats")
        let invalid = ClipboardRepresentation(type: NSPasteboard.PasteboardType.rtfd.rawValue, data: Data())
        let locked = make("Fallback", data: invalid)
        let fallback = locked.window!.initialFirstResponder as! NSTextView
        try expect(!fallback.isEditable && locked.confirmDiscard?() == false,
                   "Undecodable formats stay read-only until explicitly converted")
        let unlock = try button(locked, "Convert to Plain Text")
        unlock.performClick(nil)
        try expect(fallback.isEditable && !fallback.isRichText && locked.confirmDiscard?() == true,
                   "Explicit conversion unlocks plain editing")
        fallback.undoManager?.undo()
        try expect(!fallback.isEditable && locked.confirmDiscard?() == false, "Undo restores the protected source")
        locked.primaryButton.performClick(nil)
        try expect(saved.count == 2, "Unmodified protected clips retain their original representation")
        print("PASS native editor toolbar, formatted new clip, RTFD conversion, selection, undo and redo")

        func wait(_ message: String, until decided: () -> Bool) throws {
            let end = Date().addingTimeInterval(4)
            while !decided() && Date() < end {
                RunLoop.main.run(until: Date().addingTimeInterval(0.01))
            }
            try expect(decided(), message)
        }
        func choose(_ key: String, in dialog: ClipboardDialog, until decided: () -> Bool) throws {
            let window = dialog.window!
            if window.attachedSheet == nil { window.performClose(nil) }
            guard let sheet = window.attachedSheet, let root = sheet.contentView else {
                throw Failure(message: "Closing changed text should prompt for a decision")
            }
            sheet.alphaValue = 0
            sheet.animationBehavior = .none
            let buttons = descendants(root).compactMap { $0 as? NSButton }
            let choices = ["Save", "Cancel", "Don’t Save"].map { settingsText($0) }
            guard choices.allSatisfy({ title in buttons.contains { $0.title == title } }),
                  let choice = buttons.first(where: { $0.title == settingsText(key) }) else {
                throw Failure(message: "Closing offers Save, Cancel and Don’t Save")
            }
            choice.performClick(nil)
            // Dismissing a sheet and running its save callback occur on
            // different turns of the main loop. Wait for the visible outcome.
            try wait("Close decision must finish: \(key)") { window.attachedSheet == nil && decided() }
        }

        let draft = make(max: 5)
        let view = draft.window!.initialFirstResponder as! NSTextView
        view.string = "Too long"
        try choose("Cancel", in: draft) { draft.window?.firstResponder === view }
        try expect(saved.count == 2 && draft.window!.isVisible && view.string == "Too long",
                   "Cancel returns to an intact draft")
        try choose("Save", in: draft) {
            descendants(draft.window!.contentView!).compactMap { $0 as? NSTextField }.contains {
                !$0.isHidden && $0.stringValue == settingsText("The edited clip exceeds the configured size limit.")
            }
        }
        try expect(saved.count == 2 && draft.window!.isVisible && draft.window?.firstResponder === view,
                   "Failed save leaves the oversized draft editable")
        view.string = "OK"
        try choose("Save", in: draft) { !draft.window!.isVisible }
        try expect(saved.count == 3 && !draft.window!.isVisible, "Save from the close sheet writes exactly once")
        let discarded = make()
        (discarded.window!.initialFirstResponder as! NSTextView).string = "Do not commit"
        try choose("Don’t Save", in: discarded) { !discarded.window!.isVisible }
        try expect(saved.count == 3 && !discarded.window!.isVisible, "Discard closes without writing")
        let unmodified = make()
        unmodified.window?.performClose(nil)
        try expect(unmodified.window?.attachedSheet == nil && unmodified.window?.isVisible == false,
                   "Unmodified windows close without prompting")
        print("PASS editor close sheet, cancel, failed save, retry and discard")

        var submissions: [String] = []
        var pending: CheckedContinuation<Void, Error>?
        let delayed = open(HistoryDialogs.makeTextDialog(
            title: "Delayed", initial: "", source: EditableClipText(payload: nil, maximumBytes: limit),
            isExistingClip: false, maximumBytes: limit
        ) { text, _ in
            submissions.append(text)
            try await withCheckedThrowingContinuation { pending = $0 }
        }, active: true)
        let window = delayed.window!
        let writing = window.initialFirstResponder as! NSTextView
        let format = try button(delayed, "Use Rich Text")
        let selection = NSRange(location: 1, length: 3)

        // Exercise only the local request lifecycle. No service registration,
        // replacement process or actual application termination is involved.
        var handoffs = 0
        var warnings: [String] = []
        let busy = uiText("Finish editing or saving your clips, then try changing crash recovery again.")
        guard let recovery = try BackgroundRecovery.start(in: temp, onHandoff: { handoffs += 1 }),
              recovery.isManualLaunch else { throw Failure(message: "Could not acquire the test instance lock") }
        recovery.onError = { warnings.append($0.localizedDescription) }
        func expectHandoffBlocked(_ message: String) throws {
            do {
                _ = try recovery.prepareManualLaunch()
                throw Failure(message: message)
            } catch let error where error.localizedDescription == busy {}
            try expect(!recovery.isTransitioning && handoffs == 0, message)
        }
        let sheet = NSPanel(contentRect: NSRect(x: 0, y: 0, width: 160, height: 80),
                            styleMask: [.titled], backing: .buffered, defer: false)
        sheet.alphaValue = 0
        sheet.animationBehavior = .none
        window.beginSheet(sheet)
        try expectHandoffBlocked("A sheet blocks handoff even when the editor is unchanged")
        window.endSheet(sheet)
        try wait("Editor sheet closes") { window.attachedSheet == nil }
        let request = try recovery.prepareManualLaunch()
        try expect(request.isValid && recovery.isTransitioning, "An unchanged editor allows the initial request")
        writing.string = "First draft"
        writing.setSelectedRange(selection)
        recovery.confirmManualLaunch(request)
        recovery.confirmManualLaunch(request)
        try expect(!request.isValid && !recovery.isTransitioning && handoffs == 0 && warnings == [busy] &&
                   window.isVisible && window.attachedSheet == nil && writing.string == "First draft" &&
                   writing.selectedRange() == selection && submissions.isEmpty,
                   "Editing before confirmation revokes the request once and keeps the draft untouched")
        try expectHandoffBlocked("Unsaved edits block the initial request")
        format.performClick(nil)
        try choose("Save", in: delayed) { pending != nil }
        try expectHandoffBlocked("Saving also blocks handoff")
        try expect(delayed.isSaving && !writing.isEditable && !format.isEnabled && !delayed.primaryButton.isEnabled &&
                   delayed.primaryButton.title == settingsText("Saving…") && window.undoManager == nil,
                   "Saving freezes editing, formatting, undo and resubmission")
        delayed.primaryButton.performClick(nil)
        format.performClick(nil)
        writing.undoManager?.undo()
        writing.cancelOperation(nil)
        delayed.finish()
        var replies: [Bool] = []
        let quit = ClipboardDialog.confirmEditorTermination { replies.append($0) }
        try expect(quit == .terminateLater && replies.isEmpty && submissions == ["First draft"] &&
                   window.isVisible && window.attachedSheet == nil && writing.isRichText && writing.string == "First draft",
                   "Quit waits for the pending save without allowing a second write or discarding the draft")
        pending?.resume(throwing: Failure(message: "Failed test write"))
        pending = nil
        try wait("A failed save cancels termination") { replies == [false] }
        let errors = descendants(window.contentView!).compactMap { $0 as? NSTextField }
        try expect(!delayed.isSaving && window.isVisible && window.firstResponder === writing && writing.isEditable &&
                   writing.selectedRange() == selection && writing.string == "First draft" && format.isEnabled &&
                   delayed.primaryButton.isEnabled && errors.contains { !$0.isHidden && $0.stringValue == "Failed test write" },
                   "Save failure restores the draft, selection, editing focus, actions and error")
        writing.undoManager?.undo()
        try expect(!writing.isRichText, "Save failure preserves the editor undo history")
        writing.string = "Revised draft"
        let retryQuit = ClipboardDialog.confirmEditorTermination { replies.append($0) }
        try expect(retryQuit == .terminateLater && window.attachedSheet != nil, "Quit prompts for the edited draft")
        try choose("Save", in: delayed) { pending != nil }
        try expect(window.isVisible && replies == [false] && submissions == ["First draft", "Revised draft"],
                   "Saving from the quit sheet waits for exactly one retry")
        pending?.resume()
        pending = nil
        try wait("Successful save dismisses the editor and completes quit") { !window.isVisible && replies == [false, true] }
        print("PASS pending editor write, undo protection, error recovery, retry and delayed quit")
        let retry = try recovery.prepareManualLaunch()
        recovery.confirmManualLaunch(request)
        try expect(retry.isValid && recovery.isTransitioning && handoffs == 0 && warnings == [busy],
                   "A stale confirmation cannot consume an explicit retry")
        recovery.confirmManualLaunch(retry)
        recovery.completeCleanExit()
        try expect(handoffs == 1 && retry.isValid, "A successful handoff leaves the token for the replacement")
        try retry.cancel()
        print("PASS recovery handoff during edits, attached sheets, saving, cancellation and retry")

        let mixed = mixedTextFixture()
        let combined = EditableClipText(payload: mixed.payload, maximumBytes: limit, allowsHTMLFormatting: true)
        let initial = try combined.initialText(for: mixed.payload, kind: .richText)
        let multi = make(initial, original: mixed.payload)
        let document = multi.window!.initialFirstResponder as! NSTextView
        try expect(!document.isEditable && document.string == mixed.body,
                   "Mixed items open intact and require explicit conversion")
        try button(multi, "Convert to Plain Text").performClick(nil)
        multi.primaryButton.performClick(nil)
        let output = try saved.last.flatMap { try store.payload(for: $0) }
        try expect(saved.count == 4 && output.flatMap(ClipPresentation.plainText) == mixed.body,
                   "Editing preserves HTML-only siblings and the end of a long body")
        let onlyHTML = ClipboardPayload(items: Array(mixed.payload.items.dropFirst()))
        let web = EditableClipText(payload: onlyHTML, maximumBytes: limit, allowsHTMLFormatting: true)
        let fullText = try web.initialText(for: onlyHTML, kind: .richText)
        try expect(fullText == String(mixed.body.dropFirst("First\n".count)),
                   "Multiple HTML-only items do not use the 4096-byte list excerpt")
        let missing = ClipboardPayload(items: [mixed.payload.items[0], .init(representations: [invalid])])
        let partial = EditableClipText(payload: missing, maximumBytes: limit, allowsHTMLFormatting: true)
        do {
            _ = try partial.initialText(for: missing, kind: .richText)
            throw Failure(message: "An unreadable sibling must prevent overwriting the original")
        } catch ClipEditError.incompleteText {}
        print("PASS complete multi-item plain conversion and protection against partial text edits")

        let composed = "caf\u{e9}"
        let decomposed = "cafe\u{301}"
        let plain = ClipboardRepresentation(type: NSPasteboard.PasteboardType.string.rawValue,
                                            data: Data(composed.utf8))
        let unicode = make(composed, data: plain)
        let unicodeField = unicode.window!.initialFirstResponder as! NSTextView
        unicodeField.string = decomposed
        unicode.primaryButton.performClick(nil)
        let written = try saved.last.flatMap { try store.payload(for: $0) }
        try expect(saved.count == 5 && written?.items.first?.representations.first?.data == Data(decomposed.utf8),
                   "Changing only the Unicode representation must still save the exact edited bytes")
        print("PASS plain text editor preserves Unicode normalization changes")
    }
}
