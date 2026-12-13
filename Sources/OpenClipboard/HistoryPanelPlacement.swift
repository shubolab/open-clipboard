import AppKit
import ColorSync

enum HistoryPanelPosition: String, CaseIterable {
    case menuBar, pointer, lastLocation, centered

    var title: String {
        switch self {
        case .centered: return settingsText("Center of the current display")
        case .pointer: return settingsText("Near the pointer")
        case .menuBar: return settingsText("Near the menu bar icon")
        case .lastLocation: return settingsText("Last window position")
        }
    }
}

struct HistoryPanelLocation: Equatable {
    let displayKey: String
    let offset: NSPoint
}

enum HistoryPanelAnchor {
    case centered
    case pointer(NSPoint)
    case menuBar(NSRect?, whileStarting: (@MainActor () -> NSRect?)? = nil)
    case last(HistoryPanelLocation)
}

enum HistoryPanelPlacement {
    static func panelDefaultSize(visibleHeight: CGFloat?) -> NSSize {
        NSSize(width: 360, height: visibleHeight.map { ($0 * 0.8).rounded() } ?? 640)
    }
    static let standaloneDefaultSize = NSSize(width: 660, height: 480)

    static func displayKey(_ screen: NSScreen) -> String? {
        guard let id = screen.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? NSNumber else { return nil }
        let displayID = CGDirectDisplayID(id.uint32Value)
        if let identifier = CGDisplayCreateUUIDFromDisplayID(displayID)?.takeRetainedValue() {
            return CFUUIDCreateString(nil, identifier) as String
        }
        return "display-\(displayID)"
    }

    static func containsMenuBarButton(_ button: NSRect, screen: NSRect, menuBarHeight: CGFloat) -> Bool {
        guard !button.isEmpty else { return false }
        let midpoint = NSPoint(x: button.midX, y: button.midY)
        let menuBar = NSRect(x: screen.minX, y: screen.maxY - menuBarHeight - 8,
                             width: screen.width, height: menuBarHeight + 8)
        return menuBar.contains(midpoint)
    }

    static func frame(in screen: NSRect, desired: NSSize, minimum: NSSize, anchor: HistoryPanelAnchor) -> NSRect {
        let size = fittedSize(in: screen, desired: desired, minimum: minimum)
        let position: NSPoint
        switch anchor {
        case .pointer(let pointer):
            position = NSPoint(x: pointer.x - 24, y: pointer.y - size.height + 20)
        case .menuBar(let button, _):
            if let button {
                position = NSPoint(x: button.midX - size.width / 2,
                                   y: min(button.minY, screen.maxY) - size.height - 4)
            } else {
                position = NSPoint(x: screen.maxX - size.width, y: screen.maxY - size.height)
            }
        case .last(let location):
            position = NSPoint(x: screen.minX + location.offset.x, y: screen.maxY - location.offset.y - size.height)
        case .centered:
            position = NSPoint(x: screen.midX - size.width / 2, y: screen.midY - size.height / 2)
        }
        return clampedFrame(origin: position, size: size, in: screen)
    }

    static func location(of frame: NSRect, in screen: NSRect, displayKey: String) -> HistoryPanelLocation {
        HistoryPanelLocation(displayKey: displayKey, offset: NSPoint(x: frame.minX - screen.minX, y: screen.maxY - frame.maxY))
    }

    static func clampedFrame(origin: NSPoint, size: NSSize, in screen: NSRect) -> NSRect {
        NSRect(x: min(max(origin.x, screen.minX), max(screen.minX, screen.maxX - size.width)),
               y: min(max(origin.y, screen.minY), max(screen.minY, screen.maxY - size.height)),
               width: size.width, height: size.height)
    }

    static func fittedSize(in screen: NSRect, desired: NSSize, minimum: NSSize) -> NSSize {
        NSSize(width: max(0, min(max(desired.width, minimum.width), screen.width)),
               height: max(0, min(max(desired.height, minimum.height), screen.height)))
    }
}
