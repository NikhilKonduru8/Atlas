using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Atlas;

/// <summary>The dictation-only window (Atlas Dictate, and Atlas in Wispr-only mode): shortcuts, microphone, history, dictionary, startup.</summary>
internal sealed class DictateWindow : Window
{
    private readonly DictateController controller;
    private readonly ContentControl page = new();
    private string historyQuery = "";

    public DictateWindow(DictateController controller)
    {
        this.controller = controller;
        Title = Program.IsDictateApp ? "Atlas Dictate" : "Atlas · Wispr only";
        Width = 720;
        Height = 660;
        MinWidth = 600;
        MinHeight = 480;
        Background = Theme.Background;
        Foreground = Theme.Text;
        FontFamily = Theme.Font;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        try { Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/Assets/icon.png")); } catch { }
        SourceInitialized += (_, _) => Ui.DarkTitleBar(this);
        Content = Ui.Scroll(new Border { Child = page, Padding = new Thickness(32, 26, 32, 28) });

        controller.StatusChanged += OnStatus;
        controller.History.Entries.CollectionChanged += OnHistory;
        // Picking a shortcut stops if you click away.
        Deactivated += (_, _) => StopCapture();
        Closed += (_, _) =>
        {
            controller.Hotkeys.CancelCapture();
            controller.StatusChanged -= OnStatus;
            controller.History.Entries.CollectionChanged -= OnHistory;
        };
        Render();
    }

    private void OnStatus() => Dispatcher.BeginInvoke(() => { if (Settings.Data.Tab == "overview") Render(); });
    private void OnHistory(object? s, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) { if (Settings.Data.Tab == "history") Render(); }

    private void Render()
    {
        var status = controller.SpeechModelStatus;
        bool ready = status.StartsWith("Ready");
        var badge = new CapsuleBorder
        {
            BorderBrush = Theme.Hairline, BorderThickness = new Thickness(1), Padding = new Thickness(10, 4, 12, 5),
            Child = Status(ready, ready ? "Speech model ready" : status), ToolTip = status,
        };
        var tabs = WithMargin(Ui.Pills([("overview", "Overview"), ("history", "History"), ("dictionary", "Dictionary"), ("general", "General")],
            Settings.Data.Tab, v => { Settings.Update(s => s.Tab = v); Render(); }), 0, 0, 0, 14);
        page.Content = Page(
            Header(badge),
            Program.IsDictateApp ? new Border() : WisprOnlySwitch(),
            tabs,
            Settings.Data.Tab switch
            {
                "history" => HistoryPanel(),
                "dictionary" => DictionaryPanel(),
                "general" => GeneralPanel(),
                _ => Overview(),
            });
    }

    /// <summary>Full Atlas only: the way back to all features.</summary>
    private static UIElement WisprOnlySwitch()
    {
        var card = Ui.Card(Ui.ToggleRow("Wispr only",
            "On: Atlas runs just on-device dictation. The island, Claude, Claude Code Notch, Shelf and Text Actions are off and use no memory or CPU. Turn off to bring them back (Atlas restarts).",
            true, v => { if (!v) Program.SetWisprOnly(false); }));
        card.Margin = new Thickness(0, 0, 0, 14);
        return card;
    }

    // ── Pieces ────────────────────────────────────────────────────────────

    private static UIElement Header(UIElement trailing)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 20) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(Mark(34));
        var text = Ui.Stack(Orientation.Vertical, 2, Ui.Text(Program.IsDictateApp ? "Atlas Dictate" : "Wispr", 22, weight: FontWeights.SemiBold),
            Ui.Text("Hold a key, talk, and your words are typed. On-device, private, free.", 12.5, Theme.Secondary, wrap: true));
        text.Margin = new Thickness(14, 0, 12, 0);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        if (trailing is FrameworkElement fe) fe.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(trailing, 2);
        grid.Children.Add(trailing);
        return grid;
    }

    private static FrameworkElement Mark(double size)
    {
        var ring = new Ellipse { Width = size, Height = size, Stroke = Brushes.White, StrokeThickness = size * 0.12 };
        var core = new Ellipse
        {
            Width = size * 0.34, Height = size * 0.34, Fill = Theme.Blue,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Theme.BlueColor, BlurRadius = 10, ShadowDepth = 0, Opacity = 1 },
        };
        return new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center, Children = { ring, core } };
    }

    private static Border Card(string title, params UIElement[] rows)
    {
        var stack = new StackPanel();
        stack.Children.Add(Ui.Label(title));
        for (int i = 0; i < rows.Length; i++)
        {
            if (i > 0) stack.Children.Add(Ui.Divider());
            stack.Children.Add(rows[i]);
        }
        var card = Ui.Card(stack);
        card.Margin = new Thickness(0, 0, 0, 14);
        return card;
    }

    private static UIElement Note(string text)
    {
        var t = Ui.Text(text, 11.5, Theme.Tertiary, wrap: true);
        t.Margin = new Thickness(4, 0, 4, 0);
        return t;
    }

    private static UIElement Status(bool ok, string text) => Ui.Stack(Orientation.Horizontal, 6,
        new Ellipse { Width = 7, Height = 7, Fill = ok ? Theme.Good : Theme.Orange, VerticalAlignment = VerticalAlignment.Center },
        Ui.Text(text, 11.5, ok ? Theme.Good : Theme.Orange));

    private static StackPanel Page(params UIElement[] children)
    {
        var p = new StackPanel();
        foreach (var c in children) p.Children.Add(c);
        return p;
    }

    private static T WithMargin<T>(T e, double l, double t, double r, double b) where T : FrameworkElement
    {
        e.Margin = new Thickness(l, t, r, b);
        return e;
    }

    private static Grid LabeledRow(string title, UIElement control)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = Ui.Text(title, 13, weight: FontWeights.Medium);
        label.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(label);
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        return grid;
    }

    // ── Overview ──────────────────────────────────────────────────────────

    private UIElement Overview()
    {
        var data = Settings.Data;
        var dictate = Keys.Name(data.DictateKey);
        var handsFree = data.HandsFreeKey == 0
            ? BindRow("handsfree", "Hands-free · double-tap, tap again to finish", [dictate, dictate])
            : BindRow("handsfree", "Hands-free · press to start, press again to finish", [Keys.Name(data.HandsFreeKey)],
                TextLink("Use double-tap instead", () => { Settings.Update(s => s.HandsFreeKey = 0); Render(); }));
        var rows = new List<UIElement>
        {
            BindRow("dictate", "Dictate · hold, talk, let go", [dictate]),
            handsFree,
            BindRow("cancel", "Cancel", [data.CancelKey == 0 ? "None" : Keys.Name(data.CancelKey)]),
        };
        var help = Ui.Text("Click a shortcut, then press the key you want. Any key works: F-keys, Caps Lock, Pause, Insert, or any modifier like Right Alt.", 11.5, Theme.Tertiary, wrap: true);
        var reset = TextLink("Reset to defaults", () =>
        {
            Settings.Update(s => { s.SetDictateKey(Keys.RControl); s.HandsFreeKey = 0; s.CancelKey = 0x1B; });
            Render();
        });
        var footer = Ui.Stack(Orientation.Vertical, 6, help, reset);
        var typing = new[] { data.DictateKey, data.HandsFreeKey }.Where(k => k != 0 && KeyNames.IsTypingKey(k)).Select(Keys.Name).ToList();
        if (typing.Count > 0)
            footer.Children.Insert(0, Ui.Text($"{string.Join(" and ", typing)} won't type while {Program.ProductName} is running, because it's a shortcut.", 11.5, Theme.Orange, wrap: true));
        rows.Add(footer);
        var shortcuts = Card("Shortcuts", rows.ToArray());

        var indicator = LabeledRow("Dictation indicator", Ui.Pills([("pill", "Pill"), ("notch", "Notch")], Settings.Data.DictationIndicator,
            v => Settings.Update(s => s.DictationIndicator = v)));
        var keys = Card("Microphone & indicator", MicrophonePicker(), indicator,
            Ui.Text("Pill: a small capsule at the bottom of the screen. Notch: a black notch at the top.", 11.5, Theme.Tertiary, wrap: true));

        return Page(shortcuts, keys,
            Note("Speech is transcribed on this PC by NVIDIA Parakeet. Audio is never saved or sent anywhere. Your words are pasted where your cursor is, and your clipboard is put back afterwards."));
    }

    // ── Picking shortcuts ─────────────────────────────────────────────────

    /// <summary>The shortcut being picked ("dictate", "handsfree", "cancel"), while waiting for a key.</summary>
    private string? capturing;

    /// <summary>A shortcut row whose keys are a button: click it, then press any key.</summary>
    private FrameworkElement BindRow(string slot, string description, string[] keys, UIElement? extra = null)
    {
        var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = Ui.Stack(Orientation.Vertical, 2, Ui.Text(description, 12.5, Theme.Secondary));
        if (extra != null) label.Children.Add(extra);
        label.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(label);

        bool waiting = capturing == slot;
        var caps = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (waiting) caps.Children.Add(Ui.Text("Press a key…", 12, Theme.Blue, FontWeights.Medium));
        else foreach (var k in keys) caps.Children.Add(Ui.Keycap(k));
        var button = new Border
        {
            Child = caps,
            Padding = new Thickness(8, 4, 4, 4),
            MinWidth = 96,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = waiting ? Theme.Blue : Brushes.Transparent,
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = waiting ? "Press the key you want (click again to keep the current one)" : "Click to change",
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        button.MouseEnter += (_, _) => { if (!waiting) button.Background = Theme.Hover; };
        button.MouseLeave += (_, _) => button.Background = Brushes.Transparent;
        button.MouseLeftButtonUp += (_, _) => { if (capturing == slot) StopCapture(); else StartCapture(slot); };
        Grid.SetColumn(button, 1);
        grid.Children.Add(button);
        return grid;
    }

    private static FrameworkElement TextLink(string text, Action onClick)
    {
        var link = Ui.Text(text, 11.5, Theme.Blue);
        link.Cursor = Cursors.Hand;
        link.HorizontalAlignment = HorizontalAlignment.Left;
        link.MouseLeftButtonUp += (_, _) => onClick();
        return link;
    }

    private void StartCapture(string slot)
    {
        capturing = slot;
        controller.Hotkeys.CaptureNextKey(vk => { if (capturing == slot) Assign(slot, vk); });
        Render();
    }

    private void StopCapture()
    {
        if (capturing == null) return;
        capturing = null;
        controller.Hotkeys.CancelCapture();
        Render();
    }

    /// <summary>Gives <paramref name="slot"/> the key; a shortcut that already used it takes this one's old key.</summary>
    private void Assign(string slot, int vk)
    {
        capturing = null;
        Settings.Update(s =>
        {
            int dictate = s.DictateKey, hands = s.HandsFreeKey, cancel = s.CancelKey;
            switch (slot)
            {
                case "dictate":
                    if (vk == hands) s.HandsFreeKey = 0; // hands-free goes back to double-tap
                    if (vk == cancel) s.CancelKey = dictate;
                    s.SetDictateKey(vk);
                    break;
                case "handsfree":
                    if (vk == dictate) { s.HandsFreeKey = 0; break; } // the dictate key itself = double-tap
                    if (vk == cancel) s.CancelKey = hands != 0 && hands != vk ? hands : 0;
                    s.HandsFreeKey = vk;
                    break;
                case "cancel":
                    if (vk == dictate)
                    {
                        if (cancel == 0) return; // the dictate key needs a key to swap to
                        s.SetDictateKey(cancel);
                    }
                    if (vk == hands) s.HandsFreeKey = 0;
                    s.CancelKey = vk;
                    break;
            }
        });
        Render();
    }

    private static UIElement MicrophonePicker()
    {
        var combo = new ComboBox { MinWidth = 260, FontSize = 12.5 };
        combo.Items.Add(new ComboBoxItem { Content = "Windows default", Tag = -1 });
        foreach (var (number, name) in AudioRecorder.Devices()) combo.Items.Add(new ComboBoxItem { Content = name, Tag = number });
        combo.SelectedItem = combo.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (int)i.Tag == Settings.Data.MicrophoneDevice) ?? combo.Items[0];
        combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is ComboBoxItem item) Settings.Update(s => s.MicrophoneDevice = (int)item.Tag); };
        return LabeledRow("Microphone", combo);
    }

    // ── History ───────────────────────────────────────────────────────────

    private UIElement HistoryPanel()
    {
        var history = controller.History;
        var toggle = Ui.ToggleRow("Keep dictation history", $"Stored only on this PC. {history.Entries.Count} saved.", Settings.Data.HistoryEnabled,
            v => Settings.Update(s => s.HistoryEnabled = v));
        var search = Ui.Field(historyQuery, "Search what you said…");
        var list = new StackPanel();
        void Fill()
        {
            list.Children.Clear();
            var q = historyQuery.Trim();
            var entries = history.Entries.Where(e => q.Length == 0 || e.Text.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(200).ToList();
            if (entries.Count == 0) list.Children.Add(Ui.Text(history.Entries.Count == 0 ? "Nothing yet. Hold your dictate key and talk." : "No matches.", 12, Theme.Tertiary));
            foreach (var entry in entries)
            {
                var grid = new Grid { Margin = new Thickness(0, 0, 0, 4) };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var text = Ui.Stack(Orientation.Vertical, 3, Ui.Text(entry.Text, 13, wrap: true),
                    Ui.Text($"{entry.Date:MMM d, h:mm tt}{(entry.AppName != null ? " · " + entry.AppName : "")}", 11, Theme.Tertiary));
                grid.Children.Add(text);
                var actions = Ui.Stack(Orientation.Horizontal, 2,
                    Ui.IconButton("", () => ClipboardTools.SetText(entry.Text), "Copy"),
                    Ui.IconButton("", () => history.Delete(entry), "Delete"));
                Grid.SetColumn(actions, 1);
                grid.Children.Add(actions);
                list.Children.Add(new Border { Child = grid, Padding = new Thickness(0, 8, 0, 8), BorderBrush = Theme.Hairline, BorderThickness = new Thickness(0, 0, 0, 1) });
            }
        }
        search.TextChanged += (_, _) => { historyQuery = search.Text; Fill(); };
        Fill();
        var clear = Ui.Button("Clear history", () =>
        {
            if (MessageBox.Show(this, "Delete all dictation history? This can't be undone.", Program.ProductName, MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK)
                history.Clear();
        }, fontSize: 11.5);
        clear.HorizontalAlignment = HorizontalAlignment.Right;
        clear.IsEnabled = history.Entries.Count > 0;
        return Page(Ui.Card(Ui.Stack(Orientation.Vertical, 12, toggle, search, list, clear)));
    }

    // ── Dictionary ────────────────────────────────────────────────────────

    private UIElement DictionaryPanel()
    {
        var chips = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        foreach (var word in Settings.Data.DictionaryWords.ToList())
        {
            chips.Children.Add(new CapsuleBorder
            {
                BorderBrush = Theme.Hairline, BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 2, 2, 2), Margin = new Thickness(0, 0, 6, 6),
                Child = Ui.Stack(Orientation.Horizontal, 2, WithMargin(Ui.Text(word, 12.5), 0, 4, 0, 0),
                    Ui.IconButton("", () => { Settings.Update(s => s.DictionaryWords.Remove(word)); Render(); }, "Remove", 8)),
            });
        }
        var newWord = Ui.Field(placeholder: "e.g. Supabase");
        newWord.MinWidth = 260;
        void AddWord()
        {
            var w = newWord.Text.Trim();
            if (w.Length < 2 || Settings.Data.DictionaryWords.Contains(w, StringComparer.OrdinalIgnoreCase)) return;
            Settings.Update(s => s.DictionaryWords.Add(w));
            Render();
        }
        newWord.KeyDown += (_, e) => { if (e.Key == Key.Enter) AddWord(); };
        var words = Card("Your words",
            Ui.Stack(Orientation.Vertical, 10,
                Ui.Text("Names and jargon to spell your way. Close misses are corrected automatically (\"atlass\" → \"Atlas\").", 12, Theme.Secondary, wrap: true),
                Ui.Stack(Orientation.Horizontal, 8, newWord, Ui.Button("Add", AddWord, primary: true)),
                chips));

        var heard = Ui.Field(placeholder: "When I say…");
        var write = Ui.Field(placeholder: "Write…");
        heard.MinWidth = write.MinWidth = 170;
        void AddFix()
        {
            if (heard.Text.Trim().Length == 0) return;
            Settings.Update(s => s.DictionaryFixes.Add(new DictionaryFix { Heard = heard.Text.Trim(), Write = write.Text.Trim() }));
            Render();
        }
        write.KeyDown += (_, e) => { if (e.Key == Key.Enter) AddFix(); };
        var fixList = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        foreach (var fix in Settings.Data.DictionaryFixes.ToList())
        {
            fixList.Children.Add(Ui.Stack(Orientation.Horizontal, 10, Ui.Text(fix.Heard, 12.5, Theme.Secondary), Ui.Text("→", 12.5, Theme.Tertiary), Ui.Text(fix.Write, 12.5),
                Ui.IconButton("", () => { Settings.Update(s => s.DictionaryFixes.RemoveAll(f => f.Id == fix.Id)); Render(); }, "Remove", 8)));
        }
        var fixes = Card("Fixes",
            Ui.Stack(Orientation.Vertical, 10,
                Ui.Text("Exact replacements for things it keeps getting wrong.", 12, Theme.Secondary, wrap: true),
                Ui.Stack(Orientation.Horizontal, 8, heard, Ui.Text("→", 13, Theme.Tertiary), write, Ui.Button("Add", AddFix, primary: true)),
                fixList));

        var input = Ui.Field(placeholder: "Type a sentence to see how it would be fixed");
        var output = Ui.Text("", 13, Theme.Blue, wrap: true);
        input.TextChanged += (_, _) => output.Text = input.Text.Length == 0 ? "" : PersonalDictionary.Apply(input.Text);
        return Page(words, fixes, Card("Try it", Ui.Stack(Orientation.Vertical, 10, input, output)));
    }

    // ── General ───────────────────────────────────────────────────────────

    private UIElement GeneralPanel()
    {
        var startup = Ui.ToggleRow($"Launch {Program.ProductName} when I sign in", "Starts quietly in the tray.", Settings.Data.LaunchAtLogin,
            v => { Settings.Update(s => s.LaunchAtLogin = v); Startup.Sync(); });
        var about = Ui.Stack(Orientation.Vertical, 2, Ui.Text($"{Program.ProductName} {Program.Version} for Windows", 13, weight: FontWeights.Medium),
            Ui.Text("Speech-to-text by NVIDIA Parakeet TDT 0.6B, running on this PC.", 11, Theme.Tertiary));
        var folder = Ui.Button("Open data folder", () => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Paths.Data}\"") { UseShellExecute = true }), fontSize: 11.5);
        var quit = Ui.Button($"Quit {Program.ProductName}", () => Application.Current.Shutdown(), fontSize: 11.5);
        return Page(Card("Startup", startup), Card("About", about, Ui.Stack(Orientation.Horizontal, 8, folder, quit)),
            Note($"Closing this window keeps {Program.ProductName} running in the tray. Open it again from the tray icon or the Start menu."));
    }
}
