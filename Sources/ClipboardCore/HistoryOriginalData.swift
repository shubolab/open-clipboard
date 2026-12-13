import Foundation

extension HistoryStore {
    /// Exports the available representations of one clip. Returns false when it is no longer in history.
    public func exportOriginalData(for id: Int64, to destination: URL) throws -> Bool {
        try ensureSeparateFromDatabase(destination)
        guard let payload = try payload(for: id) else { return false }
        let staging = destination.deletingLastPathComponent().appendingPathComponent(".clipboard-\(UUID()).json")
        try Self.createPrivateFileIfNeeded(staging)
        defer { try? FileManager.default.removeItem(at: staging) }

        let output = try FileHandle(forWritingTo: staging)
        do {
            try Self.writeOriginalData(payload, to: output)
            try output.close()
        } catch {
            try? output.close()
            throw error
        }
        try Self.installExport(stagedAt: staging, destination: destination)
        return true
    }

    private static func writeOriginalData(_ payload: ClipboardPayload, to output: FileHandle) throws {
        let encoder = JSONEncoder()
        // A chunk divisible by three can be encoded without padding in the middle of a value.
        let chunkSize = 48 * 1024

        func write(_ text: String) throws {
            try output.write(contentsOf: Data(text.utf8))
        }

        func writeItem(_ item: ClipboardItem, indent: String) throws {
            try write("[\n")
            for (index, representation) in item.representations.enumerated() {
                if index > 0 { try write(",\n") }
                try write("\(indent)  {\n\(indent)    \"data\": \"")
                let data = representation.data
                for start in stride(from: data.startIndex, to: data.endIndex, by: chunkSize) {
                    let chunk = data[start..<min(start + chunkSize, data.endIndex)]
                    try output.write(contentsOf: chunk.base64EncodedData())
                }
                try write("\",\n\(indent)    \"type\": ")
                try output.write(contentsOf: encoder.encode(representation.type))
                try write("\n\(indent)  }")
            }
            try write("\n\(indent)]")
        }

        if payload.items.count == 1, let item = payload.items.first {
            try writeItem(item, indent: "")
        } else {
            // Keep separate pasteboard items distinct when a history entry represents a batch.
            try write("[\n")
            for (index, item) in payload.items.enumerated() {
                if index > 0 { try write(",\n") }
                try write("  ")
                try writeItem(item, indent: "  ")
            }
            try write("\n]")
        }
        try write("\n")
    }
}
