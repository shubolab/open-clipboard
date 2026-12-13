// swift-tools-version: 5.9
import PackageDescription

var products: [Product] = [
    .library(name: "ClipboardCore", targets: ["ClipboardCore"]),
    .executable(name: "ClipboardCoreChecks", targets: ["ClipboardCoreChecks"]),
]
var targets: [Target] = [
    .systemLibrary(name: "CSQLite",
                   providers: [.apt(["libsqlite3-dev"])]),
    .target(name: "ClipboardCore", dependencies: ["CSQLite"]),
    .executableTarget(name: "ClipboardCoreChecks", dependencies: ["ClipboardCore", "CSQLite"], path: "Tests/ClipboardCoreTests"),
]

#if os(macOS)
products.append(.executable(name: "OpenClipboard", targets: ["OpenClipboard"]))
targets.append(.executableTarget(name: "OpenClipboard", dependencies: ["ClipboardCore"]))
#endif

let package = Package(
    name: "OpenClipboard",
    platforms: [.macOS(.v14)],
    products: products,
    targets: targets,
    swiftLanguageVersions: [.v5]
)
