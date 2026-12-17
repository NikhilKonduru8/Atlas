import AppKit
import CoreGraphics

/// System-wide push-to-talk using a listen-only CGEvent tap (sees modifier-only keys and can tell
/// left from right modifiers, which AppKit global monitors and Carbon hotkeys can't). Never blocks
/// or modifies events.
///
/// - Hold **Right ⌘ Command** → dictation
/// - **Double-tap Right ⌘** → hands-free dictation; **tap Right ⌘** again to finish
/// - Hold **Right ⌘ + Right ⌥ Option** → Claude agent (adding ⌥ mid-hold upgrades the recording)
/// - **Esc** → cancel
final class HotkeyMonitor {
    enum HoldState: Equatable { case none, dictate, agent }

    var onHoldChange: ((_ from: HoldState, _ to: HoldState) -> Void)?
    var onHeldKeyInterrupted: (() -> Void)?
    var onEscape: (() -> Void)?
    var onDoubleTap: (() -> Void)?
    /// Option + Shift pressed together and released, with no other key in between.
    var onOptionShiftTap: (() -> Void)?
    private var optionShiftArmedAt: Date?
    var onHandsFreeStop: (() -> Void)?

    /// Wispr only: Right ⌘ dictates and that's all. No Claude chord (Right ⌥ counts as a normal
    /// shortcut modifier) and no ⌥⇧ Text Actions tap.
    var dictationOnly = false

    private(set) var isRunning = false
    private var eventTap: CFMachPort?
    private var holdState: HoldState = .none

    // Double-tap detection: a "tap" is a quick press+release of Right ⌘ with nothing else pressed.
    private static let maxTapDuration: TimeInterval = 0.3
    private static let maxGapBetweenTaps: TimeInterval = 0.45
    private var pressStartedAt = Date.distantPast
    private var lastTapEndedAt = Date.distantPast
    private(set) var isHandsFree = false
    private var swallowUntilRelease = false

    /// Called when hands-free dictation ends some other way (Esc, error).
    func endHandsFree() {
        isHandsFree = false
    }

    private static let escapeKeyCode: Int64 = 53

    // Device-dependent modifier bits (IOKit NX_DEVICE*KEYMASK) — these distinguish left vs right.
    private static let leftCommandBit: UInt64 = 0x0000_0008
    private static let rightCommandBit: UInt64 = 0x0000_0010
    private static let leftOptionBit: UInt64 = 0x0000_0020
    private static let rightOptionBit: UInt64 = 0x0000_0040

    /// Returns false if macOS hasn't granted Input Monitoring / Accessibility yet.
    func start() -> Bool {
        if isRunning { return true }
        let mask = (1 << CGEventType.flagsChanged.rawValue) | (1 << CGEventType.keyDown.rawValue)
        guard let tap = CGEvent.tapCreate(
            tap: .cgSessionEventTap,
            place: .headInsertEventTap,
            options: .listenOnly,
            eventsOfInterest: CGEventMask(mask),
            callback: hotkeyTapCallback,
            userInfo: Unmanaged.passUnretained(self).toOpaque()
        ) else { return false }

        let source = CFMachPortCreateRunLoopSource(kCFAllocatorDefault, tap, 0)
        CFRunLoopAddSource(CFRunLoopGetMain(), source, .commonModes)
        CGEvent.tapEnable(tap: tap, enable: true)
        eventTap = tap
        isRunning = true
        return true
    }

    fileprivate func handle(type: CGEventType, event: CGEvent) {
        if type == .tapDisabledByTimeout || type == .tapDisabledByUserInput {
            if let eventTap { CGEvent.tapEnable(tap: eventTap, enable: true) }
            return
        }
        // Ignore keystrokes Atlas itself posts (paste, agent typing) so they can't trigger hotkeys.
        if event.getIntegerValueField(.eventSourceUnixProcessID) == Int64(getpid()) { return }

        switch type {
        case .flagsChanged:
            updateHoldState(from: event.flags)
            if !dictationOnly { updateOptionShift(from: event.flags) }
        case .keyDown:
            optionShiftArmedAt = nil // ⌥⇧ + a key is a normal shortcut / special character
            if event.getIntegerValueField(.keyboardEventKeycode) == Self.escapeKeyCode {
                onEscape?()
            } else if holdState != .none {
                // A real key pressed while holding (e.g. ⌥E for é, ⌘C): not push-to-talk.
                lastTapEndedAt = .distantPast
                setHoldState(.none, interrupted: true)
            }
        default:
            break
        }
    }

    private func updateHoldState(from flags: CGEventFlags) {
        let raw = flags.rawValue
        let rightOption = raw & Self.rightOptionBit != 0
        let rightCommand = raw & Self.rightCommandBit != 0
        let leftOption = raw & Self.leftOptionBit != 0
        let leftCommand = raw & Self.leftCommandBit != 0
        let otherModifiers = flags.contains(.maskShift) || flags.contains(.maskControl)
            || leftOption || leftCommand

        if dictationOnly {
            // Right ⌘ alone → dictate; any ⌥ (either side) makes it a shortcut.
            let desired: HoldState = rightCommand && !otherModifiers && !rightOption ? .dictate : .none
            if holdState != .none && desired == .none && rightCommand {
                lastTapEndedAt = .distantPast
                setHoldState(.none, interrupted: true)
                return
            }
            setHoldState(desired, interrupted: false)
            return
        }

        // Right ⌘ alone → dictate. Right ⌘ + Right ⌥ → Claude (adding ⌥ mid-hold upgrades).
        // Once in Claude mode, stay there until both keys are released, in whatever order.
        let desired: HoldState
        if otherModifiers {
            desired = .none
        } else if rightCommand && rightOption {
            desired = .agent
        } else if holdState == .agent && (rightCommand || rightOption) {
            desired = .agent
        } else if rightCommand {
            desired = .dictate
        } else {
            desired = .none
        }

        // Dropping to "none" while a hold key is still down means another modifier joined
        // (e.g. ⌘⇧4): that's a shortcut, so cancel rather than transcribe.
        let holdKeyStillDown = rightCommand || (holdState == .agent && rightOption)
        if holdState != .none && desired == .none && holdKeyStillDown {
            lastTapEndedAt = .distantPast
            setHoldState(.none, interrupted: true)
            return
        }
        setHoldState(desired, interrupted: false)
    }

    private func updateOptionShift(from flags: CGEventFlags) {
        let option = flags.contains(.maskAlternate), shift = flags.contains(.maskShift)
        let other = flags.contains(.maskCommand) || flags.contains(.maskControl)
        if option && shift && !other {
            if optionShiftArmedAt == nil { optionShiftArmedAt = Date() }
        } else if other {
            optionShiftArmedAt = nil
        } else if !option && !shift {
            // Both released: a quick, clean tap triggers Text Actions.
            if let armed = optionShiftArmedAt, Date().timeIntervalSince(armed) < 1.0 { onOptionShiftTap?() }
            optionShiftArmedAt = nil
        }
    }

    private func setHoldState(_ newState: HoldState, interrupted: Bool) {
        guard newState != holdState else { return }
        let previous = holdState
        holdState = newState

        if interrupted {
            if !swallowUntilRelease { onHeldKeyInterrupted?() }
            swallowUntilRelease = false
            return
        }

        // While hands-free is on, the next Right ⌘ press finishes it. Any press during
        // hands-free (incl. right ⌘ shortcuts) is not treated as a new hold.
        if previous == .none && isHandsFree {
            swallowUntilRelease = true
            if newState == .dictate {
                isHandsFree = false
                onHandsFreeStop?()
            }
            return
        }
        if swallowUntilRelease {
            if newState == .none { swallowUntilRelease = false }
            return
        }

        if previous == .none { pressStartedAt = Date() }
        onHoldChange?(previous, newState)

        // Quick dictate-tap released: is it the second tap of a double-tap?
        if previous == .dictate && newState == .none {
            let now = Date()
            if now.timeIntervalSince(pressStartedAt) <= Self.maxTapDuration {
                if now.timeIntervalSince(lastTapEndedAt) <= Self.maxGapBetweenTaps {
                    lastTapEndedAt = .distantPast
                    isHandsFree = true
                    onDoubleTap?()
                } else {
                    lastTapEndedAt = now
                }
            } else {
                lastTapEndedAt = .distantPast
            }
        }
    }
}

private func hotkeyTapCallback(
    proxy: CGEventTapProxy,
    type: CGEventType,
    event: CGEvent,
    userInfo: UnsafeMutableRawPointer?
) -> Unmanaged<CGEvent>? {
    if let userInfo {
        let monitor = Unmanaged<HotkeyMonitor>.fromOpaque(userInfo).takeUnretainedValue()
        monitor.handle(type: type, event: event)
    }
    return Unmanaged.passUnretained(event)
}
