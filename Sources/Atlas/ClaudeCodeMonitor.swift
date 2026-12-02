import AppKit
import Foundation

/// Shows Claude Code sessions in the notch: running (with a timer), needs you, or done.
///
/// How it hears about sessions: Atlas adds a few hooks to `~/.claude/settings.json` (next to any
/// hooks you already have — it never touches those). Each hook runs a tiny script that drops the
/// event into `~/.atlas/claude-events/`; Atlas picks the files up and deletes them. Nothing leaves
/// your Mac, and the hook never prints anything, so Claude's behavior is unchanged.
@MainActor
final class ClaudeCodeMonitor: ObservableObject {
    struct Session: Identifiable, Equatable {
        enum State: Equatable { case running, needsYou, done, failed }
        let id: String
        var project: String
        var state: State
        var startedAt: Date
        var finishedAt: Date?
        /// The app the prompt was sent from (Terminal, Claude, VS Code…), so a click can return there.
        var hostBundleID: String?
    }

    @Published private(set) var sessions: [String: Session] = [:]
    @Published private(set) var hooksInstalled = false

    /// Called when a session finishes (for the chime + "Claude finished" flash).
    var onFinished: ((Session) -> Void)?

    static let enabledKey = "claudeNotchEnabled"
    static let soundKey = "claudeNotchSound"
    static var isEnabled: Bool { UserDefaults.standard.bool(forKey: enabledKey) }
    static var soundEnabled: Bool { UserDefaults.standard.object(forKey: soundKey) as? Bool ?? true }

    private static let home = FileManager.default.homeDirectoryForCurrentUser
    private static let atlasDir = home.appendingPathComponent(".atlas", isDirectory: true)
    private static let eventsDir = atlasDir.appendingPathComponent("claude-events", isDirectory: true)
    private static let scriptURL = atlasDir.appendingPathComponent("claude-hook.sh")
    private static let settingsURL = home.appendingPathComponent(".claude/settings.json")
    /// Marker used to recognize Atlas's own hook entries.
    private static let marker = ".atlas/claude-hook.sh"

    /// Hook event → what the script reports. PostToolUse clears "needs you" after you approve.
    private static let hookEvents: [(event: String, kind: String, matcher: String?)] = [
        ("UserPromptSubmit", "start", nil),
        ("Stop", "done", nil),
        ("StopFailure", "failed", nil),
        ("PermissionRequest", "attention", "*"),
        ("PostToolUse", "tool", "*"),
        ("SessionEnd", "end", nil),
    ]

    private var directorySource: DispatchSourceFileSystemObject?
    private var pollTimer: Timer?
    /// When you've been looking at a finished session's app since (it clears after `seenClearDelay`).
    private var seenSince: [String: Date] = [:]
    private static let seenClearDelay: TimeInterval = 10
    private static let claudeAppID = "com.anthropic.claudefordesktop"

    // MARK: Lifecycle

    func start() {
        hooksInstalled = Self.hooksArePresent()
        if Self.isEnabled {
            if !hooksInstalled { try? installHooks() }
            startWatching()
        }
    }

    func setEnabled(_ enabled: Bool) throws {
        UserDefaults.standard.set(enabled, forKey: Self.enabledKey)
        if enabled {
            try installHooks()
            startWatching()
        } else {
            try removeHooks()
            stopWatching()
            sessions = [:]
        }
    }

    // MARK: Hooks

    private func installHooks() throws {
        try FileManager.default.createDirectory(at: Self.eventsDir, withIntermediateDirectories: true,
                                                attributes: [.posixPermissions: 0o700])
        try FileManager.default.setAttributes([.posixPermissions: 0o700], ofItemAtPath: Self.atlasDir.path)
        let script = """
        #!/bin/sh
        # Atlas: forwards Claude Code hook events to the Atlas notch. Prints nothing; never blocks Claude.
        dir="$HOME/.atlas/claude-events"
        mkdir -p "$dir" 2>/dev/null
        f="$dir/$(date +%s)-$$-$1.json"
        cat > "$f.tmp" 2>/dev/null && mv "$f.tmp" "$f" 2>/dev/null
        exit 0

        """
        try script.write(to: Self.scriptURL, atomically: true, encoding: .utf8)
        try FileManager.default.setAttributes([.posixPermissions: 0o700], ofItemAtPath: Self.scriptURL.path)

        try editSettings { hooks in
            for (event, kind, matcher) in Self.hookEvents {
                var groups = hooks[event] as? [[String: Any]] ?? []
                groups.removeAll(where: Self.isAtlasGroup)
                var group: [String: Any] = ["hooks": [[
                    "type": "command",
                    "command": "\"$HOME/\(Self.marker)\" \(kind)",
                    "timeout": 5,
                ]]]
                if let matcher { group["matcher"] = matcher }
                groups.append(group)
                hooks[event] = groups
            }
        }
        hooksInstalled = true
    }

    private func removeHooks() throws {
        try editSettings { hooks in
            for key in hooks.keys {
                guard var groups = hooks[key] as? [[String: Any]] else { continue }
                groups.removeAll(where: Self.isAtlasGroup)
                hooks[key] = groups.isEmpty ? nil : groups
            }
        }
        try? FileManager.default.removeItem(at: Self.scriptURL)
        hooksInstalled = false
    }

    /// Reads ~/.claude/settings.json, lets `change` edit only the "hooks" object, writes it back.
    /// Keeps a one-time backup and refuses to touch a file it can't parse.
    private func editSettings(_ change: (inout [String: Any]) -> Void) throws {
        let fileManager = FileManager.default
        var settings: [String: Any] = [:]
        if let data = try? Data(contentsOf: Self.settingsURL), !data.isEmpty {
            guard let parsed = try JSONSerialization.jsonObject(with: data) as? [String: Any] else {
                throw MonitorError.unreadableSettings
            }
            settings = parsed
            let backup = Self.settingsURL.appendingPathExtension("atlas-backup")
            if !fileManager.fileExists(atPath: backup.path) { try data.write(to: backup) }
        } else {
            try fileManager.createDirectory(at: Self.settingsURL.deletingLastPathComponent(),
                                            withIntermediateDirectories: true)
        }
        var hooks = settings["hooks"] as? [String: Any] ?? [:]
        change(&hooks)
        settings["hooks"] = hooks.isEmpty ? nil : hooks
        let data = try JSONSerialization.data(withJSONObject: settings, options: [.prettyPrinted, .sortedKeys, .withoutEscapingSlashes])
        try data.write(to: Self.settingsURL, options: .atomic)
    }

    private static func isAtlasGroup(_ group: [String: Any]) -> Bool {
        (group["hooks"] as? [[String: Any]] ?? []).contains { ($0["command"] as? String)?.contains(marker) == true }
    }

    private static func hooksArePresent() -> Bool {
        guard let data = try? Data(contentsOf: settingsURL),
              let settings = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let hooks = settings["hooks"] as? [String: Any] else { return false }
        return hooks.values.contains { ($0 as? [[String: Any]] ?? []).contains(where: isAtlasGroup) }
    }

    // MARK: Watching

    private func startWatching() {
        guard directorySource == nil else { return }
        try? FileManager.default.createDirectory(at: Self.eventsDir, withIntermediateDirectories: true)
        let descriptor = open(Self.eventsDir.path, O_EVTONLY)
        if descriptor >= 0 {
            let source = DispatchSource.makeFileSystemObjectSource(fileDescriptor: descriptor, eventMask: .write, queue: .main)
            source.setEventHandler { [weak self] in
                MainActor.assumeIsolated { self?.drainEvents() }
            }
            source.setCancelHandler { close(descriptor) }
            source.resume()
            directorySource = source
        }
        // Safety net for missed file events, plus housekeeping, once a second.
        pollTimer = Timer.scheduledTimer(withTimeInterval: 1, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated {
                self?.drainEvents()
                self?.clearFinishedSessionsYouCanSee()
                self?.expireOldSessions()
            }
        }
        drainEvents()
    }

    private func stopWatching() {
        directorySource?.cancel()
        directorySource = nil
        pollTimer?.invalidate()
        pollTimer = nil
    }

    private func drainEvents() {
        let fileManager = FileManager.default
        guard let names = try? fileManager.contentsOfDirectory(atPath: Self.eventsDir.path) else { return }
        for name in names.filter({ $0.hasSuffix(".json") }).sorted() {
            let url = Self.eventsDir.appendingPathComponent(name)
            defer { try? fileManager.removeItem(at: url) }
            guard let data = try? Data(contentsOf: url),
                  let payload = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else { continue }
            let kind = String(name.dropLast(5).split(separator: "-").last ?? "")
            apply(kind: kind, payload: payload)
        }
    }

    private func apply(kind: String, payload: [String: Any]) {
        guard let id = payload["session_id"] as? String else { return }
        let cwd = payload["cwd"] as? String ?? ""
        let project = URL(fileURLWithPath: cwd).lastPathComponent
        let now = Date()

        switch kind {
        case "start":
            // You just pressed Enter in this app — remember it so a click on the notch goes back there.
            let front = NSWorkspace.shared.frontmostApplication?.bundleIdentifier
            let host = front == Bundle.main.bundleIdentifier ? sessions[id]?.hostBundleID : front
            sessions[id] = Session(id: id, project: project.isEmpty ? "Claude" : project, state: .running,
                                   startedAt: now, finishedAt: nil, hostBundleID: host ?? sessions[id]?.hostBundleID)
        case "attention":
            if sessions[id]?.state == .running { sessions[id]?.state = .needsYou }
        case "tool":
            if sessions[id]?.state == .needsYou { sessions[id]?.state = .running }
        case "done", "failed":
            guard var session = sessions[id], session.state == .running || session.state == .needsYou else { return }
            session.state = kind == "done" ? .done : .failed
            session.finishedAt = now
            sessions[id] = session
            onFinished?(session)
        case "end":
            sessions[id] = nil
        default:
            break
        }
    }

    /// If a session is done and you're already in the app it ran in, you can see it's done there:
    /// clear it from the notch after 10 seconds. Switching away before then keeps it.
    private func clearFinishedSessionsYouCanSee() {
        let front = NSWorkspace.shared.frontmostApplication?.bundleIdentifier
        let now = Date()
        for (id, session) in sessions {
            // "Looking at it" = the app the prompt came from, or the Claude app itself.
            let watchingApps = Set([session.hostBundleID, Self.claudeAppID].compactMap { $0 })
            guard session.state == .done || session.state == .failed,
                  let front, watchingApps.contains(front) else {
                seenSince[id] = nil
                continue
            }
            let since = seenSince[id] ?? now
            seenSince[id] = since
            if now.timeIntervalSince(since) >= Self.seenClearDelay {
                sessions[id] = nil
                seenSince[id] = nil
            }
        }
    }

    /// Finished sessions you never clicked fade away after 30 minutes; runs that never reported
    /// back (crash, killed terminal) after 6 hours.
    private func expireOldSessions() {
        let now = Date()
        sessions = sessions.filter { _, session in
            switch session.state {
            case .done, .failed: return now.timeIntervalSince(session.finishedAt ?? now) < 30 * 60
            case .running, .needsYou: return now.timeIntervalSince(session.startedAt) < 6 * 60 * 60
            }
        }
    }

    // MARK: What the notch shows

    /// The one session worth showing: needs you > just finished > running (longest first).
    var primary: Session? {
        let all = Array(sessions.values)
        if let needsYou = all.filter({ $0.state == .needsYou }).min(by: { $0.startedAt < $1.startedAt }) { return needsYou }
        if let finished = all.filter({ $0.state == .done || $0.state == .failed })
            .max(by: { ($0.finishedAt ?? .distantPast) < ($1.finishedAt ?? .distantPast) }) { return finished }
        return all.filter { $0.state == .running }.min { $0.startedAt < $1.startedAt }
    }

    var activeCount: Int { sessions.count }

    /// Click on the notch: go back to where that Claude session lives and clear finished ones.
    func openPrimary() {
        // Where the session lives: the app the prompt was sent from, else the Claude app.
        let candidates = [primary?.hostBundleID, "com.anthropic.claudefordesktop"].compactMap { $0 }
        for bundleID in candidates {
            // macOS 14+ ignores NSRunningApplication.activate() from a background app, so ask
            // Launch Services to open it instead, which always brings it to the front.
            if let url = NSWorkspace.shared.urlForApplication(withBundleIdentifier: bundleID) {
                let configuration = NSWorkspace.OpenConfiguration()
                configuration.activates = true
                NSWorkspace.shared.openApplication(at: url, configuration: configuration)
                break
            }
        }
        sessions = sessions.filter { $0.value.state == .running || $0.value.state == .needsYou }
    }
}

enum MonitorError: LocalizedError {
    case unreadableSettings
    var errorDescription: String? {
        "~/.claude/settings.json isn't valid JSON, so Atlas left it alone. Fix the file and try again."
    }
}
