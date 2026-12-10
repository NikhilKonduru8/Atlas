using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Atlas;

/// <summary>Atlas's look: pure black, white type, hairline borders, one light-blue accent.</summary>
internal static class Theme
{
    public static readonly Color BlueColor = Color.FromRgb(0x7D, 0xD4, 0xFC);
    public static readonly Brush Background = Frozen(new SolidColorBrush(Colors.Black));
    public static readonly Brush Surface = Frozen(new SolidColorBrush(Color.FromRgb(0x0B, 0x0B, 0x0C)));
    public static readonly Brush Hover = Frozen(new SolidColorBrush(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF)));
    public static readonly Brush Hairline = Frozen(new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF)));
    public static readonly Brush Text = Frozen(new SolidColorBrush(Colors.White));
    public static readonly Brush Secondary = Frozen(new SolidColorBrush(Color.FromArgb(0x8F, 0xFF, 0xFF, 0xFF)));
    public static readonly Brush Tertiary = Frozen(new SolidColorBrush(Color.FromArgb(0x57, 0xFF, 0xFF, 0xFF)));
    public static readonly Brush Good = Frozen(new SolidColorBrush(Color.FromRgb(0x4D, 0xD9, 0x80)));
    public static readonly Brush Blue = Frozen(new SolidColorBrush(BlueColor));
    public static readonly Brush Sky = Frozen(new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)));
    public static readonly Brush Orange = Frozen(new SolidColorBrush(Color.FromRgb(0xD9, 0x78, 0x57))); // Claude's terracotta
    public static readonly Brush Warning = Frozen(new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24)));
    public static readonly Brush Red = Frozen(new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71)));
    public static readonly FontFamily Font = new("Segoe UI Variable Text, Segoe UI");
    public static readonly FontFamily Mono = new("Cascadia Mono, Consolas");
    public static readonly FontFamily Symbols = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }
}

/// <summary>Small builders so windows can be written in code without XAML.</summary>
internal static class Ui
{
    public static TextBlock Text(string text, double size = 13, Brush? color = null, FontWeight? weight = null, bool wrap = false) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = color ?? Theme.Text,
        FontWeight = weight ?? FontWeights.Normal,
        FontFamily = Theme.Font,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
    };

    /// <summary>A Segoe Fluent Icons glyph.</summary>
    public static TextBlock Icon(string glyph, double size = 14, Brush? color = null) => new()
    {
        Text = glyph,
        FontFamily = Theme.Symbols,
        FontSize = size,
        Foreground = color ?? Theme.Text,
        VerticalAlignment = VerticalAlignment.Center,
    };

    public static Border Card(UIElement child, double padding = 16) => new()
    {
        Child = child,
        Padding = new Thickness(padding),
        CornerRadius = new CornerRadius(12),
        BorderBrush = Theme.Hairline,
        BorderThickness = new Thickness(1),
        Background = Theme.Surface,
        Margin = new Thickness(0, 0, 0, 14),
    };

    public static StackPanel Stack(Orientation orientation = Orientation.Vertical, double spacing = 0, params UIElement[] children)
    {
        var panel = new StackPanel { Orientation = orientation };
        for (int i = 0; i < children.Length; i++)
        {
            if (children[i] is FrameworkElement fe && spacing > 0 && i > 0)
                fe.Margin = orientation == Orientation.Vertical
                    ? new Thickness(fe.Margin.Left, fe.Margin.Top + spacing, fe.Margin.Right, fe.Margin.Bottom)
                    : new Thickness(fe.Margin.Left + spacing, fe.Margin.Top, fe.Margin.Right, fe.Margin.Bottom);
            panel.Children.Add(children[i]);
        }
        return panel;
    }

    public static Button Button(string label, Action onClick, bool primary = false, string? glyph = null, double fontSize = 12.5)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        if (glyph != null) content.Children.Add(new TextBlock { Text = glyph, FontFamily = Theme.Symbols, FontSize = fontSize, Margin = new Thickness(0, 1, label.Length > 0 ? 6 : 0, 0), VerticalAlignment = VerticalAlignment.Center });
        if (label.Length > 0) content.Children.Add(new TextBlock { Text = label, FontFamily = Theme.Font, FontSize = fontSize, VerticalAlignment = VerticalAlignment.Center });
        var button = new Button
        {
            Content = content,
            Foreground = primary ? Brushes.Black : Theme.Text,
            Background = primary ? Theme.Text : Brushes.Transparent,
            BorderBrush = primary ? Theme.Text : Theme.Hairline,
            Padding = new Thickness(12, 5, 12, 6),
            Cursor = Cursors.Hand,
            Template = PillTemplate(),
            FocusVisualStyle = null,
        };
        button.Click += (_, _) => onClick();
        return button;
    }

    private static ControlTemplate? pillTemplate;

    /// <summary>A rounded "pill" button template with a subtle hover.</summary>
    public static ControlTemplate PillTemplate()
    {
        if (pillTemplate != null) return pillTemplate;
        var template = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(CapsuleBorder), "border");
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        template.VisualTree = border;
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(UIElement.OpacityProperty, 0.82));
        template.Triggers.Add(hover);
        var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.35));
        template.Triggers.Add(disabled);
        return pillTemplate = template;
    }

    /// <summary>A flat icon button (×, copy…).</summary>
    public static Button IconButton(string glyph, Action onClick, string tooltip, double size = 12, Brush? color = null)
    {
        var b = new Button
        {
            Content = new TextBlock { Text = glyph, FontFamily = Theme.Symbols, FontSize = size, Foreground = color ?? Theme.Secondary },
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            Padding = new Thickness(6),
            Cursor = Cursors.Hand,
            ToolTip = tooltip,
            Template = PillTemplate(),
            FocusVisualStyle = null,
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    /// <summary>An iOS-style switch drawn in black and white.</summary>
    public static FrameworkElement Switch(bool initial, Action<bool> onChange)
    {
        bool value = initial;
        var knob = new Ellipse { Width = 16, Height = 16, Fill = Brushes.Black, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(initial ? 18 : 2, 0, 0, 0) };
        var track = new Border
        {
            Width = 36, Height = 20, CornerRadius = new CornerRadius(10),
            Background = initial ? Theme.Text : Theme.Tertiary,
            Child = knob,
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
        };
        track.MouseLeftButtonUp += (_, _) =>
        {
            value = !value;
            track.Background = value ? Theme.Text : Theme.Tertiary;
            knob.BeginAnimation(FrameworkElement.MarginProperty, new ThicknessAnimation(new Thickness(value ? 18 : 2, 0, 0, 0), TimeSpan.FromMilliseconds(140)) { EasingFunction = new CubicEase() });
            onChange(value);
        };
        return track;
    }

    /// <summary>A row with a title, detail and a switch on the right.</summary>
    public static FrameworkElement ToggleRow(string title, string detail, bool initial, Action<bool> onChange)
    {
        var grid = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = Stack(Orientation.Vertical, 2, Text(title, 13.5, weight: FontWeights.SemiBold), Text(detail, 12, Theme.Secondary, wrap: true));
        text.Margin = new Thickness(0, 0, 16, 0);
        grid.Children.Add(text);
        var sw = Switch(initial, onChange);
        Grid.SetColumn(sw, 1);
        grid.Children.Add(sw);
        return grid;
    }

    /// <summary>Segmented pills: pick one of several values.</summary>
    public static FrameworkElement Pills(IEnumerable<(string Value, string Label)> options, string selected, Action<string> onSelect)
    {
        var panel = new WrapPanel();
        var buttons = new List<(string, Border)>();
        foreach (var (value, label) in options)
        {
            var border = new CapsuleBorder
            {
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 5, 12, 6),
                Margin = new Thickness(0, 0, 6, 6),
                Cursor = Cursors.Hand,
                Child = new TextBlock { Text = label, FontFamily = Theme.Font, FontSize = 12.5 },
            };
            buttons.Add((value, border));
            border.MouseLeftButtonUp += (_, _) =>
            {
                Paint(value);
                onSelect(value);
            };
            panel.Children.Add(border);
        }
        Paint(selected);
        return panel;

        void Paint(string current)
        {
            foreach (var (v, b) in buttons)
            {
                bool on = v == current;
                b.Background = on ? Theme.Text : Brushes.Transparent;
                b.BorderBrush = on ? Theme.Text : Theme.Hairline;
                ((TextBlock)b.Child).Foreground = on ? Brushes.Black : Theme.Text;
            }
        }
    }

    public static Border Keycap(string label) => new()
    {
        Child = new TextBlock { Text = label, FontFamily = Theme.Font, FontSize = 11.5, Foreground = Theme.Text },
        Padding = new Thickness(7, 2, 7, 3),
        Margin = new Thickness(0, 0, 4, 0),
        CornerRadius = new CornerRadius(5),
        BorderBrush = Theme.Hairline,
        BorderThickness = new Thickness(1, 1, 1, 2),
        Background = Theme.Surface,
    };

    public static FrameworkElement ShortcutRow(string description, params string[] keys)
    {
        var grid = new Grid { Margin = new Thickness(0, 3, 0, 3) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(Text(description, 12.5, Theme.Secondary));
        var caps = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var k in keys) caps.Children.Add(k == "+" ? Text("+", 11, Theme.Tertiary) : Keycap(k));
        Grid.SetColumn(caps, 1);
        grid.Children.Add(caps);
        return grid;
    }

    public static TextBox Field(string text = "", string placeholder = "")
    {
        var box = new TextBox
        {
            Text = text,
            Background = Theme.Background,
            Foreground = Theme.Text,
            CaretBrush = Theme.Text,
            BorderBrush = Theme.Hairline,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 6, 8, 6),
            FontFamily = Theme.Font,
            FontSize = 13,
            SelectionBrush = Theme.Sky,
            Tag = placeholder,
        };
        AddPlaceholder(box, placeholder);
        return box;
    }

    private static void AddPlaceholder(TextBox box, string placeholder)
    {
        if (string.IsNullOrEmpty(placeholder)) return;
        var hint = new VisualBrush(new TextBlock { Text = placeholder, Foreground = Theme.Tertiary, FontFamily = Theme.Font, FontSize = 13, Margin = new Thickness(9, 0, 0, 0) })
        {
            AlignmentX = AlignmentX.Left,
            AlignmentY = AlignmentY.Center,
            Stretch = Stretch.None,
        };
        void Update() => box.Background = box.Text.Length == 0 ? hint : Theme.Background;
        box.TextChanged += (_, _) => Update();
        Update();
    }

    public static Rectangle Divider() => new() { Height = 1, Fill = Theme.Hairline, Margin = new Thickness(0, 10, 0, 10) };

    public static FrameworkElement Label(string text) => new TextBlock
    {
        Text = text.ToUpperInvariant(),
        FontFamily = Theme.Font,
        FontSize = 11,
        FontWeight = FontWeights.SemiBold,
        Foreground = Theme.Tertiary,
        Margin = new Thickness(0, 0, 0, 8),
    };

    public static ScrollViewer Scroll(UIElement content) => new()
    {
        Content = content,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Focusable = false,
    };

    // ── Windows 11 chrome ─────────────────────────────────────────────────

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Rounded corners + dark title bar on Windows 11 (no-op elsewhere).</summary>
    public static void RoundCorners(Window window, bool small = false)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        int pref = small ? 3 : 2; // DWMWCP_ROUNDSMALL / DWMWCP_ROUND
        DwmSetWindowAttribute(hwnd, 33, ref pref, sizeof(int));
        int dark = 1;
        DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
    }

    public static void DarkTitleBar(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        int dark = 1;
        DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
        int black = 0x000000;
        DwmSetWindowAttribute(hwnd, 35, ref black, sizeof(int)); // caption color
    }
}

/// <summary>
/// A borderless, always-on-top window that never takes focus or appears in Alt-Tab, hidden from screenshots.
/// Positioned in physical pixels.
/// </summary>
internal class OverlayWindow : Window
{
    private readonly bool clickThrough;
    public IntPtr Handle { get; private set; }

    public OverlayWindow(bool clickThrough, bool transparent = true)
    {
        this.clickThrough = clickThrough;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = transparent;
        Background = transparent ? Brushes.Transparent : Theme.Background;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        Focusable = false;
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        SourceInitialized += (_, _) =>
        {
            Handle = new WindowInteropHelper(this).Handle;
            Native.MakeOverlay(Handle, this.clickThrough);
        };
    }

    public void EnsureHandle()
    {
        if (Handle == IntPtr.Zero) Handle = new WindowInteropHelper(this).EnsureHandle();
    }

    /// <summary>Moves/resizes in physical pixels and keeps it on top.</summary>
    public void Place(int x, int y, int w, int h)
    {
        EnsureHandle();
        Native.PlacePhysical(Handle, x, y, w, h);
    }

    public void SetClickThrough(bool value)
    {
        EnsureHandle();
        Native.SetClickThrough(Handle, value);
    }

    public double DpiScale => VisualTreeHelper.GetDpi(this).DpiScaleX;
}

/// <summary>
/// A border with fully rounded ends and straight sides. (A huge CornerRadius in WPF is scaled down on both
/// axes and turns the shape into an ellipse; this keeps the radius at exactly half the height instead.)
/// </summary>
public class CapsuleBorder : Border
{
    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        CornerRadius = new CornerRadius(info.NewSize.Height / 2);
    }
}
