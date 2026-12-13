import AppKit
import ClipboardCore
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkExcelCapture() throws {
        let board = NSPasteboard.withUniqueName()
        defer { board.releaseGlobally() }
        let source = NSPasteboard.PasteboardType("org.nspasteboard.source")
        var captured: ClipDraft?
        let clipboard = MacClipboard(pasteboard: board) { draft, _, _ in captured = draft }

        func write(size: Int = 100_001, app: String = "com.microsoft.Excel", text: String? = "A\tB",
                   htmlFirst: Bool = true, concealed: Bool = false, provider: ExcelCaptureProvider? = nil) throws {
            let item = NSPasteboardItem()
            if !htmlFirst, let text { try expect(item.setString(text, forType: .string), "Write leading plain text") }
            if let provider {
                try expect(item.setDataProvider(provider, forTypes: [.html, .pdf]), "Promise Excel formats")
            } else {
                try expect(item.setData(Data(repeating: 0x61, count: size), forType: .html), "Write Excel HTML")
            }
            if htmlFirst, let text { try expect(item.setString(text, forType: .string), "Write Excel plain text") }
            if concealed { try expect(item.setData(Data(), forType: MacClipboard.concealedType), "Mark as sensitive") }
            try expect(item.setString(app, forType: source), "Identify the clipboard source")
            board.clearContents()
            try expect(board.writeObjects([item]), "Write an isolated spreadsheet fixture")
            try expect(board.types?.first == (htmlFirst ? .html : .string), "Preserve the advertised format order")
        }

        try write(size: 100_000)
        try expect(clipboard.captureCurrent() && captured?.kind == .richText
                   && captured?.payload.byteCount == 100_003, "Exactly 100,000 HTML bytes keep formatting")
        try write()
        let version = board.changeCount
        try expect(clipboard.captureCurrent() && captured?.kind == .text && captured?.text == "A\tB"
                   && captured?.payload.byteCount == 3 && captured?.sourceBundleID == "com.microsoft.Excel",
                   "By default, 100,001 HTML bytes retain only Excel's supplied plain text")
        try expect(board.changeCount == version && board.types?.contains(.html) == true,
                   "Capture must leave the source pasteboard intact")
        clipboard.savePlainTextForExcelContentOver100K = false
        try expect(clipboard.captureCurrent() && captured?.kind == .richText, "Allow full Excel capture when disabled")
        clipboard.savePlainTextForExcelContentOver100K = true
        try write(app: "dev.openclipboard.tests.other")
        try expect(clipboard.captureCurrent() && captured?.kind == .richText, "Other HTML sources retain formatting")
        try write(htmlFirst: false)
        try expect(clipboard.captureCurrent() && captured?.kind == .richText, "Only leading HTML triggers the limit")
        try write(text: nil)
        try expect(!clipboard.captureCurrent(), "Do not parse large Excel HTML to synthesize missing plain text")
        try write(text: " \n")
        try expect(!clipboard.captureCurrent(), "Blank-text filtering still applies")
        try write()
        clipboard.maximumBytes = 2
        try expect(!clipboard.captureCurrent(), "The retained string must fit the clipboard budget")
        clipboard.maximumBytes = 3
        try expect(clipboard.captureCurrent() && captured?.payload.byteCount == 3,
                   "Discarded HTML does not consume the string's byte budget")
        clipboard.maximumBytes = 1_000_000
        try write(concealed: true)
        clipboard.skipConcealed = false
        try expect(clipboard.captureCurrent() && captured?.payload.items.first?.representations.map(\.type)
                     == [NSPasteboard.PasteboardType.string.rawValue, MacClipboard.concealedType.rawValue],
                   "Allowed sensitive text retains the concealment marker when pasted again")
        clipboard.skipConcealed = true

        let provider = ExcelCaptureProvider()
        try write(concealed: true, provider: provider)
        try expect(!clipboard.captureCurrent() && provider.requests.isEmpty, "Concealed copies skip HTML inspection")
        try write(provider: provider)
        clipboard.excludedBundleIDs = ["com.microsoft.Excel"]
        try expect(!clipboard.captureCurrent() && provider.requests.isEmpty, "Blocked apps skip HTML inspection")
        clipboard.excludedBundleIDs = []
        let formatRule = ClipboardExclusionRule(field: .pasteboardType, operation: .isExactly,
                                               pattern: NSPasteboard.PasteboardType.pdf.rawValue)
        clipboard.contentExclusions = .init([formatRule])
        try expect(!clipboard.captureCurrent() && provider.requests.isEmpty,
                   "Exclusion rules see all advertised types before Excel filtering")
        let textRule = ClipboardExclusionRule(field: .text, operation: .isExactly, pattern: "A\tB")
        clipboard.contentExclusions = .init([textRule])
        if case .matched(let rule) = clipboard.testContentExclusions().result {
            try expect(rule.id == textRule.id && provider.requests == [.html],
                       "Diagnostics match the retained text without requesting PDF")
        } else {
            try expect(false, "Excel plain text must reach text rule diagnostics")
        }
        clipboard.contentExclusions = .init([])
        try expect(clipboard.captureCurrent() && captured?.kind == .text && !provider.requests.contains(.pdf),
                   "Excel capture never requests the promised PDF")
        print("PASS isolated Excel capture, HTML threshold, format priority, size limit and exclusion ordering")
    }
}

private final class ExcelCaptureProvider: NSObject, NSPasteboardItemDataProvider {
    private let lock = NSLock()
    private var types: [NSPasteboard.PasteboardType] = []
    var requests: [NSPasteboard.PasteboardType] { lock.withLock { types } }

    func pasteboard(_ pasteboard: NSPasteboard?, item: NSPasteboardItem, provideDataForType type: NSPasteboard.PasteboardType) {
        lock.withLock { types.append(type) }
        item.setData(Data(repeating: 0x61, count: type == .html ? 100_001 : 1), forType: type)
    }
}
