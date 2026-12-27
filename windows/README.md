# Atlas for Windows

Dictation, Claude on your screen, Claude Code status, a clipboard shelf and text actions, at the top of your screen on Windows 10 and 11.

## Download

**[⬇ Download Atlas-Windows.exe](https://github.com/NikhilKonduru8/Atlas/releases/latest/download/Atlas-Windows.exe)** (one file, about 80 MB, nothing else to install). All versions are on the [Releases page](https://github.com/NikhilKonduru8/Atlas/releases).

1. Run `Atlas-Windows.exe`. You can keep it anywhere, for example in a `Programs` folder or on the Desktop.
2. Windows may show **"Windows protected your PC"** because the app isn't code-signed. Click **More info → Run anyway**.
3. In the Atlas window, paste your Anthropic API key (from [console.anthropic.com](https://console.anthropic.com)). It's encrypted for your Windows account and never leaves your PC except to call Claude.
4. The first launch downloads the on-device speech model (about 660 MB) once.

Atlas lives in the system tray. Closing the window keeps it running; quit from the tray icon. **General → Launch Atlas when I sign in** starts it with Windows.

### Only want dictation?

**[⬇ Download AtlasDictate-Windows.exe](https://github.com/NikhilKonduru8/Atlas/releases/latest/download/AtlasDictate-Windows.exe)**. It is the same Parakeet dictation and the same keys, with nothing else and no API key.

- Hold **Right Ctrl** and talk. Double-tap for hands-free. **Esc** cancels.
- A small pill at the bottom of the screen shows that it's listening.
- Its settings: dictate key, microphone, history, personal dictionary, and launch at sign-in.
- It can run next to Atlas and uses the same speech model download. If you keep both, give them different dictate keys.
- The source is in [`AtlasDictate/`](AtlasDictate).

## Shortcuts

| | |
|---|---|
| Hold **Right Ctrl** | Dictate. Your words are transcribed on your PC (NVIDIA Parakeet) and typed where your cursor is. |
| Double-tap **Right Ctrl** | Hands-free dictation; tap again to finish. |
| Hold **Right Ctrl + Right Alt** | Ask Claude. It sees the screen with the focused window, answers at the top of the screen, points at things, draws diagrams, or takes over mouse and keyboard to do the task. Hold again mid-task to redirect it. |
| **Ctrl + Shift + Space** | Text Actions on the selected text: Explain, Rewrite, Translate or ask anything, then Copy or Replace. |
| **Esc** | Stop whatever Atlas is doing. |
| Hover the top centre of the screen | The Shelf: your recent copies and parked files. |

The dictation and Claude keys can be changed to Right Ctrl, Right Alt or Right Shift in **Wispr**.

**Notch or pill.** Under **Wispr → Dictation indicator**, dictation can show in the island at the top (Notch) or as a small capsule at the bottom of the screen (Pill). Claude always uses the island.

**Wispr only.** If you only want dictation, turn on **Wispr only**. The switch is at the top of the Wispr page, and also in the tray menu.
- Atlas restarts with just the keyboard hook, the microphone and the on-device model.
- The island, Claude, Claude Code Notch, Shelf and Text Actions are never started, so they use no CPU or memory. Idle CPU drops about 8×.
- Most of Atlas's memory is the speech model itself, which dictation needs.
- Claude Code hooks return immediately in this mode.
- Turn the switch off to get everything back.

**Pick any key.** In Wispr-only mode and in Atlas Dictate, click any shortcut (Dictate, Hands-free, Cancel) and press the key you want: F-keys, Caps Lock, Pause, Insert, any modifier. Hands-free can be its own key (press to start, press again to finish) instead of a double-tap.

## Claude Code Notch

Turn it on in **Claude Code Notch**. Atlas adds hooks to `%USERPROFILE%\.claude\settings.json` next to any you already have (it keeps a backup and never edits yours). You then see a timer while Claude Code works, a "needs you" state with **Allow / Deny** for permission requests, and a ✓ with the time when it's done. Click to jump back to the session's window. The hooks run Atlas directly (no shell) and in the background, so Claude Code never waits on them, except while a permission prompt is showing.

## Where things are stored

Everything stays in `%LOCALAPPDATA%\Atlas`: settings, dictation history, the encrypted API key, the speech model and a log. Claude Code events go through `%USERPROFILE%\.atlas`. Atlas's overlays are hidden from screenshots and screen sharing.

## Build from source

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
cd windows\Atlas
dotnet run
```

Build both apps as single-file exes, run their checks, and install Atlas with shortcuts:

```powershell
cd windows
powershell -ExecutionPolicy Bypass -File .\build.ps1
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

Or package just Atlas by hand:

```powershell
cd windows\Atlas
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o ..\dist
```

`Atlas.exe --selftest` runs the built-in checks; `Atlas.exe --transcribe file.wav` transcribes a 16 kHz WAV file.

The code is C# / WPF: `AppController` (the state machine), `HotkeyMonitor` (low-level keyboard hook), `Speech` (NAudio + sherpa-onnx Parakeet), `ClaudeAgent` (Anthropic SDK, computer-use toolset), `AgentCursor` / `Island` / `Shelf` / `TextActions` / `VisualPanel` (overlays) and `ClaudeCodeMonitor` (hooks).
