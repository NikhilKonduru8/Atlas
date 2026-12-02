import AppKit
import AVFoundation
import Combine

/// Central state machine: hotkeys → mic → local Parakeet → (paste | Claude agent) → notch bubble.
@MainActor
final class AppController: ObservableObject {
    enum Mode { case dictate, agent }

    @Published private(set) var speechModelStatus = "Not loaded"
    @Published private(set) var permissions = Permissions.current()

    var onStatusChange: ((String) -> Void)?

    let bubble = NotchBubbleController()
    let cursor = AgentCursorController()
    let visuals = VisualPanelController()
    let claudeMonitor = ClaudeCodeMonitor()
    private var claudeMonitorSubscription: AnyCancellable?
    let history = DictationHistory()
    let dictionary = PersonalDictionary()
    private(set) lazy var shelf = NotchShelfController(
        monitor: claudeMonitor,
        notchSize: { [weak self] in CGSize(width: self?.bubble.model.notchWidth ?? 185, height: self?.bubble.notchHeight ?? 32) },
        notchZone: { [weak self] in self?.bubble.notchZoneRect ?? .zero }
    )
    let textActions = TextActionsController()
    private let hotkeys = HotkeyMonitor()
    private let recorder = AudioRecorder()
    private let transcriber = Transcriber()
    private lazy var agent = ClaudeAgent(cursor: cursor, visuals: visuals)

    private var recordingMode: Mode?
    private var recordingIsHandsFree = false
    private var recordingIsRedirect = false
    private var recordingStartedAt = Date()
    private var hotkeyRetryTimer: Timer?

    /// The current transcription / agent job. `workGeneration` lets a superseded job (e.g. one the
    /// user interrupted to redirect) finish quietly without clobbering the new one.
    private var workTask: Task<Void, Never>?
    private var workGeneration = 0
    private var agentIsRunning = false

    // MARK: Lifecycle

    func start() {
        Keyboard.startTrackingLayout()
        recorder.onLevel = { [weak self] level in
            self?.bubble.model.pushLevel(level)
        }
        hotkeys.onHoldChange = { [weak self] from, to in
            guard let self else { return }
            switch (from, to) {
            case (.none, .dictate): self.beginRecording(.dictate)
            case (.none, .agent): self.beginRecording(.agent)
            case (.dictate, .agent): self.upgradeRecordingToAgent()
            case (_, .none): self.endRecording()
            default: break
            }
        }
        hotkeys.onDoubleTap = { [weak self] in
            self?.beginRecording(.dictate, handsFree: true)
        }
        hotkeys.onHandsFreeStop = { [weak self] in
            self?.endRecording()
        }
        hotkeys.onHeldKeyInterrupted = { [weak self] in
            // ⌘C with the right hand, etc. is a normal shortcut, not push-to-talk.
            self?.cancelRecording()
        }
        hotkeys.onEscape = { [weak self] in self?.cancelEverything() }

        // One-time settings migrations.
        let settingsVersion = UserDefaults.standard.integer(forKey: "settingsVersion")
        if settingsVersion < 2 { UserDefaults.standard.removeObject(forKey: "model") }   // Opus → Sonnet default
        if settingsVersion < 3 { UserDefaults.standard.removeObject(forKey: "wakeWordEnabled") } // wake word removed
        UserDefaults.standard.set(3, forKey: "settingsVersion")

        AVCaptureDevice.requestAccess(for: .audio) { _ in }
        Permissions.promptForAccessibility()
        // Always register for Input Monitoring so Atlas shows up in that list.
        if !CGPreflightListenEventAccess() { _ = CGRequestListenEventAccess() }
        installHotkeysWhenPermitted()
        startClaudeCodeMonitor()
        _ = shelf // starts the clipboard history and the notch drop-downs
        textActions.start()
        hotkeys.onOptionShiftTap = { [weak self] in self?.textActions.trigger() }
        textActions.onNoSelection = { [weak self] in
            self?.bubble.flash(.error(text: "Select some text first, then tap ⌥⇧."), seconds: 1.8)
        }
        loadSpeechModel()
        setStatus("Loading speech model…")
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
                }
            }
        }
    }

    private func loadSpeechModel() {
        speechModelStatus = "Loading… (first run downloads ~500 MB)"
        bubble.show(.working(icon: .download, text: "Setting up on-device speech model…"))
        Task {
            do {
                let seconds = try await transcriber.load()
                speechModelStatus = String(format: "Ready (%@, loaded in %.1fs)", transcriber.modelName, seconds)
                bubble.flash(.done(text: "Atlas is ready. Hold right ⌘ to dictate, right ⌘⌥ for Claude."), seconds: 2.5)
                setStatus(readyStatus)
            } catch {
                speechModelStatus = "Failed: \(error.localizedDescription)"
                bubble.flash(.error(text: "Speech model failed to load: \(error.localizedDescription)"), seconds: 6)
                setStatus("Speech model failed to load")
            }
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

    func resetConversation() {
        agent.resetConversation()
        bubble.flash(.done(text: "Starting fresh."), seconds: 1.2)
    }

    // MARK: Claude Code in the notch

    private func startClaudeCodeMonitor() {
        claudeMonitorSubscription = claudeMonitor.$sessions
            .receive(on: RunLoop.main)
            .sink { [weak self] _ in
                guard let self else { return }
                // Read through the monitor once its published value has landed.
                DispatchQueue.main.async { self.refreshClaudeNotch() }
            }
        claudeMonitor.onFinished = { [weak self] session in
            guard let self else { return }
            if ClaudeCodeMonitor.soundEnabled { NSSound(named: session.state == .done ? "Glass" : "Basso")?.play() }
            // A noticeable moment, unless you're mid-dictation or Claude mode is using the bubble.
            if self.recordingMode == nil && self.workTask == nil {
                let took = ClaudeStatusText.clock((session.finishedAt ?? .now).timeIntervalSince(session.startedAt))
                self.bubble.flash(session.state == .done
                                  ? .done(text: "Claude finished in \(session.project) · \(took)")
                                  : .error(text: "Claude stopped with an error in \(session.project)"),
                                  seconds: 3)
            }
        }
        bubble.onNotchClick = { [weak self] in
            guard let self else { return }
            // Click the notch: jump to the Claude session if there is one, otherwise open the shelf.
            if self.claudeMonitor.primary != nil { self.claudeMonitor.openPrimary() } else { self.shelf.notchClicked() }
        }
        bubble.onFileDragEntered = { [weak self] in self?.shelf.fileDragEntered() }
        bubble.onFilesDropped = { [weak self] urls in self?.shelf.addDroppedFiles(urls) }
        claudeMonitor.start()
    }

    private func refreshClaudeNotch() {
        guard let primary = claudeMonitor.primary else {
            bubble.setClaudeStatus(nil)
            return
        }
        bubble.setClaudeStatus(ClaudeNotchStatus(state: primary.state, project: primary.project,
                                                 startedAt: primary.startedAt, finishedAt: primary.finishedAt,
                                                 count: claudeMonitor.activeCount))
    }

    // MARK: Recording

    private func beginRecording(_ mode: Mode, handsFree: Bool = false) {
        guard recordingMode == nil else {
            if handsFree { hotkeys.endHandsFree() }
            return
        }
        // Claude is working and the user pressed the Claude keys again: stop it and listen for a
        // new direction. Anything else waits until the current job is done.
        var isRedirect = false
        if workTask != nil {
            guard mode == .agent, agentIsRunning else {
                if handsFree { hotkeys.endHandsFree() }
                return
            }
            interruptAgentForRedirect()
            isRedirect = true
        }
        guard transcriber.isReadySync else {
            if handsFree { hotkeys.endHandsFree() }
            bubble.flash(.error(text: "Speech model is still loading…"), seconds: 1.5)
            return
        }
        do {
            try recorder.start()
            if mode == .agent { ClaudeAgent.warmUpConnection() }
            recordingMode = mode
            recordingIsHandsFree = handsFree
            recordingIsRedirect = isRedirect
            let startedAt = Date()
            recordingStartedAt = startedAt
            bubble.model.resetLevels()
            let hint = Self.listeningHint(handsFree: handsFree, redirect: isRedirect)
            if handsFree || isRedirect {
                bubble.show(.listening(mode: mode, hint: hint))
            } else {
                // Audio starts immediately (no lost words), but the bubble waits a beat so quick
                // ⌘C-style shortcuts with the right-hand ⌘ don't flash it.
                DispatchQueue.main.asyncAfter(deadline: .now() + 0.18) { [weak self] in
                    guard let self, self.recordingMode == mode, self.recordingStartedAt == startedAt else { return }
                    self.bubble.show(.listening(mode: mode, hint: hint))
                }
            }
        } catch {
            if handsFree { hotkeys.endHandsFree() }
            bubble.flash(.error(text: "Microphone error: \(error.localizedDescription)"), seconds: 3)
        }
    }

    private static func listeningHint(handsFree: Bool, redirect: Bool) -> String? {
        if redirect { return "Interrupted · tell Claude what to do instead" }
        if handsFree { return "Hands-free · tap right ⌘ to finish" }
        return nil
    }

    /// Right ⌘ was held (dictation) and Right ⌥ joined: keep the same audio, send it to Claude instead.
    private func upgradeRecordingToAgent() {
        guard let current = recordingMode else {
            beginRecording(.agent)
            return
        }
        guard current == .dictate, !recordingIsHandsFree else { return }
        recordingMode = .agent
        ClaudeAgent.warmUpConnection()
        bubble.show(.listening(mode: .agent, hint: nil))
    }

    private func endRecording() {
        guard let mode = recordingMode else { return }
        recordingMode = nil
        let wasHandsFree = recordingIsHandsFree
        let wasRedirect = recordingIsRedirect
        recordingIsHandsFree = false
        recordingIsRedirect = false
        let captured = recorder.stop()
        let heldFor = Date().timeIntervalSince(recordingStartedAt)

        // A quick tap of the key is almost always accidental (or the first half of a double-tap).
        guard wasHandsFree || heldFor > 0.3, !captured.samples.isEmpty else {
            if wasRedirect {
                cursor.endTask()
                bubble.flash(.done(text: "Paused. Hold right ⌘⌥ to give new directions."), seconds: 2)
            } else {
                bubble.hide()
            }
            return
        }
        if mode == .agent && Keychain.loadAPIKey() == nil {
            bubble.flash(.error(text: "Add your Anthropic API key in the Atlas window first."), seconds: 3)
            return
        }

        bubble.show(.working(icon: .waveform, text: nil))
        // Claude mode: grab the screenshot while the speech is being transcribed.
        let screenshotTask: Task<ScreenCapture.Shot?, Never>? = mode == .agent && CGPreflightScreenCaptureAccess()
            ? Task { try? await ScreenCapture.capture(displayID: ScreenCapture.displayUnderMouse()) }
            : nil

        startWork { [weak self] in
            guard let self else { return }
            let heard = try await self.transcriber.transcribe(captured.samples, sampleRate: captured.sampleRate)
            let text = self.dictionary.apply(to: heard) // your words and fixes
            try Task.checkCancellation()
            guard !text.isEmpty else {
                if wasRedirect { self.cursor.endTask() }
                self.bubble.flash(.error(text: "Didn't catch that."), seconds: 1.2)
                return
            }
            switch mode {
            case .dictate:
                self.history.add(text, appName: NSWorkspace.shared.frontmostApplication?.localizedName)
                if AXIsProcessTrusted() {
                    TextInserter.paste(text)
                    self.bubble.flash(.done(text: nil), seconds: 0.7)
                } else {
                    // Can't post ⌘V without Accessibility; leave the text on the clipboard instead.
                    NSPasteboard.general.clearContents()
                    NSPasteboard.general.setString(text, forType: .string)
                    self.bubble.flash(.error(text: "Copied to clipboard. Allow Accessibility for Atlas to paste automatically."), seconds: 4)
                }
            case .agent:
                try await self.runAgent(instruction: text, prefetchedShot: await screenshotTask?.value)
            }
        }
    }

    private func cancelRecording() {
        guard recordingMode != nil else { return }
        let wasRedirect = recordingIsRedirect
        recordingMode = nil
        recordingIsHandsFree = false
        recordingIsRedirect = false
        hotkeys.endHandsFree()
        _ = recorder.stop()
        if wasRedirect { cursor.endTask() }
        bubble.hide()
    }

    private func cancelEverything() {
        visuals.close()
        textActions.closeAll()
        shelf.closeShelf()
        if recordingMode != nil { cancelRecording() }
        if let workTask {
            workTask.cancel()
            cursor.endTask()
        }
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
                if error is CancellationError || (error as? URLError)?.code == .cancelled {
                    self.bubble.flash(.done(text: "Stopped."), seconds: 0.8)
                } else {
                    self.bubble.flash(.error(text: error.localizedDescription), seconds: 5)
                }
            }
            guard let self, self.workGeneration == generation else { return }
            self.workTask = nil
            self.agentIsRunning = false
        }
    }

    /// Stops the running agent immediately (mid-request or mid-action) so the user can redirect it.
    private func interruptAgentForRedirect() {
        workTask?.cancel()
        workTask = nil
        agentIsRunning = false
        workGeneration += 1 // the cancelled job is now superseded
        cursor.pause()
    }

    // MARK: Agent

    private func runAgent(instruction: String, prefetchedShot: ScreenCapture.Shot? = nil) async throws {
        if !CGPreflightScreenCaptureAccess() {
            _ = CGRequestScreenCaptureAccess()
            bubble.flash(.error(text: "Allow Screen Recording for Atlas in System Settings, then try again."), seconds: 5)
            return
        }
        agentIsRunning = true
        defer { agentIsRunning = false }
        bubble.show(.working(icon: .sparkles, text: "“\(instruction)”"))
        cursor.beginTask(on: prefetchedShot?.displayID ?? ScreenCapture.displayUnderMouse())

        let answer = try await agent.run(instruction: instruction, prefetchedShot: prefetchedShot) { [weak self] progress in
            self?.bubble.show(.working(icon: .sparkles, text: progress))
        }
        cursor.endTask()
        let words = answer.split(separator: " ").count
        bubble.flash(.done(text: answer.isEmpty ? "Done." : answer), seconds: min(14, max(3.5, Double(words) / 2.5)))
    }
}
