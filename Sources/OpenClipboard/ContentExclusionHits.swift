import Foundation

struct ContentExclusionHit: Codable, Equatable, Sendable {
    let count: Int
    let lastHit: Date
}

final class ContentExclusionHits: @unchecked Sendable {
    private static let key = "contentExclusionHits"
    private static let maximumStoredBytes = 32 * 1024

    private let defaults: UserDefaults
    private let lock = NSLock()
    private let writes = DispatchQueue(label: "dev.openclipboard.exclusion-statistics", qos: .utility)
    private var ruleLifetimes: [UUID: UInt64]
    private var nextLifetime: UInt64 = 0
    private var cachedHits: [UUID: ContentExclusionHit]?
    private var lastCountedVersion: Int?
    private var dirty = false
    private var pendingWrite: DispatchWorkItem?

    init(defaults: UserDefaults, ruleIDs: Set<UUID>) {
        self.defaults = defaults
        ruleLifetimes = Dictionary(uniqueKeysWithValues: ruleIDs.map { ($0, 0) })
    }

    func statistics(for ruleID: UUID) -> ContentExclusionHit? {
        lock.withLock { loadHits()[ruleID] }
    }

    func lifetimes() -> [UUID: UInt64] {
        lock.withLock { ruleLifetimes }
    }

    /// Capture submits early and payload-based exclusions in the same serial order.
    @discardableResult
    func record(ruleID: UUID, clipboardVersion: Int, at date: Date = .now, lifetime: UInt64? = nil) -> Bool {
        lock.withLock {
            guard let currentLifetime = ruleLifetimes[ruleID], lifetime == nil || lifetime == currentLifetime,
                  clipboardVersion != lastCountedVersion, date.timeIntervalSinceReferenceDate.isFinite else { return false }
            var hits = loadHits()
            let previous = hits[ruleID]?.count ?? 0
            hits[ruleID] = ContentExclusionHit(count: previous == Int.max ? previous : previous + 1, lastHit: date)
            cachedHits = hits
            lastCountedVersion = clipboardVersion
            dirty = true
            scheduleWrite()
            return true
        }
    }

    func retainRules(_ ids: Set<UUID>) {
        lock.withLock {
            guard Set(ruleLifetimes.keys) != ids else { return }
            let hits = loadHits()
            let retainedHits = hits.filter { ids.contains($0.key) }
            cachedHits = retainedHits
            if hits.count != retainedHits.count { dirty = true }

            nextLifetime &+= 1
            ruleLifetimes = Dictionary(uniqueKeysWithValues: ids.map { ($0, ruleLifetimes[$0] ?? nextLifetime) })
            // Flush removals immediately so reimporting the same identifier starts fresh.
            flushLocked()
        }
    }

    func flush() {
        lock.withLock { flushLocked() }
    }

    private func loadHits() -> [UUID: ContentExclusionHit] {
        if let cachedHits { return cachedHits }
        guard let data = defaults.data(forKey: Self.key) else {
            cachedHits = [:]
            return [:]
        }
        guard data.count <= Self.maximumStoredBytes,
              let stored = try? JSONDecoder().decode([String: ContentExclusionHit].self, from: data) else {
            dirty = true
            cachedHits = [:]
            return [:]
        }
        var hits: [UUID: ContentExclusionHit] = [:]
        for (identifier, hit) in stored {
            guard let id = UUID(uuidString: identifier), ruleLifetimes[id] != nil, hit.count > 0,
                  hit.lastHit.timeIntervalSinceReferenceDate.isFinite else { continue }
            hits[id] = hit
        }
        if hits.count != stored.count { dirty = true }
        cachedHits = hits
        return hits
    }

    private func scheduleWrite() {
        guard pendingWrite == nil else { return }
        let write = DispatchWorkItem { [weak self] in self?.flush() }
        pendingWrite = write
        writes.asyncAfter(deadline: .now() + .seconds(2), execute: write)
    }

    private func flushLocked() {
        pendingWrite?.cancel()
        pendingWrite = nil
        guard dirty, let cachedHits else { return }
        if cachedHits.isEmpty {
            defaults.removeObject(forKey: Self.key)
        } else {
            let entries = Dictionary(uniqueKeysWithValues: cachedHits.map { ($0.key.uuidString, $0.value) })
            guard let data = try? JSONEncoder().encode(entries) else { return }
            defaults.set(data, forKey: Self.key)
        }
        dirty = false
    }
}
