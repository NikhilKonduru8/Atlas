import AppKit
import CoreGraphics

/// Inserts text into whatever field has focus, the fast way: swap the clipboard,
/// post ⌘V, then put the user's clipboard back (same technique Spokenly uses).
enum TextInserter {
    /// Same marker the full Atlas app uses, so its clipboard history skips our temporary swap too.
    static let atlasTransientType = NSPasteboard.PasteboardType("local.atlas.transient")

    @MainActor
    static func paste(_ text: String) {
        let pasteboard = NSPasteboard.general
        let savedItems = snapshot(pasteboard)

        pasteboard.clearContents()
        pasteboard.setString(text, forType: .string)
        // Tell clipboard histories this is a temporary swap.
        pasteboard.setString("", forType: atlasTransientType)
        pasteboard.setString("", forType: NSPasteboard.PasteboardType("org.nspasteboard.TransientType"))
        let ourChangeCount = pasteboard.changeCount

        sendCommandV()

        // Give the target app time to read the clipboard, then restore — but only if nothing
        // else (e.g. the user copying) has touched the clipboard since.
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.6) {
            guard pasteboard.changeCount == ourChangeCount else { return }
            pasteboard.clearContents()
            if !savedItems.isEmpty { pasteboard.writeObjects(savedItems) }
        }
    }

    private static func snapshot(_ pasteboard: NSPasteboard) -> [NSPasteboardItem] {
        (pasteboard.pasteboardItems ?? []).map { original in
            let copy = NSPasteboardItem()
            for type in original.types {
                if let data = original.data(forType: type) { copy.setData(data, forType: type) }
            }
            return copy
        }
    }

    private static func sendCommandV() {
        let vKey = Keyboard.keyCode(forCharacter: "v") ?? 9
        let source = CGEventSource(stateID: .combinedSessionState)
        let down = CGEvent(keyboardEventSource: source, virtualKey: vKey, keyDown: true)
        let up = CGEvent(keyboardEventSource: source, virtualKey: vKey, keyDown: false)
        down?.flags = .maskCommand
        up?.flags = .maskCommand
        down?.post(tap: .cghidEventTap)
        up?.post(tap: .cghidEventTap)
    }
}
