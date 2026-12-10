using System.Net;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using static Atlas.Native;

namespace Atlas;

/// <summary>
/// A small floating card: Claude's diagram (SVG) on the left, a short explanation on the right. It's placed
/// so it never covers what it's explaining (Claude passes the problem's on-screen box), and if you drag it
/// somewhere, later cards open there. Close with × or Esc.
///
/// The SVG is rendered by WebView2 with JavaScript disabled and a Content-Security-Policy that blocks every
/// network load, so the markup Claude writes can only draw.
/// </summary>
internal sealed class VisualPanel
{
    private static readonly (double W, double H)[] Sizes = [(640, 340), (520, 290), (430, 250)];
    private const double Margin = 16, BreathingRoom = 24;

    private Window? window;
    private WebView2? web;
    private bool movingProgrammatically;
    private static CoreWebView2Environment? environment;

    public bool IsShowing => window?.IsVisible ?? false;

    /// <returns>null on success, or a problem to report back to Claude.</returns>
    public async Task<string?> Show(string title, string svg, string explanation, RECT? avoid, IntPtr monitor)
    {
        var clean = SanitizedSvg(svg);
        if (clean == null) return "The svg field must contain a complete <svg>…</svg> element.";
        try
        {
            await EnsureWindow();
        }
        catch (Exception ex)
        {
            Log.Error("WebView2 unavailable", ex);
            return "The diagram card couldn't open (Microsoft Edge WebView2 Runtime is missing on this PC). Explain in words instead.";
        }

        var info = Describe(monitor == IntPtr.Zero ? ScreenCapture.MonitorUnderMouse() : monitor);
        var frame = BestFrame(info, avoid, CursorPos(), SavedFrame());
        movingProgrammatically = true;
        window!.Show();
        new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
        PlacePhysical(new System.Windows.Interop.WindowInteropHelper(window).Handle, frame.Left, frame.Top, frame.Width, frame.Height);
        movingProgrammatically = false;
        web!.NavigateToString(Html(title, clean, explanation));
        window.Opacity = 0;
        window.BeginAnimation(UIElement.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(1, TimeSpan.FromMilliseconds(180)));
        return null;
    }

    public void Close()
    {
        if (window == null || !window.IsVisible) return;
        var w = window;
        var fade = new System.Windows.Media.Animation.DoubleAnimation(0, TimeSpan.FromMilliseconds(150));
        fade.Completed += (_, _) =>
        {
            // Tear the web view down completely so it doesn't keep memory while hidden.
            w.Close();
            if (window == w) { window = null; web = null; }
        };
        w.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    private async Task EnsureWindow()
    {
        if (window != null) return;
        environment ??= await CoreWebView2Environment.CreateAsync(null, Paths.WebViewData);

        var w = new Window
        {
            Title = "Atlas visual",
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            Background = Theme.Background,
            ShowInTaskbar = false,
            Topmost = true,
            ShowActivated = false,
            Width = Sizes[0].W,
            Height = Sizes[0].H,
            BorderBrush = Theme.Hairline,
            BorderThickness = new Thickness(1),
        };
        var webView = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.Black };
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Top strip: drag to move, × to close.
        var bar = new Grid { Background = Theme.Background, Cursor = Cursors.SizeAll };
        bar.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) w.DragMove(); };
        var close = Ui.IconButton("", Close, "Close (Esc)", 11);
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Margin = new Thickness(0, 2, 6, 0);
        var mark = Ui.Text("ATLAS", 10, Theme.Tertiary, FontWeights.SemiBold);
        mark.Margin = new Thickness(14, 8, 0, 0);
        bar.Children.Add(mark);
        bar.Children.Add(close);
        grid.Children.Add(bar);
        Grid.SetRow(webView, 1);
        grid.Children.Add(webView);
        w.Content = grid;
        w.SourceInitialized += (_, _) =>
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            Native.MakeOverlay(hwnd, clickThrough: false);
            Ui.RoundCorners(w);
        };
        w.KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        w.LocationChanged += (_, _) => UserDidMove(w);

        window = w;
        web = webView;
        w.Show();
        await webView.EnsureCoreWebView2Async(environment);
        var settings = webView.CoreWebView2.Settings;
        settings.IsScriptEnabled = false;
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreDevToolsEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.IsZoomControlEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsWebMessageEnabled = false;
        // Only the card itself may load; links and anything else are blocked.
        webView.CoreWebView2.NavigationStarting += (_, e) =>
        {
            if (!e.Uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && !e.Uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) e.Cancel = true;
        };
        webView.CoreWebView2.NewWindowRequested += (_, e) => e.Handled = true;
        webView.CoreWebView2.AddWebResourceRequestedFilter("http://*", CoreWebView2WebResourceContext.All);
        webView.CoreWebView2.AddWebResourceRequestedFilter("https://*", CoreWebView2WebResourceContext.All);
        webView.CoreWebView2.WebResourceRequested += (_, e) =>
            e.Response = environment.CreateWebResourceResponse(null, 403, "Blocked", "");
    }

    // ── Placement ─────────────────────────────────────────────────────────

    private void UserDidMove(Window w)
    {
        if (movingProgrammatically || !w.IsVisible) return;
        var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
        if (GetWindowRect(hwnd, out var r)) Settings.Update(s => s.VisualCardFrame = $"{r.Left},{r.Top},{r.Width},{r.Height}");
    }

    private static RECT? SavedFrame()
    {
        var parts = Settings.Data.VisualCardFrame?.Split(',');
        if (parts is not { Length: 4 } || !parts.All(p => int.TryParse(p, out _))) return null;
        var v = parts.Select(int.Parse).ToArray();
        var rect = new RECT { Left = v[0], Top = v[1], Right = v[0] + v[2], Bottom = v[1] + v[3] };
        // Only if that spot is still on a screen.
        var center = new POINT(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2);
        var info = Monitor(center);
        return Contains(info.Work, center) ? rect : null;
    }

    private static bool Contains(RECT r, POINT p) => p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom;

    private static bool Intersects(RECT a, RECT b) => a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom;

    /// <summary>Picks where the card goes (physical pixels): beside the problem, never on top of it.</summary>
    public static RECT BestFrame(MonitorInfo monitor, RECT? avoid, POINT mouse, RECT? saved)
    {
        var work = monitor.Work;
        double s = monitor.Scale;
        int margin = (int)(Margin * s), room = (int)(BreathingRoom * s);

        RECT Clamp(int x, int y, int w, int h)
        {
            x = Math.Clamp(x, work.Left + margin, Math.Max(work.Left + margin, work.Right - w - margin));
            y = Math.Clamp(y, work.Top + margin, Math.Max(work.Top + margin, work.Bottom - h - margin));
            return new RECT { Left = x, Top = y, Right = x + w, Bottom = y + h };
        }

        RECT? keepOut = avoid is { } a
            ? new RECT { Left = a.Left - room, Top = a.Top - room, Right = a.Right + room, Bottom = a.Bottom + room }
            : null;

        // Where you last dragged it wins, as long as it doesn't cover the problem.
        if (saved is { } sv && (keepOut == null || !Intersects(sv, keepOut.Value)))
            return Clamp(sv.Left, sv.Top, (int)(Sizes[0].W * s), (int)(Sizes[0].H * s));

        foreach (var (dw, dh) in Sizes)
        {
            int w = (int)(dw * s), h = (int)(dh * s);
            if (keepOut is not { } k)
                return Clamp(mouse.X + (int)(24 * s), mouse.Y + (int)(24 * s), w, h);

            int midY = (k.Top + k.Bottom) / 2 - h / 2, midX = (k.Left + k.Right) / 2 - w / 2;
            var candidates = new[]
            {
                (k.Right, midY),          // right of the problem
                (k.Left - w, midY),       // left
                (midX, k.Bottom),         // below
                (midX, k.Top - h),        // above
            };
            foreach (var (x, y) in candidates)
            {
                var r = Clamp(x, y, w, h);
                if (!Intersects(r, k)) return r;
            }
        }
        // Nothing fits beside it: use the smallest card in the corner farthest from the problem.
        int sw = (int)(Sizes[^1].W * s), sh = (int)(Sizes[^1].H * s);
        var c = avoid!.Value;
        bool right = (c.Left + c.Right) / 2 < (work.Left + work.Right) / 2;
        bool bottom = (c.Top + c.Bottom) / 2 < (work.Top + work.Bottom) / 2;
        return Clamp(right ? work.Right - sw : work.Left, bottom ? work.Bottom - sh : work.Top, sw, sh);
    }

    // ── Content ───────────────────────────────────────────────────────────

    /// <summary>Keeps only the &lt;svg&gt;…&lt;/svg&gt; element and strips anything script-like (defense in depth).</summary>
    public static string? SanitizedSvg(string raw)
    {
        int start = raw.IndexOf("<svg", StringComparison.OrdinalIgnoreCase);
        int end = raw.LastIndexOf("</svg>", StringComparison.OrdinalIgnoreCase);
        if (start < 0 || end < 0 || end < start) return null;
        var svg = raw[start..(end + 6)];
        string[] patterns =
        [
            @"<script[\s\S]*?</script>",
            @"<foreignObject[\s\S]*?</foreignObject>",
            @"\son[a-zA-Z]+\s*=\s*""[^""]*""",
            @"\son[a-zA-Z]+\s*=\s*'[^']*'",
            @"(href|xlink:href)\s*=\s*""\s*(javascript|https?):[^""]*""",
            @"(href|xlink:href)\s*=\s*'\s*(javascript|https?):[^']*'",
        ];
        foreach (var p in patterns) svg = Regex.Replace(svg, p, "", RegexOptions.IgnoreCase);
        return svg;
    }

    public static string Html(string title, string svg, string explanation)
    {
        var paragraphs = string.Concat(explanation.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line =>
        {
            var text = WebUtility.HtmlEncode(line.Trim());
            return text.StartsWith('•') || text.StartsWith('-')
                ? $"<p class=\"bullet\">{text.TrimStart('•', '-', ' ')}</p>"
                : $"<p>{text}</p>";
        }));
        return $$"""
            <!doctype html><html><head><meta charset="utf-8">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; img-src data:">
            <style>
              :root { color-scheme: dark; }
              html, body { margin: 0; height: 100%; background: #000; color: #fff; overflow: hidden;
                           font: 13px/1.55 "Segoe UI Variable Text", "Segoe UI", system-ui, sans-serif; }
              .wrap { display: flex; height: 100%; }
              .figure { flex: 0 0 56%; box-sizing: border-box; padding: 10px 18px 18px;
                        display: flex; align-items: center; justify-content: center;
                        border-right: 1px solid rgba(255,255,255,0.08); }
              .figure svg { width: 100%; height: 100%; color: #fff; overflow: visible; }
              .text { flex: 1; box-sizing: border-box; padding: 8px 22px 20px 20px; overflow-y: auto; }
              h1 { font-size: 15px; font-weight: 600; letter-spacing: -0.01em; margin: 0 0 10px; }
              p { margin: 0 0 8px; color: rgba(255,255,255,0.76); }
              p.bullet { padding-left: 14px; position: relative; }
              p.bullet::before { content: ""; position: absolute; left: 2px; top: 0.62em; width: 5px; height: 5px;
                                 border-radius: 50%; background: #38BDF8; }
              ::selection { background: rgba(56,189,248,0.35); }
              @media (max-width: 560px) {
                html, body { font-size: 12px; }
                .figure { flex-basis: 54%; padding: 6px 10px 10px; }
                .text { padding: 6px 14px 12px 12px; }
                h1 { font-size: 13.5px; margin-bottom: 6px; }
                p { margin-bottom: 5px; }
              }
            </style></head>
            <body><div class="wrap"><div class="figure">{{svg}}</div>
            <div class="text"><h1>{{WebUtility.HtmlEncode(title)}}</h1>{{paragraphs}}</div></div></body></html>
            """;
    }
}
