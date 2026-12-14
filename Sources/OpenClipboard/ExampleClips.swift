import ClipboardCore
import CoreGraphics
import Foundation
import ImageIO

struct ExampleClipState: Equatable {
    var count = 0
    var busy = false
    var offersUndo: Bool { count > 0 }
}

/// These clips are authored locally. Creating the set never reads a pasteboard,
/// opens a file, requests a link title or impersonates a source application.
enum ExampleClips {
    static func drafts(now: Date = .now) throws -> [ClipDraft] {
        let note = uiText("Design review\nBring both covers at 10 am.")
        let code = "let name = \"Swift\"\nprint(name)"
        let html = """
            <pre style="font: 12pt Menlo, monospace; background: #132337; color: #EBF4FF">\
            <b style="color: #FF9CAB">let</b> name = <span style="color: #FFD691">"Swift"</span><br>\
            <span style="color: #78E5C0">print</span>(name)</pre>
            """
        let address = "https://www.swift.org/"
        let samples: [(ClipKind, String?, [ClipboardRepresentation])] = [
            (.text, note, []),
            (.link, address, [.init(type: "public.url", data: Data(address.utf8))]),
            (.image, nil, [.init(type: "public.png", data: try landscape())]),
            (.color, "#396BB3", []),
            (.richText, code, [.init(type: "public.html", data: Data(html.utf8))])
        ]
        return samples.enumerated().map { index, sample in
            let (kind, text, formats) = sample
            var representations = formats
            if let text { representations.append(.init(type: "public.utf8-plain-text", data: Data(text.utf8))) }
            return ClipDraft(kind: kind, title: text.flatMap(ClipDraft.suggestedTitle) ?? uiText("Sunset over the lake"),
                             text: text, sourceApp: "Open Clipboard", sourceBundleID: "dev.openclipboard.app",
                             payload: ClipboardPayload(items: [.init(representations: representations)]),
                             createdAt: now.addingTimeInterval(-Double(index)))
        }
    }

    // Render only when requested, at a fixed resolution independent of the display.
    private static func landscape() throws -> Data {
        let space = CGColorSpace(name: CGColorSpace.sRGB) ?? CGColorSpaceCreateDeviceRGB()
        guard let context = CGContext(data: nil, width: 480, height: 300, bitsPerComponent: 8, bytesPerRow: 0,
                                      space: space, bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue) else {
            throw CocoaError(.fileWriteUnknown)
        }
        func color(_ rgb: Int) -> CGColor {
            CGColor(red: CGFloat(rgb >> 16) / 255, green: CGFloat(rgb >> 8 & 255) / 255,
                    blue: CGFloat(rgb & 255) / 255, alpha: 1)
        }
        func ridge(_ rgb: Int, points: [CGPoint]) {
            context.setFillColor(color(rgb))
            context.addLines(between: points)
            context.closePath()
            context.fillPath()
        }
        context.setFillColor(color(0xFFCB99))
        context.fill(CGRect(x: 0, y: 0, width: 480, height: 300))
        context.setFillColor(color(0xFFF5CD))
        context.fillEllipse(in: CGRect(x: 270, y: 154, width: 104, height: 104))
        ridge(0x977B95, points: [.init(x: 0, y: 87), .init(x: 0, y: 148), .init(x: 124, y: 239),
                                .init(x: 228, y: 146), .init(x: 280, y: 174), .init(x: 388, y: 87)])
        ridge(0x46578B, points: [.init(x: 95, y: 87), .init(x: 187, y: 158), .init(x: 297, y: 99),
                                .init(x: 480, y: 212), .init(x: 480, y: 87)])
        context.setFillColor(color(0x65ADBD))
        context.fill(CGRect(x: 0, y: 0, width: 480, height: 88))
        context.setFillColor(color(0xFFE8B2))
        for (i, width) in [98, 58, 78, 40, 28].enumerated() {
            context.fill(CGRect(x: 322 - width / 2, y: 78 - i * 12, width: width, height: 4))
        }
        ridge(0x1F425F, points: [.zero, .init(x: 0, y: 191), .init(x: 216, y: 45),
                                .init(x: 141, y: 34), .init(x: 251, y: 0)])
        let data = NSMutableData()
        guard let image = context.makeImage(),
              let output = CGImageDestinationCreateWithData(data, "public.png" as CFString, 1, nil) else {
            throw CocoaError(.fileWriteUnknown)
        }
        CGImageDestinationAddImage(output, image, nil)
        guard CGImageDestinationFinalize(output) else { throw CocoaError(.fileWriteUnknown) }
        return data as Data
    }
}
