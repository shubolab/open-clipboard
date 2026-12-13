import AppKit
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkManualDocumentFormats() throws {
        for target in ["com.microsoft.Word", "com.apple.iWork.Pages", "com.apple.Pages"] {
            try expect(DocumentBatchPaste.supportsTarget(target), "Manual document paste supports \(target)")
        }
        try expect(!DocumentBatchPaste.supportsTarget(nil) && !DocumentBatchPaste.supportsTarget("com.apple.Notes"),
                   "An unknown or unrelated destination preserves the normal clipboard formats")

        let board = NSPasteboard.withUniqueName()
        defer { board.releaseGlobally() }
        let writer = MacClipboard(pasteboard: board) { _, _, _ in }
        func clip(_ type: NSPasteboard.PasteboardType, _ data: Data, concealed: Bool = false) -> ClipboardPayload {
            var formats = [ClipboardRepresentation(type: type.rawValue, data: data)]
            if concealed { formats.append(.init(type: MacClipboard.concealedType.rawValue, data: Data())) }
            return ClipboardPayload(items: [.init(representations: formats)])
        }
        let first = clip(.string, Data("Alpha".utf8))
        let last = clip(.rtf, Data(#"{\rtf1\ansi \b Omega\b0}"#.utf8))
        try expect(DocumentBatchPaste.make([(.richText, last)]) == nil,
                   "A single formatted clip keeps its original representations")
        try expect(DocumentBatchPaste.make([(.text, first), (.text, first)]) == nil,
                   "A plain text selection uses regular text concatenation")
        let large = clip(.string, Data(repeating: 65, count: 2 * 1024 * 1024))
        let middle = clip(.string, Data("中🌱".utf8), concealed: true)
        guard let plain = BatchPaste.concatenateText([large, middle, large]), plain.items.count == 1,
              let data = plain.items.first?.representations.first?.data else {
            throw Failure(message: "Large plain selections should reach the receiver as one text item")
        }
        try expect(data.count == 4 * 1024 * 1024 + 9 && data.dropFirst(2 * 1024 * 1024).starts(with: "\n中🌱\n".utf8)
                   && plain.items[0].representations.last?.type == MacClipboard.concealedType.rawValue,
                   "Preserve line breaks, Unicode and concealed markers above the rich conversion limit")
        guard let text = BatchPaste.concatenateText([first, last]), writer.write(text),
              let rich = board.data(forType: .rtf) else { throw Failure(message: "Missing joined rich text") }
        try expect(NSAttributedString(rtf: rich, documentAttributes: nil)?.string == "Alpha\nOmega"
                   && board.string(forType: .string) == "Alpha\nOmega"
                   && board.types?.contains(MacClipboard.concealedType) == false,
                   "Joined rich and plain alternatives preserve order and line breaks")

        guard let context = CGContext(data: nil, width: 4, height: 5, bitsPerComponent: 8, bytesPerRow: 16,
                                      space: CGColorSpaceCreateDeviceRGB(),
                                      bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue),
              let image = context.makeImage(),
              let png = NSBitmapImageRep(cgImage: image).representation(using: .png, properties: [:])
        else { throw Failure(message: "Could not generate the fixture image") }
        let picture = clip(.png, png, concealed: true)
        guard let mixed = DocumentBatchPaste.make([(.text, first), (.image, picture), (.richText, last)]),
              writer.write(mixed), let item = board.pasteboardItems?.first,
              let rtf = item.data(forType: .rtf), let rtfd = item.data(forType: .rtfd),
              let document = NSAttributedString(rtfd: rtfd, documentAttributes: nil)
        else { throw Failure(message: "Missing RTF or RTFD after writing a mixed document") }
        try expect(board.pasteboardItems?.count == 1 && item.string(forType: .string) == "Alpha\nOmega"
                   && item.types.contains(MacClipboard.concealedType),
                   "A single paste delivers all formats and propagates concealment from the middle clip")
        try expect(document.string == "Alpha\n\u{fffc}\nOmega", "RTFD places the attachment between both paragraphs")
        let attachment = document.attribute(.attachment, at: 6, effectiveRange: nil) as? NSTextAttachment
        try expect(attachment?.fileWrapper?.regularFileContents == png, "RTFD preserves the original image bytes")
        let inline = String(decoding: rtf, as: UTF8.self)
        let hex = png.map { String(format: "%02x", $0) }.joined()
        try expect(inline.contains(#"\pict\pngblip"#) && inline.contains(hex) && !inline.contains("OCPICTURE"),
                   "RTF embeds the actual PNG in place of the temporary token")
        try expect(DocumentBatchPaste.make([(.text, first), (.image, clip(.png, Data()))]) == nil,
                   "An unreadable image prevents dropping part of the selection")

        context.setFillColor(red: 1, green: 0, blue: 0, alpha: 1)
        context.fill(CGRect(x: 0, y: 0, width: 4, height: 5))
        guard let red = context.makeImage(),
              let jpeg = NSBitmapImageRep(cgImage: red).representation(using: .jpeg, properties: [:])
        else { throw Failure(message: "Could not generate a second fixture image") }
        let photo = clip(NSPasteboard.PasteboardType("public.jpeg"), jpeg)
        let group = ClipboardPayload(items: photo.items + picture.items)
        guard let combined = DocumentBatchPaste.make([(.image, group)]), writer.write(combined),
              let album = board.pasteboardItems?.first, let albumRTF = album.data(forType: .rtf),
              let albumRTFD = album.data(forType: .rtfd),
              let body = NSAttributedString(rtfd: albumRTFD, documentAttributes: nil),
              body.string == "\u{fffc}\n\u{fffc}" else {
            throw Failure(message: "One grouped image clip should produce one document with both attachments")
        }
        let attachments = [0, 2].compactMap { index in
            (body.attribute(.attachment, at: index, effectiveRange: nil) as? NSTextAttachment)?.fileWrapper?.regularFileContents
        }
        try expect(board.pasteboardItems?.count == 1 && album.types.contains(MacClipboard.concealedType)
                   && attachments == [jpeg, png], "RTFD keeps image order, bytes and the second item's concealment")
        let albumMarkup = String(decoding: albumRTF, as: UTF8.self)
        try expect(albumMarkup.contains(#"\pict\jpegblip"#) && albumMarkup.contains(#"\pict\pngblip"#)
                   && !albumMarkup.contains("OCPICTURE"), "Word receives both inline image formats")
        let unsupported = ClipboardPayload(items: picture.items + clip(.pdf, Data("%PDF-1.7".utf8)).items)
        let tooMany = ClipboardPayload(items: Array(repeating: picture.items[0], count: 17))
        var padded = png
        padded.count = 4 * 1024 * 1024
        let tooLarge = ClipboardPayload(items: picture.items + clip(.png, padded).items)
        for original in [picture, unsupported, tooMany, tooLarge] {
            try expect(DocumentBatchPaste.make([(.image, original)]) == nil,
                       "Keep single images and unsupported or over-budget groups in their original formats")
        }
        print("PASS manual Word and Pages document formats, grouped images, text order, bytes and concealment")
    }
}
