import AppKit
import SwiftUI

/// Claude's terracotta orange.
let claudeOrange = Color(red: 0.85, green: 0.47, blue: 0.34)

/// A tiny pixel-art critter standing in for Claude Code. Its legs scurry while Claude works.
struct ClaudeCritter: View {
    let scurrying: Bool

    // 11 × 6 pixel grid. B = body, E = eye (dark), L = leg.
    private static let rows = [
        " BBBBBBBBB ",
        " BBEBBBEBB ",
        "BBBBBBBBBBB",
        " BBBBBBBBB ",
        "  L L L L  ",
        "  L L L L  ",
    ]
    private static let pixel: CGFloat = 1.75

    var body: some View {
        // Only tick while scurrying (2 frames a second keeps CPU low); a standing critter is a single static drawing.
        if scurrying {
            TimelineView(.periodic(from: .now, by: 0.5)) { context in
                critter(frame: Int(context.date.timeIntervalSinceReferenceDate / 0.5) % 2)
            }
            .frame(width: 22, height: 14)
        } else {
            critter(frame: 0).frame(width: 22, height: 14)
        }
    }

    private func critter(frame: Int) -> some View {
            Canvas { canvas, _ in
                for (y, row) in Self.rows.enumerated() {
                    for (x, character) in row.enumerated() {
                        guard character != " " else { continue }
                        var rowY = CGFloat(y)
                        // Alternate legs lift on each frame → a little scurry.
                        if character == "L" && y == 5 && (x / 2) % 2 == frame { continue }
                        if character == "L" && y == 4 && (x / 2) % 2 == frame { rowY += 0.5 }
                        let rect = CGRect(x: CGFloat(x) * Self.pixel, y: rowY * Self.pixel,
                                          width: Self.pixel + 0.15, height: Self.pixel + 0.15)
                        canvas.fill(Path(rect), with: .color(character == "E" ? .black : claudeOrange))
                    }
                }
            }
            .frame(width: 11 * Self.pixel, height: 6 * Self.pixel)
            .offset(y: scurrying && frame == 1 ? -0.6 : 0)
    }
}

/// Right wing: running timer, "needs you", or a check with the total time.
struct ClaudeStatusBadge: View {
    let status: ClaudeNotchStatus

    var body: some View {
        HStack(spacing: 5) {
            switch status.state {
            case .running:
                TimelineView(.periodic(from: .now, by: 1)) { context in
                    Text(ClaudeStatusText.clock(context.date.timeIntervalSince(status.startedAt)))
                        .font(.system(size: 12, weight: .semibold, design: .monospaced))
                        .foregroundStyle(Color.white.opacity(0.9))
                }
            case .needsYou:
                Image(systemName: "exclamationmark.circle.fill")
                    .font(.system(size: 14, weight: .bold))
                    .foregroundStyle(Color.orange)
                    .symbolEffect(.pulse, options: .repeating)
            case .done:
                Image(systemName: "checkmark.circle.fill")
                    .font(.system(size: 14, weight: .bold))
                    .foregroundStyle(Color(red: 0.30, green: 0.85, blue: 0.50))
                    .transition(.scale.combined(with: .opacity))
                Text(ClaudeStatusText.clock((status.finishedAt ?? .now).timeIntervalSince(status.startedAt)))
                    .font(.system(size: 11, weight: .medium, design: .monospaced))
                    .foregroundStyle(Color.white.opacity(0.6))
            case .failed:
                Image(systemName: "xmark.circle.fill")
                    .font(.system(size: 14, weight: .bold))
                    .foregroundStyle(Color.red)
            }
            if status.count > 1 {
                Text("\(status.count)")
                    .font(.system(size: 9, weight: .bold, design: .rounded))
                    .foregroundStyle(.black)
                    .frame(minWidth: 13, minHeight: 13)
                    .background(Circle().fill(Color.white.opacity(0.85)))
            }
        }
    }
}

enum ClaudeStatusText {
    /// 0:42 · 3:07 · 1:02:15
    static func clock(_ seconds: TimeInterval) -> String {
        let total = max(0, Int(seconds))
        let (hours, minutes, secs) = (total / 3600, (total % 3600) / 60, total % 60)
        return hours > 0 ? String(format: "%d:%02d:%02d", hours, minutes, secs) : String(format: "%d:%02d", minutes, secs)
    }

    /// The line shown when you hover the notch.
    static func detail(_ status: ClaudeNotchStatus) -> String {
        let others = status.count > 1 ? " · \(status.count - 1) more session\(status.count > 2 ? "s" : "")" : ""
        switch status.state {
        case .running:
            return "Claude is working in \(status.project)\(others) · click to open"
        case .needsYou:
            return "Claude needs your permission in \(status.project) · click to open"
        case .done:
            let took = clock((status.finishedAt ?? .now).timeIntervalSince(status.startedAt))
            return "Claude finished in \(status.project) (\(took))\(others) · click to open"
        case .failed:
            return "Claude stopped with an error in \(status.project) · click to open"
        }
    }
}

/// The invisible strip over the notch wings: click → open the session, hover → show details.
final class NotchHitView: NSView {
    var onClick: (() -> Void)?
    var onHover: ((Bool) -> Void)?
    var onFileDragEntered: (() -> Void)?
    var onFilesDropped: (([URL]) -> Void)?

    override init(frame: NSRect) {
        super.init(frame: frame)
        registerForDraggedTypes([.fileURL])
    }

    required init?(coder: NSCoder) { fatalError("init(coder:) is not used") }

    override func draggingEntered(_ sender: NSDraggingInfo) -> NSDragOperation {
        onFileDragEntered?()
        return .copy
    }

    override func performDragOperation(_ sender: NSDraggingInfo) -> Bool {
        let urls = sender.draggingPasteboard.readObjects(forClasses: [NSURL.self],
                                                          options: [.urlReadingFileURLsOnly: true]) as? [URL] ?? []
        onFilesDropped?(urls)
        return !urls.isEmpty
    }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        trackingAreas.forEach(removeTrackingArea)
        addTrackingArea(NSTrackingArea(rect: bounds, options: [.mouseEnteredAndExited, .activeAlways, .inVisibleRect],
                                       owner: self, userInfo: nil))
    }

    override func mouseEntered(with event: NSEvent) { onHover?(true) }
    override func mouseExited(with event: NSEvent) { onHover?(false) }
    // Act on press (not release): a non-activating panel doesn't always get the matching mouse-up.
    override func mouseDown(with event: NSEvent) { onClick?() }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
    override func resetCursorRects() { addCursorRect(bounds, cursor: .pointingHand) }
}
