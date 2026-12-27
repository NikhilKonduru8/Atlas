using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Atlas;

/// <summary>Where Atlas keeps things. ATLAS_DATA_DIR / ATLAS_HOME override them (used by tests).</summary>
internal static class Paths
{
    public static string Data { get; } = Ensure(Environment.GetEnvironmentVariable("ATLAS_DATA_DIR")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Atlas"));

    /// <summary>The user's home (for ~/.claude and ~/.atlas, shared with Claude Code).</summary>
    public static string Home { get; } = Environment.GetEnvironmentVariable("ATLAS_HOME")
        ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>
    /// A build pointed at another data folder (ATLAS_DATA_DIR, for development and tests) gets its own
    /// single-instance lock, so it can run beside the installed Atlas.
    /// </summary>
    public static string InstanceSuffix { get; } = Environment.GetEnvironmentVariable("ATLAS_DATA_DIR") is { Length: > 0 } dir
        ? "." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(dir.ToLowerInvariant())))[..12]
        : "";

    public static string Models => Ensure(Path.Combine(Data, "models"));
    public static string SettingsFile => Path.Combine(Data, "settings.json");
    public static string HistoryFile => Path.Combine(Data, "dictation-history.json");
    public static string KeyFile => Path.Combine(Data, "anthropic-key.bin");
    public static string LogFile => Path.Combine(Data, "atlas.log");
    public static string WebViewData => Ensure(Path.Combine(Data, "WebView2"));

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
                if (file.Exists && file.Length > 2_000_000) file.Delete();
                File.AppendAllText(Paths.LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {message}{Environment.NewLine}");
            }
        }
        catch { /* logging must never crash Atlas */ }
    }
}

/// <summary>Everything the Atlas window can change. Saved as JSON next to the history.</summary>
internal sealed class SettingsData
{
    public string Model { get; set; } = ClaudeModels.Default;
    public string Effort { get; set; } = "medium";
    /// <summary>Hold to dictate. Virtual-key code of a right-side modifier.</summary>
    public int DictateKey { get; set; } = Keys.RControl;
    /// <summary>Hold together with the dictate key to ask Claude.</summary>
    public int ClaudeKey { get; set; } = Keys.RMenu;
    public int MicrophoneDevice { get; set; } = -1; // -1 = Windows default
    /// <summary>Press to start hands-free dictation and again to finish. 0 = double-tap the dictate key instead.</summary>
    public int HandsFreeKey { get; set; }
    /// <summary>Cancels dictation (Esc by default).</summary>
    public int CancelKey { get; set; } = 0x1B;
    public bool HistoryEnabled { get; set; } = true;
    public bool ClaudeNotchEnabled { get; set; }
    public bool ClaudeNotchSound { get; set; } = true;
    public bool ClaudeNotchApprovals { get; set; } = true;
    public bool ShelfEnabled { get; set; } = true;
    public bool ClipboardHistoryEnabled { get; set; } = true;
    public bool TextActionsEnabled { get; set; } = true;
    public string TranslateLanguage { get; set; } = "English";
    public bool ShowIdleIndicator { get; set; } = true;
    public bool LaunchAtLogin { get; set; }
    public string Section { get; set; } = "wispr";
    public string? VisualCardFrame { get; set; }
    public List<string> DictionaryWords { get; set; } = [];
    public List<DictionaryFix> DictionaryFixes { get; set; } = [];
    public List<QuickLink> QuickLinks { get; set; } = [];
    public List<string> FileShelfPaths { get; set; } = [];
    public Dictionary<string, double> ClaudeDailySeconds { get; set; } = [];
    public int SettingsVersion { get; set; } = 1;

    /// <summary>
    /// Wispr only: Atlas runs nothing but on-device dictation. The island, Claude, Claude Code Notch, Shelf
    /// and Text Actions are never created (switching restarts Atlas), so they use no memory or CPU.
    /// </summary>
    public bool WisprOnly { get; set; }
    /// <summary>Where dictation shows while you talk: "notch" (top of the screen) or "pill" (bottom).</summary>
    public string DictationIndicator { get; set; } = "notch";
    /// <summary>The open tab of the Wispr-only window.</summary>
    public string Tab { get; set; } = "overview";

    /// <summary>The Claude key the keyboard hook listens for (none in Wispr only).</summary>
    [JsonIgnore] public int ActiveClaudeKey => WisprOnly ? 0 : ClaudeKey;
    [JsonIgnore] public bool TextActionsActive => TextActionsEnabled && !WisprOnly;

    /// <summary>Changes the dictate key; if it was the Claude key, the two swap.</summary>
    public void SetDictateKey(int vk)
    {
        if (vk == ClaudeKey) ClaudeKey = DictateKey;
        DictateKey = vk;
    }
}

internal sealed class DictionaryFix
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Heard { get; set; } = "";
    public string Write { get; set; } = "";
}

internal sealed class QuickLink
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
}

internal static class Settings
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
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

    /// <summary>Reads the settings file again (the hook process uses this to see the current approval setting).</summary>
    public static SettingsData Reload() => Data = Load();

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

/// <summary>The Anthropic API key, encrypted with Windows DPAPI for this user only (never stored in plain text).</summary>
internal static class ApiKeyStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("local.atlas.windows/anthropic-api-key");

    public static string? Load()
    {
        var env = Environment.GetEnvironmentVariable("ATLAS_ANTHROPIC_API_KEY");
        if (!string.IsNullOrWhiteSpace(env)) return env.Trim();
        try
        {
            if (!File.Exists(Paths.KeyFile)) return null;
            var clear = ProtectedData.Unprotect(File.ReadAllBytes(Paths.KeyFile), Entropy, DataProtectionScope.CurrentUser);
            var key = Encoding.UTF8.GetString(clear).Trim();
            return key.Length == 0 ? null : key;
        }
        catch (Exception ex)
        {
            Log.Error("Couldn't read the saved API key", ex);
            return null;
        }
    }

    public static bool Save(string key)
    {
        try
        {
            var data = ProtectedData.Protect(Encoding.UTF8.GetBytes(key.Trim()), Entropy, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(Paths.KeyFile, data);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Couldn't save the API key", ex);
            return false;
        }
    }

    public static void Delete()
    {
        try { File.Delete(Paths.KeyFile); } catch { }
    }
}

internal static class ClaudeModels
{
    /// <summary>Sonnet 5.5: strong at computer use at half Opus's price (same default as Atlas for Mac).</summary>
    public const string Default = "claude-sonnet-5-5";
    public const string Haiku = "claude-haiku-5-5";
    public const string Opus = "claude-opus-5-5";
}

/// <summary>Virtual-key codes Atlas uses for its hold-to-talk keys.</summary>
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
