public struct HistoryUsageStatistics: Equatable, Sendable {
    public let copies: Int64
    public let pastes: Int64
    public let newClips: Int64

    public init(copies: Int64 = 0, pastes: Int64 = 0, newClips: Int64 = 0) {
        self.copies = copies
        self.pastes = pastes
        self.newClips = newClips
    }
}

public enum HistoryReuseAction: Sendable {
    case copy, paste
}

extension HistoryStore {
    static let usageStatisticsSchema = """
        CREATE TABLE IF NOT EXISTS history_usage_statistics (
            id INTEGER PRIMARY KEY CHECK (id = 1),
            copies INTEGER NOT NULL CHECK (copies >= 0),
            pastes INTEGER NOT NULL CHECK (pastes >= 0),
            new_clips INTEGER NOT NULL CHECK (new_clips >= 0)
        );
        """

    public func usageStatistics() throws -> HistoryUsageStatistics {
        try synchronized {
            let query = try connection.statement("SELECT copies, pastes, new_clips FROM history_usage_statistics WHERE id = 1")
            guard try query.next() else { return HistoryUsageStatistics() }
            return HistoryUsageStatistics(copies: query.integer(0), pastes: query.integer(1), newClips: query.integer(2))
        }
    }

    public func recordReuse(_ action: HistoryReuseAction) throws {
        try synchronized {
            switch action {
            case .copy: try incrementUsageStatistics(copies: 1)
            case .paste: try incrementUsageStatistics(pastes: 1)
            }
        }
    }

    func incrementUsageStatistics(copies: Int64 = 0, pastes: Int64 = 0, newClips: Int64 = 0) throws {
        try connection.run("""
            INSERT INTO history_usage_statistics (id, copies, pastes, new_clips) VALUES (1, ?, ?, ?)
            ON CONFLICT (id) DO UPDATE SET
                copies = copies + min(excluded.copies, \(Int64.max) - copies),
                pastes = pastes + min(excluded.pastes, \(Int64.max) - pastes),
                new_clips = new_clips + min(excluded.new_clips, \(Int64.max) - new_clips)
            """, [.integer(copies), .integer(pastes), .integer(newClips)])
    }
}
