import AppKit
import SwiftUI

/// Owns the menu bar item and the settings window, and starts the controller.
@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate {
    private var statusItem: NSStatusItem!
    private var statusLineItem: NSMenuItem!
    private var settingsWindow: NSWindow?
    let controller = AppController()

    func applicationDidFinishLaunching(_ notification: Notification) {
        setUpMainMenu()
        setUpStatusItem()
        controller.onStatusChange = { [weak self] status in
            self?.statusLineItem.title = status
        }
        controller.start()
        openSettings()
    }

    /// Clicking the Dock icon brings the Atlas window back.
    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        openSettings()
        return true
    }

    /// Closing the window keeps Atlas running (hotkeys keep working).
    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool {
        false
    }

    /// Standard app + Edit menus. The Edit menu is what makes ⌘V work in the API key field.
    private func setUpMainMenu() {
        let mainMenu = NSMenu()

        let appItem = NSMenuItem()
        let appMenu = NSMenu()
        appMenu.addItem(withTitle: "About Atlas", action: #selector(NSApplication.orderFrontStandardAboutPanel(_:)), keyEquivalent: "")
        appMenu.addItem(.separator())
        let settings = NSMenuItem(title: "Settings…", action: #selector(openSettings), keyEquivalent: ",")
        settings.target = self
        appMenu.addItem(settings)
        appMenu.addItem(.separator())
        appMenu.addItem(withTitle: "Hide Atlas", action: #selector(NSApplication.hide(_:)), keyEquivalent: "h")
        appMenu.addItem(withTitle: "Quit Atlas", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q")
        appItem.submenu = appMenu
        mainMenu.addItem(appItem)

        let editItem = NSMenuItem()
        let editMenu = NSMenu(title: "Edit")
        editMenu.addItem(withTitle: "Undo", action: Selector(("undo:")), keyEquivalent: "z")
        editMenu.addItem(withTitle: "Redo", action: Selector(("redo:")), keyEquivalent: "Z")
        editMenu.addItem(.separator())
        editMenu.addItem(withTitle: "Cut", action: #selector(NSText.cut(_:)), keyEquivalent: "x")
        editMenu.addItem(withTitle: "Copy", action: #selector(NSText.copy(_:)), keyEquivalent: "c")
        editMenu.addItem(withTitle: "Paste", action: #selector(NSText.paste(_:)), keyEquivalent: "v")
        editMenu.addItem(withTitle: "Select All", action: #selector(NSText.selectAll(_:)), keyEquivalent: "a")
        editItem.submenu = editMenu
        mainMenu.addItem(editItem)

        let windowItem = NSMenuItem()
        let windowMenu = NSMenu(title: "Window")
        windowMenu.addItem(withTitle: "Close", action: #selector(NSWindow.performClose(_:)), keyEquivalent: "w")
        windowMenu.addItem(withTitle: "Minimize", action: #selector(NSWindow.performMiniaturize(_:)), keyEquivalent: "m")
        windowItem.submenu = windowMenu
        mainMenu.addItem(windowItem)
        NSApp.windowsMenu = windowMenu

        NSApp.mainMenu = mainMenu
    }

    private func setUpStatusItem() {
        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        // Ring + core, matching the app mark.
        statusItem.button?.image = NSImage(systemSymbolName: "circle.circle", accessibilityDescription: "Atlas")

        let menu = NSMenu()
        menu.appearance = NSAppearance(named: .darkAqua)
        statusLineItem = NSMenuItem(title: "Starting…", action: nil, keyEquivalent: "")
        statusLineItem.isEnabled = false
        menu.addItem(statusLineItem)
        menu.addItem(.separator())

        menu.addItem(NSMenuItem.sectionHeader(title: "Wispr"))
        let dictateHint = NSMenuItem(title: "Hold right ⌘: dictate into any app", action: nil, keyEquivalent: "")
        dictateHint.isEnabled = false
        menu.addItem(dictateHint)
        let handsFreeHint = NSMenuItem(title: "Double-tap right ⌘: hands-free dictation (tap again to finish)", action: nil, keyEquivalent: "")
        handsFreeHint.isEnabled = false
        menu.addItem(handsFreeHint)
        if !controller.wisprOnly {
            let agentHint = NSMenuItem(title: "Hold right ⌘ + right ⌥: ask Claude (again while it works to redirect it)", action: nil, keyEquivalent: "")
            agentHint.isEnabled = false
            menu.addItem(agentHint)
        }
        let escHint = NSMenuItem(title: "Esc: stop what Atlas is doing", action: nil, keyEquivalent: "")
        escHint.isEnabled = false
        menu.addItem(escHint)
        menu.addItem(.separator())

        // Checkmark toggle; Atlas relaunches to apply it.
        let wisprOnlyItem = NSMenuItem(title: "Wispr Only (just dictation)", action: #selector(toggleWisprOnly), keyEquivalent: "")
        wisprOnlyItem.target = self
        wisprOnlyItem.state = controller.wisprOnly ? .on : .off
        wisprOnlyItem.toolTip = "Turns off the notch, Claude, Claude Code Notch, Shelf and Text Actions. Atlas restarts to apply."
        menu.addItem(wisprOnlyItem)
        menu.addItem(.separator())

        if !controller.wisprOnly {
            let newChat = NSMenuItem(title: "Forget Conversation", action: #selector(resetConversation), keyEquivalent: "")
            newChat.target = self
            menu.addItem(newChat)
        }
        let settings = NSMenuItem(title: "Open Atlas…", action: #selector(openSettings), keyEquivalent: ",")
        settings.target = self
        menu.addItem(settings)
        menu.addItem(NSMenuItem(title: "Quit Atlas", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q"))
        statusItem.menu = menu
    }

    @objc private func toggleWisprOnly() {
        controller.setWisprOnly(!controller.wisprOnly)
    }

    @objc private func resetConversation() {
        controller.resetConversation()
    }

    @objc func openSettings() {
        if settingsWindow == nil {
            let window = NSWindow(
                contentRect: NSRect(x: 0, y: 0, width: 840, height: 640),
                styleMask: [.titled, .closable, .miniaturizable, .fullSizeContentView],
                backing: .buffered,
                defer: false
            )
            window.title = "Atlas"
            // Pure black, edge to edge: no grey title bar.
            window.titlebarAppearsTransparent = true
            window.titleVisibility = .hidden
            window.backgroundColor = .black
            window.appearance = NSAppearance(named: .darkAqua)
            window.isMovableByWindowBackground = true
            window.isReleasedWhenClosed = false
            let hostingView = NSHostingView(rootView: SettingsView(controller: controller))
            hostingView.sizingOptions = []
            window.contentView = hostingView
            window.center()
            settingsWindow = window
        }
        NSApp.activate(ignoringOtherApps: true)
        settingsWindow?.makeKeyAndOrderFront(nil)
    }
}
