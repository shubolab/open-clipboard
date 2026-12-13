import AppKit
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkImageEditSession() async throws {
        let files = FileManager.default
        let directory = files.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? files.removeItem(at: directory) }
        let store = try HistoryStore(url: directory.appendingPathComponent("editing.sqlite"))
        let first = try bitmap(width: 64, height: 96, tiff: true)
        let second = try bitmap(width: 19, height: 11)
        let edited = try bitmap(width: 15, height: 18)
        let marker = ClipboardRepresentation(type: "org.nspasteboard.ConcealedType", data: Data())
        let view = NSView(frame: NSRect(x: 0, y: 0, width: 72, height: 96))
        let pdf = ClipboardRepresentation(type: "com.adobe.pdf", data: view.dataWithPDF(inside: view.bounds))

        func reject(_ expected: ImageMarkupError, line: Int = #line, _ operation: () throws -> Void) throws {
            do { try operation() }
            catch let error as ImageMarkupError where error == expected { return }
            throw Failure(message: "Expected \(expected) on line \(line)")
        }
        func verifyInput(_ source: ImageEditSource, index: Int, image: ClipboardRepresentation, limit: Int) throws {
            weak var retained: ImageMarkupInput?
            let folder = try autoreleasepool {
                let input = try source.prepare(index: index, maximumBytes: limit)
                retained = input
                let folder = input.url.deletingLastPathComponent()
                let contents = try files.contentsOfDirectory(atPath: folder.path)
                let mode = try files.attributesOfItem(atPath: folder.path)[.posixPermissions] as? NSNumber
                let data = try Data(contentsOf: input.url)
                try expect(contents == [input.url.lastPathComponent] && data == image.data && mode?.intValue == 0o700,
                           "Markup receives only the selected original format in a private directory")
                try expect(input.maximumBytes == min(limit, ImageMarkupInput.maximumImageBytes),
                           "Apply the editor limit independently of the total clip size")
                return folder
            }
            try expect(retained == nil && !files.fileExists(atPath: folder.path),
                       "Releasing an unused markup input removes its staging directory")
        }

        let group = ClipboardPayload(items: [
            .init(representations: [first]), .init(representations: [first, second, marker]), .init(representations: [pdf])
        ])
        let id = try store.record(.init(kind: .image, title: "Indexed pages", payload: group))
        guard let loaded = try await ClipPreviewLoader.shared.load(id, in: store),
              let pages = loaded.imageGroup, case .indexed(_, let revision) = pages else {
            throw Failure(message: "Missing indexed image preview")
        }
        let displayed = ImageEditPage(group: pages, index: 1)
        let source = try ImageEditSource(entry: loaded.entry, in: store, displayed: displayed)
        let initial = try ImageEditSource(entry: loaded.entry, in: store, displayed: nil)
        try expect(initial.group?.count == 3, "The picker sees every original page")
        try verifyInput(initial, index: 0, image: first, limit: .max)
        try verifyInput(source, index: 1, image: second, limit: second.data.count)
        try reject(.unsupportedImage) { _ = try source.prepare(index: 2, maximumBytes: .max) }
        try reject(.tooLarge) { _ = try source.prepare(index: 1, maximumBytes: second.data.count - 1) }
        let result = ClipboardPayload(items: [group.items[0], .init(representations: [edited, marker]), group.items[2]])
        try reject(.tooLarge) { try source.save(edited, at: 1, maximumBytes: result.byteCount - 1) }
        let unchanged = try store.payload(matching: revision)
        try expect(unchanged == group, "A combined size error leaves the entire group and revision intact")

        // Exercise the actual background preparation and write queues without
        // opening a system Markup window or sending any data to another app.
        let session = ImageEditSession(reader: DispatchQueue(label: "test.image.read"),
                                       writer: DispatchQueue(label: "test.image.write"), maximumBytes: result.byteCount)
        defer { session.cancel() }
        var prepared: Data?
        var responses = [Result<Bool, Error>]()
        session.testMarkup = { input, submit in
            prepared = try Data(contentsOf: input.url)
            submit(.success(edited))
            submit(.success(nil))
        }
        session.begin(entry: loaded.entry, store: store, displayed: displayed, presentIfCurrent: { true }) {
            responses.append($0)
        }
        for _ in 0..<500 {
            if !responses.isEmpty { break }
            try await Task.sleep(for: .milliseconds(10))
        }
        guard let response = responses.first else { throw Failure(message: "Image edit session did not finish") }
        let saved = try response.get()
        let stored = try store.payload(for: id)
        try expect(saved && responses.count == 1 && prepared == second.data && stored == result,
                   "Edit the displayed page once, retaining its privacy marker and untouched siblings")
        try reject(.changedClip) { _ = try source.prepare(index: 0, maximumBytes: .max) }
        try reject(.changedClip) { try initial.save(second, at: 0, maximumBytes: .max) }

        let small = ClipboardPayload(items: [.init(representations: [edited]), .init(representations: [second])])
        let smallID = try store.record(.init(kind: .image, title: "Embedded pages", payload: small))
        guard let pinned = try await ClipPreviewLoader.shared.load(smallID, in: store),
              let images = pinned.imageGroup, case .embedded = images else {
            throw Failure(message: "Missing embedded image preview")
        }
        let page = ImageEditPage(group: images, index: 1)
        let embedded = try ImageEditSource(entry: pinned.entry, in: store, displayed: page)
        try verifyInput(embedded, index: 1, image: second, limit: .max)
        try store.delete(smallID)
        try reject(.changedClip) { _ = try embedded.prepare(index: 1, maximumBytes: .max) }
        try reject(.changedClip) { try embedded.save(edited, at: 1, maximumBytes: .max) }
        print("PASS selected image editing, private temporary files, PDF refusal, size limits and stale page cancellation")
    }
}
