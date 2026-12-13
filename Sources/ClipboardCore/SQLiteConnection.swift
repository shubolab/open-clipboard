import CSQLite
import Foundation

final class SQLiteConnection {
    let handle: OpaquePointer

    init(url: URL, writable: Bool) throws {
        var pointer: OpaquePointer?
        let flags = writable ? SQLITE_OPEN_READWRITE | SQLITE_OPEN_CREATE : SQLITE_OPEN_READONLY
        let code = sqlite3_open_v2(url.path, &pointer, flags | SQLITE_OPEN_FULLMUTEX, nil)
        guard code == SQLITE_OK, let pointer else {
            let message = pointer.flatMap(sqlite3_errmsg).map(String.init(cString:)) ?? "Could not open database"
            sqlite3_close(pointer)
            throw HistoryStoreError.sqlite(code: code, message: message)
        }
        handle = pointer
        try check(sqlite3_busy_timeout(handle, 2_000))
    }

    deinit {
        sqlite3_close_v2(handle)
    }

    func error(_ code: Int32) -> HistoryStoreError {
        .sqlite(code: code, message: String(cString: sqlite3_errmsg(handle)))
    }

    func check(_ code: Int32) throws {
        if code != SQLITE_OK { throw error(code) }
    }

    func execute(_ sql: String) throws {
        try check(sqlite3_exec(handle, sql, nil, nil, nil))
    }

    func statement(_ sql: String, _ parameters: [SQLiteValue] = []) throws -> SQLiteStatement {
        try SQLiteStatement(connection: self, sql: sql, parameters: parameters)
    }

    func withSearchCancellation<Value>(_ cancellation: HistorySearchCancellation?,
                                       _ operation: () throws -> Value) throws -> Value {
        guard let cancellation else { return try operation() }
        try cancellation.checkCancellation()
        return try withExtendedLifetime(cancellation) {
            // The caller owns this reader or holds the writer lock until the callback is removed.
            sqlite3_progress_handler(handle, 256, { context in
                guard let context else { return 0 }
                let cancellation = Unmanaged<HistorySearchCancellation>.fromOpaque(context).takeUnretainedValue()
                #if DEBUG
                cancellation.onProgress?(cancellation)
                #endif
                return cancellation.isCancelled ? 1 : 0
            }, Unmanaged.passUnretained(cancellation).toOpaque())
            defer { sqlite3_progress_handler(handle, 0, nil, nil) }

            do {
                let value = try operation()
                try cancellation.checkCancellation()
                return value
            } catch HistoryStoreError.sqlite(let code, _) where code == SQLITE_INTERRUPT && cancellation.isCancelled {
                throw CancellationError()
            }
        }
    }

    func run(_ sql: String, _ parameters: [SQLiteValue] = []) throws {
        _ = try statement(sql, parameters).next()
    }

    func scalar(_ sql: String, _ parameters: [SQLiteValue] = []) throws -> Int64? {
        let query = try statement(sql, parameters)
        return try query.next() ? query.integer(0) : nil
    }
}

enum SQLiteValue {
    case integer(Int64), real(Double), text(String), blob(Data), null

    static func textOrNull(_ value: String?) -> SQLiteValue {
        value.map(SQLiteValue.text) ?? .null
    }
}

final class SQLiteStatement {
    private let connection: SQLiteConnection
    private let handle: OpaquePointer

    init(connection: SQLiteConnection, sql: String, parameters: [SQLiteValue]) throws {
        self.connection = connection
        var pointer: OpaquePointer?
        try connection.check(sqlite3_prepare_v2(connection.handle, sql, -1, &pointer, nil))
        guard let pointer else { throw connection.error(SQLITE_ERROR) }
        handle = pointer
        try bind(parameters)
    }

    func reset(with parameters: [SQLiteValue]) throws {
        try connection.check(sqlite3_reset(handle))
        try connection.check(sqlite3_clear_bindings(handle))
        try bind(parameters)
    }

    private func bind(_ parameters: [SQLiteValue]) throws {
        let transient = unsafeBitCast(-1, to: sqlite3_destructor_type.self)
        for (index, value) in parameters.enumerated() {
            let position = Int32(index + 1)
            let code: Int32
            switch value {
            case .integer(let number):
                code = sqlite3_bind_int64(handle, position, number)
            case .real(let number):
                code = sqlite3_bind_double(handle, position, number)
            case .text(let text):
                code = text.withCString { sqlite3_bind_text64(handle, position, $0, UInt64(text.utf8.count), transient, UInt8(SQLITE_UTF8)) }
            case .blob(let data) where data.isEmpty:
                code = sqlite3_bind_zeroblob(handle, position, 0)
            case .blob(let data):
                code = data.withUnsafeBytes { sqlite3_bind_blob64(handle, position, $0.baseAddress, UInt64($0.count), transient) }
            case .null:
                code = sqlite3_bind_null(handle, position)
            }
            try connection.check(code)
        }
    }

    deinit {
        sqlite3_finalize(handle)
    }

    /// Execute a write without asking SQLite to retain a second full copy of
    /// a large value. No reference to the buffer may outlive withUnsafeBytes.
    func runWithBorrowedBlob(_ data: Data, at position: Int32) throws {
        try data.withUnsafeBytes { (bytes: UnsafeRawBufferPointer) in
            let code = bytes.isEmpty
                ? sqlite3_bind_zeroblob(handle, position, 0)
                : sqlite3_bind_blob64(handle, position, bytes.baseAddress, UInt64(bytes.count), nil)
            try connection.check(code)
            defer {
                sqlite3_reset(handle)
                sqlite3_clear_bindings(handle)
            }
            _ = try next()
        }
    }

    func next() throws -> Bool {
        let code = sqlite3_step(handle)
        if code == SQLITE_ROW { return true }
        if code == SQLITE_DONE { return false }
        throw connection.error(code)
    }

    func integer(_ column: Int32) -> Int64 { sqlite3_column_int64(handle, column) }
    func real(_ column: Int32) -> Double { sqlite3_column_double(handle, column) }

    func text(_ column: Int32) -> String? {
        guard let bytes = sqlite3_column_text(handle, column) else { return nil }
        return String(decoding: UnsafeBufferPointer(start: bytes, count: Int(sqlite3_column_bytes(handle, column))), as: UTF8.self)
    }

    func blob(_ column: Int32) -> Data? {
        guard sqlite3_column_type(handle, column) != SQLITE_NULL else { return nil }
        guard let bytes = sqlite3_column_blob(handle, column) else { return Data() }
        return Data(bytes: bytes, count: Int(sqlite3_column_bytes(handle, column)))
    }
}
