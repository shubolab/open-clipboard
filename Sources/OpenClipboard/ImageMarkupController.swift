import AppKit
import ClipboardCore
import CryptoKit
import ImageIO
import UniformTypeIdentifiers

enum ImageMarkupError: LocalizedError {
    case unsupportedImage, unavailable, unreadableResult, tooLarge, changedClip

    var errorDescription: String? {
        switch self {
        case .unsupportedImage: return uiText("The selected image cannot be edited.")
        case .unavailable: return uiText("Image editing is unavailable on this Mac.")
        case .unreadableResult: return uiText("The edited image could not be read.")
        case .tooLarge: return uiText("The edited image exceeds the size limit.")
        case .changedClip: return uiText("The clip changed while the image was being edited.")
        }
    }
}

/// Prepared on the image reader queue. Cancelling an edit before AppKit
/// presents it also removes its temporary directory.
final class ImageMarkupInput: Sendable {
    let url: URL
    let maximumBytes: Int
    fileprivate let original: ImageMarkupRaster
    private let directory: URL
    static let maximumImageBytes = 24 * 1_024 * 1_024

    init(representation: ClipboardRepresentation, maximumBytes: Int) throws {
        let limit = min(maximumBytes, Self.maximumImageBytes)
        guard representation.data.count <= limit else { throw ImageMarkupError.tooLarge }
        guard let original = ImageMarkupRaster(representation.data),
              let ext = original.type.preferredFilenameExtension else { throw ImageMarkupError.unsupportedImage }
        self.original = original
        self.maximumBytes = limit
        directory = FileManager.default.temporaryDirectory
            .appendingPathComponent("OpenClipboard-Markup-\(UUID().uuidString)", isDirectory: true)
        url = directory.appendingPathComponent("Image").appendingPathExtension(ext)
        do {
            try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: false,
                                                    attributes: [.posixPermissions: 0o700])
            try representation.data.write(to: url, options: .atomic)
        } catch {
            try? FileManager.default.removeItem(at: directory)
            throw error
        }
    }

    deinit { try? FileManager.default.removeItem(at: directory) }
}

@MainActor
final class ImageMarkupController: NSWindowController, NSWindowDelegate, NSSharingServiceDelegate {
    private let service: NSSharingService
    private let input: ImageMarkupInput
    private var progress: Progress?
    private var completion: ((Result<ClipboardRepresentation?, Error>) -> Void)?

    init(input: ImageMarkupInput) throws {
        // Markup is the installed local macOS editor. Never substitute another share service.
        guard let service = NSSharingService(named: .init("com.apple.MarkupUI.Markup")),
              service.canPerform(withItems: [input.url]) else { throw ImageMarkupError.unavailable }
        self.service = service
        self.input = input

        let panel = NSPanel(contentRect: NSRect(x: 0, y: 0, width: 340, height: 102),
                            styleMask: [.titled, .closable], backing: .buffered, defer: false)
        panel.title = uiText("Edit Image")
        panel.hidesOnDeactivate = false
        panel.isReleasedWhenClosed = false
        super.init(window: panel)
        panel.delegate = self
        service.delegate = self

        let spinner = NSProgressIndicator()
        spinner.style = .spinning
        spinner.controlSize = .small
        spinner.startAnimation(nil)
        let stack = NSStackView(views: [spinner, NSTextField(labelWithString: uiText("Editing image in Markup…"))])
        stack.orientation = .horizontal
        stack.alignment = .centerY
        stack.spacing = 9
        stack.translatesAutoresizingMaskIntoConstraints = false
        if let content = panel.contentView {
            content.addSubview(stack)
            NSLayoutConstraint.activate([
                stack.centerXAnchor.constraint(equalTo: content.centerXAnchor),
                stack.centerYAnchor.constraint(equalTo: content.centerYAnchor)
            ])
        }
    }

    required init?(coder: NSCoder) { nil }

    func present(completion: @escaping (Result<ClipboardRepresentation?, Error>) -> Void) {
        self.completion = completion
        window?.center()
        NSApp.activate()
        window?.makeKeyAndOrderFront(nil)
        service.perform(withItems: [input.url])
    }

    func sharingService(_ sharingService: NSSharingService, sourceWindowForShareItems items: [Any],
                        sharingContentScope: UnsafeMutablePointer<NSSharingService.SharingContentScope>) -> NSWindow? {
        window
    }

    func sharingService(_ sharingService: NSSharingService, didShareItems items: [Any]) {
        guard completion != nil, progress == nil else { return }
        guard let provider = items.first as? NSItemProvider,
              let format = provider.registeredTypeIdentifiers.first(where: { UTType($0)?.conforms(to: .image) == true }) else {
            finish(.failure(ImageMarkupError.unreadableResult))
            return
        }
        let original = input.original
        let limit = input.maximumBytes
        progress = provider.loadFileRepresentation(forTypeIdentifier: format) { [weak self] url, _ in
            // The provider owns this file and removes it when the callback returns.
            let result = Result<ClipboardRepresentation?, Error> {
                guard let url else { throw ImageMarkupError.unreadableResult }
                let properties = try url.resourceValues(forKeys: [.fileSizeKey, .isRegularFileKey, .isSymbolicLinkKey])
                guard properties.isRegularFile == true, properties.isSymbolicLink != true else {
                    throw ImageMarkupError.unreadableResult
                }
                if let size = properties.fileSize, size > limit { throw ImageMarkupError.tooLarge }
                let handle = try FileHandle(forReadingFrom: url)
                defer { try? handle.close() }
                guard let bytes = try handle.read(upToCount: limit + 1), !bytes.isEmpty else {
                    throw ImageMarkupError.unreadableResult
                }
                guard bytes.count <= limit else { throw ImageMarkupError.tooLarge }
                return try original.replacement(with: bytes)
            }
            DispatchQueue.main.async { self?.finish(result) }
        }
    }

    func sharingService(_ sharingService: NSSharingService, didFailToShareItems items: [Any], error: Error) {
        let failure = error as NSError
        if failure.domain == NSCocoaErrorDomain, failure.code == NSUserCancelledError {
            finish(.success(nil))
        } else {
            finish(.failure(error))
        }
    }

    func windowWillClose(_ notification: Notification) {
        finish(.success(nil), closing: false)
    }

    private func finish(_ result: Result<ClipboardRepresentation?, Error>, closing: Bool = true) {
        guard let completion else { return }
        self.completion = nil
        progress?.cancel()
        progress = nil
        service.delegate = nil
        if closing { window?.close() }
        completion(result)
    }
}

private struct ImageMarkupRaster: Sendable {
    let data: Data
    let type: UTType
    private let width: Int
    private let height: Int

    init?(_ data: Data) {
        guard let source = Self.open(data), CGImageSourceGetCount(source) == 1,
              let identifier = CGImageSourceGetType(source), let type = UTType(identifier as String),
              type.conforms(to: .image),
              let properties = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any],
              let width = properties[kCGImagePropertyPixelWidth] as? Int, (1...8_192).contains(width),
              let height = properties[kCGImagePropertyPixelHeight] as? Int, (1...8_192).contains(height),
              width * height <= 8_388_608 else { return nil }
        self.data = data
        self.type = type
        let swapsAxes = (5...8).contains(properties[kCGImagePropertyOrientation] as? Int ?? 1)
        self.width = swapsAxes ? height : width
        self.height = swapsAxes ? width : height
    }

    func replacement(with data: Data) throws -> ClipboardRepresentation? {
        if data == self.data { return nil }
        guard let edited = ImageMarkupRaster(data) else { throw ImageMarkupError.unreadableResult }
        if width == edited.width, height == edited.height {
            // Markup may re-encode a no-op submission. Compare pixels before replacing the original.
            guard let before = pixelDigest(), let after = edited.pixelDigest() else {
                throw ImageMarkupError.unreadableResult
            }
            if before == after { return nil }
        }
        return ClipboardRepresentation(type: edited.type.identifier, data: data)
    }

    private static func open(_ data: Data) -> CGImageSource? {
        CGImageSourceCreateWithData(data as CFData, [kCGImageSourceShouldCache: false] as CFDictionary)
    }

    private func pixelDigest() -> SHA256.Digest? {
        autoreleasepool {
            let options = [
                kCGImageSourceCreateThumbnailFromImageAlways: true,
                kCGImageSourceCreateThumbnailWithTransform: true,
                kCGImageSourceThumbnailMaxPixelSize: max(width, height)
            ] as CFDictionary
            let rowBytes = width * 4
            guard let source = Self.open(data),
                  let image = CGImageSourceCreateThumbnailAtIndex(source, 0, options),
                  let colorSpace = CGColorSpace(name: CGColorSpace.sRGB),
                  let context = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8,
                                          bytesPerRow: rowBytes, space: colorSpace,
                                          bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue),
                  let pixels = context.data else { return nil }
            context.setBlendMode(.copy)
            context.draw(image, in: CGRect(x: 0, y: 0, width: width, height: height))
            return withExtendedLifetime(context) {
                SHA256.hash(data: Data(bytesNoCopy: pixels, count: rowBytes * height, deallocator: .none))
            }
        }
    }
}
