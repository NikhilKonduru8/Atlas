using System.Runtime.InteropServices;
using System.Windows.Threading;
using static Atlas.Native;

namespace Atlas;

/// <summary>
/// System-wide push-to-talk using a low-level keyboard hook on its own thread (so a busy UI never
/// makes Windows drop the hook). It tells right modifiers from left ones and never blocks keys,
/// except the Text Actions shortcut (Ctrl+Shift+Space), which it consumes.
///
/// - Hold the dictate key (Right Ctrl by default; any key can be picked) → dictation
/// - Double-tap it → hands-free dictation; tap again to finish (or a separate hands-free key, if one is set)
/// - Hold dictate key + Claude key (Right Alt) → ask Claude (adding it mid-hold upgrades the recording)
/// - Esc (or the chosen cancel key) → cancel
/// </summary>
internal sealed class HotkeyMonitor : IDisposable
{
    public enum HoldState { None, Dictate, Agent }

    public event Action<HoldState, HoldState>? HoldChanged;
    public event Action? HeldKeyInterrupted;
    public event Action? Escape;
    public event Action? DoubleTap;
    public event Action? HandsFreeStop;
    public event Action? TextActionShortcut;

    public bool IsRunning { get; private set; }
    public bool IsHandsFree { get; private set; }

    private readonly Dispatcher ui;
    private Thread? thread;
    private uint threadId;
    private IntPtr hook;
    private LowLevelProc? proc; // kept alive for the hook's lifetime

    // Modifier state, tracked from key events (hook thread only).
    private readonly HashSet<uint> down = [];
    private HoldState holdState = HoldState.None;
    private bool swallowUntilRelease;
    private DateTime pressStartedAt = DateTime.MinValue;
    private DateTime lastTapEndedAt = DateTime.MinValue;
    private bool textActionPending;
    private bool swallowSpaceUp;

    private static readonly TimeSpan MaxTapDuration = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan MaxGapBetweenTaps = TimeSpan.FromMilliseconds(450);

    private static readonly uint[] ModifierKeys = [0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0x5B, 0x5C];

    // Picking a shortcut: the next key pressed is reported instead of acting (hook thread reads, UI thread sets).
    private volatile Action<int>? capture;
    private uint captureVk;
    private bool handsFreeKeyDown;

    public HotkeyMonitor(Dispatcher ui) => this.ui = ui;

    /// <summary>The next key pressed (any key) goes to <paramref name="onKey"/> on the UI thread, and nothing else sees it.</summary>
    public void CaptureNextKey(Action<int> onKey)
    {
        captureVk = 0;
        capture = onKey;
    }

    public void CancelCapture() => capture = null;

    public void EndHandsFree() => IsHandsFree = false;

    public bool Start()
    {
        if (IsRunning) return true;
        var ready = new ManualResetEventSlim();
        thread = new Thread(() =>
        {
            threadId = GetCurrentThreadId();
            proc = Callback;
            hook = SetWindowsHookEx(WH_KEYBOARD_LL, proc, GetModuleHandle(null), 0);
            IsRunning = hook != IntPtr.Zero;
            if (!IsRunning) Log.Error($"Keyboard hook failed: {Marshal.GetLastWin32Error()}");
            ready.Set();
            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0) { }
            if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
        })
        { IsBackground = true, Name = "Atlas keyboard hook", Priority = ThreadPriority.Highest };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait(3000);
        return IsRunning;
    }

    public void Dispose()
    {
        if (threadId != 0) PostThreadMessage(threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
    }

    private void Post(Action action) => ui.BeginInvoke(action);

    private IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            try
            {
                var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                if (Handle(info, (int)wParam)) return 1; // consumed
            }
            catch (Exception ex) { Log.Error("Hotkey hook", ex); }
        }
        return CallNextHookEx(hook, nCode, wParam, lParam);
    }

    /// <returns>true to consume the key.</returns>
    private bool Handle(KBDLLHOOKSTRUCT info, int message)
    {
        // Ignore what Atlas types itself (paste, agent typing).
        if (info.dwExtraInfo == AtlasInputTag) return false;
        bool isDown = message is WM_KEYDOWN or WM_SYSKEYDOWN;
        uint vk = info.vkCode;

        // AltGr layouts send a fake Left Ctrl along with Right Alt: ignore it.
        if (vk == 0xA2 && info.scanCode == 0x21D) return false;

        // Generic modifier codes can arrive from some keyboards; map to left/right by the extended flag.
        if (vk == 0x11) vk = (info.flags & LLKHF_EXTENDED) != 0 ? 0xA3u : 0xA2u;
        if (vk == 0x12) vk = (info.flags & LLKHF_EXTENDED) != 0 ? 0xA5u : 0xA4u;
        if (vk == 0x10) vk = info.scanCode == 0x36 ? 0xA1u : 0xA0u;

        // Picking a shortcut in settings: report the key, swallow its press and release.
        if (capture is { } onKey)
        {
            if (isDown)
            {
                if (captureVk == 0)
                {
                    captureVk = vk;
                    Post(() => onKey((int)vk));
                }
            }
            else
            {
                if (ModifierKeys.Contains(vk)) { down.Remove(vk); swallowed.Remove(vk); }
                if (vk == captureVk) capture = null;
            }
            return true;
        }

        // A separate hands-free key: press to start, press again to finish. Apps never see it.
        int handsFreeKey = Settings.Data.HandsFreeKey;
        if (handsFreeKey != 0 && vk == handsFreeKey)
        {
            if (isDown && !handsFreeKeyDown)
            {
                handsFreeKeyDown = true;
                if (IsHandsFree)
                {
                    IsHandsFree = false;
                    Post(() => HandsFreeStop?.Invoke());
                }
                else if (holdState == HoldState.None)
                {
                    IsHandsFree = true;
                    Post(() => DoubleTap?.Invoke());
                }
            }
            else if (!isDown) handsFreeKeyDown = false;
            return true;
        }

        // A dictate (or Claude) key that isn't a modifier (F8, Caps Lock, Pause…): held like one, and
        // swallowed so it doesn't type or toggle anything while you talk.
        if (!ModifierKeys.Contains(vk) && IsHoldKey((int)vk))
        {
            bool changedOther = isDown ? down.Add(vk) : down.Remove(vk);
            if (changedOther) UpdateHoldState();
            return true;
        }

        if (ModifierKeys.Contains(vk))
        {
            // Alt / Win used as a hold key is swallowed (apps never see it) when it's pressed as part of
            // Atlas's chord: otherwise releasing it opens menus / keytips (Notepad, Office…) or the Start menu,
            // which would then eat whatever Claude types next.
            bool swallow;
            if (isDown)
            {
                swallow = swallowed.Contains(vk) || (IsMenuLikeKey(vk) && ShouldSwallow(vk));
                if (swallow) swallowed.Add(vk);
            }
            else swallow = swallowed.Remove(vk);
            bool changed = isDown ? down.Add(vk) : down.Remove(vk);
            if (isDown && changed && vk == Settings.Data.CancelKey) Post(() => Escape?.Invoke());
            if (isDown && changed && (vk == 0xA4 || vk == 0xA5) && IsHoldKey((int)vk))
                Post(Input.MaskAltMenu); // a lone Alt release would otherwise open the app's menu bar
            if (changed)
            {
                UpdateHoldState();
                UpdateTextActionChord();
            }
            return swallow;
        }

        // Ctrl+Shift+Space → Text Actions (fires when the modifiers are released, so Atlas can copy cleanly).
        if (vk == 0x20)
        {
            if (isDown && Settings.Data.TextActionsActive && IsTextActionChordHeld())
            {
                textActionPending = true;
                swallowSpaceUp = true;
                return true;
            }
            if (!isDown && swallowSpaceUp)
            {
                swallowSpaceUp = false;
                return true;
            }
        }

        if (isDown)
        {
            if (vk == Settings.Data.CancelKey) Post(() => Escape?.Invoke());
            else if (holdState != HoldState.None)
            {
                // A real key pressed while holding (Ctrl+C with the right hand…): a shortcut, not push-to-talk.
                lastTapEndedAt = DateTime.MinValue;
                SetHoldState(HoldState.None, interrupted: true);
            }
        }
        return false;
    }

    private static bool IsHoldKey(int vk) => vk == Settings.Data.DictateKey || vk == Settings.Data.ActiveClaudeKey;

    private static bool IsMenuLikeKey(uint vk) => vk is 0xA4 or 0xA5 or 0x5B or 0x5C;

    /// <summary>Keys currently being hidden from apps (their key-up is hidden too).</summary>
    private readonly HashSet<uint> swallowed = [];

    private bool ShouldSwallow(uint vk)
    {
        int dictate = Settings.Data.DictateKey, claude = Settings.Data.ActiveClaudeKey;
        // The Claude key while the dictate key is held (the Claude chord), or an Alt/Win dictate key on its own.
        if (vk == claude && down.Contains((uint)dictate) && down.All(k => k == dictate)) return true;
        if (vk == dictate && down.Count == 0) return true;
        return false;
    }

    private bool IsTextActionChordHeld()
    {
        bool ctrl = down.Contains(0xA2) || down.Contains(0xA3);
        bool shift = down.Contains(0xA0) || down.Contains(0xA1);
        bool other = down.Contains(0xA4) || down.Contains(0xA5) || down.Contains(0x5B) || down.Contains(0x5C);
        return ctrl && shift && !other;
    }

    private void UpdateTextActionChord()
    {
        if (!textActionPending) return;
        bool ctrl = down.Contains(0xA2) || down.Contains(0xA3);
        bool shift = down.Contains(0xA0) || down.Contains(0xA1);
        if (!ctrl && !shift)
        {
            textActionPending = false;
            Post(() => TextActionShortcut?.Invoke());
        }
    }

    private void UpdateHoldState()
    {
        uint dictateKey = (uint)Settings.Data.DictateKey, claudeKey = (uint)Settings.Data.ActiveClaudeKey;
        bool primary = down.Contains(dictateKey);
        bool secondary = down.Contains(claudeKey);
        bool otherModifiers = down.Any(k => k != dictateKey && k != claudeKey);

        // Dictate key alone → dictate. Dictate + Claude key → Claude (adding it mid-hold upgrades).
        // Once in Claude mode, stay there until both keys are released, in whatever order.
        HoldState desired;
        if (otherModifiers) desired = HoldState.None;
        else if (primary && secondary) desired = HoldState.Agent;
        else if (holdState == HoldState.Agent && (primary || secondary)) desired = HoldState.Agent;
        else if (primary) desired = HoldState.Dictate;
        else desired = HoldState.None;

        // Dropping to none while a hold key is still down means another modifier joined
        // (e.g. Ctrl+Shift+Esc): that's a shortcut, so cancel rather than transcribe.
        bool holdKeyStillDown = primary || (holdState == HoldState.Agent && secondary);
        if (holdState != HoldState.None && desired == HoldState.None && holdKeyStillDown)
        {
            lastTapEndedAt = DateTime.MinValue;
            SetHoldState(HoldState.None, interrupted: true);
            return;
        }
        SetHoldState(desired, interrupted: false);
    }

    private void SetHoldState(HoldState next, bool interrupted)
    {
        if (next == holdState) return;
        var previous = holdState;
        holdState = next;

        if (interrupted)
        {
            if (!swallowUntilRelease) Post(() => HeldKeyInterrupted?.Invoke());
            swallowUntilRelease = false;
            return;
        }

        // While hands-free is on, the next press of the dictate key finishes it.
        if (previous == HoldState.None && IsHandsFree)
        {
            swallowUntilRelease = true;
            if (next == HoldState.Dictate)
            {
                IsHandsFree = false;
                Post(() => HandsFreeStop?.Invoke());
            }
            return;
        }
        if (swallowUntilRelease)
        {
            if (next == HoldState.None) swallowUntilRelease = false;
            return;
        }

        if (previous == HoldState.None) pressStartedAt = DateTime.UtcNow;
        Post(() => HoldChanged?.Invoke(previous, next));

        // A quick dictate tap released: is it the second tap of a double-tap?
        if (previous == HoldState.Dictate && next == HoldState.None)
        {
            var now = DateTime.UtcNow;
            if (now - pressStartedAt <= MaxTapDuration)
            {
                // Double-tap starts hands-free unless a separate hands-free key is set.
                if (Settings.Data.HandsFreeKey == 0 && now - lastTapEndedAt <= MaxGapBetweenTaps)
                {
                    lastTapEndedAt = DateTime.MinValue;
                    IsHandsFree = true;
                    Post(() => DoubleTap?.Invoke());
                }
                else lastTapEndedAt = now;
            }
            else lastTapEndedAt = DateTime.MinValue;
        }
    }
}
