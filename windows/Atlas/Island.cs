using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using static Atlas.Native;

namespace Atlas;

internal enum IslandIcon { Waveform, Sparkles, Download }

/// <summary>What the island shows.</summary>
internal abstract record IslandPhase
{
    public sealed record Hidden : IslandPhase;
    public sealed record Listening(AppController.Mode Mode, string? Hint) : IslandPhase;
    public sealed record Working(IslandIcon Icon, string? Text) : IslandPhase;
    public sealed record Done(string? Text) : IslandPhase;
    public sealed record Error(string Text) : IslandPhase;
}

internal sealed record ClaudeStatus(ClaudeCodeMonitor.State State, string Project, DateTime StartedAt, DateTime? FinishedAt, int Count);

/// <summary>
/// The "notch" for Windows: a black island that grows down from the top-center of the primary screen
/// (Dynamic Island style). A live waveform while you talk, Claude's progress while it works, ✓ when done,
/// and Claude Code's status when a session is running. Click-through except the small Claude status strip.
/// </summary>
internal sealed class Island
{
    private const double CanvasWidth = 680, CanvasHeight = 300;
    private readonly OverlayWindow window;
    private readonly OverlayWindow hitWindow;
    private readonly Border pill;
    private readonly ContentControl body;
    private readonly DispatcherTimer clock;
    private int hideGeneration;
    private IslandPhase phase = new IslandPhase.Hidden();
    private ClaudeStatus? claude;
    private MonitorInfo monitor;

    // Waveform levels (last 28).
    private readonly float[] levels = new float[28];
    private readonly List<Rectangle> bars = [];

    public event Action? Clicked;
    public event Action<string[]>? FilesDropped;

    public Island()
    {
        body = new ContentControl { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        pill = new Border
        {
            Background = Brushes.Black,
            CornerRadius = new CornerRadius(0, 0, 18, 18),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Width = 0,
            Height = 0,
            Child = body,
            ClipToBounds = true,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, Theme.BlueColor.R, Theme.BlueColor.G, Theme.BlueColor.B)),
            BorderThickness = new Thickness(1, 0, 1, 1),
        };
        window = new OverlayWindow(clickThrough: true) { Content = new Grid { Children = { pill } }, Title = "Atlas island" };

        // A nearly invisible strip over the Claude status pill: click → jump to the session; drop files → shelf.
        var hit = new Border { Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), Cursor = System.Windows.Input.Cursors.Hand, AllowDrop = true };
        hit.MouseLeftButtonDown += (_, _) => Clicked?.Invoke();
        hit.Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files) FilesDropped?.Invoke(files);
        };
        hitWindow = new OverlayWindow(clickThrough: false) { Content = hit, Title = "Atlas island hit area", AllowDrop = true };

        for (int i = 0; i < levels.Length; i++)
            bars.Add(new Rectangle { Width = 3, RadiusX = 1.5, RadiusY = 1.5, Fill = Brushes.White, VerticalAlignment = VerticalAlignment.Center });

        clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        clock.Tick += (_, _) => { if (phase is IslandPhase.Hidden && claude != null) Render(animate: false); };

        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => window.Dispatcher.BeginInvoke(Reposition);
        Settings.Changed += () => window.Dispatcher.BeginInvoke(() => { if (phase is IslandPhase.Hidden) Render(animate: true); });
        Reposition();
        window.Show();
        Render(animate: false);
    }

    public IslandPhase Phase => phase;

    /// <summary>The island's area on screen (physical pixels), used to open the shelf on hover.</summary>
    public RECT Zone
    {
        get
        {
            double s = monitor.Scale;
            int w = (int)(Math.Max(pill.ActualWidth, 200) * s), h = (int)(Math.Max(pill.ActualHeight, 6) * s);
            int cx = (monitor.Bounds.Left + monitor.Bounds.Right) / 2;
            return new RECT { Left = cx - w / 2, Top = monitor.Bounds.Top, Right = cx + w / 2, Bottom = monitor.Bounds.Top + h };
        }
    }

    public MonitorInfo Monitor => monitor;

    public void Show(IslandPhase next)
    {
        hideGeneration++;
        phase = next;
        Render(animate: true);
    }

    public void Hide() => Show(new IslandPhase.Hidden());

    /// <summary>Shows a phase, then collapses back after a few seconds.</summary>
    public void Flash(IslandPhase next, double seconds)
    {
        Show(next);
        int generation = hideGeneration;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (generation == hideGeneration) Hide();
        };
        timer.Start();
    }

    public void SetClaudeStatus(ClaudeStatus? status)
    {
        claude = status;
        if (status != null) clock.Start(); else clock.Stop();
        if (phase is IslandPhase.Hidden) Render(animate: true);
        LayoutHitWindow();
    }

    public void PushLevel(float level)
    {
        Array.Copy(levels, 1, levels, 0, levels.Length - 1);
        levels[^1] = level;
        if (phase is IslandPhase.Listening) UpdateBars();
    }

    public void ResetLevels() => Array.Clear(levels);

    // ── Layout ────────────────────────────────────────────────────────────

    private void Reposition()
    {
        monitor = PrimaryMonitor();
        var b = monitor.Bounds;
        int w = (int)(CanvasWidth * monitor.Scale), h = (int)(CanvasHeight * monitor.Scale);
        window.Place((b.Left + b.Right) / 2 - w / 2, b.Top, w, h);
        LayoutHitWindow();
    }

    private void LayoutHitWindow()
    {
        bool show = claude != null && phase is IslandPhase.Hidden;
        if (!show)
        {
            if (hitWindow.IsVisible) hitWindow.Hide();
            return;
        }
        var z = ClaudePillSize();
        int w = (int)(z.Width * monitor.Scale), h = (int)(z.Height * monitor.Scale);
        int cx = (monitor.Bounds.Left + monitor.Bounds.Right) / 2;
        if (!hitWindow.IsVisible) hitWindow.Show();
        hitWindow.Place(cx - w / 2, monitor.Bounds.Top, w, h);
    }

    private static Size ClaudePillSize() => new(250, 30);

    private void Render(bool animate)
    {
        var (content, size) = Build();
        body.Content = content;
        Resize(size, animate);
        LayoutHitWindow();
    }

    private void Resize(Size size, bool animate)
    {
        if (!animate)
        {
            pill.BeginAnimation(FrameworkElement.WidthProperty, null);
            pill.BeginAnimation(FrameworkElement.HeightProperty, null);
            pill.Width = size.Width;
            pill.Height = size.Height;
            return;
        }
        var ease = new BackEase { Amplitude = 0.25, EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(size.Height > pill.ActualHeight ? 320 : 220);
        pill.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(size.Width, duration) { EasingFunction = ease });
        pill.BeginAnimation(FrameworkElement.HeightProperty, new DoubleAnimation(size.Height, duration) { EasingFunction = ease });
    }

    private (UIElement? Content, Size Size) Build()
    {
        switch (phase)
        {
            case IslandPhase.Listening l:
            {
                var row = new Grid { Margin = new Thickness(16, 0, 16, 0) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var icon = l.Mode == AppController.Mode.Agent
                    ? Ui.Icon("", 15, Theme.Blue)   // sparkle-ish ("lightbulb") for Claude
                    : Ui.Icon("", 15, Theme.Text);  // microphone
                row.Children.Add(icon);
                var wave = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) };
                foreach (var bar in bars)
                {
                    if (bar.Parent is Panel p) p.Children.Remove(bar);
                    bar.Margin = new Thickness(1.2, 0, 1.2, 0);
                    bar.Fill = l.Mode == AppController.Mode.Agent ? Theme.Blue : Brushes.White;
                    wave.Children.Add(bar);
                }
                Grid.SetColumn(wave, 1);
                row.Children.Add(wave);
                var label = Ui.Text(l.Hint ?? (l.Mode == AppController.Mode.Agent ? "Ask Claude" : "Listening"), 12, Theme.Secondary);
                label.VerticalAlignment = VerticalAlignment.Center;
                label.MaxWidth = 280;
                Grid.SetColumn(label, 2);
                row.Children.Add(label);
                UpdateBars();
                double width = l.Hint != null ? 520 : 330;
                return (row, new Size(width, 46));
            }

            case IslandPhase.Working w:
            {
                var row = new DockPanel { Margin = new Thickness(18, 10, 18, 12), LastChildFill = true };
                var spinner = Spinner(w.Icon);
                DockPanel.SetDock(spinner, Dock.Left);
                row.Children.Add(spinner);
                if (string.IsNullOrWhiteSpace(w.Text))
                    return (row, new Size(120, 44));
                var text = Ui.Text(Shorten(w.Text, 220), 12.5, Theme.Text, wrap: true);
                text.Margin = new Thickness(12, 0, 0, 0);
                text.MaxHeight = 58;
                text.TextTrimming = TextTrimming.CharacterEllipsis;
                text.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(text);
                return (row, SizeFor(w.Text, 220));
            }

            case IslandPhase.Done d:
            {
                var row = new DockPanel { Margin = new Thickness(18, 10, 18, 12) };
                var check = Ui.Icon("", 15, Theme.Good);
                DockPanel.SetDock(check, Dock.Left);
                row.Children.Add(check);
                if (string.IsNullOrWhiteSpace(d.Text)) return (row, new Size(110, 40));
                var text = Ui.Text(Shorten(d.Text, 600), 12.5, Theme.Text, wrap: true);
                text.Margin = new Thickness(12, 0, 0, 0);
                text.MaxHeight = 150;
                text.TextTrimming = TextTrimming.CharacterEllipsis;
                text.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(text);
                return (row, SizeFor(d.Text, 600));
            }

            case IslandPhase.Error e:
            {
                var row = new DockPanel { Margin = new Thickness(18, 10, 18, 12) };
                var bang = Ui.Icon("", 15, Theme.Orange);
                DockPanel.SetDock(bang, Dock.Left);
                row.Children.Add(bang);
                var text = Ui.Text(Shorten(e.Text, 300), 12.5, Theme.Text, wrap: true);
                text.Margin = new Thickness(12, 0, 0, 0);
                text.MaxHeight = 80;
                text.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(text);
                return (row, SizeFor(e.Text, 300));
            }

            default:
            {
                if (claude != null) return (ClaudePill(claude), ClaudePillSize());
                return Settings.Data.ShowIdleIndicator ? (null, new Size(64, 5)) : (null, new Size(0, 0));
            }
        }
    }

    private static string Shorten(string text, int max) => text.Length > max ? text[..max].TrimEnd() + "…" : text;

    /// <summary>Width/height for a text bubble: grows wider first, then taller.</summary>
    private static Size SizeFor(string text, int max)
    {
        int length = Math.Min(text.Length, max);
        double width = Math.Clamp(90 + length * 6.6, 220, 560);
        int perLine = (int)((width - 70) / 6.6);
        int lines = Math.Clamp((int)Math.Ceiling(length / (double)Math.Max(perLine, 1)), 1, 7);
        return new Size(width, 26 + lines * 19);
    }

    private static FrameworkElement Spinner(IslandIcon icon)
    {
        var host = new Grid { Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center };
        var arc = new Ellipse
        {
            Width = 18, Height = 18,
            StrokeThickness = 2,
            Stroke = new LinearGradientBrush(Theme.BlueColor, Color.FromArgb(0, Theme.BlueColor.R, Theme.BlueColor.G, Theme.BlueColor.B), 0),
            RenderTransformOrigin = new Point(0.5, 0.5),
        };
        var rotate = new RotateTransform();
        arc.RenderTransform = rotate;
        rotate.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = RepeatBehavior.Forever });
        host.Children.Add(arc);
        var glyph = icon switch { IslandIcon.Download => "", IslandIcon.Sparkles => "", _ => "" };
        host.Children.Add(new TextBlock { Text = glyph, FontFamily = Theme.Symbols, FontSize = 9, Foreground = Theme.Blue, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        return host;
    }

    private void UpdateBars()
    {
        for (int i = 0; i < bars.Count; i++)
            bars[i].Height = 3 + Math.Min(1, levels[i]) * 22;
    }

    private static FrameworkElement ClaudePill(ClaudeStatus s)
    {
        var grid = new Grid { Margin = new Thickness(14, 0, 14, 2), Width = 222 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var critter = new ClaudeCritter(scurrying: s.State == ClaudeCodeMonitor.State.Running);
        critter.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(critter);
        var project = Ui.Text(s.Project + (s.Count > 1 ? $"  +{s.Count - 1}" : ""), 11.5, Theme.Secondary);
        project.Margin = new Thickness(8, 0, 8, 0);
        project.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(project, 1);
        grid.Children.Add(project);
        FrameworkElement badge = s.State switch
        {
            ClaudeCodeMonitor.State.NeedsYou => Ui.Text("!", 15, Theme.Orange, FontWeights.Bold),
            ClaudeCodeMonitor.State.Done => Ui.Stack(Orientation.Horizontal, 4, Ui.Icon("", 11, Theme.Good),
                Ui.Text(ClaudeCodeMonitor.Clock((s.FinishedAt ?? DateTime.Now) - s.StartedAt), 11.5, Theme.Good)),
            ClaudeCodeMonitor.State.Failed => Ui.Text("×", 15, Theme.Red, FontWeights.Bold),
            _ => Ui.Text(ClaudeCodeMonitor.Clock(DateTime.Now - s.StartedAt), 11.5, Theme.Orange),
        };
        badge.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(badge, 2);
        grid.Children.Add(badge);
        grid.ToolTip = ClaudeCodeMonitor.Detail(s);
        return grid;
    }
}

/// <summary>A tiny pixel-art critter standing in for Claude Code. Its legs scurry (2 fps) while Claude works.</summary>
internal sealed class ClaudeCritter : Canvas
{
    private static readonly string[] Rows =
    [
        " BBBBBBBBB ",
        " BBEBBBEBB ",
        "BBBBBBBBBBB",
        " BBBBBBBBB ",
        "  L L L L  ",
        "  L L L L  ",
    ];
    private const double Pixel = 1.75;
    private readonly DispatcherTimer? timer;
    private int frame;

    public ClaudeCritter(bool scurrying)
    {
        Width = 11 * Pixel;
        Height = 6 * Pixel + 1;
        Draw();
        if (!scurrying) return;
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        timer.Tick += (_, _) => { frame ^= 1; Draw(); };
        Loaded += (_, _) => timer.Start();
        Unloaded += (_, _) => timer.Stop();
    }

    private void Draw()
    {
        Children.Clear();
        var orange = Theme.Orange;
        for (int y = 0; y < Rows.Length; y++)
            for (int x = 0; x < Rows[y].Length; x++)
            {
                char c = Rows[y][x];
                if (c == ' ') continue;
                double rowY = y;
                // Alternate legs lift on each frame → a little scurry.
                if (c == 'L' && y == 5 && (x / 2) % 2 == frame && timer != null) continue;
                if (c == 'L' && y == 4 && (x / 2) % 2 == frame && timer != null) rowY += 0.5;
                var r = new Rectangle { Width = Pixel + 0.15, Height = Pixel + 0.15, Fill = c == 'E' ? Brushes.Black : orange };
                SetLeft(r, x * Pixel);
                SetTop(r, rowY * Pixel - (timer != null && frame == 1 ? 0.6 : 0));
                Children.Add(r);
            }
    }
}
