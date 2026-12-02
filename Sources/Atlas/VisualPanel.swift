import AppKit
import SwiftUI
import WebKit

/// A small floating card: Claude's diagram (SVG) on the left, a short explanation on the right.
/// It's placed so it never covers what it's explaining (Claude passes the problem's on-screen
/// box), and if the user drags it somewhere, later cards open there. Close with × or Esc.
///
/// The SVG is rendered by WebKit with JavaScript disabled and a Content-Security-Policy that
/// blocks every network load, so the markup Claude writes can only draw.
@MainActor
final class VisualPanelController {
    static let size = NSSize(width: 640, height: 340)
    private static let savedFrameKey = "visualCardFrame"

    private var panel: NSPanel?
    private let model = VisualCardModel()
    private var isMovingProgrammatically = false

    var isShowing: Bool { panel?.isVisible ?? false }

    /// Shows (or replaces) the visual. Returns nil on success, or a problem to report back to Claude.
    /// - Parameters:
    ///   - avoid: on-screen area (Quartz global coordinates) the card must not cover — the problem
    ///     being explained. nil if unknown.
    ///   - displayID: the display the problem is on.
    func show(title: String, svg: String, explanation: String,
              avoid: CGRect?, displayID: CGDirectDisplayID?) -> String? {
        guard let cleanSVG = Self.sanitizedSVG(svg) else {
            return "The svg field must contain a complete <svg>…</svg> element."
        }
        model.html = Self.html(title: title, svg: cleanSVG, explanation: explanation)
        model.generation += 1

        let screen = displayID.flatMap { id in NSScreen.screens.first { $0.displayID == id } }
            ?? NSScreen.screens.first { NSMouseInRect(NSEvent.mouseLocation, $0.frame, false) }
            ?? NSScreen.main
        let visible = screen?.visibleFrame ?? NSRect(x: 0, y: 0, width: 1440, height: 900)
        let frame = VisualPlacement.bestFrame(
            visible: visible,
            avoid: avoid.map(Self.cocoaRect(fromQuartz:)),
            mouse: NSEvent.mouseLocation,
            saved: Self.savedFrame()
        )

        let panel = ensurePanel()
        isMovingProgrammatically = true
        panel.setFrame(frame, display: true)
        isMovingProgrammatically = false
        panel.alphaValue = 0
        panel.orderFrontRegardless()
        NSAnimationContext.runAnimationGroup { context in
            context.duration = 0.18
            panel.animator().alphaValue = 1
        }
        return nil
    }

    func close() {
        guard let panel, panel.isVisible else { return }
        NSAnimationContext.runAnimationGroup({ context in
            context.duration = 0.15
            panel.animator().alphaValue = 0
        }, completionHandler: {
            Task { @MainActor in
                // Tear the web view down completely so it doesn't keep memory while hidden.
                panel.orderOut(nil)
                panel.contentView = nil
                self.panel = nil
                self.model.html = ""
            }
        })
    }

    // MARK: Placement helpers

    /// Quartz (top-left origin of the primary display) → Cocoa (bottom-left origin).
    static func cocoaRect(fromQuartz rect: CGRect) -> NSRect {
        let primaryHeight = NSScreen.screens.first?.frame.height ?? 0
        return NSRect(x: rect.minX, y: primaryHeight - rect.maxY, width: rect.width, height: rect.height)
    }

    /// Where the user last dragged the card, if that spot is still on a screen.
    private static func savedFrame() -> NSRect? {
        guard let string = UserDefaults.standard.string(forKey: savedFrameKey) else { return nil }
        let frame = NSRectFromString(string)
        guard frame.width > 0,
              NSScreen.screens.contains(where: { $0.visibleFrame.intersects(frame) }) else { return nil }
        return frame
    }

    private func userDidMove(_ panel: NSPanel) {
        guard !isMovingProgrammatically else { return }
        UserDefaults.standard.set(NSStringFromRect(panel.frame), forKey: Self.savedFrameKey)
    }

    private func ensurePanel() -> NSPanel {
        if let panel { return panel }
        let panel = NSPanel(contentRect: NSRect(origin: .zero, size: Self.size),
                            styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = true
        panel.level = .floating
        panel.hidesOnDeactivate = false
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        let hostingView = NSHostingView(rootView: VisualCardView(model: model, onClose: { [weak self] in self?.close() }))
        hostingView.sizingOptions = [] // fixed-size window; never let SwiftUI resize it
        panel.contentView = hostingView
        NotificationCenter.default.addObserver(forName: NSWindow.didMoveNotification, object: panel, queue: .main) {
            [weak self, weak panel] _ in
            MainActor.assumeIsolated {
                if let panel { self?.userDidMove(panel) }
            }
        }
        self.panel = panel
        return panel
    }

    // MARK: Content

    /// Keeps only the <svg>…</svg> element and strips anything script-like (defense in depth;
    /// JavaScript is already disabled in the web view).
    static func sanitizedSVG(_ raw: String) -> String? {
        guard let start = raw.range(of: "<svg", options: .caseInsensitive),
              let end = raw.range(of: "</svg>", options: [.caseInsensitive, .backwards]),
              start.lowerBound < end.upperBound else { return nil }
        var svg = String(raw[start.lowerBound..<end.upperBound])
        let patterns = [
            #"<script[\s\S]*?</script>"#,          // script elements
            #"\son[a-zA-Z]+\s*=\s*"[^"]*""#,        // onclick="…"
            #"\son[a-zA-Z]+\s*=\s*'[^']*'"#,        // onload='…'
            #"(href|xlink:href)\s*=\s*"\s*javascript:[^"]*""#,
        ]
        for pattern in patterns {
            svg = svg.replacingOccurrences(of: pattern, with: "", options: [.regularExpression, .caseInsensitive])
        }
        return svg
    }

    static func html(title: String, svg: String, explanation: String) -> String {
        let paragraphs = explanation
            .split(whereSeparator: \.isNewline)
            .map { line -> String in
                let text = escape(line.trimmingCharacters(in: .whitespaces))
                return text.hasPrefix("•") || text.hasPrefix("-")
                    ? "<p class=\"bullet\">\(text.drop { $0 == "•" || $0 == "-" || $0 == " " })</p>"
                    : "<p>\(text)</p>"
            }
            .joined()
        return """
        <!doctype html><html><head><meta charset="utf-8">
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; img-src data:">
        <style>
          :root { color-scheme: dark; }
          html, body { margin: 0; height: 100%; background: #000; color: #fff; overflow: hidden;
                       font: 13px/1.55 -apple-system, BlinkMacSystemFont, system-ui, sans-serif; }
          .wrap { display: flex; height: 100%; }
          .figure { flex: 0 0 56%; box-sizing: border-box; padding: 40px 18px 18px;
                    display: flex; align-items: center; justify-content: center;
                    border-right: 1px solid rgba(255,255,255,0.08); }
          .figure svg { width: 100%; height: 100%; color: #fff; overflow: visible; }
          .text { flex: 1; box-sizing: border-box; padding: 40px 22px 20px 20px; overflow-y: auto; }
          h1 { font-size: 15px; font-weight: 600; letter-spacing: -0.01em; margin: 0 0 10px; }
          p { margin: 0 0 8px; color: rgba(255,255,255,0.76); }
          p.bullet { padding-left: 14px; position: relative; }
          p.bullet::before { content: ""; position: absolute; left: 2px; top: 0.62em; width: 5px; height: 5px;
                             border-radius: 50%; background: #38BDF8; }
          ::selection { background: rgba(56,189,248,0.35); }
          @media (max-width: 560px) {
            html, body { font-size: 12px; }
            .figure { flex-basis: 54%; padding: 36px 10px 10px; }
            .text { padding: 36px 14px 12px 12px; }
            h1 { font-size: 13.5px; margin-bottom: 6px; }
            p { margin-bottom: 5px; }
          }
        </style></head>
        <body><div class="wrap"><div class="figure">\(svg)</div>
        <div class="text"><h1>\(escape(title))</h1>\(paragraphs)</div></div></body></html>
        """
    }

    private static func escape(_ text: String) -> String {
        text.replacingOccurrences(of: "&", with: "&amp;")
            .replacingOccurrences(of: "<", with: "&lt;")
            .replacingOccurrences(of: ">", with: "&gt;")
    }
}

// MARK: - Placement

/// Picks where the card goes. Pure function (Cocoa coordinates) so it's easy to reason about.
enum VisualPlacement {
    static let margin: CGFloat = 16
    static let breathingRoom: CGFloat = 24   // keep this much space around the problem

    /// Sizes to try, largest first: if the full card can't sit beside the problem, a smaller one might.
    static let sizes = [NSSize(width: 640, height: 340), NSSize(width: 520, height: 290), NSSize(width: 430, height: 250)]

    static func bestFrame(visible: NSRect, avoid: NSRect?, mouse: NSPoint, saved: NSRect?) -> NSRect {
        guard let avoid else {
            return bestFrame(size: sizes[0], visible: visible, avoid: nil, mouse: mouse, saved: saved)
        }
        let keepClear = avoid.insetBy(dx: -breathingRoom, dy: -breathingRoom)
        for size in sizes {
            let frame = bestFrame(size: size, visible: visible, avoid: avoid, mouse: mouse,
                                  saved: saved.map { NSRect(origin: $0.origin, size: size) })
            if !frame.intersects(keepClear) { return frame }
        }
        // Nothing fits cleanly: the smallest card, covering as little as possible.
        return bestFrame(size: sizes[sizes.count - 1], visible: visible, avoid: avoid, mouse: mouse, saved: nil)
    }

    static func bestFrame(size: NSSize, visible: NSRect, avoid: NSRect?, mouse: NSPoint, saved: NSRect?) -> NSRect {
        let area = visible.insetBy(dx: margin, dy: margin)
        func clamp(_ rect: NSRect) -> NSRect {
            NSRect(x: min(max(rect.minX, area.minX), area.maxX - size.width),
                   y: min(max(rect.minY, area.minY), area.maxY - size.height),
                   width: size.width, height: size.height)
        }
        func at(_ x: CGFloat, _ y: CGFloat) -> NSRect { clamp(NSRect(x: x, y: y, width: size.width, height: size.height)) }

        let corners = [
            at(area.maxX - size.width, area.maxY - size.height), // top-right
            at(area.minX, area.maxY - size.height),              // top-left
            at(area.maxX - size.width, area.minY),               // bottom-right
            at(area.minX, area.minY),                            // bottom-left
            at(area.maxX - size.width, area.midY - size.height / 2), // right edge
            at(area.minX, area.midY - size.height / 2),              // left edge
            at(area.midX - size.width / 2, area.minY),               // bottom edge
            at(area.midX - size.width / 2, area.maxY - size.height), // top edge
        ]

        guard let avoid else {
            // No idea where the content is: use the user's spot, else the corner farthest from the mouse.
            if let saved { return clamp(saved) }
            return corners.prefix(4).max { distance($0.center, mouse) < distance($1.center, mouse) } ?? corners[0]
        }

        let keepClear = avoid.insetBy(dx: -breathingRoom, dy: -breathingRoom)

        // The user's own placement wins whenever it leaves the problem visible.
        if let saved, !clamp(saved).intersects(keepClear) { return clamp(saved) }

        // Right beside the problem first (closest for reading), then edges and corners.
        let beside = [
            at(keepClear.maxX, avoid.midY - size.height / 2),            // right of it
            at(keepClear.minX - size.width, avoid.midY - size.height / 2), // left of it
            at(avoid.midX - size.width / 2, keepClear.minY - size.height), // below it
            at(avoid.midX - size.width / 2, keepClear.maxY),               // above it
        ]
        let candidates = beside + corners
        let clear = candidates.filter { !$0.intersects(keepClear) }
        if let best = clear.min(by: { distance($0.center, avoid.center) < distance($1.center, avoid.center) }) {
            return best
        }
        // The problem fills most of the screen: cover as little of it as possible.
        return candidates.min { overlap($0, keepClear) < overlap($1, keepClear) } ?? corners[0]
    }

    private static func distance(_ a: NSPoint, _ b: NSPoint) -> CGFloat { hypot(a.x - b.x, a.y - b.y) }

    private static func overlap(_ a: NSRect, _ b: NSRect) -> CGFloat {
        let i = a.intersection(b)
        return i.isNull ? 0 : i.width * i.height
    }
}

private extension NSRect {
    var center: NSPoint { NSPoint(x: midX, y: midY) }
}

// MARK: - Views

final class VisualCardModel: ObservableObject {
    @Published var html = ""
    @Published var generation = 0
}

struct VisualCardView: View {
    @ObservedObject var model: VisualCardModel
    let onClose: () -> Void
    @State private var hoveringClose = false

    var body: some View {
        ZStack(alignment: .top) {
            SafeHTMLView(html: model.html)

            // Top strip: drag handle with a small Atlas mark and a close button.
            HStack(spacing: 8) {
                AtlasMark(size: 12)
                Text("Atlas")
                    .font(.system(size: 11, weight: .semibold, design: .rounded))
                    .foregroundStyle(Color.white.opacity(0.5))
                Spacer()
                Capsule()
                    .fill(Color.white.opacity(0.22))
                    .frame(width: 36, height: 4)
                    .help("Drag to move")
                Spacer()
                Button(action: onClose) {
                    Image(systemName: "xmark")
                        .font(.system(size: 10, weight: .bold))
                        .foregroundStyle(Color.white.opacity(hoveringClose ? 0.95 : 0.55))
                        .frame(width: 22, height: 22)
                        .background(Circle().fill(Color.white.opacity(hoveringClose ? 0.14 : 0.06)))
                }
                .buttonStyle(.plain)
                .onHover { hoveringClose = $0 }
            }
            .padding(.horizontal, 14)
            .frame(height: 34)
            .background(WindowDragArea())
        }
        .background(Color.black)
        .clipShape(RoundedRectangle(cornerRadius: 16, style: .continuous))
        .overlay(RoundedRectangle(cornerRadius: 16, style: .continuous).stroke(Color.white.opacity(0.12), lineWidth: 1))
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .id(model.generation) // fresh fade-in for each new visual
        .transition(.opacity)
    }
}

/// WKWebView with JavaScript off and no navigation away from the provided HTML.
struct SafeHTMLView: NSViewRepresentable {
    let html: String

    func makeNSView(context: Context) -> WKWebView {
        let configuration = WKWebViewConfiguration()
        configuration.defaultWebpagePreferences.allowsContentJavaScript = false
        configuration.websiteDataStore = .nonPersistent()
        let webView = WKWebView(frame: .zero, configuration: configuration)
        webView.navigationDelegate = context.coordinator
        webView.setValue(false, forKey: "drawsBackground")
        webView.allowsMagnification = true
        return webView
    }

    func updateNSView(_ webView: WKWebView, context: Context) {
        guard context.coordinator.loadedHTML != html else { return }
        context.coordinator.loadedHTML = html
        webView.loadHTMLString(html, baseURL: nil)
    }

    func makeCoordinator() -> Coordinator { Coordinator() }

    final class Coordinator: NSObject, WKNavigationDelegate {
        var loadedHTML = ""

        // Only the initial in-memory document may load; links and redirects are blocked.
        func webView(_ webView: WKWebView, decidePolicyFor navigationAction: WKNavigationAction,
                     decisionHandler: @escaping @MainActor @Sendable (WKNavigationActionPolicy) -> Void) {
            decisionHandler(navigationAction.navigationType == .other ? .allow : .cancel)
        }
    }
}

/// Lets the borderless panel be dragged by its top strip.
struct WindowDragArea: NSViewRepresentable {
    func makeNSView(context: Context) -> NSView { DragView() }
    func updateNSView(_ nsView: NSView, context: Context) {}

    final class DragView: NSView {
        override func mouseDown(with event: NSEvent) {
            window?.performDrag(with: event)
        }
    }
}
