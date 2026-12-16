using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace Atlas;

internal static class Program
{
    private const string InstanceMutexName = @"Local\AtlasDictate.Windows.App";
    private const string ShowEventName = @"Local\AtlasDictate.Windows.Show";
    public static string Version => typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
    public const string ProductName = "Atlas Dictate";
    public const bool IsDictateApp = true;
    public static void SetWisprOnly(bool on) { } // Atlas Dictate is always dictation only.

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length >= 1 && args[0] == "--transcribe") return TranscribeFile(args.Skip(1).FirstOrDefault());
        if (args.Length >= 1 && args[0] == "--selftest") return SelfTest.Run();

        using var instance = new Mutex(true, InstanceMutexName, out bool first);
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

        Log.Info($"Atlas Dictate {Version} starting");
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

        using var tray = new Tray(ShowWindow, () => app.Shutdown());
        controller.Start();
        Startup.Sync();

        // A second launch (or clicking the shortcut again) opens the window.
        var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        var listener = new Thread(() =>
        {
            while (showEvent.WaitOne()) app.Dispatcher.BeginInvoke(ShowWindow);
        }) { IsBackground = true, Name = "Atlas Dictate show listener" };
        listener.Start();

        if (!args.Contains("--background")) app.Dispatcher.BeginInvoke(ShowWindow);
        app.Run();
        controller.Stop();
        Log.Info("Atlas Dictate quit");
        return 0;
    }

    /// <summary>Test/diagnostic: transcribe a WAV file with the on-device model and print the text.</summary>
    private static int TranscribeFile(string? path)
    {
        Native.AttachConsole(-1);
        if (path == null || !File.Exists(path))
        {
            Console.Error.WriteLine("usage: AtlasDictate.exe --transcribe file.wav");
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

/// <summary>The tray icon: open settings, quit.</summary>
internal sealed class Tray : IDisposable
{
    private readonly System.Windows.Forms.NotifyIcon icon;

    public Tray(Action open, Action quit)
    {
        System.Drawing.Icon? appIcon = null;
        try
        {
            var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/Atlas.ico"))?.Stream;
            if (stream != null) appIcon = new System.Drawing.Icon(stream, System.Windows.Forms.SystemInformation.SmallIconSize);
        }
        catch (Exception ex) { Log.Error("Tray icon", ex); }
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Open Atlas Dictate", null, (_, _) => open());
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Quit Atlas Dictate", null, (_, _) => quit());
        icon = new System.Windows.Forms.NotifyIcon
        {
            Icon = appIcon ?? System.Drawing.SystemIcons.Application,
            Text = $"Atlas Dictate · hold {Keys.Name(Settings.Data.DictateKey)} to talk",
            ContextMenuStrip = menu,
            Visible = true,
        };
        icon.MouseClick += (_, e) => { if (e.Button == System.Windows.Forms.MouseButtons.Left) open(); };
        Settings.Changed += () => icon.Text = $"Atlas Dictate · hold {Keys.Name(Settings.Data.DictateKey)} to talk";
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
    private const string ValueName = "Atlas Dictate";

    public static void Sync()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key == null) return;
            if (Settings.Data.LaunchAtLogin && Environment.ProcessPath is { } exe) key.SetValue(ValueName, $"\"{exe}\" --background");
            else if (key.GetValue(ValueName) != null) key.DeleteValue(ValueName);
        }
        catch (Exception ex) { Log.Error("Couldn't update launch at sign-in", ex); }
    }
}

/// <summary>Quick checks of the dictionary logic (run with --selftest; prints results to the console).</summary>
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
        Check("key name", Keys.Name(Keys.RControl), "Right Ctrl");
        Check("model shared with Atlas", Path.GetFileName(Path.GetDirectoryName(Transcriber.ModelDir)!), "models");
        Console.WriteLine(failures == 0 ? "All checks passed." : $"{failures} check(s) failed.");
        return failures == 0 ? 0 : 1;
    }
}
