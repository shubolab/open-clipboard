import AppKit
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkDragWriters() throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: false,
                                                attributes: [.posixPermissions: 0o700])
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = try HistoryStore(url: directory.appendingPathComponent("history.sqlite"))
        let board = NSPasteboard.withUniqueName()
        defer { board.releaseGlobally() }
        func entry(_ kind: ClipKind, _ payload: ClipboardPayload) throws -> ClipSummary {
            let id = try store.record(.init(kind: kind, title: "Drag fixture", payload: payload))
            guard let result = try store.entry(for: id) else { throw Failure(message: "Missing drag fixture") }
            return result
        }
        func reference(_ url: URL) -> ClipboardRepresentation {
            .init(type: NSPasteboard.PasteboardType.fileURL.rawValue, data: Data(url.absoluteString.utf8))
        }

        let files = ["one.txt", "two 2.txt", "三.txt"].map { directory.appendingPathComponent($0) }
        let paths = try PropertyListSerialization.data(fromPropertyList: files.dropFirst().map(\.path),
                                                       format: .binary, options: 0)
        let merged = ClipboardPayload(items: [
            .init(representations: [reference(files[0])]),
            .init(representations: [.init(type: ClipPresentation.legacyFileType, data: paths),
                                    .init(type: MacClipboard.concealedType.rawValue, data: Data())])
        ])
        let fileEntry = try entry(.file, merged)
        let writers = HistoryDrag.writers(for: fileEntry, payload: merged)
        board.clearContents()
        try expect(writers.count == 3 && board.writeObjects(writers), "Write all files to an isolated drag board")
        let items = board.pasteboardItems ?? []
        try expect(items.compactMap { $0.string(forType: .fileURL) } == files.map(\.absoluteString)
                   && items.allSatisfy { $0.string(forType: HistoryWindow.historyEntryDragType) == String(fileEntry.id)
                       && $0.types.contains(MacClipboard.concealedType) },
                   "Modern and legacy file URLs share the history ID and concealment in source order")
        let invalid = ClipboardPayload(items: merged.items + [.init(representations: [
            .init(type: MacClipboard.concealedType.rawValue, data: Data())
        ])])
        try expect(HistoryDrag.writers(for: fileEntry, payload: invalid).isEmpty,
                   "A marker-only item cannot silently truncate a grouped drag")

        let formats = [NSPasteboard.PasteboardType.tiff, .png, .png].enumerated().map { index, type in
            ClipboardRepresentation(type: type.rawValue, data: Data([UInt8(index + 1)]))
        }
        let images = ClipboardPayload(items: formats.map { .init(representations: [$0]) })
        let imageEntry = try entry(.image, images)
        let promises = HistoryDrag.writers(for: imageEntry, payload: images).compactMap { $0 as? NSFilePromiseProvider }
        try expect(promises.count == formats.count, "Each image produces a file promise")
        let single = ClipboardPayload(items: [images.items[1]])
        guard let png = HistoryDrag.writers(for: imageEntry, payload: single).first as? NSFilePromiseProvider else {
            throw Failure(message: "Missing single image promise")
        }
        try expect(png.delegate?.filePromiseProvider(png, fileNameForType: png.fileType)
                   == uiText("Clipboard Image %lld.%@", imageEntry.id, "png"), "Keep the original single image name")
        var names = Set<String>()
        for (promise, format) in zip(promises, formats) {
            guard let delegate = promise.delegate else { throw Failure(message: "Detached file promise") }
            let name = delegate.filePromiseProvider(promise, fileNameForType: promise.fileType)
            let destination = directory.appendingPathComponent(name)
            try expect(names.insert(name).inserted && promise.fileType == format.type,
                       "Each promise keeps its own image format and distinct name")
            delegate.filePromiseProvider(promise, writePromiseTo: destination) { _ in }
            let written = try Data(contentsOf: destination)
            try expect(written == format.data, "The promised bytes belong to the corresponding image")
        }

        let original = directory.appendingPathComponent("original.png")
        try formats[1].data.write(to: original)
        let snapshots = ClipboardPayload(items: [
            .init(representations: [reference(original), formats[1]]),
            .init(representations: [reference(directory.appendingPathComponent("missing.png")), formats[2]])
        ])
        let mixed = HistoryDrag.writers(for: fileEntry, payload: snapshots)
        try expect(mixed.count == 2 && (mixed[0] as? NSPasteboardItem)?.string(forType: .fileURL) == original.absoluteString
                   && mixed[1] is NSFilePromiseProvider && !mixed[1].writableTypes(for: board).contains(.fileURL),
                   "Keep existing files as URLs and promise only the missing source's saved image")
        print("PASS grouped file and image drag writers, privacy, legacy URLs, promises and missing files")

        let expanded = HistoryDrag.writers(for: fileEntry, store: store)
        board.clearContents()
        try expect(expanded.count == 3 && board.writeObjects(expanded)
                   && board.pasteboardItems?.compactMap { $0.string(forType: .fileURL) } == files.map(\.absoluteString),
                   "Stored legacy references expand into the same ordered file URLs")

        let largeText = String(repeating: "a", count: 16_384)
        let text = ClipboardRepresentation(type: NSPasteboard.PasteboardType.string.rawValue, data: Data(largeText.utf8))
        let rtf = ClipboardRepresentation(type: NSPasteboard.PasteboardType.rtf.rawValue,
                                          data: Data(("{\\rtf1\\ansi " + largeText + "}").utf8))
        let privateMarker = ClipboardRepresentation(type: MacClipboard.concealedType.rawValue, data: Data())
        let second = ClipboardRepresentation(type: text.type, data: Data("second".utf8))
        let multi = try entry(.richText, .init(items: [
            .init(representations: [rtf, text, privateMarker]), .init(representations: [second])
        ]))
        let deferred = HistoryDrag.writers(for: multi, store: store)
        guard deferred.count == 2, let writer = deferred.first as? HistoryDragWriter else {
            throw Failure(message: "Missing delayed multi-format writers")
        }
        let idType = HistoryWindow.historyEntryDragType
        try expect(writer.writableTypes(for: board) == [.rtf, .string, idType, MacClipboard.concealedType]
                   && writer.writingOptions(forType: .rtf, pasteboard: board) == .promised
                   && writer.writingOptions(forType: .string, pasteboard: board) == .promised
                   && writer.writingOptions(forType: idType, pasteboard: board).isEmpty
                   && !writer.immediate.types.contains(.rtf) && !writer.immediate.types.contains(.string),
                   "Large content stays out of the eager representations, including the leading format")
        board.clearContents()
        try expect(board.writeObjects(deferred) && HistoryWindow.draggedEntryIDs(in: board) == [multi.id],
                   "An internal move needs only its original ID")
        try store.rename(multi.id, title: "Renamed during drag")
        let storedItems = board.pasteboardItems ?? []
        try expect(storedItems.count == 2 && storedItems.allSatisfy { $0.types.contains(MacClipboard.concealedType) }
                   && storedItems[1].data(forType: .string) == second.data
                   && storedItems[0].data(forType: .string) == text.data
                   && storedItems[0].data(forType: .rtf) == rtf.data,
                   "A receiver can request formats out of order after a metadata-only update")
        try store.delete(multi.id)
        try expect(writer.pasteboardPropertyList(forType: .rtf) == nil,
                   "Completed requests must not leave the previous data cached in a writer")

        let batch = (0..<48).map { index in
            ClipboardRepresentation(type: text.type, data: Data(repeating: UInt8(index + 65), count: 8_192))
        }
        let grouped = try entry(.text, .init(items: batch.map { .init(representations: [privateMarker, $0]) }))
        let delayed = HistoryDrag.writers(for: grouped, store: store)
        board.clearContents()
        try expect(delayed.count == batch.count && board.writeObjects(delayed),
                   "Declare one delayed writer per original clipboard item")
        let published = board.pasteboardItems ?? []
        try expect(published.count == batch.count && HistoryWindow.draggedEntryIDs(in: board) == [grouped.id],
                   "Keep one internal drag ID for a large grouped record")
        for index in batch.indices.reversed() {
            try expect(published[index].data(forType: .string) == batch[index].data,
                       "Read the exact original format after a marker, including out-of-order requests")
        }

        let textPayload = ClipboardPayload(items: [.init(representations: [text])])
        let textEntry = try entry(.text, textPayload)
        guard let textWriter = HistoryDrag.writers(for: textEntry, store: store).first,
              let legacyWriter = HistoryDrag.writers(for: textEntry, payload: textPayload, store: store).first else {
            throw Failure(message: "Missing delayed text writer")
        }
        board.clearContents()
        try expect(board.writeObjects([textWriter]), "Declare the text promise before editing")
        let changed = String(largeText.prefix(8_192)) + "b" + String(largeText.suffix(8_191))
        try store.editText(changed, id: textEntry.id)
        let updated = try store.entry(for: textEntry.id)
        try expect(updated?.byteCount == textEntry.byteCount && textWriter.pasteboardPropertyList(forType: .string) == nil
                   && legacyWriter.pasteboardPropertyList(forType: .string) == nil,
                   "Reject a same-size text edit with identical first and last bytes")
        try store.editText(largeText, id: textEntry.id)
        let replacement = HistoryDrag.writers(for: textEntry, store: store).first
        try expect(textWriter.pasteboardPropertyList(forType: .string) == nil
                   && replacement?.pasteboardPropertyList(forType: .string) as? Data == text.data,
                   "Only a new indexed drag can read a revision edited back to the same bytes")

        let image = ClipboardRepresentation(type: NSPasteboard.PasteboardType.png.rawValue,
                                            data: Data(repeating: 23, count: 32_768))
        let mixedFiles = try entry(.file, .init(items: [
            .init(representations: [reference(original), image]), merged.items[1]
        ]))
        let delayedFiles = HistoryDrag.writers(for: mixedFiles, store: store)
        let expectedURLs = [original.absoluteString] + files.dropFirst().map(\.absoluteString)
        guard delayedFiles.count == 3, let firstFile = delayedFiles.first as? HistoryDragWriter else {
            throw Failure(message: "Missing delayed URL for a retained image")
        }
        board.clearContents()
        try expect(firstFile.writingOptions(forType: .fileURL, pasteboard: board) == .promised
                   && board.writeObjects(delayedFiles)
                   && board.pasteboardItems?.compactMap { $0.string(forType: .fileURL) } == expectedURLs,
                   "Read a stored file URL beside expanded legacy paths without changing the original order")
        let originalImage = ClipboardPayload(items: [.init(representations: [image])])
        let storedImage = try entry(.image, originalImage)
        guard let promise = HistoryDrag.writers(for: storedImage, store: store).first as? HistoryImageFilePromise,
              let delegate = promise.delegate else { throw Failure(message: "Missing delayed image promise") }
        let both = try entry(.image, .init(items: [.init(representations: [formats[0], privateMarker, image])]))
        guard let pngFirst = HistoryDrag.writers(for: both, store: store).first as? HistoryImageFilePromise else {
            throw Failure(message: "Missing multi-format image promise")
        }
        try expect(pngFirst.fileType == image.type && pngFirst.pasteboardPropertyList(forType: .png) as? Data == image.data
                   && pngFirst.pasteboardPropertyList(forType: .tiff) as? Data == formats[0].data,
                   "Indexed image promises prefer PNG and retain original offsets across omitted markers")
        let destination = directory.appendingPathComponent("delayed.png")
        try expect(promise.writingOptions(forType: .png, pasteboard: board) == .promised
                   && promise.pasteboardPropertyList(forType: .png) as? Data == image.data,
                   "Raw image representations must be promised alongside Finder files")
        delegate.filePromiseProvider(promise, writePromiseTo: destination) { _ in }
        let delivered = try Data(contentsOf: destination)
        try expect(delivered == image.data, "File promises deliver the original image on demand")
        try FileManager.default.removeItem(at: destination)
        var edited = image.data
        edited[16_384] ^= 1
        let changedImage = try store.replaceImage(.init(type: image.type, data: edited),
                                                 id: storedImage.id, ifUnchanged: originalImage)
        delegate.filePromiseProvider(promise, writePromiseTo: destination) { _ in }
        try expect(changedImage && promise.pasteboardPropertyList(forType: .png) == nil
                   && !FileManager.default.fileExists(atPath: destination.path),
                   "An equal-size image edit must invalidate both image delivery paths")

        let missing = directory.appendingPathComponent("removed.png")
        let snapshot = try entry(.file, .init(items: [.init(representations: [reference(missing), image])]))
        guard let fallback = HistoryDrag.writers(for: snapshot, store: store).first as? HistoryImageFilePromise,
              let fallbackDelegate = fallback.delegate else { throw Failure(message: "Missing delayed snapshot") }
        try expect(fallback.writingOptions(forType: .png, pasteboard: board) == .promised
                   && fallback.pasteboardPropertyList(forType: .png) as? Data == image.data,
                   "Resolve the saved snapshot at its original representation index")
        try store.delete(snapshot.id)
        fallbackDelegate.filePromiseProvider(fallback, writePromiseTo: destination) { _ in }
        try expect(!FileManager.default.fileExists(atPath: destination.path), "Reject a removed file promise")
        print("PASS lazy multi-format drag, identity checks, edited or deleted clips and deferred image files")
    }
}
