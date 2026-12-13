import AppKit
import Carbon
import ClipboardCore
import PDFKit
@testable import OpenClipboard

@MainActor
extension HistoryNavigationChecks {
    static func checkImageEditPicker() async throws {
        let frame = NSRect(x: 0, y: 0, width: 440, height: 320)
        guard let bitmap = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: 32, pixelsHigh: 24, bitsPerSample: 8,
                                             samplesPerPixel: 4, hasAlpha: true, isPlanar: false,
                                             colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0),
              let bytes = bitmap.representation(using: .png, properties: [:]) else {
            throw Failure(message: "Cannot generate an image for the edit picker")
        }
        let image = ClipboardRepresentation(type: NSPasteboard.PasteboardType.png.rawValue, data: bytes)
        let pdf = ClipboardRepresentation(type: NSPasteboard.PasteboardType.pdf.rawValue,
                                           data: NSView(frame: frame).dataWithPDF(inside: frame))
        let group = ClipPreviewLoader.ImageGroup.embedded([image, pdf, nil, image])
        @MainActor func children(_ view: NSView) -> [NSView] {
            view.subviews.flatMap { [$0] + children($0) }
        }
        @MainActor func wait(_ label: String, _ condition: () -> Bool) async throws {
            for _ in 0..<300 {
                if condition() { return }
                try await Task.sleep(for: .milliseconds(10))
            }
            throw Failure(message: "Image picker did not display \(label)")
        }

        let preview = ImageGroupPreview(frame: frame, group: group, initialIndex: 3)
        try expect(preview.selectedIndex == 3 && preview.imageGroup.count == 4
                   && children(preview).compactMap { $0 as? NSButton }.count == 2,
                   "Restoring the page without a markup callback keeps only the navigation buttons")
        var edited = [Int]()
        preview.onEditImage = { [weak preview] in
            if let preview { edited.append(preview.selectedIndex) }
        }
        guard let markup = children(preview).compactMap({ $0 as? NSButton }).first(where: { $0.toolTip == uiText("Edit Image") })
        else { throw Failure(message: "Missing image preview markup button") }
        try expect(!markup.isEnabled, "Do not edit a page still loading")
        try await wait("editable preview") { preview.canEditCurrentImage && markup.isEnabled }
        markup.performClick(nil)
        try expect(edited == [3], "Markup targets the visible page")
        _ = preview.handleVimKey("h")
        try expect(!markup.isEnabled && !preview.canEditCurrentImage, "Disable markup immediately on navigation")
        preview.onEditImage = nil
        try expect(!markup.isDescendant(of: preview), "Removing the edit callback removes the action")
        preview.close()

        var choices: [Int?] = []
        let picker = ImageEditPicker(group: group) { choices.append($0) }
        defer { picker.close() }
        guard let window = picker.window, let root = window.contentView,
              let page = children(root).compactMap({ $0 as? ImageGroupPreview }).first,
              let edit = children(root).compactMap({ $0 as? NSButton }).first(where: { $0.title == uiText("Edit Image") }) else {
            throw Failure(message: "Missing image picker controls")
        }
        window.alphaValue = 0
        window.ignoresMouseEvents = true
        picker.present()
        root.layoutSubtreeIfNeeded()
        try expect(window.isVisible && !edit.isEnabled && children(page).compactMap { $0 as? NSButton }.count == 2,
                   "The picker uses one bottom Edit button without an extra toolbar action")
        @MainActor func key(_ code: Int, in target: NSWindow) {
            let event = NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: [], timestamp: 0,
                windowNumber: target.windowNumber, context: nil, characters: "", charactersIgnoringModifiers: "",
                isARepeat: false, keyCode: UInt16(code))!
            target.sendEvent(event)
        }
        key(kVK_Return, in: window)
        try await wait("first bitmap") { edit.isEnabled }
        // A child responder would normally consume arrow keys itself.
        let child = NSTextView(frame: .zero)
        root.addSubview(child)
        try expect(window.makeFirstResponder(child), "Focus a child control in the picker")
        key(kVK_RightArrow, in: window)
        try expect(page.selectedIndex == 1 && !edit.isEnabled && choices.isEmpty, "Navigation disables the previous image")
        try await wait("PDF") { children(page).contains { ($0 as? PDFView)?.document != nil } }
        key(kVK_Return, in: window)
        try expect(!edit.isEnabled && choices.isEmpty, "PDF previews cannot be sent to image markup")
        key(kVK_RightArrow, in: window)
        try await wait("unavailable page") {
            children(page).contains { ($0 as? NSTextField)?.stringValue == uiText("Preview unavailable for this format.") }
        }
        try expect(!edit.isEnabled && choices.isEmpty, "Unavailable pages cannot be edited")
        key(kVK_LeftArrow, in: window)
        key(kVK_RightArrow, in: window)
        key(kVK_RightArrow, in: window)
        try await wait("last bitmap") { page.selectedIndex == 3 && edit.isEnabled }
        window.orderOut(nil)
        picker.present()
        try expect(window.isVisible && page.selectedIndex == 3, "Bringing the picker forward preserves the page")
        key(kVK_Return, in: window)
        picker.close()
        picker.present()
        try expect(choices == [3] && !window.isVisible && !page.canEditCurrentImage,
                   "Return delivers the selected index once and retires the picker")

        for mode in ["Escape", "window", "programmatic"] {
            choices.removeAll()
            let cancelled = ImageEditPicker(group: group) { choices.append($0) }
            guard let panel = cancelled.window else { throw Failure(message: "Missing cancellation window") }
            panel.alphaValue = 0
            panel.ignoresMouseEvents = true
            cancelled.present()
            switch mode {
            case "Escape": key(kVK_Escape, in: panel)
            case "window": panel.close()
            default: cancelled.close()
            }
            try expect(!panel.isVisible && choices == [nil], "\(mode) closes the picker and returns nil")
            cancelled.close()
            await Task.yield()
            try expect(choices == [nil], "A late page cannot signal a second result")
        }
        print("PASS image edit picker, restored page, keyboard navigation, unavailable formats and cancellation")
    }
}
