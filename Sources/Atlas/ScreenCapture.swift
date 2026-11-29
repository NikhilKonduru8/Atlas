import AppKit
import ScreenCaptureKit

/// Screenshots for Claude via ScreenCaptureKit. Atlas's own windows (bubble, pointer) are
/// excluded so Claude never sees or clicks on them.
enum ScreenCapture {
    /// A screenshot plus the mapping from image pixels back to global screen points.
    struct Shot {
        let jpeg: Data
        let displayID: CGDirectDisplayID
        let displayBounds: CGRect   // global points, top-left origin
        let imageSize: CGSize       // pixels sent to Claude

        /// Image pixel → global point (what CGEvent wants).
        func globalPoint(fromImageX x: Double, y: Double) -> CGPoint {
            CGPoint(
                x: displayBounds.minX + x * displayBounds.width / imageSize.width,
                y: displayBounds.minY + y * displayBounds.height / imageSize.height
            )
        }

        /// Global point → image pixel (for cursor_position).
        func imagePoint(fromGlobal point: CGPoint) -> CGPoint {
            CGPoint(
                x: (point.x - displayBounds.minX) * imageSize.width / displayBounds.width,
                y: (point.y - displayBounds.minY) * imageSize.height / displayBounds.height
            )
        }
    }

    /// Claude accepts up to 2,576 px; 1,280 (Anthropic's recommended size for desktop/web tasks)
    /// means ~30% fewer image tokens per step than 1,568, so each step is faster and cheaper.
    static let maxLongEdge: CGFloat = 1280

    /// Display currently under the mouse pointer.
    static func displayUnderMouse() -> CGDirectDisplayID {
        let mouse = CGEvent(source: nil)?.location ?? .zero
        var displayID: CGDirectDisplayID = CGMainDisplayID()
        var count: UInt32 = 0
        CGGetDisplaysWithPoint(mouse, 1, &displayID, &count)
        return count > 0 ? displayID : CGMainDisplayID()
    }

    static func capture(displayID: CGDirectDisplayID) async throws -> Shot {
        let (filter, bounds) = try await filterAndBounds(for: displayID)
        let scale = min(1, maxLongEdge / max(bounds.width, bounds.height))
        let size = CGSize(width: (bounds.width * scale).rounded(), height: (bounds.height * scale).rounded())

        let configuration = SCStreamConfiguration()
        configuration.width = Int(size.width)
        configuration.height = Int(size.height)
        configuration.showsCursor = true
        let image = try await SCScreenshotManager.captureImage(contentFilter: filter, configuration: configuration)
        return Shot(jpeg: try jpegData(image), displayID: displayID, displayBounds: bounds, imageSize: size)
    }

    /// Captures `imageRect` (in the full screenshot's pixel space) at higher detail, for `zoom`.
    static func captureZoom(of imageRect: CGRect, reference: Shot) async throws -> Data {
        let (filter, bounds) = try await filterAndBounds(for: reference.displayID)
        // Region in display-local points.
        let sx = bounds.width / reference.imageSize.width
        let sy = bounds.height / reference.imageSize.height
        let source = CGRect(x: imageRect.minX * sx, y: imageRect.minY * sy,
                            width: max(8, imageRect.width * sx), height: max(8, imageRect.height * sy))
            .intersection(CGRect(origin: .zero, size: bounds.size))

        // Up to Retina detail (2x), capped at the long-edge limit.
        let backing = CGFloat(2)
        let detail = min(backing, maxLongEdge / max(source.width, source.height))
        let configuration = SCStreamConfiguration()
        configuration.sourceRect = source
        configuration.width = Int((source.width * detail).rounded())
        configuration.height = Int((source.height * detail).rounded())
        configuration.showsCursor = true
        let image = try await SCScreenshotManager.captureImage(contentFilter: filter, configuration: configuration)
        return try jpegData(image)
    }

    // Listing shareable content costs tens of ms; reuse it for a few seconds within a task.
    nonisolated(unsafe) private static var cachedContent: (content: SCShareableContent, at: Date)?

    private static func shareableContent() async throws -> SCShareableContent {
        if let cached = cachedContent, Date().timeIntervalSince(cached.at) < 5 { return cached.content }
        let content = try await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: true)
        cachedContent = (content, Date())
        return content
    }

    private static func filterAndBounds(for displayID: CGDirectDisplayID) async throws -> (SCContentFilter, CGRect) {
        let content = try await shareableContent()
        guard let display = content.displays.first(where: { $0.displayID == displayID }) ?? content.displays.first else {
            throw CaptureError.noDisplay
        }
        let ownApp = content.applications.filter { $0.processID == ProcessInfo.processInfo.processIdentifier }
        let filter = SCContentFilter(display: display, excludingApplications: ownApp, exceptingWindows: [])
        return (filter, CGDisplayBounds(display.displayID))
    }

    private static func jpegData(_ image: CGImage) throws -> Data {
        let rep = NSBitmapImageRep(cgImage: image)
        guard let data = rep.representation(using: .jpeg, properties: [.compressionFactor: 0.8]) else {
            throw CaptureError.encodingFailed
        }
        return data
    }
}

enum CaptureError: LocalizedError {
    case noDisplay, encodingFailed
    var errorDescription: String? {
        switch self {
        case .noDisplay: return "No display available to capture."
        case .encodingFailed: return "Couldn't encode the screenshot."
        }
    }
}
