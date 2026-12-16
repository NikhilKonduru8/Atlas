using System.Windows.Threading;
using static Atlas.Native;

namespace Atlas;

/// <summary>
/// Dictation only (Atlas Dictate, and Atlas in Wispr-only mode): hold key → microphone → on-device Parakeet →
/// personal dictionary → paste where you were typing. Nothing else is created.
/// </summary>
internal sealed class DictateController
{
    public string SpeechModelStatus { get; private set; } = "Not loaded";
    public event Action? StatusChanged;

    public readonly DictationHistory History = new();
    public readonly HotkeyMonitor Hotkeys;
    public readonly Transcriber Transcriber = new();
    private readonly AudioRecorder recorder = new();
    private readonly Pill pill = new(() => Settings.Data.DictationIndicator == "notch");
    private readonly Dispatcher ui;

    private bool recording, handsFree;
    private DateTime recordingStartedAt;
    /// <summary>The current transcription; a superseded or cancelled one finishes quietly.</summary>
    private int generation;
    private bool transcribing;

    public DictateController(Dispatcher ui)
    {
        this.ui = ui;
        Hotkeys = new HotkeyMonitor(ui);
    }

    private static string KeyName => Keys.Name(Settings.Data.DictateKey);

    public void Start()
    {
        recorder.Level += level => ui.BeginInvoke(() => pill.PushLevel(level));
        Hotkeys.HoldChanged += (from, to) =>
        {
            if (from == HotkeyMonitor.HoldState.None && to == HotkeyMonitor.HoldState.Dictate) BeginRecording(handsFree: false);
            else if (to == HotkeyMonitor.HoldState.None) EndRecording();
        };
        Hotkeys.DoubleTap += () => BeginRecording(handsFree: true);
        Hotkeys.HandsFreeStop += EndRecording;
        // Right Ctrl + C and similar are normal shortcuts, not push-to-talk.
        Hotkeys.HeldKeyInterrupted += CancelRecording;
        Hotkeys.Escape += Cancel;
        if (!Hotkeys.Start()) Log.Error("Keyboard hook failed to install");
        LoadSpeechModel();
    }

    public void Stop()
    {
        Hotkeys.Dispose();
        recorder.Stop();
        Transcriber.Dispose();
    }

    private async void LoadSpeechModel()
    {
        bool firstRun = !Transcriber.IsDownloaded();
        SpeechModelStatus = firstRun ? "Downloading (~660 MB, first run only)…" : "Loading…";
        StatusChanged?.Invoke();
        if (firstRun) pill.Message("Setting up the on-device speech model…");
        try
        {
            var seconds = await Transcriber.Load(progress => ui.BeginInvoke(() =>
            {
                pill.Message(progress);
                SpeechModelStatus = progress.Replace("Downloading the on-device speech model… ", "Downloading… ");
                StatusChanged?.Invoke();
            }));
            SpeechModelStatus = $"Ready ({Transcriber.ModelName}, loaded in {seconds:0.0}s)";
            Log.Info($"Speech model ready in {seconds:0.0}s");
            pill.Done($"{Program.ProductName} is ready. Hold {KeyName} and talk.", 2.6);
        }
        catch (Exception ex)
        {
            Log.Error("Speech model failed", ex);
            SpeechModelStatus = $"Failed: {ex.Message}";
            pill.Message($"Speech model failed to load: {ex.Message}", isError: true, seconds: 6);
        }
        StatusChanged?.Invoke();
    }

    // ── Recording ─────────────────────────────────────────────────────────

    private void BeginRecording(bool handsFree)
    {
        if (recording || transcribing)
        {
            if (handsFree) Hotkeys.EndHandsFree();
            return;
        }
        if (!Transcriber.IsReady)
        {
            if (handsFree) Hotkeys.EndHandsFree();
            pill.Message("Speech model is still loading…", seconds: 1.5);
            return;
        }
        try
        {
            recorder.Start();
            Log.Info(handsFree ? "Listening (hands-free)" : "Listening");
            recording = true;
            this.handsFree = handsFree;
            var startedAt = DateTime.UtcNow;
            recordingStartedAt = startedAt;
            if (handsFree) pill.Listening($"Hands-free · tap {KeyName} to finish");
            else
            {
                // Audio starts at once (no lost words); the pill waits a beat so quick
                // Right Ctrl shortcuts don't flash it.
                Later(0.18, () => { if (recording && recordingStartedAt == startedAt) pill.Listening(null); });
            }
        }
        catch (Exception ex)
        {
            if (handsFree) Hotkeys.EndHandsFree();
            Log.Error("Microphone", ex);
            pill.Message($"Microphone error: {ex.Message}", isError: true, seconds: 3);
        }
    }

    private async void EndRecording()
    {
        if (!recording) return;
        recording = false;
        bool wasHandsFree = handsFree;
        handsFree = false;
        var samples = recorder.Stop();
        double heldFor = (DateTime.UtcNow - recordingStartedAt).TotalSeconds;
        Log.Info($"Stopped listening after {heldFor:0.0}s ({samples.Length / 16000.0:0.0}s of audio)");

        // A quick tap is almost always accidental (or the first half of a double-tap).
        if (!(wasHandsFree || heldFor > 0.3) || samples.Length == 0)
        {
            pill.Hide();
            return;
        }

        pill.Transcribing();
        var target = GetForegroundWindow();
        int job = ++generation;
        transcribing = true;
        try
        {
            var heard = await Transcriber.Transcribe(samples);
            if (job != generation) return; // cancelled with Esc
            var text = PersonalDictionary.Apply(heard);
            if (text.Length == 0)
            {
                pill.Message("Didn't catch that.", isError: true, seconds: 1.2);
                return;
            }
            History.Add(text, AppNameFor(target));
            // Your words go where you were typing, even if focus wandered while transcribing.
            if (GetForegroundWindow() != target && IsWindow(target)) ForceForeground(target);
            ClipboardTools.Paste(text);
            Log.Info($"Pasted {text.Length} characters");
            pill.Done();
        }
        catch (Exception ex)
        {
            Log.Error("Transcription failed", ex);
            if (job == generation) pill.Message($"Couldn't transcribe: {ex.Message}", isError: true, seconds: 3);
        }
        finally
        {
            if (job == generation) transcribing = false;
        }
    }

    private void CancelRecording()
    {
        if (!recording) return;
        recording = handsFree = false;
        Hotkeys.EndHandsFree();
        recorder.Stop();
        pill.Hide();
    }

    /// <summary>Esc: drop the recording or the transcription in progress.</summary>
    private void Cancel()
    {
        if (recording) CancelRecording();
        else if (transcribing)
        {
            generation++;
            transcribing = false;
            pill.Hide();
        }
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

    private static void Later(double seconds, Action action)
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        t.Tick += (_, _) => { t.Stop(); action(); };
        t.Start();
    }
}
