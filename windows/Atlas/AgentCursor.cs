using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using static Atlas.Native;

namespace Atlas;

/// <summary>
/// Claude's own "ghost" cursor. It drops out of the island at the top of the screen when a task starts,
/// glides along curved paths (with a short comet trail) to wherever Claude is about to act, squishes and
/// ripples on every click, and carries a small label describing the action. Your real cursor stays yours;
/// this one lives on a click-through overlay that screenshots exclude.
/// </summary>
internal sealed class AgentCursor
{
    private OverlayWindow? window;
    private Canvas? canvas;
    private FrameworkElement? arrow;
    private ScaleTransform? arrowScale;
    private Border? label;
    private TextBlock? labelText;
    private readonly List<Ellipse> trail = [];

    private IntPtr currentMonitor;
    private RECT bounds;
    private double scale = 1;
    private bool visible;
    private bool paused;
    private int hideGeneration;

    // Motion (monitor-local physical pixels).
    private Point resting;
    private Flight? flight;
    private readonly Queue<Point> recent = new();

    private sealed record Flight(Point From, Point Control, Point To, DateTime Start, double Duration)
    {
        public double Progress(DateTime now)
        {
            double t = Math.Clamp((now - Start).TotalSeconds / Duration, 0, 1);
            return t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
        }

        public Point At(double e)
        {
            double u = 1 - e;
            return new Point(u * u * From.X + 2 * u * e * Control.X + e * e * To.X, u * u * From.Y + 2 * u * e * Control.Y + e * e * To.Y);
        }
    }

    // ── Task lifecycle ────────────────────────────────────────────────────

    /// <summary>Shows the cursor for a new task: it drops out of the top-center of the monitor.</summary>
    public void BeginTask(IntPtr monitor)
    {
        hideGeneration++;
        paused = false;
        SetLabel(null);
        if (visible && currentMonitor == monitor) return;
        Prepare(monitor);
        var top = new Point(bounds.Width / 2.0, 4);
        flight = null;
        resting = top;
        Render(top);
        visible = true;
        window!.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(220)));
        _ = Glide(new Point(top.X, 110));
    }

    /// <summary>Dims the cursor while the user is redirecting Claude.</summary>
    public void Pause()
    {
        hideGeneration++;
        paused = true;
        if (arrow != null) arrow.Opacity = 0.45;
        SetLabel("Paused");
    }

    /// <summary>Fades the cursor out shortly after the task ends.</summary>
    public void EndTask(double delaySeconds = 1.2)
    {
        int generation = ++hideGeneration;
        _ = HideLater();

        async Task HideLater()
        {
            await Task.Delay(TimeSpan.FromSeconds(delaySeconds));
            if (generation != hideGeneration || window == null) return;
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(350));
            fade.Completed += (_, _) =>
            {
                if (generation != hideGeneration) return;
                visible = false;
                window?.Hide();
            };
            window.BeginAnimation(UIElement.OpacityProperty, fade);
            SetLabel(null);
            paused = false;
        }
    }

    // ── Actions ───────────────────────────────────────────────────────────

    /// <summary>Flies to a screen point and returns when it arrives, so the real click lands exactly as the ghost does.</summary>
    public async Task Fly(POINT target, string? text, IntPtr monitor)
    {
        hideGeneration++;
        if (currentMonitor != monitor || !visible) BeginTask(monitor);
        paused = false;
        if (arrow != null) arrow.Opacity = 1;
        SetLabel(text);
        await Glide(new Point(target.X - bounds.Left, target.Y - bounds.Top));
    }

    public void SetLabel(string? text)
    {
        hideGeneration++;
        if (label == null || labelText == null) return;
        labelText.Text = text ?? "";
        label.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Click feedback: squish + ripple.</summary>
    public void Press()
    {
        if (canvas == null || arrowScale == null) return;
        var squish = new DoubleAnimation(0.82, TimeSpan.FromMilliseconds(70)) { AutoReverse = true };
        arrowScale.BeginAnimation(ScaleTransform.ScaleXProperty, squish);
        arrowScale.BeginAnimation(ScaleTransform.ScaleYProperty, squish);

        var p = ToDip(resting);
        var ripple = new Ellipse { Width = 10, Height = 10, Stroke = Theme.Blue, StrokeThickness = 2, IsHitTestVisible = false };
        Canvas.SetLeft(ripple, p.X - 5);
        Canvas.SetTop(ripple, p.Y - 5);
        var grow = new ScaleTransform(1, 1, 5, 5);
        ripple.RenderTransform = grow;
        canvas.Children.Add(ripple);
        var duration = TimeSpan.FromMilliseconds(450);
        grow.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, 4.2, duration) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        grow.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, 4.2, duration) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        var fade = new DoubleAnimation(0.9, 0, duration);
        fade.Completed += (_, _) => canvas.Children.Remove(ripple);
        ripple.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    // ── Motion ────────────────────────────────────────────────────────────

    private Point CurrentPosition() => flight is { } f ? f.At(f.Progress(DateTime.UtcNow)) : resting;

    private async Task Glide(Point target)
    {
        var from = CurrentPosition();
        double dx = target.X - from.X, dy = target.Y - from.Y;
        double distance = Math.Sqrt(dx * dx + dy * dy);
        if (distance <= 2) { resting = target; Render(target); return; }

        // Quick but readable: ~0.16 s for short hops, up to ~0.42 s across the screen.
        double duration = Math.Min(0.42, Math.Max(0.16, distance / 2200 / scale));
        // Bow the path upward (like a thrown arc) by offsetting the bezier control point.
        var mid = new Point((from.X + target.X) / 2, (from.Y + target.Y) / 2);
        var normal = new Point(-dy / distance, dx / distance);
        if (normal.Y > 0) normal = new Point(-normal.X, -normal.Y);
        double bow = Math.Min(140 * scale, distance * 0.24);
        var control = new Point(mid.X + normal.X * bow, mid.Y + normal.Y * bow);

        var f = new Flight(from, control, target, DateTime.UtcNow, duration);
        flight = f;
        CompositionTarget.Rendering -= OnFrame;
        CompositionTarget.Rendering += OnFrame;
        await Task.Delay(TimeSpan.FromSeconds(duration));
        if (flight == f)
        {
            flight = null;
            resting = target;
            Render(target);
            CompositionTarget.Rendering -= OnFrame;
            FadeTrail();
        }
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        if (flight is not { } f) { CompositionTarget.Rendering -= OnFrame; return; }
        var p = f.At(f.Progress(DateTime.UtcNow));
        recent.Enqueue(p);
        while (recent.Count > trail.Count) recent.Dequeue();
        Render(p);
        int i = 0;
        foreach (var q in recent.Reverse())
        {
            if (i >= trail.Count) break;
            var dot = trail[i];
            var d = ToDip(q);
            double size = 7 - i;
            dot.Width = dot.Height = Math.Max(2, size);
            Canvas.SetLeft(dot, d.X - dot.Width / 2 + 2);
            Canvas.SetTop(dot, d.Y - dot.Height / 2 + 3);
            dot.Opacity = 0.45 * (1 - i / (double)trail.Count);
            i++;
        }
    }

    private void FadeTrail()
    {
        recent.Clear();
        foreach (var dot in trail) dot.Opacity = 0;
    }

    private Point ToDip(Point physical) => new(physical.X / scale, physical.Y / scale);

    private void Render(Point physical)
    {
        if (arrow == null || label == null) return;
        var p = ToDip(physical);
        Canvas.SetLeft(arrow, p.X - 1);
        Canvas.SetTop(arrow, p.Y - 1);
        Canvas.SetLeft(label, p.X + 20);
        Canvas.SetTop(label, p.Y + 22);
    }

    // ── Window ────────────────────────────────────────────────────────────

    private void Prepare(IntPtr monitor)
    {
        var info = Describe(monitor);
        currentMonitor = monitor;
        bounds = info.Bounds;
        EnsureWindow();
        window!.Show();
        window.Place(bounds.Left, bounds.Top, bounds.Width, bounds.Height);
        scale = window.DpiScale;
        if (Math.Abs(scale - info.Scale) > 0.01) scale = info.Scale;
    }

    private void EnsureWindow()
    {
        if (window != null) return;
        canvas = new Canvas { IsHitTestVisible = false, ClipToBounds = true };

        for (int i = 0; i < 6; i++)
        {
            var dot = new Ellipse { Fill = Theme.Blue, Opacity = 0, IsHitTestVisible = false };
            trail.Add(dot);
            canvas.Children.Add(dot);
        }

        var path = new Path
        {
            Data = Geometry.Parse("M 0,0 L 0,19 L 5,14.5 L 8.6,22 L 11.8,20.6 L 8.3,13.3 L 14.6,13.3 Z"),
            Fill = Theme.Blue,
            Stroke = Brushes.White,
            StrokeThickness = 1.4,
            StrokeLineJoin = PenLineJoin.Round,
        };
        arrowScale = new ScaleTransform(1, 1, 0, 0);
        var arrowHost = new Grid
        {
            Children = { path },
            RenderTransform = arrowScale,
            Effect = new DropShadowEffect { Color = Theme.BlueColor, BlurRadius = 14, ShadowDepth = 0, Opacity = 0.9 },
        };
        arrow = arrowHost;
        canvas.Children.Add(arrow);

        labelText = new TextBlock { FontFamily = Theme.Font, FontSize = 12, FontWeight = FontWeights.Medium, Foreground = Brushes.White };
        label = new CapsuleBorder
        {
            Child = labelText,
            Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x0A, 0x0A, 0x0A)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, Theme.BlueColor.R, Theme.BlueColor.G, Theme.BlueColor.B)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(9, 3, 9, 4),
            Visibility = Visibility.Collapsed,
        };
        canvas.Children.Add(label);

        window = new OverlayWindow(clickThrough: true) { Content = canvas, Opacity = 0, Title = "Atlas cursor" };
        window.EnsureHandle();
    }
}
