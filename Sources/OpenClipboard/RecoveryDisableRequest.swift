import Darwin
import Foundation

struct RecoveryDisableRequest: Equatable {
    private static let lifetime: TimeInterval = 60

    private let directory: URL
    let token: UUID

    init(directory: URL, token: UUID) {
        self.directory = directory
        self.token = token
    }

    private var requestDirectory: URL {
        directory.appendingPathComponent(".recovery-disable-\(token.uuidString)", isDirectory: true)
    }

    private var requestFile: URL { requestDirectory.appendingPathComponent("request") }
    private var readyFile: URL { requestDirectory.appendingPathComponent("ready") }

    func create() throws {
        try FileManager.default.createDirectory(at: requestDirectory, withIntermediateDirectories: false,
                                                attributes: [.posixPermissions: 0o700])
        do {
            try Data(token.uuidString.utf8).write(to: requestFile, options: .atomic)
        } catch {
            try? cancel()
            throw error
        }
    }

    var isValid: Bool {
        guard let values = try? requestFile.resourceValues(forKeys: [.contentModificationDateKey]),
              let modified = values.contentModificationDate,
              (0..<Self.lifetime).contains(Date.now.timeIntervalSince(modified)) else { return false }
        return Self.readSmallFile(requestFile, limit: 36) == token.uuidString
    }

    func acknowledge() throws -> Bool {
        guard isValid else { return false }
        let message = "\(token.uuidString)\n\(getpid())\n"
        do {
            // Only one child claims the request. A final newline marks a complete acknowledgement.
            try Data(message.utf8).write(to: readyFile, options: .withoutOverwriting)
        } catch let error as CocoaError where error.code == .fileWriteFileExists || !isValid {
            return false
        }
        return isValid
    }

    var acknowledgedProcess: pid_t? {
        guard isValid, let message = Self.readSmallFile(readyFile, limit: 48) else { return nil }
        let lines = message.split(separator: "\n", omittingEmptySubsequences: false)
        guard lines.count == 3, lines[0] == token.uuidString, lines[2].isEmpty,
              let pid = pid_t(lines[1]), pid > 1, pid != getpid(),
              Self.isRunning(pid), isValid else { return nil }
        return pid
    }

    func cancel() throws {
        do {
            try FileManager.default.removeItem(at: requestDirectory)
        } catch let error as CocoaError where error.code == .fileNoSuchFile {
            return
        }
    }

    private static func isRunning(_ pid: pid_t) -> Bool {
        var query = [CTL_KERN, KERN_PROC, KERN_PROC_PID, pid]
        var process = kinfo_proc()
        var size = MemoryLayout<kinfo_proc>.size
        // An exited child can still have a PID until its parent reaps it.
        return sysctl(&query, UInt32(query.count), &process, &size, nil, 0) == 0
            && size == MemoryLayout<kinfo_proc>.size && Int32(process.kp_proc.p_stat) != SZOMB
    }

    private static func readSmallFile(_ url: URL, limit: Int) -> String? {
        let descriptor = url.withUnsafeFileSystemRepresentation { path -> Int32 in
            guard let path else { return -1 }
            return Darwin.open(path, O_RDONLY | O_CLOEXEC | O_NOFOLLOW | O_NONBLOCK)
        }
        guard descriptor >= 0 else { return nil }
        let handle = FileHandle(fileDescriptor: descriptor, closeOnDealloc: true)
        var details = stat()
        guard fstat(descriptor, &details) == 0, details.st_mode & S_IFMT == S_IFREG,
              details.st_size <= limit, let bytes = try? handle.read(upToCount: limit + 1),
              bytes.count <= limit else { return nil }
        return String(data: bytes, encoding: .utf8)
    }
}
