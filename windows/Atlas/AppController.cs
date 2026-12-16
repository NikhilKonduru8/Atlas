using System.Windows;
using System.Windows.Threading;
using static Atlas.Native;

namespace Atlas;

/// <summary>Central state machine: hotkeys → mic → local Parakeet → (paste | Claude agent) → island.</summary>
internal sealed class AppController
{
    public enum Mode { Dictate, Agent }

    public string SpeechModelStatus { get; private set; } = "Not loaded";
    public event Action? StatusChanged;

    public readonly Island Island;
    public readonly AgentCursor Cursor = new();
    public readonly VisualPanel Visuals = new();
    public readonly ClaudeCodeMonitor ClaudeMonitor = new();
    public readonly DictationHistory History = new();
    public readonly Shelf Shelf;
    public readonly TextActions TextActions = new();
    public readonly HotkeyMonitor Hotkeys;
    private readonly AudioRecorder recorder = new();
    public readonly Transcriber Transcriber = new();
    private readonly ClaudeAgent agent;
    private readonly Dispatcher ui;

    /// <summary>Dictation feedback at the bottom of the screen, when the user picked "pill" over the island.</summary>
    private Pill? pill;
    private Pill Pill => pill ??= new Pill();
    /// <summary>True while the current dictation shows in the pill (picked when it starts).</summary>
    private bool usingPill;
    private static bool PillChosen => Settings.Data.DictationIndicator == "pill";

    private Mode? recordingMode;
    private bool recordingIsHandsFree, recordingIsRedirect;
    private DateTime recordingStartedAt;

    /// <summary>The current transcription / agent job; a superseded job finishes quietly.</summary>
    private CancellationTokenSource? work;
    private int workGeneration;
    private bool agentIsRunning;

    public AppController(Dispatcher ui)
    {
        this.ui = ui;
        Island = new Island();
        Shelf = new Shelf(ClaudeMonitor, Island);
        Hotkeys = new HotkeyMonitor(ui);
        agent = new ClaudeAgent(Cursor, Visuals);
    }

    private static string DictateKeyName => Keys.Name(Settings.Data.DictateKey);
    private static string ClaudeKeysName => $"{Keys.Name(Settings.Data.DictateKey)} + {Keys.Name(Settings.Data.ClaudeKey)}";

    // ── Lifecycle ─────────────────────────────────────────────────────────

    public void Start()
    {
        recorder.Level += level => ui.BeginInvoke(() =>
        {
            if (usingPill) Pill.PushLevel(level);
            else Island.PushLevel(level);
        });
        Hotkeys.HoldChanged += (from, to) =>
        {
            switch (from, to)
            {
                case (HotkeyMonitor.HoldState.None, HotkeyMonitor.HoldState.Dictate): BeginRecording(Mode.Dictate); break;
                case (HotkeyMonitor.HoldState.None, HotkeyMonitor.HoldState.Agent): BeginRecording(Mode.Agent); break;
                case (HotkeyMonitor.HoldState.Dictate, HotkeyMonitor.HoldState.Agent): UpgradeRecordingToAgent(); break;
                case (_, HotkeyMonitor.HoldState.None): EndRecording(); break;
            }
        };
        Hotkeys.DoubleTap += () => BeginRecording(Mode.Dictate, handsFree: true);
        Hotkeys.HandsFreeStop += EndRecording;
        // Ctrl+C with the right hand, etc. is a normal shortcut, not push-to-talk.
        Hotkeys.HeldKeyInterrupted += CancelRecording;
        Hotkeys.Escape += CancelEverything;
        Hotkeys.TextActionShortcut += () => TextActions.Trigger();
        TextActions.NoSelection += () => Island.Flash(new IslandPhase.Error("Select some text first, then press Ctrl+Shift+Space."), 1.8);
        if (!Hotkeys.Start()) Log.Error("Keyboard hook failed to install");

        StartClaudeCodeMonitor();
        LoadSpeechModel();
    }

    public void Stop()
    {
        Hotkeys.Dispose();
        recorder.Stop();
        work?.Cancel();
    }

    private async void LoadSpeechModel()
    {
        SpeechModelStatus = Transcriber.IsDownloaded() ? "Loading…" : "Downloading (~660 MB, first run only)…";
        StatusChanged?.Invoke();
        Island.Show(new IslandPhase.Working(IslandIcon.Download, "Setting up on-device speech model…"));
        try
        {
            var seconds = await Transcriber.Load(progress => ui.BeginInvoke(() =>
            {
                Island.Show(new IslandPhase.Working(IslandIcon.Download, progress));
                SpeechModelStatus = progress.Replace("Downloading the on-device speech model… ", "Downloading… ");
                StatusChanged?.Invoke();
            }));
            SpeechModelStatus = $"Ready ({Transcriber.ModelName}, loaded in {seconds:0.0}s)";
            Island.Flash(new IslandPhase.Done($"Atlas is ready. Hold {DictateKeyName} to dictate, {ClaudeKeysName} for Claude."), 3);
        }
        catch (Exception ex)
        {
            Log.Error("Speech model failed", ex);
            SpeechModelStatus = $"Failed: {ex.Message}";
            Island.Flash(new IslandPhase.Error($"Speech model failed to load: {ex.Message}"), 6);
        }
        StatusChanged?.Invoke();
    }

    public void ResetConversation()
    {
        agent.ResetConversation();
        Island.Flash(new IslandPhase.Done("Starting fresh."), 1.2);
    }

    // ── Claude Code in the island ─────────────────────────────────────────

    private void StartClaudeCodeMonitor()
    {
        ClaudeMonitor.Changed += RefreshClaudeIsland;
        ClaudeMonitor.Finished += session =>
        {
            if (Settings.Data.ClaudeNotchSound)
            {
                if (session.State == ClaudeCodeMonitor.State.Done) System.Media.SystemSounds.Asterisk.Play();
                else System.Media.SystemSounds.Hand.Play();
            }
            // A noticeable moment, unless you're mid-dictation or Claude mode is using the island.
            if (recordingMode == null && work == null)
            {
                var took = ClaudeCodeMonitor.Clock((session.FinishedAt ?? DateTime.Now) - session.StartedAt);
                Island.Flash(session.State == ClaudeCodeMonitor.State.Done
                    ? new IslandPhase.Done($"Claude finished in {session.Project} · {took}")
                    : new IslandPhase.Error($"Claude stopped with an error in {session.Project}"), 3);
            }
        };
        // Click the island: jump to the Claude session if there is one, otherwise open the shelf.
        Island.Clicked += () =>
        {
            if (ClaudeMonitor.Primary != null) ClaudeMonitor.OpenPrimary();
            else Shelf.IslandClicked();
        };
        Island.FilesDropped += Shelf.AddFiles;
        ClaudeMonitor.Start();
        RefreshClaudeIsland();
    }

    private void RefreshClaudeIsland()
    {
        var p = ClaudeMonitor.Primary;
        Island.SetClaudeStatus(p == null ? null : new ClaudeStatus(p.State, p.Project, p.StartedAt, p.FinishedAt, ClaudeMonitor.ActiveCount));
    }

    // ── Recording ─────────────────────────────────────────────────────────

    private void BeginRecording(Mode mode, bool handsFree = false)
    {
        if (recordingMode != null)
        {
            if (handsFree) Hotkeys.EndHandsFree();
            return;
        }
        // Claude is working and the user pressed the Claude keys again: stop it and listen for a new
        // direction. Anything else waits until the current job is done.
        bool isRedirect = false;
        if (work != null)
        {
            if (mode != Mode.Agent || !agentIsRunning)
            {
                if (handsFree) Hotkeys.EndHandsFree();
                return;
            }
            InterruptAgentForRedirect();
            isRedirect = true;
        }
        if (!Transcriber.IsReady)
        {
            if (handsFree) Hotkeys.EndHandsFree();
            if (mode == Mode.Dictate && PillChosen) Pill.Message("Speech model is still loading…", seconds: 1.5);
            else Island.Flash(new IslandPhase.Error("Speech model is still loading…"), 1.5);
            return;
        }
        try
        {
            recorder.Start();
            if (mode == Mode.Agent) ClaudeClient.WarmUp();
            recordingMode = mode;
            recordingIsHandsFree = handsFree;
            recordingIsRedirect = isRedirect;
            var startedAt = DateTime.UtcNow;
            recordingStartedAt = startedAt;
            usingPill = mode == Mode.Dictate && PillChosen;
            Island.ResetLevels();
            var hint = ListeningHint(handsFree, isRedirect);
            void ShowListening()
            {
                if (usingPill) Pill.Listening(hint);
                else Island.Show(new IslandPhase.Listening(mode, hint));
            }
            if (handsFree || isRedirect) ShowListening();
            else
            {
                // Audio starts immediately (no lost words), but the indicator waits a beat so quick
                // Ctrl+C-style shortcuts with the right-hand key don't flash it.
                Later(0.18, () =>
                {
                    if (recordingMode == mode && recordingStartedAt == startedAt) ShowListening();
                });
            }
        }
        catch (Exception ex)
        {
            if (handsFree) Hotkeys.EndHandsFree();
            Log.Error("Microphone", ex);
            if (mode == Mode.Dictate && PillChosen) Pill.Message($"Microphone error: {ex.Message}", isError: true, seconds: 3);
            else Island.Flash(new IslandPhase.Error($"Microphone error: {ex.Message}"), 3);
        }
    }

    private static string? ListeningHint(bool handsFree, bool redirect)
    {
        if (redirect) return "Interrupted · tell Claude what to do instead";
        if (handsFree) return $"Hands-free · tap {DictateKeyName} to finish";
        return null;
    }

    /// <summary>The dictate key was held and the Claude key joined: keep the same audio, send it to Claude instead.</summary>
    private void UpgradeRecordingToAgent()
    {
        if (recordingMode is not { } current)
        {
            BeginRecording(Mode.Agent);
            return;
        }
        if (current != Mode.Dictate || recordingIsHandsFree) return;
        recordingMode = Mode.Agent;
        ClaudeClient.WarmUp();
        if (usingPill)
        {
            usingPill = false;
            Pill.Hide();
        }
        Island.Show(new IslandPhase.Listening(Mode.Agent, null));
    }

    private void EndRecording()
    {
        if (recordingMode is not { } mode) return;
        recordingMode = null;
        bool wasHandsFree = recordingIsHandsFree, wasRedirect = recordingIsRedirect;
        recordingIsHandsFree = recordingIsRedirect = false;
        bool toPill = usingPill;
        usingPill = false;
        var samples = recorder.Stop();
        double heldFor = (DateTime.UtcNow - recordingStartedAt).TotalSeconds;

        // A quick tap of the key is almost always accidental (or the first half of a double-tap).
        if (!(wasHandsFree || heldFor > 0.3) || samples.Length == 0)
        {
            if (wasRedirect)
            {
                Cursor.EndTask();
                Island.Flash(new IslandPhase.Done($"Paused. Hold {ClaudeKeysName} to give new directions."), 2);
            }
            else if (toPill) Pill.Hide();
            else Island.Hide();
            return;
        }
        if (mode == Mode.Agent && ApiKeyStore.Load() == null)
        {
            Island.Flash(new IslandPhase.Error("Add your Anthropic API key in the Atlas window first."), 3);
            return;
        }

        if (toPill) Pill.Transcribing();
        else Island.Show(new IslandPhase.Working(IslandIcon.Waveform, null));
        // Claude mode: grab the screenshot while the speech is being transcribed.
        var screenshot = mode == Mode.Agent ? ScreenCapture.Capture(ScreenCapture.ActiveMonitor()) : null;
        var target = GetForegroundWindow();

        StartWork(toPill, async token =>
        {
            var heard = await Transcriber.Transcribe(samples);
            var text = PersonalDictionary.Apply(heard);
            token.ThrowIfCancellationRequested();
            if (text.Length == 0)
            {
                if (wasRedirect) Cursor.EndTask();
                if (toPill) Pill.Message("Didn't catch that.", isError: true, seconds: 1.2);
                else Island.Flash(new IslandPhase.Error("Didn't catch that."), 1.2);
                return;
            }
            switch (mode)
            {
                case Mode.Dictate:
                    History.Add(text, AppNameFor(target));
                    // Dictation goes where you were typing, even if focus wandered while transcribing.
                    if (GetForegroundWindow() != target && IsWindow(target)) ForceForeground(target);
                    ClipboardTools.Paste(text);
                    if (toPill) Pill.Done();
                    else Island.Flash(new IslandPhase.Done(null), 0.7);
                    break;
                case Mode.Agent:
                    ScreenCapture.Shot? shot = null;
                    try { shot = screenshot == null ? null : await screenshot; } catch (Exception ex) { Log.Error("Screenshot", ex); }
                    await RunAgent(text, shot, token);
                    break;
            }
        });
    }

    private static string? AppNameFor(IntPtr hwnd)
    {
        try
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            using var p = System.Diagnostics.Process.GetProcessById((int)pid);
            var name = p.MainModule?.FileVersionInfo.FileDescription;
            return string.IsNullOrWhiteSpace(name) ? p.ProcessName : name;
        }
        catch { return null; }
    }

    private void CancelRecording()
    {
        if (recordingMode == null) return;
        bool wasRedirect = recordingIsRedirect;
        recordingMode = null;
        recordingIsHandsFree = recordingIsRedirect = false;
        Hotkeys.EndHandsFree();
        recorder.Stop();
        if (wasRedirect) Cursor.EndTask();
        if (usingPill) Pill.Hide();
        else Island.Hide();
        usingPill = false;
    }

    private void CancelEverything()
    {
        pill?.Hide();
        Visuals.Close();
        TextActions.CloseAll();
        Shelf.CloseShelf();
        if (recordingMode != null) CancelRecording();
        if (work != null)
        {
            work.Cancel();
            Cursor.EndTask(0.2);
        }
    }

    // ── Work ──────────────────────────────────────────────────────────────

    /// <summary>Runs a job, making sure a superseded job can't clear the newer one's state or UI.</summary>
    private void StartWork(Func<CancellationToken, Task> job) => StartWork(false, job);

    /// <param name="inPill">A dictation job whose progress shows in the pill (errors go there too).</param>
    private async void StartWork(bool inPill, Func<CancellationToken, Task> job)
    {
        int generation = ++workGeneration;
        var cts = new CancellationTokenSource();
        work = cts;
        try
        {
            await job(cts.Token);
        }
        catch (Exception ex)
        {
            if (workGeneration != generation) return; // superseded: stay quiet
            if (ex is OperationCanceledException || cts.IsCancellationRequested)
            {
                Log.Info($"Work stopped ({(cts.IsCancellationRequested ? "cancelled" : ex.GetType().Name)}): {ex.Message}");
                if (inPill) Pill.Hide();
                else Island.Flash(new IslandPhase.Done("Stopped."), 0.8);
            }
            else
            {
                Log.Error("Work failed", ex);
                Cursor.EndTask(0.2);
                if (inPill) Pill.Message($"Couldn't transcribe: {ex.Message}", isError: true, seconds: 3);
                else Island.Flash(new IslandPhase.Error(ex is InvalidOperationException ? ex.Message : ClaudeClient.FriendlyError(ex)), 5);
            }
        }
        if (workGeneration != generation) return;
        work = null;
        agentIsRunning = false;
    }

    /// <summary>Stops the running agent immediately (mid-request or mid-action) so the user can redirect it.</summary>
    private void InterruptAgentForRedirect()
    {
        work?.Cancel();
        work = null;
        agentIsRunning = false;
        workGeneration++; // the cancelled job is now superseded
        Cursor.Pause();
    }

    // ── Agent ─────────────────────────────────────────────────────────────

    private async Task RunAgent(string instruction, ScreenCapture.Shot? shot, CancellationToken token)
    {
        agentIsRunning = true;
        try
        {
            Island.Show(new IslandPhase.Working(IslandIcon.Sparkles, $"“{instruction}”"));
            Cursor.BeginTask(shot?.Monitor ?? ScreenCapture.ActiveMonitor());
            var answer = await agent.Run(instruction, shot, progress => Island.Show(new IslandPhase.Working(IslandIcon.Sparkles, progress)), token);
            Cursor.EndTask();
            int words = answer.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
            Island.Flash(new IslandPhase.Done(answer.Length == 0 ? "Done." : answer), Math.Min(14, Math.Max(3.5, words / 2.5)));
        }
        finally
        {
            agentIsRunning = false;
        }
    }

    private static void Later(double seconds, Action action)
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        t.Tick += (_, _) => { t.Stop(); action(); };
        t.Start();
    }
}
