using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using static Atlas.Native;

namespace Atlas;

/// <summary>
/// Shows Claude Code sessions in the island: running (with a timer), needs you, or done.
///
/// How it hears about sessions: Atlas adds a few hooks to ~/.claude/settings.json (next to any hooks you
/// already have — it never touches those). Each hook runs <c>Atlas.exe --atlas-hook &lt;kind&gt;</c> (exec form, no shell), which drops
/// the event into ~/.atlas/claude-events/; Atlas picks the files up and deletes them. Nothing leaves your PC,
/// and the hook prints nothing (Claude's behavior is unchanged) except an Allow/Deny you click in the island.
/// </summary>
internal sealed class ClaudeCodeMonitor
{
    public enum State { Running, NeedsYou, Done, Failed }
    public enum Decision { Allow, Deny, Defer }

    public sealed class Session
    {
        public required string Id;
        public string Project = "Claude";
        public State State;
        public DateTime StartedAt;
        public DateTime? FinishedAt;
        /// <summary>The window the prompt was sent from (terminal, VS Code, Claude app…), so a click can return there.</summary>
        public IntPtr HostWindow;
        public uint HostProcess;
        /// <summary>What Claude is doing right now ("Editing AppController.cs").</summary>
        public string? Activity;
        public PermissionPrompt? PendingRequest;
    }

    public sealed record PermissionPrompt(string RequestId, string Tool, string Summary, DateTime ExpiresAt);

    public const string HookFlag = "--atlas-hook";
    /// <summary>How long the hook waits for an Allow/Deny click before deferring to Claude's own prompt.</summary>
    public const int ApprovalWindowSeconds = 25;
    public static readonly string InstanceMutexName = @"Local\Atlas.Windows.App" + Paths.InstanceSuffix;

    public static string AtlasDir => Path.Combine(Paths.Home, ".atlas");
    public static string EventsDir => Path.Combine(AtlasDir, "claude-events");
    public static string ResponsesDir => Path.Combine(AtlasDir, "claude-responses");
    public static string ClaudeSettingsFile => Path.Combine(Paths.Home, ".claude", "settings.json");

    /// <summary>Hook event → what the hook reports. PostToolUse clears "needs you" after you approve.</summary>
    private static readonly (string Event, string Kind, string? Matcher)[] HookEvents =
    [
        ("UserPromptSubmit", "start", null),
        ("PreToolUse", "pretool", "*"),
        ("Stop", "done", null),
        ("StopFailure", "failed", null),
        ("PermissionRequest", "attention", "*"),
        ("PostToolUse", "tool", "*"),
        ("SessionEnd", "end", null),
    ];

    public readonly Dictionary<string, Session> Sessions = [];
    public bool HooksInstalled { get; private set; }
    public double TodaySeconds { get; private set; }

    /// <summary>Raised whenever the sessions change.</summary>
    public event Action? Changed;
    /// <summary>A session finished (for the chime + "Claude finished" flash).</summary>
    public event Action<Session>? Finished;

    private FileSystemWatcher? watcher;
    private DispatcherTimer? poll;
    private readonly Dictionary<string, DateTime> seenSince = [];
    private readonly Dispatcher ui = Dispatcher.CurrentDispatcher;

    // ── Lifecycle ─────────────────────────────────────────────────────────

    public void Start()
    {
        HooksInstalled = HooksArePresent();
        TodaySeconds = Settings.Data.ClaudeDailySeconds.GetValueOrDefault(TodayKey);
        if (!Settings.Data.ClaudeNotchEnabled) return;
        try { InstallHooks(); } catch (Exception ex) { Log.Error("Couldn't refresh Claude Code hooks", ex); }
        StartWatching();
    }

    /// <summary>Turns the Claude Code notch on or off (adds/removes the hooks). Throws with a readable message.</summary>
    public void SetEnabled(bool enabled)
    {
        if (enabled)
        {
            InstallHooks();
            StartWatching();
        }
        else
        {
            RemoveHooks();
            StopWatching();
            Sessions.Clear();
            Changed?.Invoke();
        }
        Settings.Update(s => s.ClaudeNotchEnabled = enabled);
    }

    // ── Hooks ─────────────────────────────────────────────────────────────

    /// <summary>
    /// The hook entry Claude Code runs. Exec form (<c>command</c> + <c>args</c>): Claude Code starts Atlas.exe
    /// directly, with no shell, so it works the same under Git Bash or PowerShell and with spaces in the path.
    /// Everything except the permission request runs in the background (<c>async</c>), so Claude never waits on Atlas.
    /// </summary>
    private static JsonObject HookEntry(string kind)
    {
        var entry = new JsonObject
        {
            ["type"] = "command",
            ["command"] = Environment.ProcessPath ?? "Atlas.exe",
            ["args"] = new JsonArray(HookFlag, kind),
            ["timeout"] = kind == "attention" ? ApprovalWindowSeconds + 10 : 10,
        };
        if (kind != "attention") entry["async"] = true;
        return entry;
    }

    /// <summary>Maps a Claude Code hook_event_name to Atlas's event kind (used when Atlas is started without args).</summary>
    public static string? KindForEvent(string? hookEventName) =>
        HookEvents.FirstOrDefault(e => e.Event == hookEventName).Kind;

    private static bool IsAtlasGroup(JsonNode? group) =>
        group?["hooks"] is JsonArray hooks && hooks.Any(h =>
            h?["command"]?.GetValue<string>()?.Contains(HookFlag) == true ||
            (h?["args"] as JsonArray)?.Any(a => a?.GetValue<string>() == HookFlag) == true);

    public void InstallHooks()
    {
        Directory.CreateDirectory(EventsDir);
        Directory.CreateDirectory(ResponsesDir);
        EditSettings(hooks =>
        {
            foreach (var (evt, kind, matcher) in HookEvents)
            {
                var groups = hooks[evt] as JsonArray ?? [];
                foreach (var g in groups.Where(IsAtlasGroup).ToList()) groups.Remove(g);
                var group = new JsonObject
                {
                    ["hooks"] = new JsonArray(HookEntry(kind)),
                };
                if (matcher != null) group["matcher"] = matcher;
                groups.Add(group);
                hooks[evt] = groups;
            }
        });
        HooksInstalled = true;
    }

    private void RemoveHooks()
    {
        EditSettings(hooks =>
        {
            foreach (var key in hooks.Select(p => p.Key).ToList())
            {
                if (hooks[key] is not JsonArray groups) continue;
                foreach (var g in groups.Where(IsAtlasGroup).ToList()) groups.Remove(g);
                if (groups.Count == 0) hooks.Remove(key);
            }
        });
        HooksInstalled = false;
    }

    /// <summary>
    /// Reads ~/.claude/settings.json, lets <paramref name="change"/> edit only the "hooks" object, writes it back.
    /// Keeps a one-time backup and refuses to touch a file it can't parse.
    /// </summary>
    private static void EditSettings(Action<JsonObject> change)
    {
        var path = ClaudeSettingsFile;
        JsonObject settings;
        if (File.Exists(path) && new FileInfo(path).Length > 0)
        {
            var text = File.ReadAllText(path);
            try
            {
                settings = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
                    ?? throw new InvalidDataException();
            }
            catch
            {
                throw new InvalidOperationException("~/.claude/settings.json isn't valid JSON, so Atlas left it alone. Fix the file and try again.");
            }
            var backup = path + ".atlas-backup";
            if (!File.Exists(backup)) File.WriteAllText(backup, text);
        }
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            settings = [];
        }
        var hooks = settings["hooks"] as JsonObject ?? [];
        settings.Remove("hooks");
        change(hooks);
        if (hooks.Count > 0) settings["hooks"] = hooks;
        var tmp = path + ".atlas-tmp";
        File.WriteAllText(tmp, settings.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        File.Move(tmp, path, overwrite: true);
    }

    private static bool HooksArePresent()
    {
        try
        {
            if (JsonNode.Parse(File.ReadAllText(ClaudeSettingsFile))?["hooks"] is not JsonObject hooks) return false;
            return hooks.Any(p => p.Value is JsonArray groups && groups.Any(IsAtlasGroup));
        }
        catch { return false; }
    }

    // ── Watching ──────────────────────────────────────────────────────────

    private void StartWatching()
    {
        if (watcher != null) return;
        Directory.CreateDirectory(EventsDir);
        try
        {
            watcher = new FileSystemWatcher(EventsDir, "*.json") { NotifyFilter = NotifyFilters.FileName, EnableRaisingEvents = true };
            watcher.Created += (_, _) => ui.BeginInvoke(DrainEvents);
            watcher.Renamed += (_, _) => ui.BeginInvoke(DrainEvents);
        }
        catch (Exception ex) { Log.Error("Event folder watch failed; polling only", ex); }
        // Safety net for missed file events, plus housekeeping, once a second.
        poll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        poll.Tick += (_, _) =>
        {
            DrainEvents();
            ClearFinishedSessionsYouCanSee();
            ExpirePendingRequests();
            ExpireOldSessions();
        };
        poll.Start();
        DrainEvents();
    }

    private void StopWatching()
    {
        watcher?.Dispose();
        watcher = null;
        poll?.Stop();
        poll = null;
    }

    private void DrainEvents()
    {
        string[] files;
        try { files = Directory.GetFiles(EventsDir, "*.json"); } catch { return; }
        bool changed = false;
        foreach (var file in files.OrderBy(f => f, StringComparer.Ordinal))
        {
            try
            {
                var name = Path.GetFileNameWithoutExtension(file);
                var parts = name.Split('-');
                var kind = parts[^1];
                var requestId = string.Join("-", parts[..^1]); // "<time>-<pid>": the hook's answer file
                JsonObject? payload = null;
                try { payload = JsonNode.Parse(File.ReadAllText(file)) as JsonObject; } catch (IOException) { continue; } catch { }
                if (payload != null) changed |= Apply(kind, payload, requestId);
            }
            finally
            {
                try { File.Delete(file); } catch { }
            }
        }
        if (changed) Changed?.Invoke();
    }

    private bool Apply(string kind, JsonObject payload, string requestId)
    {
        if (payload["session_id"]?.GetValue<string>() is not { } id) return false;
        var cwd = payload["cwd"]?.GetValue<string>() ?? "";
        var project = Path.GetFileName(cwd.TrimEnd('\\', '/'));
        var now = DateTime.Now;
        Sessions.TryGetValue(id, out var session);

        switch (kind)
        {
            case "start":
            {
                // You just pressed Enter in this window — remember it so a click on the island goes back there.
                var front = GetForegroundWindow();
                GetWindowThreadProcessId(front, out var pid);
                bool isAtlas = pid == Environment.ProcessId;
                Sessions[id] = new Session
                {
                    Id = id,
                    Project = string.IsNullOrEmpty(project) ? "Claude" : project,
                    State = State.Running,
                    StartedAt = now,
                    HostWindow = isAtlas ? session?.HostWindow ?? IntPtr.Zero : front,
                    HostProcess = isAtlas ? session?.HostProcess ?? 0 : pid,
                };
                return true;
            }
            case "pretool":
                if (session == null || payload["tool_name"]?.GetValue<string>() is not { } toolName) return false;
                session.Activity = Describe(toolName, payload["tool_input"] as JsonObject);
                return true;
            case "attention":
            {
                if (session is not { State: State.Running or State.NeedsYou }) return false;
                var tool = payload["tool_name"]?.GetValue<string>() ?? "a tool";
                session.State = State.NeedsYou;
                session.PendingRequest = Settings.Data.ClaudeNotchApprovals
                    ? new PermissionPrompt(requestId, tool, Describe(tool, payload["tool_input"] as JsonObject), now.AddSeconds(ApprovalWindowSeconds - 1))
                    : null;
                return true;
            }
            case "tool":
                if (session?.State != State.NeedsYou) return false;
                session.State = State.Running;
                session.PendingRequest = null;
                return true;
            case "done" or "failed":
            {
                if (session is not { State: State.Running or State.NeedsYou }) return false;
                session.State = kind == "done" ? State.Done : State.Failed;
                session.FinishedAt = now;
                session.PendingRequest = null;
                session.Activity = null;
                AddToToday((now - session.StartedAt).TotalSeconds);
                Finished?.Invoke(session);
                return true;
            }
            case "end":
                return Sessions.Remove(id);
            default:
                return false;
        }
    }

    /// <summary>
    /// If a session is done and you're already in the window it ran in, you can see it's done there:
    /// clear it after 10 seconds. Switching away before then keeps it.
    /// </summary>
    private void ClearFinishedSessionsYouCanSee()
    {
        var front = GetForegroundWindow();
        GetWindowThreadProcessId(front, out var frontPid);
        var now = DateTime.Now;
        bool changed = false;
        foreach (var s in Sessions.Values.ToList())
        {
            bool watching = s.State is State.Done or State.Failed
                && ((s.HostProcess != 0 && frontPid == s.HostProcess) || IsClaudeApp(frontPid));
            if (!watching) { seenSince.Remove(s.Id); continue; }
            var since = seenSince.TryGetValue(s.Id, out var t) ? t : now;
            seenSince[s.Id] = since;
            if ((now - since).TotalSeconds >= 10)
            {
                Sessions.Remove(s.Id);
                seenSince.Remove(s.Id);
                changed = true;
            }
        }
        if (changed) Changed?.Invoke();
    }

    private static bool IsClaudeApp(uint pid)
    {
        if (pid == 0) return false;
        try
        {
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName.Equals("claude", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>After the hook stops waiting, Claude's own prompt is in charge: drop the island buttons.</summary>
    private void ExpirePendingRequests()
    {
        var now = DateTime.Now;
        bool changed = false;
        foreach (var s in Sessions.Values)
            if (s.PendingRequest is { } p && p.ExpiresAt < now) { s.PendingRequest = null; changed = true; }
        if (changed) Changed?.Invoke();
    }

    /// <summary>Finished sessions fade away after 30 minutes; runs that never reported back after 6 hours.</summary>
    private void ExpireOldSessions()
    {
        var now = DateTime.Now;
        var stale = Sessions.Values.Where(s => s.State is State.Done or State.Failed
            ? (now - (s.FinishedAt ?? now)).TotalMinutes >= 30
            : (now - s.StartedAt).TotalHours >= 6).Select(s => s.Id).ToList();
        foreach (var id in stale) Sessions.Remove(id);
        if (stale.Count > 0) Changed?.Invoke();
    }

    // ── Answering permission requests from the island ─────────────────────

    /// <summary>Sends your Allow / Deny to the waiting hook, or (Defer) lets Claude's own prompt take over.</summary>
    public void Respond(string sessionId, Decision decision)
    {
        if (!Sessions.TryGetValue(sessionId, out var s) || s.PendingRequest is not { } prompt) return;
        try
        {
            Directory.CreateDirectory(ResponsesDir);
            var file = Path.Combine(ResponsesDir, prompt.RequestId);
            File.WriteAllText(file + ".tmp", decision.ToString().ToLowerInvariant());
            File.Move(file + ".tmp", file, overwrite: true);
        }
        catch (Exception ex) { Log.Error("Couldn't answer the permission request", ex); }
        s.PendingRequest = null;
        if (decision == Decision.Defer) OpenSession(sessionId);
        else s.State = State.Running;
        Changed?.Invoke();
    }

    public Session? SessionNeedingApproval =>
        Sessions.Values.Where(s => s.PendingRequest != null).OrderBy(s => s.StartedAt).FirstOrDefault();

    // ── What the island shows ─────────────────────────────────────────────

    /// <summary>The one session worth showing: needs you > just finished > running (longest first).</summary>
    public Session? Primary
    {
        get
        {
            var all = Sessions.Values.ToList();
            return all.Where(s => s.State == State.NeedsYou).OrderBy(s => s.StartedAt).FirstOrDefault()
                ?? all.Where(s => s.State is State.Done or State.Failed).OrderByDescending(s => s.FinishedAt).FirstOrDefault()
                ?? all.Where(s => s.State == State.Running).OrderBy(s => s.StartedAt).FirstOrDefault();
        }
    }

    public int ActiveCount => Sessions.Count;

    /// <summary>Click on the island: go back to where that Claude session lives and clear finished ones.</summary>
    public void OpenPrimary()
    {
        OpenSession(Primary?.Id);
        foreach (var s in Sessions.Values.Where(s => s.State is State.Done or State.Failed).ToList()) Sessions.Remove(s.Id);
        Changed?.Invoke();
    }

    public void OpenSession(string? id)
    {
        if (id != null && Sessions.TryGetValue(id, out var s) && s.HostWindow != IntPtr.Zero && IsWindow(s.HostWindow))
        {
            ForceForeground(s.HostWindow);
            return;
        }
        // Otherwise the Claude desktop app, if it's running.
        foreach (var p in Process.GetProcessesByName("claude"))
        {
            using (p)
                if (p.MainWindowHandle != IntPtr.Zero) { ForceForeground(p.MainWindowHandle); return; }
        }
    }

    // ── Descriptions ──────────────────────────────────────────────────────

    /// <summary>"Editing AppController.cs", "Running dotnet build", …</summary>
    public static string Describe(string tool, JsonObject? input)
    {
        string? Field(string key) => input?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        var path = Field("file_path") ?? Field("notebook_path");
        var file = path == null ? null : Path.GetFileName(path.TrimEnd('\\', '/'));
        switch (tool)
        {
            case "Edit" or "MultiEdit" or "Write" or "NotebookEdit": return $"Editing {file ?? "a file"}";
            case "Read": return $"Reading {file ?? "a file"}";
            case "Bash" or "PowerShell":
            {
                var command = (Field("command") ?? "").Replace('\n', ' ');
                return $"Running {(command.Length > 48 ? command[..48] + "…" : command)}";
            }
            case "Grep" or "Glob": return "Searching the code";
            case "WebFetch" or "WebSearch": return "Browsing the web";
            case "Task" or "Agent": return "Running a subagent";
            default:
                if (tool.StartsWith("mcp__"))
                    return $"Using {tool.Split('_', StringSplitOptions.RemoveEmptyEntries).Skip(1).FirstOrDefault() ?? "a tool"}";
                return $"Using {tool}";
        }
    }

    public static string Clock(TimeSpan span)
    {
        var s = (int)Math.Max(0, span.TotalSeconds);
        if (s < 60) return $"{s}s";
        if (s < 3600) return $"{s / 60}:{s % 60:00}";
        return $"{s / 3600}h {s % 3600 / 60:00}m";
    }

    public static string Detail(ClaudeStatus s) => s.State switch
    {
        State.NeedsYou => $"Claude needs your permission in {s.Project}",
        State.Done => $"Claude finished in {s.Project}",
        State.Failed => $"Claude stopped with an error in {s.Project}",
        _ => $"Claude is working in {s.Project}",
    };

    // ── Daily total ───────────────────────────────────────────────────────

    private static string TodayKey => DateTime.Now.ToString("yyyy-MM-dd");

    private void AddToToday(double seconds)
    {
        Settings.Update(s =>
        {
            s.ClaudeDailySeconds[TodayKey] = s.ClaudeDailySeconds.GetValueOrDefault(TodayKey) + Math.Max(0, seconds);
            foreach (var key in s.ClaudeDailySeconds.Keys.OrderBy(k => k).SkipLast(14).ToList()) s.ClaudeDailySeconds.Remove(key);
            TodaySeconds = s.ClaudeDailySeconds[TodayKey];
        });
    }
}

/// <summary>
/// What runs when Claude Code calls a hook: <c>Atlas.exe --atlas-hook &lt;kind&gt;</c>. Reads the event from stdin,
/// drops it into ~/.atlas/claude-events, and (for a permission request, while Atlas is running) waits up to
/// 25 s for an Allow/Deny clicked in the island. Prints nothing otherwise.
/// </summary>
internal static class HookRunner
{
    public static int Run(string kind, string? input = null)
    {
        try
        {
            input ??= new StreamReader(Console.OpenStandardInput(), Encoding.UTF8).ReadToEnd();
            // Wispr only: nothing is watching Claude Code, so don't queue events or hold up permission prompts.
            if (Settings.Reload().WisprOnly) return 0;
            Directory.CreateDirectory(ClaudeCodeMonitor.EventsDir);
            Directory.CreateDirectory(ClaudeCodeMonitor.ResponsesDir);
            // Milliseconds, zero-padded, so events sort in the order they happened.
            var id = $"{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds():D14}-{Environment.ProcessId}";
            var file = Path.Combine(ClaudeCodeMonitor.EventsDir, $"{id}-{kind}.json");
            File.WriteAllText(file + ".tmp", input);
            File.Move(file + ".tmp", file, overwrite: true);

            if (kind != "attention" || !AtlasIsRunning()) return 0;
            if (!Settings.Reload().ClaudeNotchApprovals) return 0;

            var answer = Path.Combine(ClaudeCodeMonitor.ResponsesDir, id);
            var deadline = DateTime.UtcNow.AddSeconds(ClaudeCodeMonitor.ApprovalWindowSeconds);
            while (DateTime.UtcNow < deadline)
            {
                if (File.Exists(answer))
                {
                    string decision = "";
                    try { decision = File.ReadAllText(answer).Trim(); } catch { }
                    try { File.Delete(answer); } catch { }
                    var output = decision switch
                    {
                        "allow" => """{"hookSpecificOutput":{"hookEventName":"PermissionRequest","decision":{"behavior":"allow"}}}""",
                        "deny" => """{"hookSpecificOutput":{"hookEventName":"PermissionRequest","decision":{"behavior":"deny","message":"Denied from the Atlas notch."}}}""",
                        _ => null,
                    };
                    if (output != null)
                    {
                        using var stdout = Console.OpenStandardOutput();
                        var bytes = Encoding.UTF8.GetBytes(output);
                        stdout.Write(bytes, 0, bytes.Length);
                        stdout.Flush();
                    }
                    return 0;
                }
                Thread.Sleep(200);
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Hook {kind} failed", ex);
        }
        return 0;
    }

    private static bool AtlasIsRunning()
    {
        if (Environment.GetEnvironmentVariable("ATLAS_HOOK_ASSUME_RUNNING") == "1") return true;
        return Mutex.TryOpenExisting(ClaudeCodeMonitor.InstanceMutexName, out var m) && m != null && Dispose(m);

        static bool Dispose(Mutex m) { m.Dispose(); return true; }
    }
}
