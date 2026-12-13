import AppKit

MainActor.assumeIsolated {
    // Check the bundle's own permission without starting the service, opening
    // the user's database or sending a key to the foreground application.
    if CommandLine.arguments.contains("--check-auto-paste") {
        print(MacClipboard.canPostEvents ? "event-posting=allowed" : "event-posting=denied")
        return
    }
    let application = NSApplication.shared
    let delegate = AppDelegate()
    application.setActivationPolicy(.accessory)
    application.delegate = delegate
    application.run()
}
