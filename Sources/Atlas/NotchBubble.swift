import AppKit
import SwiftUI

// MARK: - Model

enum BubbleIcon: Equatable {
    case waveform, sparkles, download
}

enum BubblePhase: Equatable {
    case hidden
    case listening(mode: AppController.Mode, hint: String?)
    case working(icon: BubbleIcon, text: String?)
    case done(text: String?)
    case error(text: String)

    var detailText: String? {
        switch self {
        case .listening(_, let hint): return hint
        case .working(_, let text): return text
        case .done(let text): return text
        case .error(let text): return text
        default: return nil
        }
    }
}

final class BubbleModel: ObservableObject {
    @Published var phase: BubblePhase = .hidden
    @Published var levels: [Float] = Array(repeating: 0, count: 6)
    @Published var notchWidth: CGFloat = 185
    @Published var notchHeight: CGFloat = 32
    @Published var hasNotch = true

    func pushLevel(_ level: Float) {
        levels.removeFirst()
        levels.append(level)
    }

    func resetLevels() {
        levels = Array(repeating: 0, count: levels.count)
    }
}

// MARK: - Window controller

/// A click-through panel pinned to the top-center of the notched screen. The black bubble
/// grows out of the camera housing so it reads as part of the hardware (Dynamic Island style).
@MainActor
final class NotchBubbleController {
    let model = BubbleModel()
    private let panel: NSPanel
    private var hideGeneration = 0
    private static let canvasSize = NSSize(width: 640, height: 320)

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
        panel.level = NSWindow.Level(rawValue: NSWindow.Level.statusBar.rawValue + 1) // above the menu bar
        panel.collectionBehavior = [.canJoinAllSpaces, .stationary, .fullScreenAuxiliary, .ignoresCycle]
        let hostingView = NSHostingView(rootView: NotchBubbleView(model: model))
        // The bubble animates its size constantly; if the window tried to follow, AppKit could
        // hit an update-constraints loop and abort. The canvas is fixed-size, so opt out.
        hostingView.sizingOptions = []
        panel.contentView = hostingView

        NotificationCenter.default.addObserver(
            forName: NSApplication.didChangeScreenParametersNotification, object: nil, queue: .main
        ) { [weak self] _ in
            Task { @MainActor in self?.reposition() }
        }
        reposition()
        panel.orderFrontRegardless()
    }

    func show(_ phase: BubblePhase) {
        hideGeneration += 1
        model.phase = phase
    }

    func hide() {
        hideGeneration += 1
        model.phase = .hidden
    }

    /// Shows a phase, then collapses back into the notch after `seconds`.
    func flash(_ phase: BubblePhase, seconds: Double) {
        show(phase)
        let generation = hideGeneration
        DispatchQueue.main.asyncAfter(deadline: .now() + seconds) { [weak self] in
            guard let self, self.hideGeneration == generation else { return }
            self.model.phase = .hidden
        }
    }

    private func reposition() {
        // Prefer the built-in notched display; fall back to the main screen.
        let notched = NSScreen.screens.first { $0.safeAreaInsets.top > 0 }
        guard let screen = notched ?? NSScreen.main else { return }

        if let notched,
           let left = notched.auxiliaryTopLeftArea, let right = notched.auxiliaryTopRightArea {
            model.hasNotch = true
            model.notchWidth = notched.frame.width - left.width - right.width
            model.notchHeight = notched.safeAreaInsets.top
        } else {
            model.hasNotch = false
            model.notchWidth = 120
            model.notchHeight = max(24, screen.frame.maxY - screen.visibleFrame.maxY)
        }

        let size = Self.canvasSize
        panel.setFrame(
            NSRect(x: screen.frame.midX - size.width / 2, y: screen.frame.maxY - size.height,
                   width: size.width, height: size.height),
            display: true
        )
    }
}

// MARK: - Views

struct NotchBubbleView: View {
    @ObservedObject var model: BubbleModel

    private let wingWidth: CGFloat = 52

    var body: some View {
        VStack(spacing: 0) {
            bubble
            Spacer(minLength: 0)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .top)
    }

    private var isHidden: Bool { model.phase == .hidden }

    private var bubbleWidth: CGFloat {
        if isHidden { return model.notchWidth }
        let compact = model.notchWidth + wingWidth * 2 + 16
        return model.phase.detailText == nil ? compact : max(compact, 400)
    }

    private var bubble: some View {
        VStack(spacing: 0) {
            HStack(spacing: 0) {
                leftWing.frame(width: wingWidth, alignment: .leading)
                Spacer(minLength: 0) // the camera housing sits here
                rightWing.frame(width: wingWidth, alignment: .trailing)
            }
            .padding(.horizontal, 8)
            .frame(height: model.notchHeight)
            .opacity(isHidden ? 0 : 1)

            if let text = model.phase.detailText {
                Text(text)
                    .font(.system(size: 13, weight: .regular))
                    .foregroundStyle(.white.opacity(0.88))
                    .lineSpacing(2)
                    .multilineTextAlignment(.leading)
                    .lineLimit(6)
                    .fixedSize(horizontal: false, vertical: true)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(.horizontal, 18)
                    .padding(.top, 4)
                    .padding(.bottom, 14)
                    .transition(.opacity.combined(with: .move(edge: .top)))
                    .id(text)
            }
        }
        .frame(width: bubbleWidth)
        .background(
            NotchShape(bottomRadius: model.phase.detailText == nil ? 14 : 22)
                .fill(Color.black)
                .shadow(color: .black.opacity(isHidden ? 0 : 0.5), radius: 14, y: 6)
        )
        .clipShape(NotchShape(bottomRadius: model.phase.detailText == nil ? 14 : 22))
        // On a screen without a notch, there's no hardware to hide behind: fade instead.
        .opacity(isHidden && !model.hasNotch ? 0 : 1)
        .animation(.spring(response: 0.38, dampingFraction: 0.78), value: model.phase)
        .animation(.easeOut(duration: 0.08), value: model.levels)
    }

    @ViewBuilder private var leftWing: some View {
        switch model.phase {
        case .listening(let mode, _):
            HStack(spacing: 6) {
                // Red = dictation (text goes into your app). White = Claude is listening.
                PulsingDot(color: mode == .dictate ? Color(red: 1, green: 0.27, blue: 0.23) : .white)
                Image(systemName: mode == .dictate ? "mic.fill" : "sparkle")
                    .font(.system(size: 12, weight: .semibold))
                    .foregroundStyle(Color.white)
            }
        case .working(let icon, _):
            Image(systemName: icon == .sparkles ? "sparkle" : icon == .download ? "arrow.down" : "waveform")
                .font(.system(size: 12, weight: .semibold))
                .foregroundStyle(Color.white)
                .symbolEffect(.pulse, options: .repeating)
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

    @ViewBuilder private var rightWing: some View {
        switch model.phase {
        case .listening:
            WaveformBars(levels: model.levels)
        case .working:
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
