import ClipboardCore
import Foundation
import Darwin

/// Each invocation starts with a fresh process. The incoming bytes already
/// exist at the baseline, as they would after reading the pasteboard.
@main
struct CheckCaptureMemory {
    private static func peakMiB() -> Double {
        var info = task_vm_info_data_t()
        var count = mach_msg_type_number_t(MemoryLayout.size(ofValue: info) / MemoryLayout<integer_t>.stride)
        let status = withUnsafeMutablePointer(to: &info) {
            $0.withMemoryRebound(to: integer_t.self, capacity: Int(count)) {
                task_info(mach_task_self_, task_flavor_t(TASK_VM_INFO), $0, &count)
            }
        }
        precondition(status == KERN_SUCCESS)
        return Double(info.ledger_phys_footprint_peak) / 1_048_576
    }

    static func main() throws {
        let args = CommandLine.arguments
        guard args.count == 4, ["text", "image"].contains(args[1]),
              ["new", "repeat", "changed"].contains(args[2]) else { throw CocoaError(.fileReadUnknown) }
        let image = args[1] == "image"
        let changed = args[2] == "changed"
        let url = URL(fileURLWithPath: args[3], isDirectory: true).appendingPathComponent(args[1] + ".sqlite")
        let store = try HistoryStore(url: url)
        let previous = try store.entries().first
        guard (args[2] == "new") == (previous == nil) else { throw CocoaError(.fileReadCorruptFile) }
        var bytes = Data(repeating: 0x61, count: (image ? 24 : 6) * 1_048_576)
        // Preserve the fingerprint samples and indexed text prefix.
        if changed { bytes[bytes.count / 2] = 0x62 }
        let format = ClipboardRepresentation(type: image ? "public.tiff" : "public.utf8-plain-text", data: bytes)
        let draft = ClipDraft(kind: image ? .image : .text, title: args[1],
                              text: image ? nil : String(decoding: bytes, as: UTF8.self),
                              payload: .init(items: [.init(representations: [format])]))
        let base = peakMiB()
        let started = ProcessInfo.processInfo.systemUptime
        let ids = try store.recordCaptured([draft])
        let elapsed = ProcessInfo.processInfo.systemUptime - started
        let peak = peakMiB()
        let entries = try store.entries()
        guard ids.count == 1, entries.count == (changed ? 2 : 1),
              entries.first?.id == ids.first, (ids.first == previous?.id) == (args[2] == "repeat") else {
            throw CocoaError(.fileReadCorruptFile)
        }
        print(String(format: "Capture %@ %@, %.2f MiB peak, %.2f MiB added to peak, %.3f s",
                     args[1], args[2], peak, peak - base, elapsed))
        print("Completed capture checks")
    }
}
