# Atlas: working notes

Read this first when picking the project up on a new computer. User-facing docs are in `README.md` (Mac) and `windows/README.md`.

## What's here

| Path | What | Builds on |
|---|---|---|
| `Sources/Atlas` | Atlas for Mac (Swift): notch, dictation, Claude computer use, Claude Code Notch, shelf, text actions | Mac only |
| `Sources/AtlasDictate` | Atlas Dictate for Mac: dictation only | Mac only |
| `windows/Atlas` | Atlas for Windows (C#, .NET 10, WPF) | Windows |
| `windows/AtlasDictate` | Atlas Dictate for Windows. Links shared files from `windows/Atlas` (see its `.csproj`), so a change there can affect both apps | Windows |
| `.github/workflows/macos-app.yml` | Builds both Mac apps (zip and dmg) | GitHub |

Current versions: Windows Atlas 0.4.1, Atlas Dictate 1.0.1 (Windows) and 1.0.0 (Mac), Mac Atlas 0.3.0. Release: `v0.4.1`.

## Set up a new computer

**Windows**

```powershell
git clone https://github.com/NikhilKonduru8/Atlas.git
cd Atlas\windows
powershell -ExecutionPolicy Bypass -File .\build.ps1     # needs the .NET 10 SDK
powershell -ExecutionPolicy Bypass -File .\install.ps1   # installs, adds shortcuts, starts Atlas
```

**Mac** (Apple Silicon, macOS 14+, Xcode with Swift 6.2+): `./build.sh --install`, or `bash build-dictate.sh` for Atlas Dictate.

**Not in the repo, on purpose** (it's public): API keys, personal settings, dictation history and the speech model. On a new computer, paste the API key in Atlas's window; the model downloads on first launch. Never commit a key, or a build that has one inside.

## Building and releasing

- Mac code can't be compiled on Windows. Push to a pull request and let the workflow compile it.
- Release: bump the versions (Windows: `<Version>` in both `.csproj` files and the fallback in each `Program.cs`; Mac: `Support/Info.plist` and `Support/AtlasDictate/Info.plist`), run `build.ps1`, then create the release with the exes named `Atlas-Windows.exe` and `AtlasDictate-Windows.exe`. Then run the workflow with `tag` set to attach the Mac files. The READMEs link to `releases/latest/download/<name>`, so keep the names.
- **Built-in-key build:** running the workflow with `friend_build` makes a Mac Atlas with a key inside, locked to Haiku 5.5. It needs two repository secrets: `ATLAS_FRIEND_API_KEY`, and `ATLAS_FRIEND_ARTIFACT_PASSWORD` (any long random string).
  - Anyone can download this repo's build artifacts, so the disk image is encrypted before upload.
  - Decrypt: `openssl enc -d -aes-256-cbc -pbkdf2 -iter 200000 -md sha256 -in Atlas-Friend.dmg.enc -out Atlas.dmg -pass file:<password file>`.
  - Afterwards delete the run and both secrets. Never attach this build to a release.
  - The key is only scrambled, so a determined person can extract it, and the Haiku lock is only in the app. Use a separate key with a spend limit.

## Testing on Windows

- `Atlas.exe --selftest` and `--transcribe file.wav` (16 kHz) work without opening a window. Same for `AtlasDictate.exe`.
- Debug builds need `DOTNET_ROOT` set if the SDK is per-user (`%LOCALAPPDATA%\Microsoft\dotnet`).
- Environment variables that keep tests away from real data:

| Variable | Effect |
|---|---|
| `ATLAS_DATA_DIR` | Use another data folder. In full Atlas this also lets a test copy run beside the installed one |
| `ATLAS_HOME` | Stand-in home folder, so tests never touch the real `~/.claude/settings.json` |
| `ATLAS_TEST_AUDIO` | A WAV file used instead of the microphone |
| `ATLAS_SHOW_IN_CAPTURE=1` | Overlays show up in screenshots (normally hidden) |
| `ATLAS_API_BASE_URL` | Send Claude requests to a mock server |

- Dictation pastes into whatever window has focus. In automated tests, check the focused window first, or use silent audio.
- The Claude desktop app redirects its own writes under `%LOCALAPPDATA%`. Run `install.ps1` from a normal terminal.

## Good to know

- **Windows Filter Keys:** holding Right Shift for 8 seconds turns it on; keys then beep and quick presses are ignored. This affects anyone who uses Right Shift as the dictate key.
- **Windows shortcuts:** Claude is the dictate key **plus** the Claude key held together (Right Ctrl + Right Alt by default), not the Claude key alone.
- **Claude plans:** Atlas needs an Anthropic API key. Anthropic doesn't allow third-party apps to offer claude.ai (Pro/Max) login without approval.

## Open items

- Pick-any-key: one report that pressing a key didn't set the shortcut. Filter Keys was on at the time and is the likely cause, but this wasn't confirmed or retested.
- Pick-any-key exists only on Windows, and only in Wispr-only mode and Atlas Dictate. Full Atlas on Windows and both Mac apps still use preset keys.
- Idea, not built: warn when Right Shift is chosen as the dictate key.
- The Mac Wispr-only mode, notch/pill choice, Atlas Dictate and built-in-key build compile on GitHub, but haven't been tried on a real Mac by us.
