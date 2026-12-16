using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Atlas;

internal static class Program
{
    private static readonly string ShowEventName = @"Local\Atlas.Windows.Show" + Paths.InstanceSuffix;
    public static string Version => typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "0.4.0";
    public const string ProductName = "Atlas";
    public const bool IsDictateApp = false;
    private const string RestartFlag = "--restart-from";

    /// <summary>
    /// Switches Wispr-only mode and restarts Atlas, so the parts that are off are never created in the new
    /// process (nothing left idling in memory).
    /// </summary>
    public static void SetWisprOnly(bool on)
    {
        if (Settings.Data.WisprOnly == on) return;
        Settings.Update(s => s.WisprOnly = on);
        Log.Info($"Wispr only {(on ? "on" : "off")}: restarting");
        try
        {
            if (Environment.ProcessPath is { } exe)
                Process.Start(new ProcessStartInfo(exe, $"{RestartFlag} {Environment.ProcessId}") { UseShellExecute = false });
        }
        catch (Exception ex) { Log.Error("Couldn't restart Atlas", ex); }
        Application.Current.Shutdown();
    }

    /// <summary>After a mode switch, wait for the old Atlas to finish quitting so this one can take over.</summary>
    private static void WaitForPreviousInstance(string[] args)
    {
        int i = Array.IndexOf(args, RestartFlag);
        if (i < 0 || i + 1 >= args.Length || !int.TryParse(args[i + 1], out var pid)) return;
        try { using var old = Process.GetProcessById(pid); old.WaitForExit(15000); } catch { }
    }

    /// <summary>Claude Code pipes a JSON event with "hook_event_name" on stdin; a normal launch has no stdin.</summary>
    private static (string Kind, string Input)? ReadHookInput()
    {
        try
        {
            if (!Console.IsInputRedirected) return null;
            var read = Task.Run(() => new StreamReader(Console.OpenStandardInput(), System.Text.Encoding.UTF8).ReadToEnd());
            if (!read.Wait(TimeSpan.FromSeconds(2))) return null;
            var input = read.Result;
            var name = System.Text.Json.Nodes.JsonNode.Parse(input)?["hook_event_name"]?.GetValue<string>();
            return ClaudeCodeMonitor.KindForEvent(name) is { } kind ? (kind, input) : null;
        }
        catch { return null; }
    }

    [STAThread]
    public static int Main(string[] args)
    {
        // Claude Code hook: must be fast and never show UI.
        if (args.Length >= 2 && args[0] == ClaudeCodeMonitor.HookFlag) return HookRunner.Run(args[1]);
        if (args.Length >= 1 && args[0] == "--transcribe") return TranscribeFile(args.Skip(1).FirstOrDefault());
        if (args.Length >= 1 && args[0] == "--selftest") return SelfTest.Run();
        // A Claude Code version that ignores the hook's "args" starts Atlas with none: recognize the hook from stdin.
        if (args.Length == 0 && ReadHookInput() is { } hook) return HookRunner.Run(hook.Kind, hook.Input);

        WaitForPreviousInstance(args);
        using var instance = new Mutex(true, ClaudeCodeMonitor.InstanceMutexName, out bool first);
        if (!first)
        {
            // Already running: bring its window up instead.
            try { using var show = EventWaitHandle.OpenExisting(ShowEventName); show.Set(); } catch { }
            return 0;
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) =>
        {
            Log.Error("Unhandled UI exception", e.Exception);
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("Unhandled exception", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Error("Unobserved task exception", e.Exception); e.SetObserved(); };

        Log.Info($"Atlas {Version} starting{(Settings.Data.WisprOnly ? " (Wispr only)" : "")}");
        if (Settings.Data.WisprOnly) return RunWisprOnly(app, args);
        var controller = new AppController(app.Dispatcher);
        SettingsWindow? window = null;
        void ShowWindow()
        {
            if (window == null)
            {
                window = new SettingsWindow(controller);
                window.Closed += (_, _) => window = null;
                window.Show();
            }
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
        }

        using var tray = new Tray(ShowWindow, controller.ResetConversation, () => app.Shutdown());
        controller.Start();
        Startup.Sync();

        // A second launch (or clicking the shortcut again) opens the window.
        var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        var listener = new Thread(() =>
        {
            while (showEvent.WaitOne()) app.Dispatcher.BeginInvoke(ShowWindow);
        }) { IsBackground = true, Name = "Atlas show listener" };
        listener.Start();

        if (!args.Contains("--background")) app.Dispatcher.BeginInvoke(ShowWindow);
        app.Run();
        controller.Stop();
        Log.Info("Atlas quit");
        return 0;
    }

    /// <summary>
    /// Wispr only: just the keyboard hook, microphone, on-device model, the small listening pill and the
    /// dictation window. The island, Claude, Claude Code Notch, Shelf and Text Actions are never created.
    /// </summary>
    private static int RunWisprOnly(Application app, string[] args)
    {
        var controller = new DictateController(app.Dispatcher);
        DictateWindow? window = null;
        void ShowWindow()
        {
            if (window == null)
            {
                window = new DictateWindow(controller);
                window.Closed += (_, _) => window = null;
                window.Show();
            }
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
        }

        using var tray = new Tray(ShowWindow, null, () => app.Shutdown());
        controller.Start();
        Startup.Sync();

        var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        var listener = new Thread(() =>
        {
            while (showEvent.WaitOne()) app.Dispatcher.BeginInvoke(ShowWindow);
        }) { IsBackground = true, Name = "Atlas show listener" };
        listener.Start();

        if (!args.Contains("--background")) app.Dispatcher.BeginInvoke(ShowWindow);
        app.Run();
        controller.Stop();
        Log.Info("Atlas quit");
        return 0;
    }

    /// <summary>Test/diagnostic: transcribe a WAV file with the on-device model and print the text.</summary>
    private static int TranscribeFile(string? path)
    {
        Native.AttachConsole(-1);
        if (path == null || !File.Exists(path))
        {
            Console.Error.WriteLine("usage: Atlas.exe --transcribe file.wav");
            return 2;
        }
        using var transcriber = new Transcriber();
        var seconds = transcriber.Load(p => Console.Error.WriteLine(p)).GetAwaiter().GetResult();
        var samples = Transcriber.ReadWav(path);
        var watch = Stopwatch.StartNew();
        var text = transcriber.Transcribe(samples).GetAwaiter().GetResult();
        Console.Error.WriteLine($"[model loaded in {seconds:0.0}s, {samples.Length / 16000.0:0.0}s of audio transcribed in {watch.Elapsed.TotalSeconds:0.00}s]");
        Console.WriteLine(PersonalDictionary.Apply(text));
        return 0;
    }
}

/// <summary>The tray icon (Windows' equivalent of the Mac menu bar item).</summary>
internal sealed class Tray : IDisposable
{
    private readonly System.Windows.Forms.NotifyIcon icon;

    public Tray(Action open, Action? startFresh, Action quit)
    {
        System.Drawing.Icon? appIcon = null;
        try
        {
            var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/Atlas.ico"))?.Stream;
            if (stream != null) appIcon = new System.Drawing.Icon(stream, System.Windows.Forms.SystemInformation.SmallIconSize);
        }
        catch (Exception ex) { Log.Error("Tray icon", ex); }
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Open Atlas", null, (_, _) => open());
        if (startFresh != null) menu.Items.Add("Start a fresh Claude conversation", null, (_, _) => startFresh());
        var wisprOnly = new System.Windows.Forms.ToolStripMenuItem("Wispr only (just dictation)") { Checked = Settings.Data.WisprOnly };
        wisprOnly.Click += (_, _) => Program.SetWisprOnly(!Settings.Data.WisprOnly);
        menu.Items.Add(wisprOnly);
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Quit Atlas", null, (_, _) => quit());
        icon = new System.Windows.Forms.NotifyIcon
        {
            Icon = appIcon ?? System.Drawing.SystemIcons.Application,
            Text = Settings.Data.WisprOnly ? "Atlas · Wispr only" : "Atlas",
            ContextMenuStrip = menu,
            Visible = true,
        };
        icon.MouseClick += (_, e) => { if (e.Button == System.Windows.Forms.MouseButtons.Left) open(); };
    }

    public void Dispose()
    {
        icon.Visible = false;
        icon.Dispose();
    }
}

/// <summary>Launch at sign-in, via the current user's Run key (no admin needed).</summary>
internal static class Startup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static void Sync()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key == null) return;
            if (Settings.Data.LaunchAtLogin && Environment.ProcessPath is { } exe) key.SetValue("Atlas", $"\"{exe}\" --background");
            else if (key.GetValue("Atlas") != null) key.DeleteValue("Atlas");
        }
        catch (Exception ex) { Log.Error("Couldn't update launch at sign-in", ex); }
    }
}

/// <summary>Quick checks of the pure logic (run with --selftest; prints results to the console).</summary>
internal static class SelfTest
{
    public static int Run()
    {
        Native.AttachConsole(-1);
        int failures = 0;
        void Check(string name, string actual, string expected)
        {
            bool ok = actual == expected;
            if (!ok) failures++;
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}: \"{actual}\"{(ok ? "" : $" (expected \"{expected}\")")}");
        }
        string[] words = ["Atlas", "Supabase", "LMAO", "Parakeet"];
        (string, string)[] fixes = [("clod", "Claude"), ("open ai", "OpenAI")];
        Check("typo", DictionaryCorrector.Correct("open atlass now", words, []), "open Atlas now");
        Check("sound-alike", DictionaryCorrector.Correct("deploy to super bass today", words, []), "deploy to Supabase today");
        Check("spelled", DictionaryCorrector.Correct("that was L M A O.", words, []), "that was LMAO.");
        Check("punctuation kept", DictionaryCorrector.Correct("try parakeat, please", words, []), "try Parakeet, please");
        Check("fix", DictionaryCorrector.Correct("ask clod about Open AI", words, fixes), "ask Claude about OpenAI");
        Check("no false hit", DictionaryCorrector.Correct("the cat sat on the mat", words, fixes), "the cat sat on the mat");
        Check("svg sanitize", VisualPanel.SanitizedSvg("x<svg onload=\"alert(1)\"><script>bad()</script><circle r=\"2\"/></svg>y") ?? "null", "<svg><circle r=\"2\"/></svg>");
        Check("combo label", ClaudeAgent.PrettyCombo("ctrl+shift+t"), "Ctrl+Shift+T");
        Check("link title", Shelf.DefaultLinkTitle("https://www.linkedin.com/in/someone"), "Linkedin");
        Check("describe", ClaudeCodeMonitor.Describe("Edit", System.Text.Json.Nodes.JsonNode.Parse("{\"file_path\":\"C:\\\\src\\\\App.cs\"}") as System.Text.Json.Nodes.JsonObject), "Editing App.cs");
        var (mods, key) = Input.ParseCombo("ctrl+shift+t");
        Check("parse combo", $"{string.Join(",", mods.Select(m => m.ToString("X")))}:{key:X}", "A2,A0:54");
        var frame = VisualPanel.BestFrame(new Native.MonitorInfo(IntPtr.Zero, new Native.RECT { Right = 1920, Bottom = 1080 }, new Native.RECT { Right = 1920, Bottom = 1040 }, 1, true),
            new Native.RECT { Left = 100, Top = 200, Right = 900, Bottom = 600 }, new Native.POINT(500, 400), null);
        Check("card beside problem", $"{frame.Left},{frame.Top},{frame.Width}x{frame.Height}", "924,230,640x340");
        Console.WriteLine(failures == 0 ? "All checks passed." : $"{failures} check(s) failed.");
        return failures == 0 ? 0 : 1;
    }
}
