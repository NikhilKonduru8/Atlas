import AppKit
import FluidAudio

// Dev self-test: `Atlas --transcribe file.wav` runs the on-device model on a file and exits.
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

// Regular app: Dock icon, app menu, settings window. Also lives in the menu bar.
MainActor.assumeIsolated {
    let application = NSApplication.shared
    let appDelegate = AppDelegate()
    application.delegate = appDelegate
    application.setActivationPolicy(.regular)
    withExtendedLifetime(appDelegate) {
        application.run()
    }
}
