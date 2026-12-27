import AppKit
import FluidAudio

// Dev self-test: `AtlasDictate --transcribe file.wav` runs the on-device model on a file and exits.
if let flagIndex = CommandLine.arguments.firstIndex(of: "--transcribe"),
   CommandLine.arguments.count > flagIndex + 1 {
    let path = CommandLine.arguments[flagIndex + 1]
    Task { @MainActor in
        do {
            let transcriber = Transcriber()
            let loadSeconds = try await transcriber.load()
            print(String(format: "Loaded %@ in %.1fs", transcriber.modelName, loadSeconds))
            let samples = try AudioConverter().resampleAudioFile(path: path)
            let start = Date()
            let text = try await transcriber.transcribe(samples, sampleRate: 16_000)
            let audioSeconds = Double(samples.count) / 16_000
            let took = Date().timeIntervalSince(start)
            print(String(format: "Audio %.1fs → transcribed in %.3fs (%.0fx real time)", audioSeconds, took, audioSeconds / took))
            print("Text: \(text)")
            exit(0)
        } catch {
            print("Error: \(error)")
            exit(1)
        }
    }
    RunLoop.main.run()
}

// Menu bar app (LSUIElement): no Dock icon. Lives in the menu bar; the settings window opens on demand.
MainActor.assumeIsolated {
    // Single instance: if Atlas Dictate is already running, ask it to show its settings and quit.
    if let bundleID = Bundle.main.bundleIdentifier {
        let ownPID = ProcessInfo.processInfo.processIdentifier
        let others = NSRunningApplication.runningApplications(withBundleIdentifier: bundleID)
            .filter { $0.processIdentifier != ownPID }
        if !others.isEmpty {
            DistributedNotificationCenter.default().postNotificationName(
                AppDelegate.showSettingsNotification, object: nil, userInfo: nil, deliverImmediately: true
            )
            appLog.info("Atlas Dictate is already running; showing its settings instead")
            exit(0)
        }
    }

    let application = NSApplication.shared
    let appDelegate = AppDelegate()
    application.delegate = appDelegate
    application.setActivationPolicy(.accessory)
    withExtendedLifetime(appDelegate) {
        application.run()
    }
}
