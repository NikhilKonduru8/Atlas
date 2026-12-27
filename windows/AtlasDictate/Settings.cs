using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Atlas;

/// <summary>
/// Where Atlas Dictate keeps things: its own folder for settings and history, and the speech model in the
/// full Atlas app's folder so the two apps share one 660 MB download. ATLAS_DATA_DIR overrides both (tests).
/// </summary>
internal static class Paths
{
    private static readonly string? Override = Environment.GetEnvironmentVariable("ATLAS_DATA_DIR");
    private static readonly string LocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    public static string Data { get; } = Ensure(Override ?? Path.Combine(LocalAppData, "AtlasDictate"));
    public static string Models => Ensure(Override != null ? Path.Combine(Override, "models") : Path.Combine(LocalAppData, "Atlas", "models"));
    public static string SettingsFile => Path.Combine(Data, "settings.json");
    public static string HistoryFile => Path.Combine(Data, "dictation-history.json");
    public static string LogFile => Path.Combine(Data, "atlas-dictate.log");

    public static string Ensure(string dir)
    {
        Directory.CreateDirectory(dir);
        return dir;
    }
}

internal static class Log
{
    private static readonly object Gate = new();

    public static void Info(string message) => Write("INFO", message);
    public static void Error(string message, Exception? ex = null) => Write("ERROR", ex == null ? message : $"{message}: {ex}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                var file = new FileInfo(Paths.LogFile);
                if (file.Exists && file.Length > 1_000_000) file.Delete();
                File.AppendAllText(Paths.LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {message}{Environment.NewLine}");
            }
        }
        catch { /* logging must never crash the app */ }
    }
}

/// <summary>Every setting Atlas Dictate has: the dictation ones from Atlas, nothing else.</summary>
internal sealed class SettingsData
{
    /// <summary>Hold to dictate. Virtual-key code of a right-side modifier.</summary>
    public int DictateKey { get; set; } = Keys.RControl;
    public int MicrophoneDevice { get; set; } = -1; // -1 = Windows default
    /// <summary>Press to start hands-free dictation and again to finish. 0 = double-tap the dictate key instead.</summary>
    public int HandsFreeKey { get; set; }
    /// <summary>Cancels dictation (Esc by default).</summary>
    public int CancelKey { get; set; } = 0x1B;
    public bool HistoryEnabled { get; set; } = true;
    public bool LaunchAtLogin { get; set; }
    public string Tab { get; set; } = "overview";
    /// <summary>Where dictation shows while you talk: "pill" (bottom of the screen) or "notch" (top).</summary>
    public string DictationIndicator { get; set; } = "pill";
    public List<string> DictionaryWords { get; set; } = [];
    public List<DictionaryFix> DictionaryFixes { get; set; } = [];

    // The shared keyboard hook also serves the full app's Claude and Text Actions shortcuts; both are off here.
    [JsonIgnore] public int ActiveClaudeKey => 0;
    [JsonIgnore] public bool TextActionsActive => false;

    public void SetDictateKey(int vk) => DictateKey = vk;
}

internal sealed class DictionaryFix
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Heard { get; set; } = "";
    public string Write { get; set; } = "";
}

internal static class Settings
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static readonly object Gate = new();

    public static SettingsData Data { get; private set; } = Load();

    public static event Action? Changed;

    private static SettingsData Load()
    {
        try
        {
            if (File.Exists(Paths.SettingsFile))
                return JsonSerializer.Deserialize<SettingsData>(File.ReadAllText(Paths.SettingsFile), Json) ?? new SettingsData();
        }
        catch (Exception ex)
        {
            Log.Error("Settings unreadable; keeping a copy and starting fresh", ex);
            try { File.Copy(Paths.SettingsFile, Paths.SettingsFile + ".bad", overwrite: true); } catch { }
        }
        return new SettingsData();
    }

    public static void Save()
    {
        lock (Gate)
        {
            try
            {
                var tmp = Paths.SettingsFile + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(Data, Json));
                File.Move(tmp, Paths.SettingsFile, overwrite: true);
            }
            catch (Exception ex) { Log.Error("Couldn't save settings", ex); }
        }
        Changed?.Invoke();
    }

    public static void Update(Action<SettingsData> change)
    {
        change(Data);
        Save();
    }
}

/// <summary>Virtual-key codes for the hold-to-talk key.</summary>
internal static class Keys
{
    public const int LShift = 0xA0, RShift = 0xA1, LControl = 0xA2, RControl = 0xA3, LMenu = 0xA4, RMenu = 0xA5, LWin = 0x5B, RWin = 0x5C;

    public static readonly (int Vk, string Name)[] HoldChoices =
    [
        (RControl, "Right Ctrl"),
        (RMenu, "Right Alt"),
        (RShift, "Right Shift"),
    ];

    public static string Name(int vk) => KeyNames.Of(vk);

    /// <summary>What finishes hands-free dictation: the hands-free key if one is set, else a tap of the dictate key.</summary>
    public static string HandsFreeFinishHint => Settings.Data.HandsFreeKey != 0
        ? $"Hands-free · press {Name(Settings.Data.HandsFreeKey)} to finish"
        : $"Hands-free · tap {Name(Settings.Data.DictateKey)} to finish";
}
