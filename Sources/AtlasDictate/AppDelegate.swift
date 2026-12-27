import AppKit
import os
import SwiftUI

let appLog = Logger(subsystem: "local.atlas.dictate", category: "app")

/// Owns the menu bar item and the settings window, and starts the controller.
@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate {
    /// Posted by a second copy of the app on launch, so the running one shows its window.
    static let showSettingsNotification = Notification.Name("local.atlas.dictate.showSettings")
    private static let hasLaunchedKey = "hasLaunchedBefore"

    private var statusItem: NSStatusItem!
    private var statusLineItem: NSMenuItem!
    private var settingsWindow: NSWindow?
    private var showSettingsObserver: NSObjectProtocol?
    let controller = DictationController()

    func applicationDidFinishLaunching(_ notification: Notification) {
        setUpMainMenu()
        setUpStatusItem()
        controller.onStatusChange = { [weak self] status in
            self?.statusLineItem.title = status
        }
        showSettingsObserver = DistributedNotificationCenter.default().addObserver(
            forName: Self.showSettingsNotification, object: nil, queue: .main
        ) { [weak self] _ in
            Task { @MainActor in self?.openSettings() }
        }
        controller.start()
        appLog.info("Atlas Dictate started")

        // Open the window on first launch, and whenever a permission is still missing.
        let defaults = UserDefaults.standard
        let firstLaunch = !defaults.bool(forKey: Self.hasLaunchedKey)
        defaults.set(true, forKey: Self.hasLaunchedKey)
        controller.refreshPermissions()
        if firstLaunch || !controller.permissions.allGranted {
            openSettings()
        }
    }

    /// Opening the app again (Finder, Spotlight) while it runs brings the settings window back.
    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        openSettings()
        return true
    }

    /// Closing the window keeps Atlas Dictate running (the hotkey keeps working).
    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool {
        false
    }

    func applicationWillTerminate(_ notification: Notification) {
        controller.shutdown()
        if let showSettingsObserver {
            DistributedNotificationCenter.default().removeObserver(showSettingsObserver)
        }
        appLog.info("Atlas Dictate quit")
    }

    /// App + Edit menus. Not visible (menu bar app), but the Edit menu is what makes ⌘C / ⌘V / ⌘A
    /// work in the settings window's text fields.
    private func setUpMainMenu() {
        let mainMenu = NSMenu()

        let appItem = NSMenuItem()
        let appMenu = NSMenu()
        appMenu.addItem(withTitle: "About Atlas Dictate", action: #selector(NSApplication.orderFrontStandardAboutPanel(_:)), keyEquivalent: "")
        appMenu.addItem(.separator())
        let settings = NSMenuItem(title: "Settings…", action: #selector(openSettings), keyEquivalent: ",")
        settings.target = self
        appMenu.addItem(settings)
        appMenu.addItem(.separator())
        appMenu.addItem(withTitle: "Quit Atlas Dictate", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q")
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
        statusItem.button?.image = NSImage(systemSymbolName: "waveform", accessibilityDescription: "Atlas Dictate")

        let menu = NSMenu()
        statusLineItem = NSMenuItem(title: "Starting…", action: nil, keyEquivalent: "")
        statusLineItem.isEnabled = false
        menu.addItem(statusLineItem)
        menu.addItem(.separator())

        let dictateHint = NSMenuItem(title: "Hold Right ⌘ to dictate", action: nil, keyEquivalent: "")
        dictateHint.isEnabled = false
        menu.addItem(dictateHint)
        let handsFreeHint = NSMenuItem(title: "Double-tap Right ⌘ for hands-free (tap again to finish)", action: nil, keyEquivalent: "")
        handsFreeHint.isEnabled = false
        menu.addItem(handsFreeHint)
        menu.addItem(.separator())

        let settings = NSMenuItem(title: "Settings…", action: #selector(openSettings), keyEquivalent: ",")
        settings.target = self
        menu.addItem(settings)
        menu.addItem(NSMenuItem(title: "Quit Atlas Dictate", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q"))
        statusItem.menu = menu
    }

    @objc func openSettings() {
        if settingsWindow == nil {
            let window = NSWindow(
                contentRect: NSRect(x: 0, y: 0, width: DictateSettingsView.size.width, height: DictateSettingsView.size.height),
                styleMask: [.titled, .closable, .miniaturizable, .fullSizeContentView],
                backing: .buffered,
                defer: false
            )
            window.title = "Atlas Dictate"
            // Pure black, edge to edge: no grey title bar.
            window.titlebarAppearsTransparent = true
            window.titleVisibility = .hidden
            window.backgroundColor = .black
            window.appearance = NSAppearance(named: .darkAqua)
            window.isMovableByWindowBackground = true
            window.isReleasedWhenClosed = false
            let hostingView = NSHostingView(rootView: DictateSettingsView(controller: controller))
            hostingView.sizingOptions = []
            window.contentView = hostingView
            window.center()
            settingsWindow = window
        }
        controller.refreshPermissions()
        NSApp.activate(ignoringOtherApps: true)
        settingsWindow?.makeKeyAndOrderFront(nil)
    }
}
