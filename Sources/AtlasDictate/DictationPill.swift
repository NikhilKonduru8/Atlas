import AppKit
import SwiftUI

// MARK: - Setting

/// Where dictation feedback shows.
/// - `notch`: a small black tab at the top-center, drawn like the notch (under the camera housing).
/// - `pill`: a small capsule at the bottom-center of the screen.
enum DictationIndicator: String, CaseIterable {
    case notch, pill

    static let key = "dictationIndicator"
    static let defaultValue: DictationIndicator = .pill

    static var current: DictationIndicator {
        UserDefaults.standard.string(forKey: key).flatMap(DictationIndicator.init(rawValue:)) ?? defaultValue
    }
}

// MARK: - Model

enum PillPhase: Equatable {
    case hidden
    case listening(handsFree: Bool)
    case transcribing
    /// Longer background work with a message (first-run model download / preparation).
    case working(text: String)
    case done(text: String?)
    case error(text: String)

    var detailText: String? {
        switch self {
        case .listening(let handsFree): return handsFree ? "Hands-free · tap Right ⌘ to finish" : nil
        case .working(let text): return text
        case .done(let text): return text
        case .error(let text): return text
        default: return nil
        }
    }
}

final class PillModel: ObservableObject {
    static let barCount = 12

    @Published var phase: PillPhase = .hidden
    @Published var levels: [Float] = Array(repeating: 0, count: PillModel.barCount)
    /// `.notch` = drawn like the notch at the top; `.pill` = capsule at the bottom.
    @Published var style: DictationIndicator = .pill
    /// Camera-housing size on the current screen (top style only).
    @Published var notchWidth: CGFloat = 185
    @Published var notchHeight: CGFloat = 32

    func pushLevel(_ level: Float) {
        levels.removeFirst()
        levels.append(level)
    }

    func resetLevels() {
        levels = Array(repeating: 0, count: levels.count)
    }
}

// MARK: - Window controller

/// One small click-through panel on the screen you're working on (the one with the mouse):
/// bottom-center capsule, or a notch-like tab at the top, per the "Dictation indicator" setting.
/// The panel is ordered out whenever it's hidden, so nothing draws while idle.
@MainActor
final class DictationPillController {
    let model = PillModel()
    private let panel: NSPanel
    private var hideGeneration = 0
    /// Fixed canvas; the pill sizes itself inside it (top edge for `.notch`, bottom for `.pill`).
    private static let canvasSize = NSSize(width: 640, height: 150)

    /// Where and how the pill is drawn. Changing it while visible moves the panel.
    private var style: DictationIndicator = .pill {
        didSet {
            guard style != oldValue else { return }
            model.style = style
            if panel.isVisible { reposition() }
        }
    }

    init() {
        panel = NSPanel(
            contentRect: NSRect(origin: .zero, size: Self.canvasSize),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = false
        panel.ignoresMouseEvents = true
        panel.hidesOnDeactivate = false
        panel.sharingType = .none // never shows up in screenshots or screen recordings
        panel.level = NSWindow.Level(rawValue: NSWindow.Level.statusBar.rawValue + 1) // above the menu bar
        panel.collectionBehavior = [.canJoinAllSpaces, .stationary, .fullScreenAuxiliary, .ignoresCycle]
        let hostingView = NSHostingView(rootView: DictationPillView(model: model))
        // The pill animates its size; keep the window fixed so AppKit never chases it.
        hostingView.sizingOptions = []
        panel.contentView = hostingView
    }

    func show(_ phase: PillPhase) {
        hideGeneration += 1
        style = DictationIndicator.current
        if !panel.isVisible {
            reposition()
            panel.orderFrontRegardless()
        }
        model.phase = phase
    }

    func hide() {
        hideGeneration += 1
        collapse(generation: hideGeneration)
    }

    /// Shows a phase, then hides after `seconds`.
    func flash(_ phase: PillPhase, seconds: Double) {
        show(phase)
        let generation = hideGeneration
        DispatchQueue.main.asyncAfter(deadline: .now() + seconds) { [weak self] in
            guard let self, self.hideGeneration == generation else { return }
            self.collapse(generation: generation)
        }
    }

    /// Fades the pill out, then removes the panel from the screen once the animation is over.
    private func collapse(generation: Int) {
        model.phase = .hidden
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.4) { [weak self] in
            guard let self, self.hideGeneration == generation else { return }
            self.panel.orderOut(nil)
        }
    }

    /// The screen with the mouse (where you're working): top-center under the camera housing for
    /// `.notch`, bottom-center above the Dock for `.pill`.
    private func reposition() {
        let mouse = NSEvent.mouseLocation
        let mouseScreen = NSScreen.screens.first { $0.frame.contains(mouse) }
        guard let screen = mouseScreen ?? NSScreen.main ?? NSScreen.screens.first else { return }
        let size = Self.canvasSize
        switch style {
        case .notch:
            if screen.safeAreaInsets.top > 0,
               let left = screen.auxiliaryTopLeftArea, let right = screen.auxiliaryTopRightArea {
                model.notchWidth = screen.frame.width - left.width - right.width
                model.notchHeight = screen.safeAreaInsets.top
            } else {
                // No camera housing: a compact black tab under the menu bar's top edge.
                model.notchWidth = 24
                model.notchHeight = max(24, screen.frame.maxY - screen.visibleFrame.maxY)
            }
            panel.setFrame(
                NSRect(x: screen.frame.midX - size.width / 2, y: screen.frame.maxY - size.height,
                       width: size.width, height: size.height),
                display: true
            )
        case .pill:
            let visible = screen.visibleFrame
            panel.setFrame(
                NSRect(x: visible.midX - size.width / 2, y: visible.minY + 16, width: size.width, height: size.height),
                display: true
            )
        }
    }
}

// MARK: - Views

struct DictationPillView: View {
    @ObservedObject var model: PillModel

    private static let wingWidth: CGFloat = 64

    var body: some View {
        Group {
            if model.style == .notch {
                notchLayout
            } else {
                pillLayout
            }
        }
        .animation(.spring(response: 0.3, dampingFraction: 0.82), value: model.phase)
    }

    // MARK: Bottom capsule

    private var pillLayout: some View {
        VStack(spacing: 0) {
            Spacer(minLength: 0)
            if model.phase != .hidden {
                pill
                    .transition(.opacity.combined(with: .scale(scale: 0.9, anchor: .bottom)))
            }
        }
        .padding(.horizontal, 40) // the widest the pill gets; longer text wraps
        .padding(.bottom, 12)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .bottom)
    }

    private var pill: some View {
        HStack(spacing: 9) {
            leading
            pillTrailing
            if let text = model.phase.detailText {
                detail(text)
            }
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 9)
        .frame(minHeight: 36)
        .background(
            RoundedRectangle(cornerRadius: 18, style: .continuous)
                .fill(Color.black.opacity(0.92))
                .shadow(color: .black.opacity(0.35), radius: 10, y: 4)
        )
        .overlay(
            RoundedRectangle(cornerRadius: 18, style: .continuous)
                .stroke(Color.white.opacity(0.14), lineWidth: 1)
        )
    }

    // MARK: Top, like the notch

    private var notchLayout: some View {
        VStack(spacing: 0) {
            if model.phase != .hidden {
                notchBody
                    .transition(.move(edge: .top).combined(with: .opacity))
            }
            Spacer(minLength: 0)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .top)
    }

    /// Black, flush with the top edge, square top corners and rounded bottom corners; the
    /// icon and waveform sit either side of the camera housing, any message underneath.
    private var notchBody: some View {
        let text = model.phase.detailText
        let compact = model.notchWidth + Self.wingWidth * 2 + 20
        let width = text == nil ? compact : max(compact, 380)
        let radius: CGFloat = text == nil ? 12 : 18
        return VStack(spacing: 0) {
            HStack(spacing: 0) {
                leading.frame(width: Self.wingWidth, alignment: .leading)
                Spacer(minLength: 0) // the camera housing sits here
                notchTrailing.frame(width: Self.wingWidth, alignment: .trailing)
            }
            .padding(.horizontal, 10)
            .frame(height: model.notchHeight)

            if let text {
                detail(text)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(.horizontal, 16)
                    .padding(.top, 2)
                    .padding(.bottom, 12)
            }
        }
        .frame(width: width)
        .background(
            NotchShape(bottomRadius: radius)
                .fill(Color.black)
                .shadow(color: .black.opacity(0.4), radius: 10, y: 4)
        )
    }

    // MARK: Pieces

    private func detail(_ text: String) -> some View {
        Text(text)
            .font(.system(size: 12.5, weight: .medium))
            .foregroundStyle(.white.opacity(0.9))
            .multilineTextAlignment(.leading)
            .lineLimit(3)
            .fixedSize(horizontal: false, vertical: true)
            .id(text)
    }

    @ViewBuilder private var leading: some View {
        switch model.phase {
        case .listening:
            HStack(spacing: 6) {
                PulsingDot(color: Color(red: 1, green: 0.27, blue: 0.23))
                Image(systemName: "mic.fill")
                    .font(.system(size: 12, weight: .semibold))
                    .foregroundStyle(Color.white)
            }
        case .transcribing:
            Image(systemName: "waveform")
                .font(.system(size: 12, weight: .semibold))
                .foregroundStyle(Color.white)
                .symbolEffect(.pulse, options: .repeating)
        case .working:
            Image(systemName: "arrow.down.circle")
                .font(.system(size: 13, weight: .semibold))
                .foregroundStyle(Color.white)
        case .done:
            Image(systemName: "checkmark.circle.fill")
                .font(.system(size: 15, weight: .semibold))
                .foregroundStyle(.green)
                .transition(.scale.combined(with: .opacity))
        case .error:
            Image(systemName: "exclamationmark.triangle.fill")
                .font(.system(size: 14, weight: .semibold))
                .foregroundStyle(.yellow)
        case .hidden:
            EmptyView()
        }
    }

    @ViewBuilder private var pillTrailing: some View {
        switch model.phase {
        case .listening:
            WaveformBars(levels: model.levels)
                .animation(.easeOut(duration: 0.08), value: model.levels)
        case .transcribing, .working:
            SpinnerArc()
        default:
            EmptyView()
        }
    }

    /// The notch wing is narrower: the last six levels, like the full app's notch bubble.
    @ViewBuilder private var notchTrailing: some View {
        switch model.phase {
        case .listening:
            WaveformBars(levels: Array(model.levels.suffix(6)))
                .animation(.easeOut(duration: 0.08), value: model.levels)
        case .transcribing, .working:
            SpinnerArc()
        default:
            EmptyView()
        }
    }
}

/// Rectangle flush with the top edge of the screen, rounded at the bottom like the notch.
struct NotchShape: Shape {
    var bottomRadius: CGFloat

    var animatableData: CGFloat {
        get { bottomRadius }
        set { bottomRadius = newValue }
    }

    func path(in rect: CGRect) -> Path {
        let radius = min(bottomRadius, rect.height / 2, rect.width / 2)
        var path = Path()
        path.move(to: CGPoint(x: rect.minX, y: rect.minY))
        path.addLine(to: CGPoint(x: rect.maxX, y: rect.minY))
        path.addLine(to: CGPoint(x: rect.maxX, y: rect.maxY - radius))
        path.addQuadCurve(to: CGPoint(x: rect.maxX - radius, y: rect.maxY),
                          control: CGPoint(x: rect.maxX, y: rect.maxY))
        path.addLine(to: CGPoint(x: rect.minX + radius, y: rect.maxY))
        path.addQuadCurve(to: CGPoint(x: rect.minX, y: rect.maxY - radius),
                          control: CGPoint(x: rect.minX, y: rect.maxY))
        path.closeSubpath()
        return path
    }
}

struct WaveformBars: View {
    let levels: [Float]

    var body: some View {
        HStack(alignment: .center, spacing: 3) {
            ForEach(levels.indices, id: \.self) { index in
                Capsule()
                    .fill(Color.white)
                    .frame(width: 3, height: 4 + CGFloat(levels[index]) * 14)
            }
        }
        .frame(height: 20)
    }
}

struct PulsingDot: View {
    let color: Color
    @State private var pulsing = false

    var body: some View {
        Circle()
            .fill(color)
            .frame(width: 6, height: 6)
            .opacity(pulsing ? 0.35 : 1)
            .onAppear {
                withAnimation(.easeInOut(duration: 0.7).repeatForever(autoreverses: true)) { pulsing = true }
            }
    }
}

struct SpinnerArc: View {
    @State private var rotating = false

    var body: some View {
        Circle()
            .trim(from: 0.15, to: 0.85)
            .stroke(Color.white.opacity(0.9), style: StrokeStyle(lineWidth: 2, lineCap: .round))
            .frame(width: 14, height: 14)
            .rotationEffect(.degrees(rotating ? 360 : 0))
            .onAppear {
                withAnimation(.linear(duration: 0.8).repeatForever(autoreverses: false)) { rotating = true }
            }
    }
}
