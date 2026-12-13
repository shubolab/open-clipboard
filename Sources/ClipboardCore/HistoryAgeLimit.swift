import Foundation

/// A rolling window. Existing day limits are fixed 24-hour intervals.
public enum HistoryAgeLimit: Equatable, Sendable {
    case unlimited
    case days(Int)
    case calendarMonths(Int)

    /// Calculate one cutoff per cleanup, never once per clip. Use the local
    /// time of day, clamping the day to the end of a shorter month.
    public func maximumAge(at now: Date, timeZone: TimeZone = .current) -> TimeInterval? {
        switch self {
        case .unlimited:
            return nil
        case .days(let days):
            return days > 0 ? Double(days) * 86_400 : nil
        case .calendarMonths(let months):
            guard months > 0 else { return nil }
            var calendar = Calendar(identifier: .gregorian)
            calendar.timeZone = timeZone
            let unit: Calendar.Component = months == 12 ? .year : .month
            let offset = months == 12 ? -1 : -months
            guard let cutoff = calendar.date(byAdding: unit, value: offset, to: now),
                  cutoff < now else { return nil }
            return now.timeIntervalSince(cutoff)
        }
    }
}
