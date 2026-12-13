import AppKit
import ClipboardCore
@testable import OpenClipboard

/// Use separate processes for setup and each measurement so allocations from
/// producing the images or the previous run don't mask the cost of a drag.
@main @MainActor
struct CheckDragMemory {
    private static let imageCount = 24

    private static func memoryMiB() -> Double {
        var info = task_vm_info_data_t()
        var count = mach_msg_type_number_t(MemoryLayout.size(ofValue: info) / MemoryLayout<integer_t>.stride)
        let status = withUnsafeMutablePointer(to: &info) {
            $0.withMemoryRebound(to: integer_t.self, capacity: Int(count)) {
                task_info(mach_task_self_, task_flavor_t(TASK_VM_INFO), $0, &count)
            }
        }
        precondition(status == KERN_SUCCESS)
        return Double(info.phys_footprint) / 1_048_576
    }

    private static func seed(_ store: HistoryStore) throws {
        for index in 0..<imageCount {
            try autoreleasepool {
                let bitmap = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: 1024, pixelsHigh: 512,
                                              bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false,
                                              colorSpaceName: .deviceRGB, bytesPerRow: 4096, bitsPerPixel: 32)!
                bitmap.bitmapData!.initialize(repeating: UInt8(index), count: bitmap.bytesPerRow * bitmap.pixelsHigh)
                let data = bitmap.tiffRepresentation(using: .none, factor: 0)!
                let tiff = ClipboardRepresentation(type: NSPasteboard.PasteboardType.tiff.rawValue, data: data)
                _ = try store.record(.init(kind: .image, title: "Fixture \(index)",
                                           payload: .init(items: [.init(representations: [tiff])])))
            }
        }
    }

    static func main() throws {
        NSApplication.shared.setActivationPolicy(.prohibited)
        let arguments = CommandLine.arguments
        precondition(arguments.count == 3 && ["seed", "deferred", "inline"].contains(arguments[1]))
        let mode = arguments[1]
        let url = URL(fileURLWithPath: arguments[2], isDirectory: true).appendingPathComponent("drag.sqlite")
        let store = try HistoryStore(url: url)
        if mode == "seed" {
            try seed(store)
            print("Completed drag checks")
            return
        }
        let board = NSPasteboard.withUniqueName()
        defer { board.releaseGlobally() }
        let rows = try store.entries()
        precondition(rows.count == imageCount)
        let totalMiB = Double(rows.reduce(0) { $0 + $1.byteCount }) / 1_048_576
        let base = memoryMiB()
        let start = DispatchTime.now().uptimeNanoseconds
        let group: NSPasteboardWriting
        if mode == "deferred" {
            group = HistoryDragGroup.selection(rows.map(\.id), in: store)!
        } else {
            let inline = try rows.flatMap { entry in
                try autoreleasepool {
                    HistoryDrag.writers(for: entry, payload: try store.payload(for: entry.id)!)
                }
            }
            group = HistoryDragGroup.writer(for: inline)!
        }
        let writers = HistoryDragGroup.expand([NSDraggingItem(pasteboardWriter: group)]).compactMap { $0.item as? NSPasteboardWriting }
        let elapsed = Double(DispatchTime.now().uptimeNanoseconds - start) / 1_000_000
        let delta = memoryMiB() - base
        precondition(writers.count == imageCount)
        for writer in writers {
            let promised = writer.writingOptions!(forType: .tiff, pasteboard: board).contains(.promised)
            precondition(promised == (mode == "deferred"))
        }
        let bytes = writers[8].pasteboardPropertyList(forType: .tiff) as? Data
        let original = try store.payload(for: rows[8].id)?.items.first?.representations.first?.data
        precondition(bytes != nil && bytes == original)
        print(mode, String(format: "%d images, %.2f MiB, setup %.1f ms, footprint change %+.2f MiB",
                           imageCount, totalMiB, elapsed, delta))
        print("Completed drag checks")
    }
}
