import AppKit
import ClipboardCore

/// A preview page carries the identity of the displayed group, not just its ordinal.
struct ImageEditPage: Sendable {
    let group: ClipPreviewLoader.ImageGroup
    let index: Int
}

/// Modern groups retain only the database revision while Markup is open.
/// Small clips and older archives without a revision require an exact snapshot.
struct ImageEditSource: Sendable {
    private enum Snapshot: Sendable {
        case indexed(ClipboardPayloadLayout)
        case embedded(ClipboardPayload)
    }

    private let store: HistoryStore
    private let id: Int64
    private let snapshot: Snapshot

    init(entry: ClipSummary, in store: HistoryStore, displayed: ImageEditPage?) throws {
        guard entry.kind == .image else { throw ImageMarkupError.unsupportedImage }
        self.store = store
        id = entry.id
        if case .indexed(let source, let layout)? = displayed?.group {
            guard source === store, layout.id == entry.id else { throw ImageMarkupError.changedClip }
            snapshot = .indexed(layout)
        } else if displayed == nil, let layout = try store.payloadLayout(for: id, maximumEncodedBytes: entry.byteCount) {
            snapshot = .indexed(layout)
        } else {
            guard let payload = try store.payload(for: id, maximumEncodedBytes: entry.byteCount),
                  !payload.items.isEmpty else { throw ImageMarkupError.changedClip }
            if case .embedded(let images)? = displayed?.group,
               ClipPreviewLoader.ImageGroup.images(in: payload) != images {
                throw ImageMarkupError.changedClip
            }
            snapshot = .embedded(payload)
        }
    }

    var group: ClipPreviewLoader.ImageGroup? {
        switch snapshot {
        case .indexed(let layout):
            return layout.items.count > 1 ? .indexed(store, layout) : nil
        case .embedded(let payload):
            return payload.items.count > 1 ? .embedded(ClipPreviewLoader.ImageGroup.images(in: payload)) : nil
        }
    }

    func prepare(index: Int, maximumBytes: Int) throws -> ImageMarkupInput {
        let image: ClipboardRepresentation
        switch snapshot {
        case .indexed(let layout):
            // Reading the exact format avoids holding sibling images or a WAL
            // reader during editing. In particular, never load a fallback TIFF
            // together with an available PNG.
            guard let parts = try store.imageParts(for: id, matching: layout),
                  parts.indices.contains(index) else { throw ImageMarkupError.changedClip }
            guard let part = ClipPresentation.imagePart(parts[index]),
                  part.type != NSPasteboard.PasteboardType.pdf.rawValue else { throw ImageMarkupError.unsupportedImage }
            guard part.byteCount <= min(maximumBytes, ImageMarkupInput.maximumImageBytes) else {
                throw ImageMarkupError.tooLarge
            }
            image = ClipboardRepresentation(type: part.type, data: try part.data())
        case .embedded(let payload):
            guard payload.items.indices.contains(index), try store.matchesImage(payload, id: id) else {
                throw ImageMarkupError.changedClip
            }
            let item = payload.items[index]
            guard !item.representations.contains(where: { $0.type == "public.file-url" || $0.type == "NSFilenamesPboardType" }),
                  let selected = ClipPresentation.imageRepresentation(.init(items: [item])),
                  selected.type != NSPasteboard.PasteboardType.pdf.rawValue else { throw ImageMarkupError.unsupportedImage }
            image = selected
        }
        return try ImageMarkupInput(representation: image, maximumBytes: maximumBytes)
    }

    func save(_ image: ClipboardRepresentation, at index: Int, maximumBytes: Int) throws {
        let saved: Bool
        do {
            switch snapshot {
            case .indexed(let layout):
                saved = try store.replaceImage(image, id: id, itemAt: index, ifUnchanged: layout, maximumBytes: maximumBytes)
            case .embedded(let payload):
                saved = try store.replaceImage(image, id: id, itemAt: index, ifUnchanged: payload, maximumBytes: maximumBytes)
            }
        } catch HistoryStoreError.selectionTooLarge {
            throw ImageMarkupError.tooLarge
        }
        guard saved else { throw ImageMarkupError.changedClip }
    }
}

@MainActor
final class ImageEditSession {
    private enum Step: Sendable {
        case choose(ImageEditSource, ClipPreviewLoader.ImageGroup)
        case edit(ImageEditSource, Int, ImageMarkupInput)
    }

    typealias Completion = (Result<ClipboardRepresentation?, Error>) -> Void
    #if DEBUG
    var testMarkup: ((ImageMarkupInput, @escaping Completion) throws -> Void)?
    #endif
    private let reader: DispatchQueue
    private let writer: DispatchQueue
    private let maximumBytes: Int
    private var picker: ImageEditPicker?
    private var editor: ImageMarkupController?
    private var completion: ((Result<Bool, Error>) -> Void)?
    private var saving = false

    init(reader: DispatchQueue, writer: DispatchQueue, maximumBytes: Int) {
        self.reader = reader
        self.writer = writer
        self.maximumBytes = maximumBytes
    }

    func reveal() {
        if let picker { picker.window?.makeKeyAndOrderFront(nil) }
        else { editor?.showWindow(nil) }
    }

    func cancel() {
        completion = nil
        picker?.close()
        picker = nil
        editor?.close()
        editor = nil
    }

    private func finish(_ result: Result<Bool, Error>) {
        let notify = completion
        completion = nil
        editor = nil
        picker = nil
        notify?(result)
    }

    func begin(entry: ClipSummary, store: HistoryStore, displayed: ImageEditPage?,
               presentIfCurrent: @escaping @MainActor () -> Bool,
               completion: @escaping (Result<Bool, Error>) -> Void) {
        self.completion = completion
        reader.async { [weak self, maximumBytes] in
            let result = Result { () -> Step in
                let source = try ImageEditSource(entry: entry, in: store, displayed: displayed)
                if displayed == nil, let group = source.group { return .choose(source, group) }
                let index = displayed?.index ?? 0
                return .edit(source, index, try source.prepare(index: index, maximumBytes: maximumBytes))
            }
            DispatchQueue.main.async { [weak self] in
                guard let self, self.completion != nil else { return }
                guard presentIfCurrent() else { finish(.success(false)); return }
                do {
                    switch try result.get() {
                    case .choose(let source, let group): choose(group, from: source)
                    case .edit(let source, let index, let input): try present(input, source: source, index: index)
                    }
                } catch { finish(.failure(error)) }
            }
        }
    }

    private func choose(_ group: ClipPreviewLoader.ImageGroup, from source: ImageEditSource) {
        let picker = ImageEditPicker(group: group) { [weak self] index in
            guard let self, completion != nil else { return }
            self.picker = nil
            guard let index else { finish(.success(false)); return }
            reader.async { [weak self, maximumBytes] in
                let input = Result { try source.prepare(index: index, maximumBytes: maximumBytes) }
                DispatchQueue.main.async { [weak self] in
                    guard let self, self.completion != nil else { return }
                    do { try present(input.get(), source: source, index: index) }
                    catch { finish(.failure(error)) }
                }
            }
        }
        self.picker = picker
        picker.present()
    }

    private func present(_ input: ImageMarkupInput, source: ImageEditSource, index: Int) throws {
        let submit: Completion = { [weak self] result in
            guard let self, completion != nil, !saving else { return }
            editor = nil
            do {
                guard let image = try result.get() else { finish(.success(false)); return }
                saving = true
                writer.async { [weak self, maximumBytes] in
                    let outcome = Result {
                        try source.save(image, at: index, maximumBytes: maximumBytes)
                        return true
                    }
                    DispatchQueue.main.async { [weak self] in self?.finish(outcome) }
                }
            } catch { finish(.failure(error)) }
        }
        #if DEBUG
        if let testMarkup { try testMarkup(input, submit); return }
        #endif
        let controller = try ImageMarkupController(input: input)
        editor = controller
        controller.present(completion: submit)
    }
}
