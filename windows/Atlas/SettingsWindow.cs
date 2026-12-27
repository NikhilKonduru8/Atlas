using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Atlas;

/// <summary>The Atlas window: Wispr, Claude Code Notch, Shelf, Text Actions, General. Pure black, built in code.</summary>
internal sealed class SettingsWindow : Window
{
    private readonly AppController controller;
    private readonly ContentControl page = new();
    private readonly StackPanel sidebarItems = new();
    private string wisprTab = "overview";
    private string historyQuery = "";

    public SettingsWindow(AppController controller)
    {
        this.controller = controller;
        Title = "Atlas";
        Width = 940;
        Height = 700;
        MinWidth = 820;
        MinHeight = 520;
        Background = Theme.Background;
        Foreground = Theme.Text;
        FontFamily = Theme.Font;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        try { Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/Assets/icon.png")); } catch { }
        SourceInitialized += (_, _) => Ui.DarkTitleBar(this);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(232) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(Sidebar());
        var line = new Rectangle { Width = 1, Fill = Theme.Hairline, HorizontalAlignment = HorizontalAlignment.Right };
        grid.Children.Add(line);
        var scroll = Ui.Scroll(new Border { Child = page, Padding = new Thickness(36, 28, 36, 28), MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left });
        Grid.SetColumn(scroll, 1);
        grid.Children.Add(scroll);
        Content = grid;

        controller.StatusChanged += OnStatus;
        controller.History.Entries.CollectionChanged += OnHistory;
        controller.ClaudeMonitor.Changed += OnMonitor;
        Closed += (_, _) =>
        {
            controller.StatusChanged -= OnStatus;
            controller.History.Entries.CollectionChanged -= OnHistory;
            controller.ClaudeMonitor.Changed -= OnMonitor;
        };
        Render();
    }

    private void OnStatus() => Dispatcher.BeginInvoke(() => { if (Settings.Data.Section == "wispr") Render(); });
    private void OnHistory(object? s, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) { if (Settings.Data.Section == "wispr" && wisprTab == "history") Render(); }
    private void OnMonitor() { if (Settings.Data.Section == "claude") Render(); }

    private void Go(string section)
    {
        Settings.Update(s => s.Section = section);
        Render();
    }

    private void Render()
    {
        RenderSidebar();
        page.Content = Settings.Data.Section switch
        {
            "claude" => ClaudeNotchPage(),
            "shelf" => ShelfPage(),
            "text" => TextActionsPage(),
            "general" => GeneralPage(),
            _ => WisprPage(),
        };
    }

    // ── Sidebar ───────────────────────────────────────────────────────────

    private UIElement Sidebar()
    {
        var header = Ui.Stack(Orientation.Horizontal, 10, Mark(26),
            Ui.Stack(Orientation.Vertical, 0, Ui.Text("Atlas", 15, weight: FontWeights.SemiBold), Ui.Text("Your Windows toolbox", 11, Theme.Tertiary)));
        header.Margin = new Thickness(18, 22, 18, 22);
        var stack = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        stack.Children.Add(header);
        var footer = Ui.Text($"v{Program.Version}", 10.5, Theme.Tertiary);
        footer.Margin = new Thickness(20, 0, 0, 16);
        DockPanel.SetDock(footer, Dock.Bottom);
        stack.Children.Add(footer);
        sidebarItems.Margin = new Thickness(10, 0, 10, 0);
        stack.Children.Add(sidebarItems);
        return stack;
    }

    private void RenderSidebar()
    {
        sidebarItems.Children.Clear();
        sidebarItems.Children.Add(Ui.Label("Features"));
        ((FrameworkElement)sidebarItems.Children[0]).Margin = new Thickness(10, 0, 0, 8);
        Item("wispr", "", "Wispr", "Dictation & Claude");
        Item("claude", "", "Claude Code Notch", "Sessions in the island");
        Item("shelf", "", "Shelf", "Clipboard & files");
        Item("text", "", "Text Actions", "Explain, rewrite, translate");
        var space = new Border { Height = 14 };
        sidebarItems.Children.Add(space);
        Item("general", "", "General", "Startup & about");

        void Item(string id, string glyph, string title, string subtitle)
        {
            bool on = Settings.Data.Section == id;
            var row = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 2),
                Background = on ? new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)) : Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = Ui.Stack(Orientation.Horizontal, 12, Ui.Icon(glyph, 15, on ? Theme.Text : Theme.Secondary),
                    Ui.Stack(Orientation.Vertical, 1, Ui.Text(title, 13, on ? Theme.Text : Theme.Secondary, FontWeights.Medium), Ui.Text(subtitle, 11, Theme.Tertiary))),
            };
            row.MouseEnter += (_, _) => { if (!on) row.Background = Theme.Hover; };
            row.MouseLeave += (_, _) => { if (!on) row.Background = Brushes.Transparent; };
            row.MouseLeftButtonUp += (_, _) => Go(id);
            sidebarItems.Children.Add(row);
        }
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

    // ── Shared pieces ─────────────────────────────────────────────────────

    private static UIElement Header(string glyph, string title, string subtitle, UIElement? trailing = null)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 20) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var badge = new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(11), BorderBrush = Theme.Hairline, BorderThickness = new Thickness(1),
            Background = Theme.Surface, Child = new Border { Child = Ui.Icon(glyph, 18), HorizontalAlignment = HorizontalAlignment.Center },
        };
        grid.Children.Add(badge);
        var text = Ui.Stack(Orientation.Vertical, 2, Ui.Text(title, 22, weight: FontWeights.SemiBold), Ui.Text(subtitle, 12.5, Theme.Secondary, wrap: true));
        text.Margin = new Thickness(14, 0, 12, 0);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        if (trailing != null)
        {
            if (trailing is FrameworkElement fe) fe.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(trailing, 2);
            grid.Children.Add(trailing);
        }
        return grid;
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
        return Ui.Card(stack);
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

    // ── Wispr ─────────────────────────────────────────────────────────────

    private UIElement WisprPage()
    {
        var status = controller.SpeechModelStatus;
        bool ready = status.StartsWith("Ready");
        var badge = new CapsuleBorder
        {
            BorderBrush = Theme.Hairline, BorderThickness = new Thickness(1), Padding = new Thickness(10, 4, 12, 5),
            Child = Status(ready, ready ? "Speech model ready" : status), ToolTip = status,
        };
        var p = Page(
            Header("", "Wispr", "Dictate anywhere, or have Claude see and control your screen.", badge),
            WithMargin(Ui.Card(Ui.ToggleRow("Wispr only",
                "Just on-device dictation. Turns off the island, Claude, Claude Code Notch, Shelf and Text Actions so they use no memory or CPU. Atlas restarts to switch.",
                false, v => { if (v) Program.SetWisprOnly(true); })), 0, 0, 0, 14),
            WithMargin(Ui.Pills([("overview", "Overview"), ("history", "History"), ("dictionary", "Dictionary")], wisprTab, v => { wisprTab = v; Render(); }), 0, 0, 0, 12));
        p.Children.Add(wisprTab switch
        {
            "history" => HistoryPanel(),
            "dictionary" => DictionaryPanel(),
            _ => WisprOverview(),
        });
        return p;
    }

    private static T WithMargin<T>(T e, double l, double t, double r, double b) where T : FrameworkElement
    {
        e.Margin = new Thickness(l, t, r, b);
        return e;
    }

    private UIElement WisprOverview()
    {
        var dictate = Keys.Name(Settings.Data.DictateKey);
        var claude = Keys.Name(Settings.Data.ClaudeKey);
        var shortcuts = Card("Shortcuts",
            Ui.ShortcutRow("Dictate · hold", dictate),
            Ui.ShortcutRow("Hands-free dictation · double-tap, tap to finish", dictate, dictate),
            Ui.ShortcutRow("Ask Claude or have it do anything · hold both, again to interrupt", dictate, "+", claude),
            Ui.ShortcutRow("Text Actions on selected text", "Ctrl", "+", "Shift", "+", "Space"),
            Ui.ShortcutRow("Stop", "Esc"));

        var keys = Card("Keys & microphone",
            KeyPicker("Dictate key", Settings.Data.DictateKey, vk =>
            {
                if (vk == Settings.Data.ClaudeKey) Settings.Data.ClaudeKey = Settings.Data.DictateKey;
                Settings.Data.DictateKey = vk;
            }),
            KeyPicker("Claude key (hold with the dictate key)", Settings.Data.ClaudeKey, vk =>
            {
                if (vk == Settings.Data.DictateKey) Settings.Data.DictateKey = Settings.Data.ClaudeKey;
                Settings.Data.ClaudeKey = vk;
            }),
            MicrophonePicker(),
            IndicatorPicker());

        // Claude: API key, model, effort.
        bool hasKey = ApiKeyStore.Load() != null;
        var keyBox = new PasswordBox
        {
            Background = Theme.Background, Foreground = Theme.Text, CaretBrush = Theme.Text, BorderBrush = Theme.Hairline,
            BorderThickness = new Thickness(1), Padding = new Thickness(8, 6, 8, 6), FontSize = 13, MinWidth = 300,
            ToolTip = hasKey ? "Saved (encrypted for your Windows account) · paste to replace" : "sk-ant-…",
        };
        var saveKey = Ui.Button("Save", () => { }, primary: true);
        saveKey.IsEnabled = false;
        keyBox.PasswordChanged += (_, _) => saveKey.IsEnabled = keyBox.Password.Trim().Length > 0;
        saveKey.Click += (_, _) =>
        {
            var key = keyBox.Password.Trim();
            if (key.Length == 0) return;
            ApiKeyStore.Save(key);
            keyBox.Clear();
            Render();
        };
        var keyRow = Ui.Stack(Orientation.Horizontal, 10, keyBox, saveKey);
        var keyStack = Ui.Stack(Orientation.Vertical, 8, Ui.Label("API key"), keyRow);
        if (hasKey)
        {
            var remove = Ui.Button("Remove", () => { ApiKeyStore.Delete(); Render(); }, fontSize: 11);
            remove.Padding = new Thickness(10, 3, 10, 4);
            keyStack.Children.Add(Ui.Stack(Orientation.Horizontal, 10,
                Status(true, Environment.GetEnvironmentVariable("ATLAS_ANTHROPIC_API_KEY") is { Length: > 0 } ? "Using ATLAS_ANTHROPIC_API_KEY" : "Key saved (encrypted with Windows DPAPI)"), remove));
        }
        else keyStack.Children.Add(Ui.Text("Get one at console.anthropic.com → API keys. Stored encrypted for your Windows account only.", 11.5, Theme.Tertiary, wrap: true));

        var hint = Ui.Text(ModelHint(Settings.Data.Model), 11.5, Theme.Tertiary, wrap: true);
        var model = Ui.Stack(Orientation.Vertical, 8, Ui.Label("Model"),
            Ui.Pills([(ClaudeModels.Haiku, "Haiku 5.5"), (ClaudeModels.Default, "Sonnet 5.5"), (ClaudeModels.Opus, "Opus 5.5")], Settings.Data.Model,
                v => { Settings.Update(s => s.Model = v); hint.Text = ModelHint(v); }),
            hint);
        var effort = Ui.Stack(Orientation.Vertical, 8, Ui.Label("Effort"),
            Ui.Pills([("low", "Fast"), ("medium", "Balanced"), ("high", "Careful")], Settings.Data.Effort, v => Settings.Update(s => s.Effort = v)));
        var fresh = Ui.Button("Start a fresh conversation", controller.ResetConversation, fontSize: 11.5);
        fresh.HorizontalAlignment = HorizontalAlignment.Left;

        return Page(shortcuts, Card("Claude", keyStack, model, effort, fresh), keys,
            Note($"Speech never leaves your PC. Only Claude requests ({Keys.Name(Settings.Data.DictateKey)} + {Keys.Name(Settings.Data.ClaudeKey)}) and Text Actions go to Claude."));
    }

    private static string ModelHint(string model) => model switch
    {
        ClaudeModels.Haiku => "Cheapest by far ($0.10 / $0.50 per M tokens). Great for questions and pointing; less reliable on long multi-step tasks.",
        ClaudeModels.Opus => "Most capable ($4 / $20 per M tokens). Worth it for long, tricky tasks.",
        _ => "Recommended. Half Opus's price ($2 / $10 per M tokens) and strong at controlling apps.",
    };

    private UIElement KeyPicker(string title, int current, Action<int> set)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = Ui.Text(title, 13, weight: FontWeights.Medium);
        label.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(label);
        var pills = Ui.Pills(Keys.HoldChoices.Select(c => (c.Vk.ToString(), c.Name)), current.ToString(), v =>
        {
            Settings.Update(_ => set(int.Parse(v)));
            Render();
        });
        Grid.SetColumn(pills, 1);
        grid.Children.Add(pills);
        return grid;
    }

    /// <summary>Where dictation shows: the island at the top, or a small pill at the bottom.</summary>
    private static UIElement IndicatorPicker()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = Ui.Stack(Orientation.Vertical, 2, Ui.Text("Dictation indicator", 13, weight: FontWeights.Medium),
            Ui.Text("While you dictate: the island at the top, or a small pill at the bottom. Claude always uses the island.", 11.5, Theme.Tertiary, wrap: true));
        label.Margin = new Thickness(0, 0, 16, 0);
        grid.Children.Add(label);
        var pills = Ui.Pills([("notch", "Notch"), ("pill", "Pill")], Settings.Data.DictationIndicator, v => Settings.Update(s => s.DictationIndicator = v));
        pills.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(pills, 1);
        grid.Children.Add(pills);
        return grid;
    }

    private static UIElement MicrophonePicker()
    {
        var combo = new ComboBox { MinWidth = 260, FontSize = 12.5 };
        combo.Items.Add(new ComboBoxItem { Content = "Windows default", Tag = -1 });
        foreach (var (number, name) in AudioRecorder.Devices()) combo.Items.Add(new ComboBoxItem { Content = name, Tag = number });
        combo.SelectedItem = combo.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (int)i.Tag == Settings.Data.MicrophoneDevice) ?? combo.Items[0];
        combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is ComboBoxItem item) Settings.Update(s => s.MicrophoneDevice = (int)item.Tag); };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = Ui.Text("Microphone", 13, weight: FontWeights.Medium);
        label.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(label);
        Grid.SetColumn(combo, 1);
        grid.Children.Add(combo);
        return grid;
    }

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
                    Ui.IconButton("", () => { history.Delete(entry); }, "Delete"));
                Grid.SetColumn(actions, 1);
                grid.Children.Add(actions);
                list.Children.Add(new Border { Child = grid, Padding = new Thickness(0, 8, 0, 8), BorderBrush = Theme.Hairline, BorderThickness = new Thickness(0, 0, 0, 1) });
            }
        }
        search.TextChanged += (_, _) => { historyQuery = search.Text; Fill(); };
        Fill();
        var clear = Ui.Button("Clear history", () =>
        {
            if (MessageBox.Show(this, "Delete all dictation history? This can't be undone.", "Atlas", MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK)
                history.Clear();
        }, fontSize: 11.5);
        clear.HorizontalAlignment = HorizontalAlignment.Right;
        clear.IsEnabled = history.Entries.Count > 0;
        return Page(Ui.Card(Ui.Stack(Orientation.Vertical, 12, toggle, search, list, clear)));
    }

    private UIElement DictionaryPanel()
    {
        // Words.
        var chips = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        foreach (var word in Settings.Data.DictionaryWords.ToList())
        {
            var chip = new CapsuleBorder
            {
                BorderBrush = Theme.Hairline, BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 2, 2, 2), Margin = new Thickness(0, 0, 6, 6),
                Child = Ui.Stack(Orientation.Horizontal, 2, WithMargin(Ui.Text(word, 12.5), 0, 4, 0, 0),
                    Ui.IconButton("", () => { Settings.Update(s => s.DictionaryWords.Remove(word)); Render(); }, "Remove", 8)),
            };
            chips.Children.Add(chip);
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
                Ui.Text("Names and jargon Wispr should spell your way. Close misses are corrected automatically (\"atlass\" → \"Atlas\").", 12, Theme.Secondary, wrap: true),
                Ui.Stack(Orientation.Horizontal, 8, newWord, Ui.Button("Add", AddWord, primary: true)),
                chips));

        // Fixes.
        var heard = Ui.Field(placeholder: "When I say…");
        var write = Ui.Field(placeholder: "Write…");
        heard.MinWidth = write.MinWidth = 180;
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
            var row = Ui.Stack(Orientation.Horizontal, 10, Ui.Text(fix.Heard, 12.5, Theme.Secondary), Ui.Text("→", 12.5, Theme.Tertiary), Ui.Text(fix.Write, 12.5),
                Ui.IconButton("", () => { Settings.Update(s => s.DictionaryFixes.RemoveAll(f => f.Id == fix.Id)); Render(); }, "Remove", 8));
            fixList.Children.Add(row);
        }
        var fixes = Card("Fixes",
            Ui.Stack(Orientation.Vertical, 10,
                Ui.Text("Exact replacements for things Wispr keeps getting wrong.", 12, Theme.Secondary, wrap: true),
                Ui.Stack(Orientation.Horizontal, 8, heard, Ui.Text("→", 13, Theme.Tertiary), write, Ui.Button("Add", AddFix, primary: true)),
                fixList));

        // Try it.
        var input = Ui.Field(placeholder: "Type a sentence to see how Wispr would fix it");
        var output = Ui.Text("", 13, Theme.Blue, wrap: true);
        input.TextChanged += (_, _) => output.Text = input.Text.Length == 0 ? "" : PersonalDictionary.Apply(input.Text);
        var test = Card("Try it", Ui.Stack(Orientation.Vertical, 10, input, output));
        return Page(words, fixes, test);
    }

    // ── Claude Code Notch ─────────────────────────────────────────────────

    private UIElement ClaudeNotchPage()
    {
        var monitor = controller.ClaudeMonitor;
        var error = Ui.Text("", 11.5, Theme.Orange, wrap: true);
        var enable = Ui.ToggleRow("Show Claude Code in the island",
            "A timer while Claude works, a ✓ when it's done. Click the island to jump back to it. Adds Atlas hooks to ~/.claude/settings.json (your own hooks are left alone).",
            Settings.Data.ClaudeNotchEnabled, v =>
            {
                try { monitor.SetEnabled(v); error.Text = ""; }
                catch (Exception ex) { error.Text = ex.Message; }
                Render();
            });
        var sound = Ui.ToggleRow("Chime when Claude finishes", "A short system sound when a session finishes or fails.", Settings.Data.ClaudeNotchSound,
            v => Settings.Update(s => s.ClaudeNotchSound = v));
        var approvals = Ui.ToggleRow("Allow / Deny from the island",
            $"Permission requests drop down from the island for {ClaudeCodeMonitor.ApprovalWindowSeconds}s, then Claude's own prompt takes over.",
            Settings.Data.ClaudeNotchApprovals, v => Settings.Update(s => s.ClaudeNotchApprovals = v));

        var today = Ui.Stack(Orientation.Horizontal, 12, new ClaudeCritter(scurrying: monitor.Sessions.Values.Any(s => s.State == ClaudeCodeMonitor.State.Running)),
            Ui.Stack(Orientation.Vertical, 2, Ui.Text(ClaudeCodeMonitor.Clock(TimeSpan.FromSeconds(monitor.TodaySeconds)), 20, weight: FontWeights.SemiBold),
                Ui.Text("Claude Code worked for you today", 11, Theme.Tertiary)));

        var sessions = new StackPanel();
        if (monitor.Sessions.Count == 0)
            sessions.Children.Add(Ui.Text(Settings.Data.ClaudeNotchEnabled ? "No sessions right now. Send Claude Code a prompt and it shows up here and in the island." : "Turn it on above, then send Claude Code a prompt.", 12, Theme.Tertiary, wrap: true));
        foreach (var s in monitor.Sessions.Values.OrderBy(s => s.StartedAt))
        {
            var state = s.State switch
            {
                ClaudeCodeMonitor.State.Running => s.Activity ?? "Working",
                ClaudeCodeMonitor.State.NeedsYou => "Needs your permission",
                ClaudeCodeMonitor.State.Done => "Finished",
                _ => "Stopped with an error",
            };
            sessions.Children.Add(Ui.Stack(Orientation.Horizontal, 10, Ui.Text(s.Project, 12.5, weight: FontWeights.Medium), Ui.Text(state, 12, Theme.Secondary),
                Ui.Text(ClaudeCodeMonitor.Clock((s.FinishedAt ?? DateTime.Now) - s.StartedAt), 12, Theme.Tertiary)));
        }

        var status = Settings.Data.ClaudeNotchEnabled
            ? Status(monitor.HooksInstalled, monitor.HooksInstalled ? "Hooks installed in ~/.claude/settings.json" : "Hooks missing — toggle off and on again")
            : Status(false, "Off");
        return Page(
            Header("", "Claude Code Notch", "See Claude Code sessions in the island: running, needs you, or done."),
            Card("Claude Code", enable, sound, approvals, Ui.Stack(Orientation.Vertical, 6, status, error)),
            Card("Today", today, sessions),
            Note("Works with Claude Code in Windows Terminal, the Claude app and IDEs. Hover the island for details; click it to jump back to that session's window. Nothing leaves your PC."));
    }

    // ── Shelf ─────────────────────────────────────────────────────────────

    private UIElement ShelfPage()
    {
        var shelf = Card("Shelf",
            Ui.ToggleRow("Open the shelf when I rest the pointer on the island", "At the top-center of your main screen. Also opens when you drag files there.", Settings.Data.ShelfEnabled,
                v => Settings.Update(s => s.ShelfEnabled = v)),
            Ui.ToggleRow("Clipboard history", "Your last 20 copies, in memory only (gone when Atlas quits). Skips passwords from password managers.",
                Settings.Data.ClipboardHistoryEnabled, v => Settings.Update(s => s.ClipboardHistoryEnabled = v)),
            WithAlignment(Ui.Stack(Orientation.Horizontal, 8,
                Ui.Button("Clear clipboard history", controller.Shelf.Clipboard.Clear, fontSize: 11.5),
                Ui.Button("Clear files", () => Settings.Update(s => s.FileShelfPaths.Clear()), fontSize: 11.5)), HorizontalAlignment.Right));

        // Quick links.
        var title = Ui.Field(placeholder: "Name");
        var url = Ui.Field(placeholder: "https://…");
        title.Width = 150;
        url.MinWidth = 260;
        void Add()
        {
            var u = url.Text.Trim();
            if (u.Length == 0) return;
            var t = title.Text.Trim();
            Settings.Update(s => s.QuickLinks.Add(new QuickLink { Title = t.Length > 0 ? t : Shelf.DefaultLinkTitle(u), Url = u }));
            Render();
        }
        url.KeyDown += (_, e) => { if (e.Key == Key.Enter) Add(); };
        var list = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        var links = Settings.Data.QuickLinks;
        for (int i = 0; i < links.Count; i++)
        {
            var link = links[i];
            int index = i;
            var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(Ui.Stack(Orientation.Horizontal, 10, Ui.Icon("", 11, Theme.Secondary), Ui.Text(link.Title, 12.5, weight: FontWeights.Medium), Ui.Text(link.Url, 12, Theme.Tertiary)));
            var buttons = Ui.Stack(Orientation.Horizontal, 0,
                Ui.IconButton("", () => Move(index, -1), "Move up", 9),
                Ui.IconButton("", () => Move(index, 1), "Move down", 9),
                Ui.IconButton("", () => { Settings.Update(s => s.QuickLinks.RemoveAll(l => l.Id == link.Id)); Render(); }, "Remove", 9));
            Grid.SetColumn(buttons, 1);
            grid.Children.Add(buttons);
            list.Children.Add(grid);
        }
        void Move(int index, int offset)
        {
            int target = index + offset;
            if (target < 0 || target >= Settings.Data.QuickLinks.Count) return;
            Settings.Update(s => (s.QuickLinks[index], s.QuickLinks[target]) = (s.QuickLinks[target], s.QuickLinks[index]));
            Render();
        }
        var quick = Card("Quick links", Ui.Stack(Orientation.Vertical, 10,
            Ui.Text("Links you copy all the time. They sit at the top of the shelf; click one to copy it.", 12, Theme.Secondary, wrap: true),
            Ui.Stack(Orientation.Horizontal, 8, title, url, Ui.Button("Add", Add, primary: true)),
            list));

        var how = Card("How it works",
            Ui.Stack(Orientation.Vertical, 6,
                Bullet("Rest the pointer on the island at the top of your main screen → the shelf drops down. Click an item to copy it again."),
                Bullet("Drag files to the island to park them; drag them back out into any app or folder."),
                Bullet("Double-click a parked file to open it. Parked files are links, not copies.")));
        return Page(Header("", "Shelf", "Rest the pointer on the island for your quick links, recent copies and parked files."), shelf, quick, how);
    }

    private static T WithAlignment<T>(T e, HorizontalAlignment a) where T : FrameworkElement
    {
        e.HorizontalAlignment = a;
        return e;
    }

    private static UIElement Bullet(string text)
    {
        var dot = new Ellipse { Width = 4, Height = 4, Fill = Theme.Secondary, Margin = new Thickness(0, 7, 10, 0), VerticalAlignment = VerticalAlignment.Top };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(dot);
        var t = Ui.Text(text, 12.5, Theme.Secondary, wrap: true);
        Grid.SetColumn(t, 1);
        grid.Children.Add(t);
        return grid;
    }

    // ── Text Actions ──────────────────────────────────────────────────────

    private UIElement TextActionsPage()
    {
        var toggle = Ui.ToggleRow("Text Actions", "Select text, then press Ctrl + Shift + Space.", Settings.Data.TextActionsEnabled,
            v => Settings.Update(s => s.TextActionsEnabled = v));
        var language = Ui.Stack(Orientation.Vertical, 8, Ui.Label("Translate into"),
            Ui.Pills([("English", "English"), ("Spanish", "Spanish"), ("French", "French"), ("Hindi", "Hindi"), ("Telugu", "Telugu")],
                Settings.Data.TranslateLanguage, v => Settings.Update(s => s.TranslateLanguage = v)));
        UIElement Row(string glyph, string title, string detail) => Ui.Stack(Orientation.Horizontal, 12, Ui.Icon(glyph, 14),
            Ui.Stack(Orientation.Vertical, 2, Ui.Text(title, 13, weight: FontWeights.Medium), Ui.Text(detail, 11.5, Theme.Tertiary)));
        return Page(
            Header("", "Text Actions", "Select text anywhere, press Ctrl + Shift + Space, and explain, rewrite or translate it."),
            Card("Text Actions", toggle, language),
            Card("Actions",
                Row("", "Explain", "What it means, in a few short lines."),
                Row("", "Rewrite", "Clearer wording, same meaning. Replace your selection in one click."),
                Row("", "Translate", "Into the language above. Replace in one click."),
                Row("", "Ask…", "Type anything: \"make it shorter\", \"turn into bullets\", \"is this correct?\"")),
            Note("Your selection is read on this PC and only sent to Claude when you pick an action. Password fields are never read."));
    }

    // ── General ───────────────────────────────────────────────────────────

    private UIElement GeneralPage()
    {
        var startup = Ui.ToggleRow("Launch Atlas when I sign in", "Starts quietly in the tray.", Settings.Data.LaunchAtLogin,
            v => { Settings.Update(s => s.LaunchAtLogin = v); Startup.Sync(); });
        var indicator = Ui.ToggleRow("Island indicator", "A small black bar at the top-center of your main screen so you know Atlas is running (and where to point for the shelf).",
            Settings.Data.ShowIdleIndicator, v => Settings.Update(s => s.ShowIdleIndicator = v));
        var privacy = Ui.Stack(Orientation.Vertical, 6,
            Bullet("Speech is transcribed on this PC (NVIDIA Parakeet via ONNX Runtime). Audio is never saved or sent."),
            Bullet("Claude sees a screenshot of the display with the focused window only when you hold the Claude keys. Atlas's own overlays are hidden from it."),
            Bullet("Your API key is encrypted with Windows DPAPI for your account only."));
        var about = Ui.Stack(Orientation.Horizontal, 12, Mark(28),
            Ui.Stack(Orientation.Vertical, 2, Ui.Text($"Atlas {Program.Version} for Windows", 13, weight: FontWeights.Medium),
                Ui.Text("Wispr · Claude · Claude Code Notch · Shelf · Text Actions", 11, Theme.Tertiary)));
        var folder = Ui.Button("Open data folder", () => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Paths.Data}\"") { UseShellExecute = true }), fontSize: 11.5);
        var quit = Ui.Button("Quit Atlas", () => Application.Current.Shutdown(), fontSize: 11.5);
        return Page(
            Header("", "General", "Startup, privacy and app info."),
            Card("Startup", startup),
            Card("Look", indicator),
            Card("Privacy", privacy),
            Card("About", about, Ui.Stack(Orientation.Horizontal, 8, folder, quit)));
    }
}
