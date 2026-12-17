// Synthetic data only. The two real ClipboardCore builds write the SQLite
// schema and binary property lists. No AppKit or system pasteboard access.
import Foundation
import ClipboardCore

let scratch = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
try FileManager.default.createDirectory(at: scratch, withIntermediateDirectories: false)
defer { try? FileManager.default.removeItem(at: scratch) }
let store = try HistoryStore(url: scratch.appendingPathComponent("mixed.sqlite"))
let output = URL(fileURLWithPath: CommandLine.arguments[1])
precondition(!FileManager.default.fileExists(atPath: output.path))

typealias Rep = ClipboardRepresentation
func plain(_ value: String, type: String = "public.utf8-plain-text") -> Rep {
    Rep(type: type, data: Data(value.utf8))
}
func names(_ values: [Any], format: PropertyListSerialization.PropertyListFormat) throws -> Rep {
    Rep(type: "NSFilenamesPboardType", data: try PropertyListSerialization.data(fromPropertyList: values, format: format, options: 0))
}
var order: Double = 0
func add(_ kind: ClipKind, _ name: String, _ sets: [[Rep]]) throws {
    order += 1
    let id = try store.record(.init(kind: kind, title: name, text: "not the payload", sourceApp: "Notes",
        sourceBundleID: "com.apple.Notes", payload: .init(items: sets.map(ClipboardItem.init(representations:))),
        createdAt: Date(timeIntervalSince1970: 1_700_000_000 + order)))
    try store.rename(id, title: name)
}

let png = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAYAAAD0In+KAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAAEnQAABJ0Ad5mH3gAAAAOSURBVBhXY/jPwABC/wEP+QP98+IdQAAAAABJRU5ErkJggg=="
let image = Rep(type: "public.png", data: Data(base64Encoded: png)!)
try add(.text, "窄字符", [[plain("清晨的湖面 🌿", type: "public.plain-text")]])
try add(.text, "宽字符", [[Rep(type: "public.plain-text", data: "鸢尾 🌼".data(using: .utf16)!)]])
let path = "/Users/example/北岸 记事.txt"
try add(.file, "旧文件组", [[try names([path, "/Volumes/Photos/湖畔.png", path], format: .binary)]])
try add(.file, "文件清单", [[try names(["/tmp/蓝天 & 雨.md", "/tmp/Sample.pdf"], format: .xml), plain("wrong paths")]])
try add(.image, "图文手记", [[image], [plain("沿着堤岸"), plain("<b>沿着</b>堤岸", type: "public.html")], [image]])
let photo = "<i>日出</i><img alt=\"薄雾\" src=\"data:image/png;base64,\(png)\">湖边"
try add(.richText, "嵌图长信", [[plain("日出薄雾湖边"), plain(photo, type: "public.html")], [plain("林中小路")]])
try add(.richText, "文字优先", [[plain("日光"), plain("<b>日光</b>", type: "public.html"), image], [plain("轻风")]])
try add(.text, "多段正文", [[plain("秋日"), image], [plain("晨雾"), image]])
// None of the following should become an incomplete selection or filename.
try add(.file, "错误清单", [[try names([path, 3], format: .binary), plain("only a title")]])
try add(.image, "残缺的图组", [[image], [plain("not a picture", type: "public.png")]])
try add(.text, "私有数据", [[plain("Incomplete")], [plain("Private"), plain("1", type: "org.nspasteboard.ConcealedType")]])
try store.exportArchive(to: output)
print("Stored", try store.entries().count, "clips")
