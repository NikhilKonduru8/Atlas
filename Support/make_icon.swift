// Renders the Atlas app icon (black squircle, white ring, glowing core) into AppIcon.icns.
// Usage: swift Support/make_icon.swift Support/AppIcon.icns
import AppKit

let outputPath = CommandLine.arguments.count > 1 ? CommandLine.arguments[1] : "AppIcon.icns"
let fileManager = FileManager.default
let iconsetURL = URL(fileURLWithPath: NSTemporaryDirectory()).appendingPathComponent("Atlas.iconset")
try? fileManager.removeItem(at: iconsetURL)
try fileManager.createDirectory(at: iconsetURL, withIntermediateDirectories: true)

func renderIcon(pixels: Int) -> Data {
    let size = CGFloat(pixels)
    let rep = NSBitmapImageRep(
        bitmapDataPlanes: nil, pixelsWide: pixels, pixelsHigh: pixels, bitsPerSample: 8,
        samplesPerPixel: 4, hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB,
        bytesPerRow: 0, bitsPerPixel: 0
    )!
    NSGraphicsContext.saveGraphicsState()
    NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: rep)
    let context = NSGraphicsContext.current!.cgContext
    let unit = size / 1024

    // macOS icon grid: 824pt body centered on a 1024 canvas.
    let body = CGRect(x: 100 * unit, y: 100 * unit, width: 824 * unit, height: 824 * unit)
    let bodyPath = CGPath(roundedRect: body, cornerWidth: 185 * unit, cornerHeight: 185 * unit, transform: nil)

    // Drop shadow under the body.
    context.saveGState()
    context.setShadow(offset: CGSize(width: 0, height: -10 * unit), blur: 28 * unit,
                      color: NSColor.black.withAlphaComponent(0.45).cgColor)
    context.addPath(bodyPath)
    context.setFillColor(NSColor.black.cgColor)
    context.fillPath()
    context.restoreGState()

    // Pure black body with a hairline rim so it reads on a dark Dock.
    context.addPath(bodyPath)
    context.setFillColor(NSColor.black.cgColor)
    context.fillPath()
    context.addPath(bodyPath)
    context.setStrokeColor(NSColor.white.withAlphaComponent(0.14).cgColor)
    context.setLineWidth(3 * unit)
    context.strokePath()

    let center = CGPoint(x: body.midX, y: body.midY)

    // Soft halo behind the mark.
    let halo = CGGradient(
        colorsSpace: CGColorSpaceCreateDeviceRGB(),
        colors: [NSColor.white.withAlphaComponent(0.20).cgColor, NSColor.white.withAlphaComponent(0).cgColor] as CFArray,
        locations: [0, 1]
    )!
    context.saveGState()
    context.addPath(bodyPath)
    context.clip()
    context.drawRadialGradient(halo, startCenter: center, startRadius: 0, endCenter: center,
                               endRadius: 330 * unit, options: [])
    context.restoreGState()

    // White ring.
    let ringRadius = 210 * unit
    context.setStrokeColor(NSColor.white.cgColor)
    context.setLineWidth(30 * unit)
    context.strokeEllipse(in: CGRect(x: center.x - ringRadius, y: center.y - ringRadius,
                                     width: ringRadius * 2, height: ringRadius * 2))

    // Glowing core.
    let coreRadius = 70 * unit
    context.saveGState()
    context.setShadow(offset: .zero, blur: 60 * unit, color: NSColor.white.withAlphaComponent(0.95).cgColor)
    context.setFillColor(NSColor.white.cgColor)
    context.fillEllipse(in: CGRect(x: center.x - coreRadius, y: center.y - coreRadius,
                                   width: coreRadius * 2, height: coreRadius * 2))
    context.restoreGState()

    NSGraphicsContext.restoreGraphicsState()
    return rep.representation(using: .png, properties: [:])!
}

for base in [16, 32, 128, 256, 512] {
    try renderIcon(pixels: base).write(to: iconsetURL.appendingPathComponent("icon_\(base)x\(base).png"))
    try renderIcon(pixels: base * 2).write(to: iconsetURL.appendingPathComponent("icon_\(base)x\(base)@2x.png"))
}
try renderIcon(pixels: 1024).write(to: URL(fileURLWithPath: outputPath).deletingPathExtension().appendingPathExtension("png"))

let process = Process()
process.executableURL = URL(fileURLWithPath: "/usr/bin/iconutil")
process.arguments = ["-c", "icns", iconsetURL.path, "-o", outputPath]
try process.run()
process.waitUntilExit()
print(process.terminationStatus == 0 ? "Wrote \(outputPath)" : "iconutil failed")
