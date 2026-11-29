import Carbon.HIToolbox
import CoreGraphics
import Foundation

/// Maps key names and characters to virtual key codes, respecting the current keyboard layout
/// (so ⌘V is really ⌘V on Dvorak/AZERTY, which Spokenly works around by switching layouts).
enum Keyboard {
    static let namedKeys: [String: CGKeyCode] = [
        "return": 36, "enter": 36, "kp_enter": 76, "tab": 48, "space": 49,
        "backspace": 51, "delete": 117, "forwarddelete": 117, "escape": 53, "esc": 53,
        "left": 123, "right": 124, "down": 125, "up": 126,
        "home": 115, "end": 119, "page_up": 116, "pageup": 116, "prior": 116,
        "page_down": 121, "pagedown": 121, "next": 121,
        "f1": 122, "f2": 120, "f3": 99, "f4": 118, "f5": 96, "f6": 97,
        "f7": 98, "f8": 100, "f9": 101, "f10": 109, "f11": 103, "f12": 111,
        "capslock": 57, "caps_lock": 57,
    ]

    /// US-ANSI positions, used when the current input source exposes no layout data.
    private static let ansiKeys: [Character: CGKeyCode] = [
        "a": 0, "s": 1, "d": 2, "f": 3, "h": 4, "g": 5, "z": 6, "x": 7, "c": 8, "v": 9,
        "b": 11, "q": 12, "w": 13, "e": 14, "r": 15, "y": 16, "t": 17, "1": 18, "2": 19,
        "3": 20, "4": 21, "6": 22, "5": 23, "=": 24, "9": 25, "7": 26, "-": 27, "8": 28,
        "0": 29, "]": 30, "o": 31, "u": 32, "[": 33, "i": 34, "p": 35, "l": 37, "j": 38,
        "'": 39, "k": 40, ";": 41, "\\": 42, ",": 43, "/": 44, "n": 45, "m": 46, ".": 47, "`": 50,
    ]

    static func keyCode(forName rawName: String) -> CGKeyCode? {
        let name = rawName.lowercased()
        if let code = namedKeys[name] { return code }
        if name.count == 1, let character = name.first {
            return keyCode(forCharacter: character)
        }
        return nil
    }

    static func keyCode(forCharacter character: Character) -> CGKeyCode? {
        let target = String(character).lowercased()
        if let code = layoutMap[target] { return code }
        return ansiKeys[Character(target)]
    }

    // The character → key code map for the current layout. Text Input Source APIs must be called
    // on the main thread (calling them elsewhere crashes), so the map is built there once and
    // refreshed only when the user switches keyboard layouts.
    private static let mapLock = NSLock()
    nonisolated(unsafe) private static var cachedLayoutMap: [String: CGKeyCode] = [:]

    private static var layoutMap: [String: CGKeyCode] {
        mapLock.lock(); defer { mapLock.unlock() }
        return cachedLayoutMap
    }

    /// Call once at launch (main thread). Rebuilds the map whenever the input source changes.
    @MainActor
    static func startTrackingLayout() {
        rebuildLayoutMap()
        DistributedNotificationCenter.default().addObserver(
            forName: NSNotification.Name(kTISNotifySelectedKeyboardInputSourceChanged as String),
            object: nil, queue: .main
        ) { _ in
            MainActor.assumeIsolated { rebuildLayoutMap() }
        }
    }

    @MainActor
    private static func rebuildLayoutMap() {
        var map: [String: CGKeyCode] = [:]
        if let source = TISCopyCurrentKeyboardLayoutInputSource()?.takeRetainedValue(),
           let rawLayout = TISGetInputSourceProperty(source, kTISPropertyUnicodeKeyLayoutData) {
            let layoutData = Unmanaged<CFData>.fromOpaque(rawLayout).takeUnretainedValue() as Data
            layoutData.withUnsafeBytes { buffer in
                guard let layout = buffer.bindMemory(to: UCKeyboardLayout.self).baseAddress else { return }
                for code in 0..<128 {
                    var deadKeyState: UInt32 = 0
                    var length = 0
                    var characters = [UniChar](repeating: 0, count: 4)
                    let status = UCKeyTranslate(
                        layout, UInt16(code), UInt16(kUCKeyActionDisplay), 0, UInt32(LMGetKbdType()),
                        OptionBits(kUCKeyTranslateNoDeadKeysBit), &deadKeyState, 4, &length, &characters
                    )
                    guard status == noErr, length == 1 else { continue }
                    let character = String(utf16CodeUnits: characters, count: 1).lowercased()
                    if map[character] == nil { map[character] = CGKeyCode(code) }
                }
            }
        }
        mapLock.lock()
        cachedLayoutMap = map
        mapLock.unlock()
    }

    /// Parses "ctrl+shift+t" / "super+space" / "Return" into flags + key.
    static func parseCombo(_ combo: String) -> (flags: CGEventFlags, key: CGKeyCode?) {
        var flags: CGEventFlags = []
        var key: CGKeyCode?
        // "+" itself as a key (e.g. "super+plus" or a trailing "+") is handled via "plus".
        let parts = combo.split(separator: "+", omittingEmptySubsequences: true).map {
            $0.trimmingCharacters(in: .whitespaces)
        }
        for part in parts {
            switch part.lowercased() {
            case "ctrl", "control": flags.insert(.maskControl)
            case "alt", "option", "opt": flags.insert(.maskAlternate)
            case "shift": flags.insert(.maskShift)
            case "super", "cmd", "command", "meta", "win": flags.insert(.maskCommand)
            case "fn": flags.insert(.maskSecondaryFn)
            case "plus": key = keyCode(forCharacter: "=")
            case "minus": key = keyCode(forCharacter: "-")
            default: key = keyCode(forName: part)
            }
        }
        return (flags, key)
    }
}
