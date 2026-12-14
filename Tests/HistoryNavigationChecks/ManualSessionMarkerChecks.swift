import Foundation
@testable import OpenClipboard

extension HistoryNavigationChecks {
    static func checkManualSessionMarker() throws {
        let files = FileManager.default
        let directory = files.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        try files.createDirectory(at: directory, withIntermediateDirectories: false)
        defer { try? files.removeItem(at: directory) }
        let marker = directory.appendingPathComponent(".manual-session")
        let other = directory.appendingPathComponent("other")
        func start(_ session: ManualSessionMarker, interrupted: Bool) throws {
            let previous = try session.begin()
            try expect(previous == interrupted, "Only an unfinished manual launch should trigger a suggestion")
        }

        let first = ManualSessionMarker(directory: directory)
        try start(first, interrupted: false)
        let valid = try Data(contentsOf: marker)
        let mode = try files.attributesOfItem(atPath: marker.path)[.posixPermissions] as? NSNumber
        try expect(valid.count == 40 && mode?.intValue == 0o600, "Session marker must be small and private")
        try start(first, interrupted: false)
        let next = ManualSessionMarker(directory: directory)
        try start(next, interrupted: true)
        try first.finish()
        let updated = try Data(contentsOf: marker)
        try expect(updated != valid, "Late cleanup must preserve the new session's marker")
        try next.finish()
        try next.finish()
        let remaining = try files.contentsOfDirectory(atPath: directory.path)
        try expect(remaining.isEmpty, "Clean shutdown must remove the marker without leaving sidecars")

        try start(first, interrupted: false)
        try next.discard()
        try expect(!files.fileExists(atPath: marker.path), "A managed launch can discard a stale manual marker")
        try next.discard()

        for data in [Data(), Data(valid.prefix(10)), Data(repeating: 0xff, count: valid.count),
                     Data("OC1:00000000-0000-0000-0000-000000000000".utf8),
                     Data("OC1:".utf8) + Data(repeating: 0x78, count: 36), valid + Data([0])] {
            try data.write(to: marker)
            try first.finish()
            try next.discard()
            let before = try Data(contentsOf: marker)
            try expect(before == data, "Cleanup must ignore malformed session files")
            let repaired = ManualSessionMarker(directory: directory)
            try start(repaired, interrupted: false)
            try start(next, interrupted: true)
            try next.finish()
        }

        try valid.write(to: marker)
        let oversized = try FileHandle(forWritingTo: marker)
        try oversized.truncate(atOffset: 4 * 1_024 * 1_024)
        try oversized.close()
        try start(next, interrupted: false)
        try next.finish()

        try valid.write(to: other)
        try files.createSymbolicLink(at: marker, withDestinationURL: other)
        try first.finish()
        try next.discard()
        try start(next, interrupted: false)
        try next.finish()
        let destination = try files.destinationOfSymbolicLink(atPath: marker.path)
        let target = try Data(contentsOf: other)
        try expect(destination == other.path && target == valid, "Never follow or replace a linked marker")
        try files.removeItem(at: marker)
        try files.linkItem(at: other, to: marker)
        try first.finish()
        try next.discard()
        try start(next, interrupted: false)
        try next.finish()
        let linked = try Data(contentsOf: marker)
        try expect(linked == valid, "Leave a multiply linked marker alone")
        try files.removeItem(at: marker)
        try files.createDirectory(at: marker, withIntermediateDirectories: false)
        try start(next, interrupted: false)
        try next.finish()
        try next.discard()
        _ = try files.contentsOfDirectory(atPath: marker.path)
        print("PASS clean and interrupted manual launches, late cleanup, invalid files, links and directories")
    }
}
