import AppKit
import CoreGraphics

/// Executes mouse and keyboard actions with CGEvent (needs Accessibility permission).
/// All points are Quartz global coordinates (top-left origin of the primary display).
@MainActor
enum InputController {
    enum Button { case left, right, middle }

    private static var source: CGEventSource? { CGEventSource(stateID: .hidSystemState) }

    static var cursorPosition: CGPoint { CGEvent(source: nil)?.location ?? .zero }

    static func move(to point: CGPoint) {
        CGEvent(mouseEventSource: source, mouseType: .mouseMoved, mouseCursorPosition: point, mouseButton: .left)?
            .post(tap: .cghidEventTap)
    }

    static func click(_ button: Button, count: Int, at point: CGPoint?, modifiers: CGEventFlags = []) async {
        let target = point ?? cursorPosition
        if point != nil {
            move(to: target)
            try? await Task.sleep(nanoseconds: 40_000_000)
        }
        let (downType, upType, cgButton) = eventTypes(for: button)
        for clickNumber in 1...max(1, count) {
            for type in [downType, upType] {
                guard let event = CGEvent(mouseEventSource: source, mouseType: type,
                                          mouseCursorPosition: target, mouseButton: cgButton) else { continue }
                event.setIntegerValueField(.mouseEventClickState, value: Int64(clickNumber))
                event.flags = modifiers
                event.post(tap: .cghidEventTap)
            }
            try? await Task.sleep(nanoseconds: 30_000_000)
        }
    }

    static func drag(from start: CGPoint, to end: CGPoint, modifiers: CGEventFlags = []) async {
        move(to: start)
        try? await Task.sleep(nanoseconds: 50_000_000)
        post(.leftMouseDown, at: start, modifiers: modifiers)
        let steps = 20
        for step in 1...steps {
            let t = CGFloat(step) / CGFloat(steps)
            let point = CGPoint(x: start.x + (end.x - start.x) * t, y: start.y + (end.y - start.y) * t)
            post(.leftMouseDragged, at: point, modifiers: modifiers)
            try? await Task.sleep(nanoseconds: 12_000_000)
        }
        post(.leftMouseUp, at: end, modifiers: modifiers)
    }

    static func mouseDown() { post(.leftMouseDown, at: cursorPosition) }
    static func mouseUp() { post(.leftMouseUp, at: cursorPosition) }

    static func scroll(direction: String, amount: Int, at point: CGPoint?, modifiers: CGEventFlags = []) {
        if let point { move(to: point) }
        let lines = Int32(max(1, amount) * 3)
        var vertical: Int32 = 0, horizontal: Int32 = 0
        switch direction.lowercased() {
        case "up": vertical = lines
        case "down": vertical = -lines
        case "left": horizontal = lines
        case "right": horizontal = -lines
        default: break
        }
        let event = CGEvent(scrollWheelEvent2Source: source, units: .line, wheelCount: 2,
                            wheel1: vertical, wheel2: horizontal, wheel3: 0)
        event?.flags = modifiers
        event?.post(tap: .cghidEventTap)
    }

    /// Types arbitrary Unicode text, independent of keyboard layout.
    static func type(_ text: String) async {
        for line in text.components(separatedBy: "\n").enumerated() {
            if Task.isCancelled { return } // user interrupted: stop typing immediately
            if line.offset > 0 { await pressCombo("Return") }
            var chunk: [UniChar] = []
            for unit in line.element.utf16 {
                chunk.append(unit)
                if chunk.count == 20 {
                    if Task.isCancelled { return }
                    postUnicode(chunk)
                    chunk.removeAll()
                }
            }
            if !chunk.isEmpty { postUnicode(chunk) }
            try? await Task.sleep(nanoseconds: 10_000_000)
        }
    }

    /// Presses a key or combination like "super+space", "ctrl+shift+t", "Return".
    @discardableResult
    static func pressCombo(_ combo: String, repeatCount: Int = 1) async -> Bool {
        let parsed = Keyboard.parseCombo(combo)
        guard let key = parsed.key else { return false }
        for _ in 0..<max(1, min(repeatCount, 100)) {
            if Task.isCancelled { break }
            keyEvent(key, down: true, flags: parsed.flags)
            keyEvent(key, down: false, flags: parsed.flags)
            try? await Task.sleep(nanoseconds: 15_000_000)
        }
        return true
    }

    @discardableResult
    static func holdCombo(_ combo: String, seconds: Double) async -> Bool {
        let parsed = Keyboard.parseCombo(combo)
        guard let key = parsed.key else { return false }
        keyEvent(key, down: true, flags: parsed.flags)
        try? await Task.sleep(nanoseconds: UInt64(min(seconds, 30) * 1_000_000_000))
        keyEvent(key, down: false, flags: parsed.flags)
        return true
    }

    // MARK: Helpers

    private static func eventTypes(for button: Button) -> (CGEventType, CGEventType, CGMouseButton) {
        switch button {
        case .left: return (.leftMouseDown, .leftMouseUp, .left)
        case .right: return (.rightMouseDown, .rightMouseUp, .right)
        case .middle: return (.otherMouseDown, .otherMouseUp, .center)
        }
    }

    private static func post(_ type: CGEventType, at point: CGPoint, modifiers: CGEventFlags = []) {
        let event = CGEvent(mouseEventSource: source, mouseType: type, mouseCursorPosition: point, mouseButton: .left)
        event?.flags = modifiers
        event?.post(tap: .cghidEventTap)
    }

    private static func keyEvent(_ key: CGKeyCode, down: Bool, flags: CGEventFlags) {
        let event = CGEvent(keyboardEventSource: source, virtualKey: key, keyDown: down)
        event?.flags = flags
        event?.post(tap: .cghidEventTap)
    }

    private static func postUnicode(_ characters: [UniChar]) {
        for isDown in [true, false] {
            let event = CGEvent(keyboardEventSource: source, virtualKey: 0, keyDown: isDown)
            characters.withUnsafeBufferPointer { buffer in
                event?.keyboardSetUnicodeString(stringLength: buffer.count, unicodeString: buffer.baseAddress)
            }
            event?.post(tap: .cghidEventTap)
        }
    }

    /// Modifier keys passed as the `text` param of click/scroll actions ("shift", "ctrl+shift").
    static func modifierFlags(_ text: String?) -> CGEventFlags {
        guard let text, !text.isEmpty else { return [] }
        return Keyboard.parseCombo(text).flags
    }
}
