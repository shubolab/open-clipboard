import AppKit

let iconset = URL(fileURLWithPath: CommandLine.arguments[1], isDirectory: true)
try FileManager.default.createDirectory(at: iconset, withIntermediateDirectories: true)

func rounded(_ x: CGFloat, _ y: CGFloat, _ width: CGFloat, _ height: CGFloat, _ radius: CGFloat) -> NSBezierPath {
    NSBezierPath(roundedRect: NSRect(x: x, y: y, width: width, height: height), xRadius: radius, yRadius: radius)
}

func render(_ pixels: Int) -> Data? {
    guard let bitmap = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: pixels, pixelsHigh: pixels,
        bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB,
        bytesPerRow: 0, bitsPerPixel: 0),
        let context = NSGraphicsContext(bitmapImageRep: bitmap) else { return nil }
    NSGraphicsContext.saveGraphicsState()
    defer { NSGraphicsContext.restoreGraphicsState() }
    NSGraphicsContext.current = context
    context.cgContext.scaleBy(x: CGFloat(pixels) / 1024, y: CGFloat(pixels) / 1024)

    NSColor(srgbRed: 0.09, green: 0.13, blue: 0.24, alpha: 0.22).setFill()
    rounded(106, 96, 812, 808, 183).fill()
    let background = rounded(106, 112, 812, 808, 183)
    NSGradient(starting: NSColor(srgbRed: 0.29, green: 0.36, blue: 0.64, alpha: 1),
               ending: NSColor(srgbRed: 0.13, green: 0.18, blue: 0.37, alpha: 1))?.draw(in: background, angle: -50)
    NSColor(srgbRed: 0.80, green: 0.87, blue: 0.99, alpha: 0.23).setStroke()
    background.lineWidth = 5
    background.stroke()

    let sheet = rounded(303, 272, 418, 474, 57)
    NSColor(srgbRed: 0.95, green: 0.97, blue: 1.0, alpha: 1).setFill()
    sheet.fill()
    NSColor(srgbRed: 0.54, green: 0.93, blue: 0.80, alpha: 1).setFill()
    rounded(410, 703, 204, 83, 29).fill()
    NSColor(srgbRed: 0.22, green: 0.32, blue: 0.54, alpha: 1).setFill()
    rounded(387, 588, 250, 32, 16).fill()
    rounded(387, 511, 250, 32, 16).fill()
    rounded(387, 434, 174, 32, 16).fill()
    return bitmap.representation(using: .png, properties: [:])
}

for size in [16, 32, 128, 256, 512] {
    for scale in [1, 2] {
        guard let data = render(size * scale) else { fatalError("Could not render the app icon") }
        let suffix = scale == 1 ? "" : "@2x"
        try data.write(to: iconset.appendingPathComponent("icon_\(size)x\(size)\(suffix).png"))
    }
}
