import Darwin
import Foundation

/// The caller holds the application instance lock across begin and finish.
/// Only a complete marker left by a different launch suggests an unclean exit.
struct ManualSessionMarker {
    private static let name = ".manual-session"
    private static let prefix = "OC1:"
    private let directory: URL
    private let id = UUID()

    init(directory: URL) {
        self.directory = directory
    }

    func begin() throws -> Bool {
        try withDirectory { folder in
            let previous = try read(in: folder)
            guard previous != .unavailable, previous != .session(id) else { return false }
            let temporary = "\(Self.name).\(id.uuidString)"
            let fd = Darwin.openat(folder, temporary, O_WRONLY | O_CREAT | O_EXCL | O_NOFOLLOW | O_CLOEXEC, 0o600)
            guard fd >= 0 else { throw Self.fileError() }
            do {
                let handle = FileHandle(fileDescriptor: fd, closeOnDealloc: true)
                try handle.write(contentsOf: Data((Self.prefix + id.uuidString).utf8))
                try handle.close()
                guard renameat(folder, temporary, folder, Self.name) == 0 else { throw Self.fileError() }
            } catch {
                unlinkat(folder, temporary, 0)
                throw error
            }
            if case .session = previous { return true }
            return false
        }
    }

    func finish() throws {
        try remove(ownedBy: id)
    }

    /// A managed launch or an explicit opt-out supersedes any manual session.
    func discard() throws {
        try remove(ownedBy: nil)
    }

    private func remove(ownedBy owner: UUID?) throws {
        try withDirectory { folder in
            guard case .session(let token) = try read(in: folder), owner == nil || owner == token else { return }
            if unlinkat(folder, Self.name, 0) != 0, errno != ENOENT { throw Self.fileError() }
        }
    }

    private enum Entry: Equatable {
        case unavailable, empty, session(UUID)
    }

    private func read(in folder: Int32) throws -> Entry {
        var info = stat()
        guard fstatat(folder, Self.name, &info, AT_SYMLINK_NOFOLLOW) == 0 else {
            if errno == ENOENT { return .empty }
            throw Self.fileError()
        }
        guard info.st_mode & S_IFMT == S_IFREG, info.st_nlink == 1 else { return .unavailable }
        let size = Self.prefix.utf8.count + 36
        guard info.st_size == size else { return .empty }
        let fd = Darwin.openat(folder, Self.name, O_RDONLY | O_NOFOLLOW | O_NONBLOCK | O_CLOEXEC)
        guard fd >= 0 else { throw Self.fileError() }
        let handle = FileHandle(fileDescriptor: fd, closeOnDealloc: true)
        guard let bytes = try handle.read(upToCount: size + 1), bytes.count == size,
              let text = String(data: bytes, encoding: .ascii), text.hasPrefix(Self.prefix),
              let token = UUID(uuidString: String(text.dropFirst(Self.prefix.count))),
              text == Self.prefix + token.uuidString, token.uuid.6 & 0xf0 == 0x40,
              token.uuid.8 & 0xc0 == 0x80 else { return .empty }
        return .session(token)
    }

    private func withDirectory<T>(_ action: (Int32) throws -> T) throws -> T {
        let fd = directory.withUnsafeFileSystemRepresentation { path -> Int32 in
            guard let path else { return -1 }
            return Darwin.open(path, O_RDONLY | O_DIRECTORY | O_NOFOLLOW | O_CLOEXEC)
        }
        guard fd >= 0 else { throw Self.fileError() }
        defer { Darwin.close(fd) }
        return try action(fd)
    }

    private static func fileError() -> POSIXError {
        POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO)
    }
}
