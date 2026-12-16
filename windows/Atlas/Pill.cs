using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using static Atlas.Native;

namespace Atlas;

/// <summary>
/// The lightweight dictation indicator: a small capsule at the bottom-center of the screen you're working
/// on, or (atTop) a black notch hanging from the top edge. A live waveform while listening, dots while
/// transcribing, a ✓ when your words are in. Click-through, never takes focus, hidden from screenshots,
/// and fully idle (no timers) when hidden.
/// </summary>
internal sealed class Pill
{
    private const int BarCount = 22;
    private const double Height = 38;

    private readonly OverlayWindow window;
    private readonly CapsuleBorder body;
    private readonly Border notch;
    private readonly Grid root;
    private readonly Func<bool> atTop;
    private bool shownAtTop;
    private readonly StackPanel row;
    private readonly Ellipse dot;
    private readonly StackPanel waveform;
    private readonly Rectangle[] bars = new Rectangle[BarCount];
    private readonly float[] levels = new float[BarCount];
    private readonly StackPanel dots;
    private readonly TextBlock icon;
    private readonly TextBlock text;
    private readonly DispatcherTimer dotTimer;
    private readonly DispatcherTimer hideTimer;
    private int dotStep;
    private bool visible;

    /// <param name="atTop">Asked each time the pill appears: true shows it as a notch at the top of the screen.</param>
    public Pill(Func<bool>? atTop = null)
    {
        this.atTop = atTop ?? (() => false);
        dot = new Ellipse { Width = 8, Height = 8, Fill = Theme.Red, VerticalAlignment = VerticalAlignment.Center };
        waveform = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Height = 22 };
        for (int i = 0; i < BarCount; i++)
        {
            bars[i] = new Rectangle { Width = 3, Height = 3, RadiusX = 1.5, RadiusY = 1.5, Fill = Brushes.White, Margin = new Thickness(1, 0, 1, 0), VerticalAlignment = VerticalAlignment.Center };
            waveform.Children.Add(bars[i]);
        }
        dots = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < 3; i++)
            dots.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = Brushes.White, Margin = new Thickness(3, 0, 3, 0), Opacity = 0.35 });
        icon = Ui.Icon("", 13, Theme.Good);
        icon.VerticalAlignment = VerticalAlignment.Center;
        text = Ui.Text("", 12.5, Theme.Text, FontWeights.Medium);
        text.VerticalAlignment = VerticalAlignment.Center;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.MaxWidth = 420;

        row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        body = new CapsuleBorder
        {
            Background = new SolidColorBrush(Color.FromArgb(0xF0, 0x0A, 0x0A, 0x0A)),
            BorderBrush = Theme.Hairline,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16, 0, 16, 0),
            Height = Height,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Child = row,
        };
        notch = new Border
        {
            Background = Brushes.Black,
            CornerRadius = new CornerRadius(0, 0, 16, 16),
            Padding = new Thickness(18, 0, 18, 2),
            Height = Height,
            MinWidth = 180,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
        };
        root = new Grid { Children = { body } };
        window = new OverlayWindow(clickThrough: true)
        {
            Title = "Atlas dictation",
            Content = root,
            Opacity = 0,
        };

        dotTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
        dotTimer.Tick += (_, _) =>
        {
            dotStep = (dotStep + 1) % 3;
            for (int i = 0; i < 3; i++) dots.Children[i].Opacity = i == dotStep ? 1 : 0.35;
        };
        hideTimer = new DispatcherTimer();
        hideTimer.Tick += (_, _) => { hideTimer.Stop(); Hide(); };
    }

    // ── States ────────────────────────────────────────────────────────────

    public void Listening(string? hint)
    {
        ResetLevels();
        Set(dot, Spacer(10), waveform, hint == null ? null : Spacer(12), hint == null ? null : Label(hint, Theme.Secondary));
    }

    public void Transcribing() => Set(dots);

    public void Message(string message, bool isError = false, double seconds = 0)
    {
        icon.Text = isError ? "" : "";
        icon.Foreground = isError ? Theme.Orange : Theme.Secondary;
        Set(icon, Spacer(8), Label(message, isError ? Theme.Orange : Theme.Text));
        if (seconds > 0) HideAfter(seconds);
    }

    public void Done(string? message = null, double seconds = 0.7)
    {
        icon.Text = "";
        icon.Foreground = Theme.Good;
        if (message == null) Set(icon);
        else Set(icon, Spacer(8), Label(message, Theme.Text));
        HideAfter(seconds);
    }

    public void PushLevel(float level)
    {
        if (!visible) return;
        Array.Copy(levels, 1, levels, 0, levels.Length - 1);
        levels[^1] = level;
        for (int i = 0; i < BarCount; i++) bars[i].Height = 3 + Math.Min(1f, levels[i]) * 19;
    }

    public void Hide()
    {
        hideTimer.Stop();
        dotTimer.Stop();
        if (!visible) return;
        visible = false;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(140));
        fade.Completed += (_, _) => { if (!visible) window.Hide(); };
        window.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    // ── Plumbing ──────────────────────────────────────────────────────────

    private void ResetLevels()
    {
        Array.Clear(levels);
        foreach (var bar in bars) bar.Height = 3;
    }

    private static FrameworkElement Spacer(double width) => new Border { Width = width };

    private TextBlock Label(string message, Brush color)
    {
        text.Text = message;
        text.Foreground = color;
        return text;
    }

    private void Set(params FrameworkElement?[] parts)
    {
        hideTimer.Stop();
        row.Children.Clear();
        foreach (var part in parts)
            if (part != null) row.Children.Add(part);
        if (parts.Contains(dots)) { dotStep = 0; dotTimer.Start(); } else dotTimer.Stop();
        Show();
    }

    private void HideAfter(double seconds)
    {
        hideTimer.Stop();
        hideTimer.Interval = TimeSpan.FromSeconds(seconds);
        hideTimer.Start();
    }

    private void Show()
    {
        // The screen you're working on: the one with the focused window, else the one under the mouse.
        var fg = GetForegroundWindow();
        var monitor = fg != IntPtr.Zero ? Describe(MonitorFromWindow(fg, 2 /* MONITOR_DEFAULTTONEAREST */)) : Monitor(CursorPos());
        double s = monitor.Scale;
        int width = (int)(560 * s), height = (int)((Height + 4) * s);
        int x = monitor.Work.Left + (monitor.Work.Right - monitor.Work.Left - width) / 2;
        int y = monitor.Work.Bottom - height - (int)(28 * s);
        if (!visible)
        {
            // The style is picked when it appears, so a settings change applies from the next dictation.
            bool top = atTop();
            if (top != shownAtTop || root.Children.Count == 0)
            {
                shownAtTop = top;
                body.Child = null;
                notch.Child = null;
                root.Children.Clear();
                if (top) { notch.Child = row; root.Children.Add(notch); }
                else { body.Child = row; root.Children.Add(body); }
            }
        }
        if (shownAtTop)
        {
            // Hang from the top edge of the screen, centered (over a taskbar at the top, too).
            x = monitor.Bounds.Left + (monitor.Bounds.Right - monitor.Bounds.Left - width) / 2;
            y = monitor.Bounds.Top;
        }
        if (!visible)
        {
            window.Show();
            window.Place(x, y, width, height);
            visible = true;
            window.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(110)));
        }
        else window.Place(x, y, width, height);
    }
}
