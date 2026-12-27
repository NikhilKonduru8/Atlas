<p align="center">
  <img src="docs/icon.png" width="128" alt="Atlas icon">
</p>

<h1 align="center">Atlas</h1>

<p align="center">
  <b>Your Mac toolbox, living in the notch.</b> <b>Wispr</b>: on-device dictation into any app, plus a Claude-powered assistant that sees your screen, points at things, draws diagrams and drives your computer. <b>Claude Code Notch</b>: see when Claude Code is working or done, right in your notch.
</p>

<p align="center">
  macOS 14+ · Apple Silicon · Swift / SwiftUI · on-device Parakeet speech-to-text · Claude computer use
</p>

<p align="center">
  <b>Download:</b>
  <a href="https://github.com/NikhilKonduru8/Atlas/releases/latest/download/Atlas-macOS.zip">⬇ Mac (Apple Silicon)</a> ·
  <a href="https://github.com/NikhilKonduru8/Atlas/releases/latest/download/Atlas-Windows.exe">⬇ Windows 10/11</a> ·
  <a href="https://github.com/NikhilKonduru8/Atlas/releases">all releases</a>
  <br>
  <b>Just want dictation?</b> <a href="#atlas-dictate-dictation-only">Atlas Dictate</a>:
  <a href="https://github.com/NikhilKonduru8/Atlas/releases/latest/download/AtlasDictate-macOS.zip">⬇ Mac</a> ·
  <a href="https://github.com/NikhilKonduru8/Atlas/releases/latest/download/AtlasDictate-Windows.exe">⬇ Windows</a>
  <br>
  <a href="#install">Mac install steps</a> · <a href="windows/README.md">Windows guide</a>
</p>

---

## What it does

Atlas is a set of tools in one app, each with its own page in the Atlas window's sidebar.

### Wispr: dictation + Claude on your screen

| | |
|---|---|
| 🎙️ **Dictate anywhere** | Hold **Right ⌘**, talk, let go. Your words are transcribed **on-device** by NVIDIA Parakeet running on the Apple Neural Engine and pasted where your cursor is. It's free, works offline, and takes about 0.1 s to transcribe a sentence. |
| 🖐️ **Hands-free dictation** | **Double-tap Right ⌘** to keep talking without holding a key; tap again to finish. |
| ✨ **Ask Claude / have it do things** | Hold **Right ⌘ + Right ⌥** and ask: *"what's this error?"*, *"open Safari and find the best tacos in SF"*, *"where's the export button?"*. Claude sees a screenshot, answers in the notch, or takes over the mouse and keyboard to do it. |
| 👻 **Ghost cursor** | When Claude acts, its own glowing cursor flies out of the notch, glides along curved paths to each target, pulses on clicks, and labels every action (`⌘L`, `Type "…"`, `Scroll ↓`). Your real cursor stays yours. |
| ✋ **Interrupt & redirect** | Hold **Right ⌘ + Right ⌥** again mid-task. Claude stops instantly, listens, and continues the same task with your correction. **Esc** stops everything. |
| 📐 **Visual explanations** | Ask *"show me a diagram for this problem"* and a small card opens with a clean diagram and a 2–4 line explanation. It's placed beside the problem on screen, never on top of it, and remembers where you drag it. |
| ⚫ **The notch bubble** | A black bubble grows out of the MacBook notch: a live waveform while you talk, Claude's progress notes while it works, ✓ when done. |

### Claude Code Notch

| | |
|---|---|
| ⏱️ **Working** | A tiny orange Claude critter scurries in the notch next to a live timer while Claude Code runs. |
| ❗ **Needs you** | It turns to an orange **!** when Claude is waiting for your permission. |
| ✅ **Done** | A chime, a quick "Claude finished" flash, then a green ✓ with the total time. |
| 👆 **Click** | Jump straight back to the app the session is in (Terminal, the Claude app, your IDE). Hover for the project name. |

Turn it on in **Atlas → Claude Code Notch**. Atlas adds a few hooks to `~/.claude/settings.json` next to any you already have (it never edits those, and keeps a backup). The hooks just drop tiny event files in `~/.atlas/` for Atlas to read. Nothing is sent anywhere, and Claude's behavior doesn't change. Switching it off removes the hooks.

### More tools

| | |
|---|---|
| 📜 **Dictation history** | Wispr → History: search everything you've dictated, re-copy it, delete it. Stored only on your Mac; can be turned off. |
| 📖 **Personal dictionary** | Wispr → Dictionary: your words ("Supabase", names) are spelled your way, close misses are fixed ("atlass" → "Atlas"), plus exact "heard → write" fixes. |
| 💊 **Notch or pill** | Wispr → Dictation indicator: show dictation in the notch at the top, or as a small pill at the bottom of the screen. Claude always uses the notch. |
| 🎙️ **Wispr only** | One switch (Wispr page, or the menu bar / tray menu) turns Atlas into just on-device dictation. The notch, Claude, Claude Code Notch, Shelf and Text Actions are never started (Atlas restarts to switch), so nothing else idles in the background. Switch it off to get everything back. |
| 🗂️ **Notch shelf** | Hover the notch and it grows into a shelf: your last 20 copies, including screenshots and copied files (memory only, skips password-manager secrets), and files you've parked by dragging them toward the notch. Drag them back out anywhere. |
| 🔵 **Notch outline** | A thin light-blue outline around the notch shows Atlas is running. Static by design: Atlas idles at ~0.5% CPU and ~46 MB of memory. |
| ✍️ **Text actions** | Select text in any app, tap **⌥ Option + ⇧ Shift** → **Explain · Rewrite · Translate · Ask anything…**. Answers open in a card with your original beside the suggestion; ask follow-ups ("shorter", "why?"), and Replace your selection in one click. |
| 🔐 **Approve from the notch** | Claude Code permission requests drop down from the notch with **Allow / Deny**. Hover shows what Claude is doing right now, and the page shows how long it worked for you today. |

## How it works

```
Right ⌘ (hold)            Right ⌘ + Right ⌥ (hold)
      │                              │
      ▼                              ▼
 AVAudioEngine ──► 16 kHz mono ──► Parakeet (CoreML, Neural Engine) ──► text
      │                                                       │
      ▼                                                       ▼
 clipboard swap + ⌘V                         screenshot (ScreenCaptureKit) + text
 (paste into any app)                                         │
                                                              ▼
                                          Claude Messages API (computer-use toolset)
                                                              │
                         ┌────────────────────┬───────────────┴──────────┐
                         ▼                    ▼                          ▼
                  answer in notch     ghost cursor + CGEvent      show_visual → SVG card
                                      clicks / typing / keys
```

- **Speech-to-text:** [FluidAudio](https://github.com/FluidInference/FluidAudio) runs NVIDIA's Parakeet model as CoreML on the Neural Engine. The model downloads once (~600 MB), is warmed up at launch, and stays in memory.
- **Text insertion:** Atlas saves your clipboard, pastes the transcript with a layout-aware ⌘V, then restores the clipboard.
- **Claude:** the app calls the Messages API over raw HTTPS (there's no official Swift SDK) with the `computer_toolset_20260801` tool, plus two custom tools: `point_at` (fly the ghost cursor to something) and `show_visual` (draw an SVG diagram card). Prompt caching is on, and the screenshot is taken while your speech is still being transcribed.
- **Hotkeys:** a listen-only `CGEvent` tap reads device-level modifier bits to tell **right** ⌘/⌥ from left. Normal shortcuts like ⌘C never trigger it.

## Install

Requires macOS 14+ on Apple Silicon. On Windows, see the [Windows guide](windows/README.md).

### Download

1. Download **[Atlas-macOS.zip](https://github.com/NikhilKonduru8/Atlas/releases/latest/download/Atlas-macOS.zip)**, unzip it, and drag **Atlas.app** into **Applications**.
2. The download isn't notarized by Apple, so the first time macOS says it can't verify Atlas. Click **Done**, then open **System Settings → Privacy & Security**, scroll down and click **Open Anyway** next to Atlas. (Or run `xattr -dr com.apple.quarantine /Applications/Atlas.app` in Terminal.)
3. Open Atlas.

Downloaded builds are ad-hoc signed, so after installing a newer version macOS may ask for the permissions below again.

### Atlas Dictate (dictation only)

Atlas Dictate is a lighter app that does one thing: on-device Parakeet dictation into any app. It has no Claude, no notch, no shelf and no API key.

- **Same keys:** hold the dictate key (**Right ⌘** on Mac, **Right Ctrl** on Windows) and talk, double-tap for hands-free, **Esc** to cancel.
- While you talk, a small pill at the bottom of the screen shows a live waveform.
- **Settings:** dictate key, microphone (Windows), history, your personal dictionary, and launch at sign-in (Windows).

| | |
|---|---|
| **Mac** | Download **[AtlasDictate-macOS.zip](https://github.com/NikhilKonduru8/Atlas/releases/latest/download/AtlasDictate-macOS.zip)**, unzip, drag **Atlas Dictate.app** into Applications, and open it the same way as Atlas (**Open Anyway**, step 2 above). Then allow Microphone, Accessibility and Input Monitoring. Build from source with `./build-dictate.sh` (`--install` puts it in /Applications). |
| **Windows** | Download **[AtlasDictate-Windows.exe](https://github.com/NikhilKonduru8/Atlas/releases/latest/download/AtlasDictate-Windows.exe)** and run it (**More info → Run anyway** if SmartScreen asks). It lives in the tray. |

It shares the speech model with Atlas, so if you already have Atlas it starts without downloading anything.

### Build from source

Needs Xcode (Swift 6.2+).

```bash
git clone https://github.com/NikhilKonduru8/Atlas.git
cd Atlas
./build.sh --install
open /Applications/Atlas.app
```

The first launch downloads the speech model. Then:

1. **Paste your Anthropic API key** in the Atlas window. It's stored in your macOS Keychain, never in a file.
2. **Allow permissions** (the Atlas window shows which are missing):
   - **Microphone**, to hear you while you hold the key
   - **Accessibility**, to paste, click and type
   - **Input Monitoring**, to notice the right ⌘ / ⌥ shortcuts
   - **Screen Recording**, so Claude can see your screen when you ask

`build.sh` signs the app with your Apple Development certificate if you have one, so permissions survive rebuilds. Without one it ad-hoc signs.

## Choosing a model

Pick one in the Atlas window. Dictation is always free and local; only Claude requests cost anything.

| Model | Price (per M tokens, in / out) | Good for |
|---|---|---|
| Haiku 5.5 | $0.10 / $0.50 | Quick questions and pointing; cheapest by far |
| **Sonnet 5.5** (default) | $2 / $10 | Everyday computer use; the best balance |
| Opus 5.5 | $4 / $20 | Long, tricky multi-step tasks |

## Privacy & safety

- **Your voice stays on your Mac.** Dictation never touches the network, and the mic is only open while you hold the key.
- **Only "ask" requests go to Claude**, with one screenshot of the display you're on. Atlas's own windows are excluded from screenshots.
- **Your API key lives in the macOS Keychain.** It's never written to disk or committed.
- **Claude asks before anything irreversible** (sending, posting, buying, deleting), never enters passwords or payment details, and treats text on screen as data, not instructions.
- **Visual cards can only draw.** They're rendered by WebKit with JavaScript disabled and a no-network content security policy.
- **You can always stop it.** Esc stops everything, and Right ⌘ + Right ⌥ interrupts.

## Project layout

| File | What it does |
|---|---|
| `AppController.swift` | The state machine: hotkeys → mic → Parakeet → paste or Claude → UI |
| `HotkeyMonitor.swift` | Right-⌘ / right-⌥ detection, double-tap, interrupt handling |
| `AudioRecorder.swift` | Mic capture with a persistent 16 kHz converter |
| `Transcriber.swift` | FluidAudio / Parakeet loading, warm-up and transcription |
| `TextInserter.swift` | Clipboard-swap paste with clipboard restore |
| `ClaudeAgent.swift` | Claude agent loop, tools, prompts, interrupt-and-redirect |
| `AgentCursor.swift` | The ghost cursor (bezier flight, trail, click ripple, labels) |
| `NotchBubble.swift` | The notch UI |
| `VisualPanel.swift` | Diagram cards and placement that avoids the problem on screen |
| `ScreenCapture.swift` / `InputController.swift` / `Keyboard.swift` | Screenshots, CGEvent mouse/keyboard, layout-aware key codes |
| `SettingsView.swift` | The all-black Atlas window |

## Credits

- [FluidAudio](https://github.com/FluidInference/FluidAudio) (Apache-2.0) and NVIDIA Parakeet for fast on-device speech recognition
- Inspired by [Clicky](https://github.com/farzaa/clicky) by Farza (the cursor-buddy idea) and by on-device dictation apps like Spokenly
- Built with [Claude](https://www.anthropic.com/claude)

## License

[MIT](LICENSE)
