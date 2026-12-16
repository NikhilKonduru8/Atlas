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
        /// What Claude is doing right now ("Editing AppController.swift").
        var activity: String?
        /// A permission request you can answer from the notch.
        var pendingRequest: PermissionPrompt?
    }

    struct PermissionPrompt: Equatable {
        let requestID: String
        let tool: String
        let summary: String
        /// The hook stops waiting for the notch after this; Claude's own prompt takes over.
        let expiresAt: Date
    }

    enum Decision: String { case allow, deny, defer_ = "defer" }

    @Published private(set) var sessions: [String: Session] = [:]
    @Published private(set) var hooksInstalled = false
    /// Seconds Claude spent working today (finished runs).
    @Published private(set) var todaySeconds: TimeInterval = 0

    /// Called when a session finishes (for the chime + "Claude finished" flash).
    var onFinished: ((Session) -> Void)?

    static let enabledKey = "claudeNotchEnabled"
    static let soundKey = "claudeNotchSound"
    static var isEnabled: Bool { UserDefaults.standard.bool(forKey: enabledKey) }
    static var soundEnabled: Bool { UserDefaults.standard.object(forKey: soundKey) as? Bool ?? true }

    private static let home = FileManager.default.homeDirectoryForCurrentUser
    private static let atlasDir = home.appendingPathComponent(".atlas", isDirectory: true)
    private static let eventsDir = atlasDir.appendingPathComponent("claude-events", isDirectory: true)
    private static let responsesDir = atlasDir.appendingPathComponent("claude-responses", isDirectory: true)
    /// How long the hook waits for an Allow/Deny click before deferring to Claude's own prompt.
    static let notchApprovalWindow: TimeInterval = 25
    static let approvalKey = "claudeNotchApprovals"
    static var approvalsEnabled: Bool { UserDefaults.standard.object(forKey: approvalKey) as? Bool ?? true }
    private static let scriptURL = atlasDir.appendingPathComponent("claude-hook.sh")
    private static let settingsURL = home.appendingPathComponent(".claude/settings.json")
    /// Marker used to recognize Atlas's own hook entries.
    private static let marker = ".atlas/claude-hook.sh"

    /// Hook event → what the script reports. PostToolUse clears "needs you" after you approve.
    private static let hookEvents: [(event: String, kind: String, matcher: String?)] = [
        ("UserPromptSubmit", "start", nil),
        ("PreToolUse", "pretool", "*"),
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
        todaySeconds = Self.dailyTotals()[Self.todayKey] ?? 0
        if Self.isEnabled {
            try? installHooks() // refresh: picks up new hook events after an update
            startWatching()
        }
    }

    /// Re-writes the hook script (e.g. after toggling notch approvals).
    func refreshHooks() {
        if Self.isEnabled { try? installHooks() }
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
        try FileManager.default.createDirectory(at: Self.responsesDir, withIntermediateDirectories: true,
                                                attributes: [.posixPermissions: 0o700])
        try FileManager.default.setAttributes([.posixPermissions: 0o700], ofItemAtPath: Self.atlasDir.path)
        try Self.writeHookScript()

        try editSettings { hooks in
            for (event, kind, matcher) in Self.hookEvents {
                var groups = hooks[event] as? [[String: Any]] ?? []
                groups.removeAll(where: Self.isAtlasGroup)
                var group: [String: Any] = ["hooks": [[
                    "type": "command",
                    "command": "\"$HOME/\(Self.marker)\" \(kind)",
                    "timeout": kind == "attention" ? Int(Self.notchApprovalWindow) + 10 : 5,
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

    /// The hook script. Writing it never touches ~/.claude/settings.json.
    private static func writeHookScript() throws {
        let waitSteps = Int(notchApprovalWindow * 5)
        let approvals = approvalsEnabled ? "1" : "0"
        let script = """
        #!/bin/sh
        # Atlas: forwards Claude Code hook events to the Atlas notch. Prints nothing (so Claude's
        # behavior is unchanged), except an Allow/Deny decision that YOU click in the notch.

        # Atlas is in Wispr-only mode (Claude Code Notch is off): do nothing, return at once.
        if [ -f "$HOME/.atlas/wispr-only" ]; then
          cat > /dev/null 2>&1
          exit 0
        fi

        dir="$HOME/.atlas/claude-events"
        resp="$HOME/.atlas/claude-responses"
        mkdir -p "$dir" "$resp" 2>/dev/null
        id="$(date +%s)-$$"
        f="$dir/$id-$1.json"
        cat > "$f.tmp" 2>/dev/null && mv "$f.tmp" "$f" 2>/dev/null

        # Permission request: wait briefly for an Allow/Deny click in the notch, only if Atlas is running.
        if [ "$1" = "attention" ] && [ "\(approvals)" = "1" ] && pgrep -xq Atlas; then
          answer="${resp:?}/${id:?}"
          i=0
          while [ $i -lt \(waitSteps) ]; do
            if [ -f "$answer" ]; then
              d=$(cat "$answer" 2>/dev/null); rm -f "$answer"
              if [ "$d" = "allow" ]; then
                printf '%s' '{"hookSpecificOutput":{"hookEventName":"PermissionRequest","decision":{"behavior":"allow"}}}'
              elif [ "$d" = "deny" ]; then
                printf '%s' '{"hookSpecificOutput":{"hookEventName":"PermissionRequest","decision":{"behavior":"deny","message":"Denied from the Atlas notch."}}}'
              fi
              exit 0
            fi
            # Wispr-only mode switched on while waiting: stop waiting.
            [ -f "$HOME/.atlas/wispr-only" ] && exit 0
            sleep 0.2; i=$((i+1))
          done
        fi
        exit 0

        """
        try script.write(to: scriptURL, atomically: true, encoding: .utf8)
        try FileManager.default.setAttributes([.posixPermissions: 0o700], ofItemAtPath: scriptURL.path)
    }

    // MARK: Wispr only

    private static let wisprOnlyFlagURL = atlasDir.appendingPathComponent("wispr-only")

    /// Called at launch. In Wispr-only mode nothing reads the hook events, so a flag file makes the
    /// hook script exit immediately (no event files pile up, no permission prompt waits on the
    /// notch). The script is refreshed so an older copy learns to check the flag. The user's
    /// ~/.claude/settings.json is never edited here.
    static func setWisprOnlyFlag(_ on: Bool) {
        let fileManager = FileManager.default
        guard on else {
            try? fileManager.removeItem(at: wisprOnlyFlagURL)
            return
        }
        // Only relevant if Atlas's hook script exists (Claude Code Notch was turned on at some point).
        guard fileManager.fileExists(atPath: scriptURL.path) else { return }
        fileManager.createFile(atPath: wisprOnlyFlagURL.path, contents: Data())
        try? writeHookScript()
        // Drop events nobody will read; the monitor starts fresh when Wispr only is turned off.
        if let names = try? fileManager.contentsOfDirectory(atPath: eventsDir.path) {
            for name in names { try? fileManager.removeItem(at: eventsDir.appendingPathComponent(name)) }
        }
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
                self?.expirePendingRequests()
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
            let parts = name.dropLast(5).split(separator: "-")
            let kind = String(parts.last ?? "")
            let requestID = parts.dropLast().joined(separator: "-") // "<time>-<pid>", the hook's answer file
            apply(kind: kind, payload: payload, requestID: requestID)
        }
    }

    private func apply(kind: String, payload: [String: Any], requestID: String) {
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
        case "pretool":
            if sessions[id] != nil, let tool = payload["tool_name"] as? String {
                sessions[id]?.activity = Self.describe(tool: tool, input: payload["tool_input"] as? [String: Any] ?? [:])
            }
        case "attention":
            guard sessions[id]?.state == .running || sessions[id]?.state == .needsYou else { return }
            let tool = payload["tool_name"] as? String ?? "a tool"
            sessions[id]?.state = .needsYou
            sessions[id]?.pendingRequest = PermissionPrompt(
                requestID: requestID, tool: tool,
                summary: Self.describe(tool: tool, input: payload["tool_input"] as? [String: Any] ?? [:]),
                expiresAt: now.addingTimeInterval(Self.notchApprovalWindow - 1))
        case "tool":
            if sessions[id]?.state == .needsYou {
                sessions[id]?.state = .running
                sessions[id]?.pendingRequest = nil
            }
        case "done", "failed":
            guard var session = sessions[id], session.state == .running || session.state == .needsYou else { return }
            session.state = kind == "done" ? .done : .failed
            session.finishedAt = now
            session.pendingRequest = nil
            session.activity = nil
            sessions[id] = session
            addToToday(now.timeIntervalSince(session.startedAt))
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

    /// After the hook stops waiting, Claude's own prompt is in charge: drop the notch buttons.
    private func expirePendingRequests() {
        let now = Date()
        for (id, session) in sessions where (session.pendingRequest?.expiresAt ?? .distantFuture) < now {
            sessions[id]?.pendingRequest = nil
        }
    }

    // MARK: Answering permission requests from the notch

    /// Sends your Allow / Deny to the waiting hook, or ("defer") lets Claude's own prompt take over.
    func respond(sessionID: String, decision: Decision) {
        guard let prompt = sessions[sessionID]?.pendingRequest else { return }
        let file = Self.responsesDir.appendingPathComponent(prompt.requestID)
        try? decision.rawValue.write(to: file, atomically: true, encoding: .utf8)
        sessions[sessionID]?.pendingRequest = nil
        if decision == .defer_ {
            openSession(sessionID)
        } else {
            sessions[sessionID]?.state = .running
        }
    }

    /// The session currently asking for permission, if any.
    var sessionNeedingApproval: Session? {
        sessions.values.filter { $0.pendingRequest != nil }.min { $0.startedAt < $1.startedAt }
    }

    // MARK: Descriptions

    /// "Editing AppController.swift", "Running swift build", …
    static func describe(tool: String, input: [String: Any]) -> String {
        let file = (input["file_path"] as? String ?? input["notebook_path"] as? String)
            .map { URL(fileURLWithPath: $0).lastPathComponent }
        switch tool {
        case "Edit", "MultiEdit", "Write", "NotebookEdit":
            return "Editing \(file ?? "a file")"
        case "Read":
            return "Reading \(file ?? "a file")"
        case "Bash":
            let command = (input["command"] as? String ?? "").replacingOccurrences(of: "\n", with: " ")
            return "Running \(command.count > 48 ? String(command.prefix(48)) + "…" : command)"
        case "Grep", "Glob":
            return "Searching the code"
        case "WebFetch", "WebSearch":
            return "Browsing the web"
        case "Task", "Agent":
            return "Running a subagent"
        default:
            if tool.hasPrefix("mcp__") {
                return "Using \(tool.split(separator: "_").filter { !$0.isEmpty }.dropFirst().first ?? "a tool")"
            }
            return "Using \(tool)"
        }
    }

    // MARK: Daily total

    private static let dailyKey = "claudeDailySeconds"
    private static var todayKey: String {
        let formatter = DateFormatter()
        formatter.dateFormat = "yyyy-MM-dd"
        return formatter.string(from: Date())
    }

    private static func dailyTotals() -> [String: Double] {
        UserDefaults.standard.dictionary(forKey: dailyKey) as? [String: Double] ?? [:]
    }

    private func addToToday(_ seconds: TimeInterval) {
        var totals = Self.dailyTotals()
        totals[Self.todayKey, default: 0] += max(0, seconds)
        for key in totals.keys.sorted().dropLast(14) { totals[key] = nil } // keep two weeks
        UserDefaults.standard.set(totals, forKey: Self.dailyKey)
        todaySeconds = totals[Self.todayKey] ?? 0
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
        openSession(primary?.id)
        sessions = sessions.filter { $0.value.state == .running || $0.value.state == .needsYou }
    }

    func openSession(_ id: String?) {
        // Where the session lives: the app the prompt was sent from, else the Claude app.
        let candidates = [id.flatMap { sessions[$0]?.hostBundleID }, Self.claudeAppID].compactMap { $0 }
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
    }
}

enum MonitorError: LocalizedError {
    case unreadableSettings
    var errorDescription: String? {
        "~/.claude/settings.json isn't valid JSON, so Atlas left it alone. Fix the file and try again."
    }
}
