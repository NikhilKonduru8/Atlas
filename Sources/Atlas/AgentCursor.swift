import AppKit
import SwiftUI

/// Claude's own "ghost" cursor. It emerges from the notch when a task starts, glides along a
/// curved path (with a short comet trail) to wherever Claude is about to act, squishes and sends a
/// ripple on every click, and carries a small label describing the action. Your real cursor is
/// never hidden; this one is drawn on a click-through overlay that screenshots exclude.
@MainActor
final class AgentCursorController {
    private let model = AgentCursorModel()
    private var panel: NSPanel?
    private var displayBounds: CGRect = .zero
    private var currentDisplayID: CGDirectDisplayID?
    private var hideGeneration = 0

    // MARK: Task lifecycle

    /// Shows the cursor for a new task: it drops out of the notch on `displayID`.
    func beginTask(on displayID: CGDirectDisplayID) {
        hideGeneration += 1
        model.paused = false
        model.label = nil
        guard !model.visible || currentDisplayID != displayID else { return }
        prepare(displayID)
        let notch = CGPoint(x: displayBounds.width / 2, y: 4)
        model.flight = nil
        model.resting = notch
        withAnimation(.spring(response: 0.35, dampingFraction: 0.7)) { model.visible = true }
        Task { await self.glide(toLocal: CGPoint(x: notch.x, y: 110)) }
    }

    /// Dims the cursor while the user is redirecting Claude.
    func pause() {
        hideGeneration += 1
        model.paused = true
        model.label = "Paused"
    }

    /// Fades the cursor out shortly after the task ends.
    func endTask(after delay: Double = 1.2) {
        hideGeneration += 1
        let generation = hideGeneration
        DispatchQueue.main.asyncAfter(deadline: .now() + delay) { [weak self] in
            guard let self, self.hideGeneration == generation else { return }
            withAnimation(.easeOut(duration: 0.35)) { self.model.visible = false }
            self.model.label = nil
            self.model.paused = false
        }
    }

    // MARK: Actions

    /// Flies to `global` (Quartz coordinates) and returns when it arrives, so the real click lands
    /// exactly as the ghost cursor does.
    func fly(to global: CGPoint, label: String?, on displayID: CGDirectDisplayID) async {
        hideGeneration += 1
        if currentDisplayID != displayID || !model.visible { beginTask(on: displayID) }
        model.paused = false
        model.label = label
        await glide(toLocal: CGPoint(x: global.x - displayBounds.minX, y: global.y - displayBounds.minY))
    }

    /// Updates the label without moving (typing, key presses, scrolling…).
    func setLabel(_ label: String?) {
        hideGeneration += 1
        model.label = label
    }

    /// Click feedback: squish + ripple.
    func press() {
        model.pressCount += 1
    }

    // MARK: Motion

    private func glide(toLocal target: CGPoint) async {
        let from = model.position(at: Date())
        let dx = target.x - from.x, dy = target.y - from.y
        let distance = hypot(dx, dy)
        guard distance > 2 else { return }

        // Quick but readable: ~0.16 s for short hops, up to ~0.42 s across the screen.
        let duration = min(0.42, max(0.16, Double(distance) / 2200))
        // Bow the path upward (like a thrown arc) by offsetting the bezier control point.
        let mid = CGPoint(x: (from.x + target.x) / 2, y: (from.y + target.y) / 2)
        var normal = CGPoint(x: -dy / distance, y: dx / distance)
        if normal.y > 0 { normal = CGPoint(x: -normal.x, y: -normal.y) }
        let bow = min(140, distance * 0.24)
        let control = CGPoint(x: mid.x + normal.x * bow, y: mid.y + normal.y * bow)

        model.flight = CursorFlight(from: from, control: control, to: target, start: Date(), duration: duration)
        try? await Task.sleep(nanoseconds: UInt64(duration * 1_000_000_000))
        model.resting = target
        model.flight = nil
    }

    private func prepare(_ displayID: CGDirectDisplayID) {
        guard let screen = NSScreen.screens.first(where: { $0.displayID == displayID }) ?? NSScreen.main else { return }
        currentDisplayID = displayID
        displayBounds = CGDisplayBounds(displayID)
        let panel = ensurePanel()
        if panel.frame != screen.frame { panel.setFrame(screen.frame, display: true) }
        panel.orderFrontRegardless()
    }

    private func ensurePanel() -> NSPanel {
        if let panel { return panel }
        let panel = NSPanel(contentRect: NSScreen.main?.frame ?? .zero,
                            styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = false
        panel.ignoresMouseEvents = true
        panel.level = .screenSaver
        panel.collectionBehavior = [.canJoinAllSpaces, .stationary, .fullScreenAuxiliary, .ignoresCycle]
        let hostingView = NSHostingView(rootView: AgentCursorView(model: model))
        // Fixed-size overlay: never let SwiftUI resize the window (avoids AppKit constraint-loop crashes).
        hostingView.sizingOptions = []
        panel.contentView = hostingView
        self.panel = panel
        return panel
    }
}

// MARK: - Model

struct CursorFlight: Equatable {
    let from: CGPoint
    let control: CGPoint
    let to: CGPoint
    let start: Date
    let duration: Double

    /// 0…1 with ease-in-out so it launches and lands softly.
    func progress(at date: Date) -> Double {
        let t = min(1, max(0, date.timeIntervalSince(start) / duration))
        return t < 0.5 ? 4 * t * t * t : 1 - pow(-2 * t + 2, 3) / 2
    }

    /// Point on the quadratic bezier at eased progress `e`.
    func point(_ e: Double) -> CGPoint {
        let u = 1 - e
        return CGPoint(
            x: u * u * from.x + 2 * u * e * control.x + e * e * to.x,
            y: u * u * from.y + 2 * u * e * control.y + e * e * to.y
        )
    }
}

final class AgentCursorModel: ObservableObject {
    @Published var resting: CGPoint = .zero
    @Published var flight: CursorFlight?
    @Published var visible = false
    @Published var label: String?
    @Published var pressCount = 0
    @Published var paused = false

    func position(at date: Date) -> CGPoint {
        guard let flight else { return resting }
        return flight.point(flight.progress(at: date))
    }
}

// MARK: - Views

struct AgentCursorView: View {
    @ObservedObject var model: AgentCursorModel

    var body: some View {
        TimelineView(.animation(minimumInterval: nil, paused: !model.visible)) { context in
            let now = context.date
            let tip = model.position(at: now)
            let moving = model.flight != nil
            let bob = moving ? 0 : CGFloat(sin(now.timeIntervalSinceReferenceDate * 2.6)) * 1.8

            // Everything is placed by offsetting from the top-left corner: deterministic layout.
            ZStack(alignment: .topLeading) {
                Color.clear

                if model.visible {
                    if let flight = model.flight {
                        CometTrail(flight: flight, now: now)
                    }

                    ClickRipple(trigger: model.pressCount)
                        .offset(x: tip.x - ClickRipple.size / 2, y: tip.y - ClickRipple.size / 2)

                    CursorArrow(pressTrigger: model.pressCount)
                        .rotationEffect(.degrees(tilt(now: now)), anchor: CursorArrow.tipAnchor)
                        .opacity(model.paused ? 0.45 : 1)
                        .offset(x: tip.x - CursorArrow.tipInset, y: tip.y - CursorArrow.tipInset + bob)

                    if let label = model.label, !label.isEmpty {
                        CursorLabel(text: label)
                            .offset(x: tip.x + 14, y: tip.y + 26 + bob)
                            .transition(.opacity)
                    }
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
            .animation(.easeOut(duration: 0.15), value: model.label)
            .animation(.easeOut(duration: 0.2), value: model.paused)
        }
        .ignoresSafeArea()
    }

    /// Leans the arrow into the direction of travel.
    private func tilt(now: Date) -> Double {
        guard let flight = model.flight else { return 0 }
        let e = flight.progress(at: now)
        let here = flight.point(e)
        let ahead = flight.point(min(1, e + 0.03))
        return max(-16, min(16, Double(ahead.x - here.x) * 1.1))
    }
}

/// Fading dots behind the cursor while it flies.
struct CometTrail: View {
    let flight: CursorFlight
    let now: Date

    var body: some View {
        let e = flight.progress(at: now)
        ZStack(alignment: .topLeading) {
            ForEach(1..<8, id: \.self) { step in
                let point = flight.point(max(0, e - Double(step) * 0.04))
                let diameter = max(2, 10 - CGFloat(step) * 1.1)
                Circle()
                    .fill(Color.white.opacity(max(0, 0.42 - Double(step) * 0.055)))
                    .frame(width: diameter, height: diameter)
                    .blur(radius: 0.6)
                    .offset(x: point.x - diameter / 2, y: point.y - diameter / 2)
            }
        }
    }
}

/// Classic pointer silhouette.
struct CursorArrowShape: Shape {
    func path(in rect: CGRect) -> Path {
        let grid: [CGPoint] = [
            CGPoint(x: 0, y: 0), CGPoint(x: 0, y: 17.2), CGPoint(x: 4.3, y: 13.4),
            CGPoint(x: 7.2, y: 19.8), CGPoint(x: 10.1, y: 18.5), CGPoint(x: 7.2, y: 12.3),
            CGPoint(x: 12.8, y: 12.3),
        ]
        let sx = rect.width / 12.8, sy = rect.height / 19.8
        var path = Path()
        path.move(to: CGPoint(x: rect.minX + grid[0].x * sx, y: rect.minY + grid[0].y * sy))
        for point in grid.dropFirst() {
            path.addLine(to: CGPoint(x: rect.minX + point.x * sx, y: rect.minY + point.y * sy))
        }
        path.closeSubpath()
        return path
    }
}

struct CursorArrow: View {
    let pressTrigger: Int
    @State private var squish = false

    static let size = CGSize(width: 21, height: 32)
    /// The tip sits this far in from the view's top-left corner (room for the outline).
    static let tipInset: CGFloat = 2
    static let tipAnchor = UnitPoint(x: tipInset / size.width, y: tipInset / size.height)

    var body: some View {
        ZStack {
            CursorArrowShape()
                .fill(LinearGradient(colors: [.white, Color(white: 0.84)], startPoint: .top, endPoint: .bottom))
            CursorArrowShape()
                .stroke(Color.black, style: StrokeStyle(lineWidth: 1.6, lineJoin: .round))
        }
        .frame(width: Self.size.width - 4, height: Self.size.height - 4)
        .frame(width: Self.size.width, height: Self.size.height)
        .shadow(color: .white.opacity(0.9), radius: 9)
        .shadow(color: .black.opacity(0.55), radius: 2, y: 1)
        .scaleEffect(squish ? 0.8 : 1, anchor: Self.tipAnchor)
        .onChange(of: pressTrigger) { _, _ in
            withAnimation(.easeOut(duration: 0.07)) { squish = true }
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.09) {
                withAnimation(.spring(response: 0.25, dampingFraction: 0.5)) { squish = false }
            }
        }
    }
}

/// Expanding ring at the tip on each click.
struct ClickRipple: View {
    static let size: CGFloat = 34
    let trigger: Int
    @State private var expanding = false
    @State private var visible = false

    var body: some View {
        Circle()
            .stroke(Color.white, lineWidth: 2)
            .frame(width: Self.size, height: Self.size)
            .scaleEffect(expanding ? 1.6 : 0.2)
            .opacity(visible ? (expanding ? 0 : 0.95) : 0)
            .shadow(color: .white.opacity(0.8), radius: 6)
            .onChange(of: trigger) { _, _ in
                expanding = false
                visible = true
                withAnimation(.easeOut(duration: 0.45)) { expanding = true }
                DispatchQueue.main.asyncAfter(deadline: .now() + 0.5) { visible = false }
            }
    }
}

struct CursorLabel: View {
    let text: String

    var body: some View {
        Text(text)
            .font(.system(size: 12, weight: .semibold, design: .rounded))
            .foregroundStyle(.white)
            .lineLimit(1)
            .padding(.horizontal, 10)
            .padding(.vertical, 5)
            .background(Capsule().fill(Color.black))
            .overlay(Capsule().stroke(Color.white.opacity(0.2), lineWidth: 1))
            .shadow(color: .black.opacity(0.45), radius: 8, y: 3)
            .fixedSize()
    }
}

extension NSScreen {
    var displayID: CGDirectDisplayID? {
        deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? CGDirectDisplayID
    }
}
