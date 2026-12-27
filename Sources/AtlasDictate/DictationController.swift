import AppKit
import AVFoundation
import Combine
import FluidAudio

/// Central state machine: Right ⌘ → mic → local Parakeet → paste where the cursor is → pill feedback.
@MainActor
final class DictationController: ObservableObject {
    @Published private(set) var speechModelStatus = "Not loaded"
    @Published private(set) var permissions = Permissions.current()

    var onStatusChange: ((String) -> Void)?

    let pill = DictationPillController()
    let history = DictationHistory()
    let dictionary = PersonalDictionary()
    private let hotkeys = HotkeyMonitor()
    private let recorder = AudioRecorder()
    private let transcriber = Transcriber()

    private var isRecording = false
    private var recordingIsHandsFree = false
    private var recordingStartedAt = Date()
    private var hotkeyRetryTimer: Timer?

    /// The current transcription job. `workGeneration` lets a superseded job finish quietly.
    private var workTask: Task<Void, Never>?
    private var workGeneration = 0

    /// First-run model download: shown in the pill only when there really is a download.
    private var modelDownloadShown = false
    private var downloadPercent = 0

    // MARK: Lifecycle

    func start() {
        Keyboard.startTrackingLayout()
        recorder.onLevel = { [weak self] level in
            self?.pill.model.pushLevel(level)
        }
        hotkeys.onHoldChange = { [weak self] from, to in
            guard let self else { return }
            switch (from, to) {
            case (.none, .dictate): self.beginRecording()
            case (_, .none): self.endRecording()
            default: break
            }
        }
        hotkeys.onDoubleTap = { [weak self] in
            self?.beginRecording(handsFree: true)
        }
        hotkeys.onHandsFreeStop = { [weak self] in
            self?.endRecording()
        }
        hotkeys.onHeldKeyInterrupted = { [weak self] in
            // ⌘C with the right hand, etc. is a normal shortcut, not push-to-talk.
            self?.cancelRecording()
        }
        hotkeys.onEscape = { [weak self] in self?.cancelEverything() }

        AVCaptureDevice.requestAccess(for: .audio) { [weak self] _ in
            Task { @MainActor in self?.refreshPermissions() }
        }
        Permissions.promptForAccessibility()
        // Always register for Input Monitoring so Atlas Dictate shows up in that list.
        if !CGPreflightListenEventAccess() { _ = CGRequestListenEventAccess() }
        installHotkeysWhenPermitted()
        loadSpeechModel()
        setStatus("Loading speech model…")
    }

    /// Called when the app quits: close the mic and stop any running job.
    func shutdown() {
        if isRecording {
            isRecording = false
            _ = recorder.stop()
        }
        workTask?.cancel()
        hotkeyRetryTimer?.invalidate()
        hotkeyRetryTimer = nil
    }

    private func installHotkeysWhenPermitted() {
        if hotkeys.start() { return }
        // Event taps need Input Monitoring / Accessibility. Ask once, then retry until granted.
        _ = CGRequestListenEventAccess()
        hotkeyRetryTimer = Timer.scheduledTimer(withTimeInterval: 2, repeats: true) { [weak self] timer in
            Task { @MainActor in
                guard let self else { timer.invalidate(); return }
                self.permissions = Permissions.current()
                if self.hotkeys.start() {
                    timer.invalidate()
                    self.hotkeyRetryTimer = nil
                    self.setStatus(self.readyStatus)
                    appLog.info("Hotkeys installed")
                }
            }
        }
    }

    private func loadSpeechModel() {
        speechModelStatus = "Loading… (first run downloads ~600 MB)"
        Task {
            do {
                let seconds = try await transcriber.load(onProgress: { [weak self] progress in
                    self?.handleModelProgress(progress)
                })
                let modelName = transcriber.modelName
                speechModelStatus = String(format: "Ready (%@, loaded in %.1fs)", modelName, seconds)
                appLog.info("Speech model ready: \(modelName, privacy: .public)")
                if modelDownloadShown {
                    pill.flash(.done(text: "Speech model ready. Hold Right ⌘ to dictate."), seconds: 2.5)
                }
                modelDownloadShown = false
                setStatus(readyStatus)
            } catch {
                speechModelStatus = "Failed: \(error.localizedDescription)"
                appLog.error("Speech model failed to load: \(error.localizedDescription, privacy: .public)")
                pill.flash(.error(text: "Speech model failed to load: \(error.localizedDescription)"), seconds: 6)
                setStatus("Speech model failed to load")
            }
        }
    }

    /// First run only: the model is being downloaded / compiled. Never shown when it's cached.
    private func handleModelProgress(_ progress: DownloadProgress) {
        guard !transcriber.isReadySync, !isRecording, workTask == nil else { return }
        if case .downloading = progress.phase {
            modelDownloadShown = true
            // Repo loads report the download as the first half of the operation (compile is the rest).
            let fraction = min(1, max(0, progress.fractionCompleted / 0.5))
            downloadPercent = max(downloadPercent, Int(fraction * 100))
            speechModelStatus = "Downloading… \(downloadPercent)% (first run, ~600 MB)"
            pill.show(.working(text: "Downloading speech model… \(downloadPercent)%"))
        } else if case .compiling = progress.phase {
            guard modelDownloadShown else { return }
            speechModelStatus = "Preparing for the Neural Engine…"
            pill.show(.working(text: "Preparing speech model…"))
        }
    }

    private var readyStatus: String {
        hotkeys.isRunning ? "Ready" : "Waiting for Input Monitoring / Accessibility permission"
    }

    private func setStatus(_ status: String) {
        onStatusChange?(status)
    }

    func refreshPermissions() {
        permissions = Permissions.current()
    }

    /// Microphone: ask directly the first time; afterwards macOS only lets you change it in Settings.
    func requestMicrophoneAccess() {
        if AVCaptureDevice.authorizationStatus(for: .audio) == .notDetermined {
            AVCaptureDevice.requestAccess(for: .audio) { [weak self] _ in
                Task { @MainActor in self?.refreshPermissions() }
            }
        } else {
            Permissions.openSettingsPane("Privacy_Microphone")
        }
    }

    // MARK: Recording

    private func beginRecording(handsFree: Bool = false) {
        guard !isRecording, workTask == nil else {
            if handsFree { hotkeys.endHandsFree() }
            return
        }
        guard transcriber.isReadySync else {
            if handsFree { hotkeys.endHandsFree() }
            pill.flash(.error(text: "Speech model is still loading…"), seconds: 1.5)
            return
        }
        do {
            try recorder.start()
            isRecording = true
            recordingIsHandsFree = handsFree
            let startedAt = Date()
            recordingStartedAt = startedAt
            pill.model.resetLevels()
            if handsFree {
                pill.show(.listening(handsFree: true))
            } else {
                // Audio starts immediately (no lost words), but the pill waits a beat so quick
                // ⌘C-style shortcuts with the right-hand ⌘ don't flash it.
                DispatchQueue.main.asyncAfter(deadline: .now() + 0.18) { [weak self] in
                    guard let self, self.isRecording, self.recordingStartedAt == startedAt else { return }
                    self.pill.show(.listening(handsFree: false))
                }
            }
        } catch {
            if handsFree { hotkeys.endHandsFree() }
            appLog.error("Microphone error: \(error.localizedDescription, privacy: .public)")
            pill.flash(.error(text: "Microphone error: \(error.localizedDescription)"), seconds: 3)
        }
    }

    private func endRecording() {
        guard isRecording else { return }
        isRecording = false
        let wasHandsFree = recordingIsHandsFree
        recordingIsHandsFree = false
        let captured = recorder.stop()
        let heldFor = Date().timeIntervalSince(recordingStartedAt)

        // A quick tap of the key is almost always accidental (or the first half of a double-tap).
        guard wasHandsFree || heldFor > 0.3, !captured.samples.isEmpty else {
            pill.hide()
            return
        }

        pill.show(.transcribing)
        startWork { [weak self] in
            guard let self else { return }
            let heard = try await self.transcriber.transcribe(captured.samples, sampleRate: captured.sampleRate)
            let text = self.dictionary.apply(to: heard) // your words and fixes
            try Task.checkCancellation()
            guard !text.isEmpty else {
                self.pill.flash(.error(text: "Didn't catch that."), seconds: 1.2)
                return
            }
            self.history.add(text, appName: NSWorkspace.shared.frontmostApplication?.localizedName)
            if AXIsProcessTrusted() {
                TextInserter.paste(text)
                self.pill.flash(.done(text: nil), seconds: 0.7)
            } else {
                // Can't post ⌘V without Accessibility; leave the text on the clipboard instead.
                NSPasteboard.general.clearContents()
                NSPasteboard.general.setString(text, forType: .string)
                self.pill.flash(.error(text: "Copied to clipboard. Allow Accessibility for Atlas Dictate to paste automatically."), seconds: 4)
            }
        }
    }

    private func cancelRecording() {
        guard isRecording else { return }
        isRecording = false
        recordingIsHandsFree = false
        hotkeys.endHandsFree()
        _ = recorder.stop()
        pill.hide()
    }

    private func cancelEverything() {
        if isRecording { cancelRecording() }
        workTask?.cancel()
    }

    // MARK: Work

    /// Runs a job, making sure a superseded job can't clear the newer one's state or UI.
    private func startWork(_ job: @escaping @MainActor () async throws -> Void) {
        workGeneration += 1
        let generation = workGeneration
        workTask = Task { [weak self] in
            do {
                try await job()
            } catch {
                guard let self, self.workGeneration == generation else { return } // superseded: stay quiet
                if error is CancellationError {
                    self.pill.flash(.done(text: "Stopped."), seconds: 0.8)
                } else {
                    appLog.error("Transcription failed: \(error.localizedDescription, privacy: .public)")
                    self.pill.flash(.error(text: error.localizedDescription), seconds: 5)
                }
            }
            guard let self, self.workGeneration == generation else { return }
            self.workTask = nil
        }
    }
}
