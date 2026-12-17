// Test-only bridge to the actual ClipboardCore from origin/main.
// Build with swiftc -I <core> -L <core> -lClipboardCore -I Sources/CSQLite.
import Foundation
import ClipboardCore

let temp = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
try FileManager.default.createDirectory(at: temp, withIntermediateDirectories: false)
defer { try? FileManager.default.removeItem(at: temp) }
let store = try HistoryStore(url: temp.appendingPathComponent("test.sqlite"))
let archive = URL(fileURLWithPath: CommandLine.arguments[1])
let mode = CommandLine.arguments.dropFirst(2).first
if mode == "--check" || mode == "--defaults" || mode == "--defaults-en" {
    // Same names as HistoryCollectionLayout.swift and zh-Hans.lproj.
    if mode != "--check" {
        let names: [DefaultSmartList: String] = mode == "--defaults-en"
            ? [.today: "Today", .text: "Text", .image: "Image", .link: "Links"]
            : [.today: "今天", .text: "文本", .image: "图像", .link: "链接"]
        _ = try store.installDefaultSmartLists(named: names)
    }
    try store.importArchive(from: archive)
    let rows = try store.entries(limit: 10000)
    let visible = try store.entries(limit: 10000, excludingHiddenFromHistory: true)
    let pins = try store.entries(pinnedOnly: true)
    print("Total", rows.count, "visible", visible.count)
    print("Pins", try store.pinnedSortMode(), pins.map(\.title))
    print("Groups", try store.lists().count)
    for list in try store.lists() {
        let entries = try store.entries(listID: list.id)
        if mode != "--check" {
            print("Members", list.name, entries.count)
            continue
        }
        print(list.name, list.sortMode, list.rule == nil ? "plain" : "smart", entries.map(\.title))
    }
    for row in rows {
        let payload = try store.payload(for: row.id)!
        print(row.title, row.kind, payload.items.flatMap { $0.representations.map { "\($0.type):\($0.data.count)" } })
    }
    if CommandLine.arguments.count > 3 {
        try store.exportArchive(to: URL(fileURLWithPath: CommandLine.arguments[3]))
    }
} else {
    precondition(!FileManager.default.fileExists(atPath: archive.path))
    func item(_ type: String, _ text: String) -> ClipboardRepresentation {
        .init(type: type, data: Data(text.utf8))
    }
    func plain(_ text: String) -> ClipboardRepresentation { item("public.utf8-plain-text", text) }
    var index: Double = 0
    @discardableResult
    func add(_ kind: ClipKind, _ title: String, _ text: String?, _ items: [[ClipboardRepresentation]]) throws -> Int64 {
        index += 1
        return try store.record(.init(kind: kind, title: title, text: text, sourceApp: "Notes",
            sourceBundleID: "com.apple.Notes", payload: .init(items: items.map(ClipboardItem.init(representations:))),
            createdAt: Date(timeIntervalSince1970: 1_700_000_000.25 + index)))
    }
    let original = "雾桥归档 · 春潮 🪷\n" + String(repeating: "潮", count: 2700) + "｜完整尾部"
    let a = try add(.text, "雾桥", original, [[plain(original), item("public.plain-text", original)]])
    try store.rename(a, title: "雾桥手记")
    let b = try add(.richText, "春潮来信", "春潮来信", [[
        item("public.html", "<p><strong>春潮</strong>来信</p>"), plain("春潮来信")]])
    let url = "https://example.org/path?q=spring"
    let c = try add(.link, "Spring", url, [[item("public.url", url), item("public.url-name", "Spring"), plain(url)]])
    try add(.text, "多段", "北岸\n南岸", [[plain("北岸")], [plain("南岸")]])
    try add(.color, "#00AABB", "#00AABB", [[plain("#00AABB")]])
    try add(.file, "雾桥.txt", nil, [[item("public.file-url", "file:///Users/test/%E9%9B%BE%E6%A1%A5.txt")]])
    try add(.text, "旧编码", "旧编码", [[.init(type: "public.utf16-external-plain-text", data: "旧编码".data(using: .utf16)!) ]])
    let png = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAYAAAD0In+KAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAAEnQAABJ0Ad5mH3gAAAAOSURBVBhXY/jPwABC/wEP+QP98+IdQAAAAABJRU5ErkJggg=="
    try add(.image, "双色", nil, [[.init(type: "public.png", data: Data(base64Encoded: png)!)]])
    try add(.other, "不能当作正文", "仅摘要", [[item("example.unsupported", "opaque")]])
    try store.setPinned(true, entryIDs: [a,c])
    try store.reorderPinned([a,c])
    let group = try store.createList(name: "雾桥资料", sortMode: .manual)
    try store.setMembership(true, entryIDs: [a,b,c], listID: group)
    try store.reorderMemberships([b,a,c], listID: group)
    try store.setHiddenFromHistory(true, entryIDs: [b])
    _ = try store.createList(name: "春潮精选", rule: .init(matchMode: .any, conditions: [
        .containsText("春潮"), .kinds([.link,.image]), .sourceApps(["com.apple.Notes"])]))
    _ = try store.createList(name: "雾桥文档", rule: .init(matchMode: .all, conditions: [
        .fileExtensions(["doc","txt"]), .pastDays(14)]))
    if CommandLine.arguments.contains("--legacy") {
        _ = try store.createList(name: "雾桥检索", rule: .init(search: "春潮", kinds: [.text,.richText], sourceBundleIDs: ["com.apple.Notes"], maxAgeDays: 3650))
    }
    _ = try store.installDefaultSmartLists(named: [.text:"Mac 文本",.image:"Mac 图片",.today:"Mac 今天",.link:"Mac 链接"])
    try store.exportArchive(to: archive)
}
