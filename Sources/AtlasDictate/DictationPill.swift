import AppKit
import SwiftUI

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

    func pushLevel(_ level: Float) {
        levels.removeFirst()
        levels.append(level)
    }

    func resetLevels() {
        levels = Array(repeating: 0, count: levels.count)
    }
}

// MARK: - Window controller

/// A small click-through pill at the bottom-center of the screen you're working on.
/// The panel is ordered out whenever the pill is hidden, so nothing draws while idle.
@MainActor
final class DictationPillController {
    let model = PillModel()
    private let panel: NSPanel
    private var hideGeneration = 0
    /// Fixed canvas; the pill sits at its bottom and sizes itself inside it.
    private static let canvasSize = NSSize(width: 640, height: 150)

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
        panel.level = .statusBar
        panel.collectionBehavior = [.canJoinAllSpaces, .stationary, .fullScreenAuxiliary, .ignoresCycle]
        let hostingView = NSHostingView(rootView: DictationPillView(model: model))
        // The pill animates its size; keep the window fixed so AppKit never chases it.
        hostingView.sizingOptions = []
        panel.contentView = hostingView
    }

    func show(_ phase: PillPhase) {
        hideGeneration += 1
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

    /// Bottom-center of the screen with the mouse (where you're working), above the Dock.
    private func reposition() {
        let mouse = NSEvent.mouseLocation
        let mouseScreen = NSScreen.screens.first { $0.frame.contains(mouse) }
        guard let screen = mouseScreen ?? NSScreen.main ?? NSScreen.screens.first else { return }
        let visible = screen.visibleFrame
        let size = Self.canvasSize
        panel.setFrame(
            NSRect(x: visible.midX - size.width / 2, y: visible.minY + 16, width: size.width, height: size.height),
            display: true
        )
    }
}

// MARK: - Views

struct DictationPillView: View {
    @ObservedObject var model: PillModel

    var body: some View {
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
        .animation(.spring(response: 0.3, dampingFraction: 0.82), value: model.phase)
    }

    private var pill: some View {
        HStack(spacing: 9) {
            leading
            trailing
            if let text = model.phase.detailText {
                Text(text)
                    .font(.system(size: 12.5, weight: .medium))
                    .foregroundStyle(.white.opacity(0.9))
                    .multilineTextAlignment(.leading)
                    .lineLimit(3)
                    .fixedSize(horizontal: false, vertical: true)
                    .id(text)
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

    @ViewBuilder private var trailing: some View {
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
