using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using static Atlas.Native;

namespace Atlas;

// ── Clipboard history (memory only) ──────────────────────────────────────

/// <summary>
/// Your recent copies — text, images (screenshots) and files — kept in memory only, never written to disk.
/// Skips anything password managers mark as private (and what Windows' own clipboard history would skip),
/// plus Atlas's own temporary pastes.
/// </summary>
internal sealed class ClipboardHistory
{
    public abstract record Content
    {
        public sealed record Text(string Value) : Content;
        public sealed record Image(byte[] Png, BitmapSource Thumbnail, int Width, int Height) : Content
        {
            public bool Equals(Image? other) => other != null && Png.AsSpan().SequenceEqual(other.Png);
            public override int GetHashCode() => Png.Length;
        }
        public sealed record Files(string[] Paths) : Content
        {
            public bool Equals(Files? other) => other != null && Paths.SequenceEqual(other.Paths);
            public override int GetHashCode() => Paths.Length;
        }
    }

    public sealed record Item(Guid Id, Content Content, DateTime Date, string? AppName);

    public ObservableCollection<Item> Items { get; } = [];
    private const int Limit = 20, ImageLimit = 6, ImageBytesLimit = 40 * 1024 * 1024;
    private HwndSource? listener;
    private uint lastSequence;

    public void Start()
    {
        var parameters = new HwndSourceParameters("Atlas clipboard listener") { Width = 0, Height = 0, WindowStyle = 0, ParentWindow = new IntPtr(-3) /* HWND_MESSAGE */ };
        listener = new HwndSource(parameters);
        listener.AddHook(WndProc);
        AddClipboardFormatListener(listener.Handle);
        lastSequence = GetClipboardSequenceNumber();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_CLIPBOARDUPDATE)
        {
            // Let the copying app finish writing all its formats.
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, Poll);
        }
        return IntPtr.Zero;
    }

    /// <summary>Removes everything. The current clipboard goes too, so a "cleared" item can't still be pasted.</summary>
    public void Clear()
    {
        Items.Clear();
        ForgetSystemClipboard();
    }

    /// <summary>Removes one item. If it's what's on the clipboard right now, that's cleared as well.</summary>
    public void Remove(Item item)
    {
        bool isCurrent = Items.FirstOrDefault()?.Id == item.Id && GetClipboardSequenceNumber() == lastSequence;
        Items.Remove(item);
        if (isCurrent) ForgetSystemClipboard();
    }

    private void ForgetSystemClipboard()
    {
        ClipboardTools.Retry(Clipboard.Clear);
        lastSequence = GetClipboardSequenceNumber();
    }

    public void Copy(Item item)
    {
        ClipboardTools.Retry(() =>
        {
            switch (item.Content)
            {
                case Content.Text t: Clipboard.SetText(t.Value); break;
                case Content.Image i:
                {
                    var data = new DataObject();
                    data.SetData("PNG", new MemoryStream(i.Png));
                    data.SetImage(Decode(i.Png));
                    Clipboard.SetDataObject(data, true);
                    break;
                }
                case Content.Files f:
                {
                    var list = new System.Collections.Specialized.StringCollection();
                    list.AddRange(f.Paths);
                    Clipboard.SetFileDropList(list);
                    break;
                }
            }
        });
    }

    private void Poll()
    {
        uint sequence = GetClipboardSequenceNumber();
        if (sequence == lastSequence) return;
        lastSequence = sequence;
        if (!Settings.Data.ShelfEnabled || !Settings.Data.ClipboardHistoryEnabled) return;
        if (sequence <= ClipboardTools.IgnoreThroughSequence) return;
        Content? content = null;
        try
        {
            var data = Clipboard.GetDataObject();
            if (data == null || IsPrivate(data)) return;
            content = Read(data);
        }
        catch (Exception ex) { Log.Error("Clipboard read failed", ex); }
        if (content == null) return;
        foreach (var existing in Items.Where(i => i.Content.Equals(content)).ToList()) Items.Remove(existing);
        Items.Insert(0, new Item(Guid.NewGuid(), content, DateTime.Now, ClaudeAgent.ForegroundAppName()));
        Trim();
    }

    /// <summary>Formats apps use to say "don't keep a history of this" (password managers, Atlas's own pastes).</summary>
    private static bool IsPrivate(IDataObject data)
    {
        string[] formats;
        try { formats = data.GetFormats(false); } catch { return true; }
        if (formats.Contains(ClipboardTools.ExcludeFormat) || formats.Contains("Clipboard Viewer Ignore") || formats.Contains(ClipboardTools.AtlasFormat))
            return true;
        foreach (var flag in new[] { "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" }.Take(1))
        {
            if (!formats.Contains(flag)) continue;
            try
            {
                if (data.GetData(flag) is MemoryStream ms && ms.Length >= 4)
                {
                    var bytes = ms.ToArray();
                    if (BitConverter.ToInt32(bytes, 0) == 0) return true;
                }
            }
            catch { }
        }
        return false;
    }

    /// <summary>Files first (Explorer copies), then images (screenshots), then text.</summary>
    private static Content? Read(IDataObject data)
    {
        if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
            return new Content.Files(files);
        BitmapSource? image = null;
        byte[]? png = null;
        if (data.GetDataPresent("PNG") && data.GetData("PNG") is MemoryStream pngStream)
        {
            png = pngStream.ToArray();
            try { image = Decode(png); } catch { png = null; }
        }
        if (image == null && data.GetDataPresent(DataFormats.Bitmap))
        {
            try
            {
                image = Clipboard.GetImage();
                if (image != null)
                {
                    // Screenshots often come without an alpha channel set; draw onto opaque.
                    var opaque = new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(opaque));
                    using var ms = new MemoryStream();
                    encoder.Save(ms);
                    png = ms.ToArray();
                    image = opaque;
                }
            }
            catch { image = null; }
        }
        if (image != null && png != null)
            return new Content.Image(png, Thumbnail(image), image.PixelWidth, image.PixelHeight);
        if (data.GetDataPresent(DataFormats.UnicodeText) && data.GetData(DataFormats.UnicodeText) is string text && !string.IsNullOrWhiteSpace(text))
            return new Content.Text(text);
        return null;
    }

    private static BitmapSource Decode(byte[] png)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = new MemoryStream(png);
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    private static BitmapSource Thumbnail(BitmapSource image)
    {
        double scale = Math.Min(1, 120.0 / Math.Max(image.PixelWidth, Math.Max(image.PixelHeight, 1)));
        var thumb = new TransformedBitmap(image, new ScaleTransform(scale, scale));
        thumb.Freeze();
        return thumb;
    }

    /// <summary>Keep at most 20 items, 6 images, and ~40 MB of image data (all in memory).</summary>
    private void Trim()
    {
        int imageCount = 0, imageBytes = 0;
        foreach (var item in Items.ToList())
        {
            if (item.Content is not Content.Image i) continue;
            imageCount++;
            imageBytes += i.Png.Length;
            if (imageCount > ImageLimit || imageBytes > ImageBytesLimit) Items.Remove(item);
        }
        while (Items.Count > Limit) Items.RemoveAt(Items.Count - 1);
    }
}

// ── Shelf coordinator + windows ──────────────────────────────────────────

/// <summary>
/// The drop-downs under the island. A pending Claude Code permission prompt wins; otherwise resting the
/// pointer on the island (or dragging a file toward it) opens the shelf: quick links, Claude Code status,
/// clipboard history and parked files. Closes shortly after the mouse leaves.
/// </summary>
internal sealed class Shelf
{
    private const double ShelfWidth = 460, ShelfHeight = 300, PromptHeight = 156;
    public readonly ClipboardHistory Clipboard = new();
    private readonly ClaudeCodeMonitor monitor;
    private readonly Island island;
    private readonly OverlayWindow shelfWindow;
    private readonly OverlayWindow promptWindow;
    private readonly Border shelfBody;
    private readonly Border promptBody;
    private readonly DispatcherTimer timer;
    private bool shelfShown, promptShown;
    private string tab = "clipboard";
    private Guid? copiedId;
    private string? copiedLinkId;
    private DateTime? zoneEnteredAt, leftAt, stayOpenUntil;
    private bool fileDragActive, dropTargeted, mouseWasDown, openedForDrag;
    private POINT mouseDownAt;
    private string? promptShownFor;

    public Shelf(ClaudeCodeMonitor monitor, Island island)
    {
        this.monitor = monitor;
        this.island = island;
        (shelfWindow, shelfBody) = MakeDropDown(ShelfWidth, ShelfHeight, Theme.Hairline);
        (promptWindow, promptBody) = MakeDropDown(ShelfWidth, PromptHeight, new SolidColorBrush(Color.FromArgb(0x66, 0xFB, 0x92, 0x3C)));

        shelfWindow.AllowDrop = true;
        shelfWindow.DragEnter += (_, e) => { dropTargeted = true; tab = "files"; Render(); e.Effects = DragDropEffects.Link; e.Handled = true; };
        shelfWindow.DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None; e.Handled = true; };
        shelfWindow.DragLeave += (_, _) => { dropTargeted = false; Render(); };
        shelfWindow.Drop += (_, e) =>
        {
            dropTargeted = false;
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files) AddFiles(files);
        };

        Clipboard.Items.CollectionChanged += (_, _) => { if (shelfShown) Render(); };
        monitor.Changed += () => { if (shelfShown) Render(); };
        Clipboard.Start();
        // ~15×/s: cheap checks for permission prompts, opening/closing, and file drags.
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(66) };
        timer.Tick += (_, _) => Tick();
        timer.Start();
    }

    private (OverlayWindow, Border) MakeDropDown(double width, double height, Brush border)
    {
        var body = new Border
        {
            Background = Brushes.Black,
            BorderBrush = border,
            BorderThickness = new Thickness(1, 0, 1, 1),
            CornerRadius = new CornerRadius(0, 0, 22, 22),
            Width = width,
            Height = height,
            VerticalAlignment = VerticalAlignment.Top,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.5, Color = Colors.Black },
            RenderTransform = new TranslateTransform(0, -height),
        };
        var window = new OverlayWindow(clickThrough: false)
        {
            Content = new Grid { Children = { body }, Margin = new Thickness(0, 0, 0, 0) },
            Title = "Atlas shelf",
        };
        window.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) CloseShelf(); };
        return (window, body);
    }

    // ── Opening and closing ───────────────────────────────────────────────

    public void IslandClicked() => OpenShelf();

    public void AddFiles(string[] paths)
    {
        Settings.Update(s =>
        {
            foreach (var p in paths.Where(p => File.Exists(p) || Directory.Exists(p)))
                if (!s.FileShelfPaths.Contains(p)) s.FileShelfPaths.Add(p);
        });
        tab = "files";
        fileDragActive = false;
        stayOpenUntil = DateTime.Now.AddSeconds(1.2);
        OpenShelf();
        Render();
    }

    public void CloseShelf() => Slide(shelfWindow, shelfBody, ref shelfShown, false, ShelfHeight);

    private void OpenShelf()
    {
        if (!Settings.Data.ShelfEnabled || monitor.SessionNeedingApproval != null) return;
        if (!shelfShown) Render();
        Slide(shelfWindow, shelfBody, ref shelfShown, true, ShelfHeight);
    }

    private void Slide(OverlayWindow window, Border body, ref bool shown, bool open, double height)
    {
        if (shown == open) return;
        shown = open;
        var translate = (TranslateTransform)body.RenderTransform;
        if (open)
        {
            var m = island.Monitor;
            double s = m.Scale;
            int w = (int)((ShelfWidth + 40) * s), h = (int)((height + 30) * s);
            int cx = (m.Bounds.Left + m.Bounds.Right) / 2;
            window.Show();
            window.Place(cx - w / 2, m.Bounds.Top, w, h);
            translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(260)) { EasingFunction = new BackEase { Amplitude = 0.2, EasingMode = EasingMode.EaseOut } });
        }
        else
        {
            var anim = new DoubleAnimation(-height - 30, TimeSpan.FromMilliseconds(170)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
            bool stillClosed() => window == shelfWindow ? !shelfShown : !promptShown;
            anim.Completed += (_, _) => { if (stillClosed()) window.Hide(); };
            translate.BeginAnimation(TranslateTransform.YProperty, anim);
        }
    }

    private void Tick()
    {
        // Permission prompts appear on their own and take priority over the shelf.
        var asking = monitor.SessionNeedingApproval;
        if (asking != null)
        {
            if (shelfShown) CloseShelf();
            var key = asking.PendingRequest!.RequestId;
            if (promptShownFor != key) { promptShownFor = key; RenderPrompt(); }
            else UpdateCountdown();
            Slide(promptWindow, promptBody, ref promptShown, true, PromptHeight);
        }
        else if (promptShown)
        {
            promptShownFor = null;
            Slide(promptWindow, promptBody, ref promptShown, false, PromptHeight);
        }
        TrackFileDrags();
        UpdateShelfForPointer();
    }

    /// <summary>Opens when the pointer rests on the island; closes once it has left both for a moment.</summary>
    private void UpdateShelfForPointer()
    {
        if (!Settings.Data.ShelfEnabled)
        {
            if (shelfShown) CloseShelf();
            return;
        }
        var mouse = CursorPos();
        var z = island.Zone;
        double s = island.Monitor.Scale;
        bool inZone = mouse.X >= z.Left - 6 * s && mouse.X <= z.Right + 6 * s && mouse.Y >= z.Top && mouse.Y <= z.Bottom + 4 * s;
        bool inShelf = false;
        if (shelfShown && GetWindowRect(shelfWindow.Handle, out var r))
        {
            int pad = (int)(8 * s);
            int bodyBottom = r.Top + (int)((ShelfHeight + 8) * s);
            inShelf = mouse.X >= r.Left + (int)(20 * s) - pad && mouse.X <= r.Right - (int)(20 * s) + pad && mouse.Y >= r.Top && mouse.Y <= bodyBottom + pad;
        }
        var now = DateTime.Now;

        if (inZone && island.Phase is IslandPhase.Hidden)
        {
            zoneEnteredAt ??= now;
            // A short dwell, so flicking to the top edge for a browser tab doesn't pop the shelf.
            if (!shelfShown && (now - zoneEnteredAt.Value).TotalSeconds >= 0.25) OpenShelf();
        }
        else zoneEnteredAt = null;

        if (!shelfShown) { leftAt = null; return; }
        bool keepOpen = inZone || inShelf || fileDragActive || dropTargeted || (stayOpenUntil is { } until && now < until);
        if (keepOpen) leftAt = null;
        else
        {
            leftAt ??= now;
            if ((now - leftAt.Value).TotalSeconds >= 0.15)
            {
                CloseShelf();
                leftAt = null;
            }
        }
    }

    /// <summary>
    /// While you drag a file anywhere, moving it toward the top-center of the screen opens the shelf as a big
    /// drop target. Windows has no public "a file drag is happening" signal, so this looks for a held left
    /// button whose cursor isn't one of the standard ones (OLE drags show their own drag cursors).
    /// </summary>
    private void TrackFileDrags()
    {
        bool down = (GetAsyncKeyState(0x01) & 0x8000) != 0;
        var mouse = CursorPos();
        if (down && !mouseWasDown)
        {
            mouseWasDown = true;
            mouseDownAt = mouse;
            return;
        }
        if (!down)
        {
            if (mouseWasDown)
            {
                mouseWasDown = false;
                if (fileDragActive)
                {
                    fileDragActive = false;
                    if (openedForDrag) { openedForDrag = false; stayOpenUntil = DateTime.Now.AddSeconds(1.2); }
                    Render();
                }
            }
            return;
        }
        if (!Settings.Data.ShelfEnabled || fileDragActive) return;
        if (Math.Abs(mouse.X - mouseDownAt.X) + Math.Abs(mouse.Y - mouseDownAt.Y) < 40) return;
        var m = island.Monitor;
        double s = m.Scale;
        int cx = (m.Bounds.Left + m.Bounds.Right) / 2;
        bool nearTop = mouse.Y >= m.Bounds.Top && mouse.Y < m.Bounds.Top + 160 * s && Math.Abs(mouse.X - cx) < 340 * s;
        if (!nearTop || !LooksLikeDragDrop()) return;
        fileDragActive = true;
        tab = "files";
        openedForDrag = !shelfShown;
        OpenShelf();
        Render();
    }

    private static readonly int[] StandardCursors = [IDC_ARROW, IDC_IBEAM, IDC_WAIT, IDC_CROSS, IDC_SIZEALL, IDC_SIZENWSE, IDC_SIZENESW, IDC_SIZEWE, IDC_SIZENS, IDC_HAND, IDC_APPSTARTING];
    private static HashSet<IntPtr>? standardHandles;

    private static bool LooksLikeDragDrop()
    {
        standardHandles ??= StandardCursors.Select(c => LoadCursor(IntPtr.Zero, c)).ToHashSet();
        var ci = new CURSORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<CURSORINFO>() };
        return GetCursorInfo(ref ci) && ci.hCursor != IntPtr.Zero && !standardHandles.Contains(ci.hCursor);
    }

    // ── Shelf content ─────────────────────────────────────────────────────

    private void Render()
    {
        var root = new Grid { Margin = new Thickness(14, 10, 14, 14) };
        var stack = new DockPanel { LastChildFill = true };
        root.Children.Add(stack);

        if (Settings.Data.QuickLinks.Count > 0)
        {
            var links = QuickLinksRow();
            DockPanel.SetDock(links, Dock.Top);
            stack.Children.Add(links);
        }
        if (monitor.Primary is { } session)
        {
            var row = ClaudeRow(session);
            DockPanel.SetDock(row, Dock.Top);
            stack.Children.Add(row);
            var line = new Rectangle { Height = 1, Fill = Theme.Hairline, Margin = new Thickness(0, 8, 0, 8) };
            DockPanel.SetDock(line, Dock.Top);
            stack.Children.Add(line);
        }

        var files = Settings.Data.FileShelfPaths;
        var tabs = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        var tabButtons = Ui.Stack(Orientation.Horizontal, 4,
            TabButton("Clipboard", "clipboard", Clipboard.Items.Count),
            TabButton("Files", "files", files.Count));
        tabs.Children.Add(tabButtons);
        if ((tab == "clipboard" && Clipboard.Items.Count > 0) || (tab == "files" && files.Count > 0))
        {
            var clear = Ui.Button("Clear", () =>
            {
                if (tab == "clipboard") Clipboard.Clear();
                else Settings.Update(s => s.FileShelfPaths.Clear());
                Render();
            }, fontSize: 11);
            clear.Padding = new Thickness(10, 3, 10, 4);
            clear.HorizontalAlignment = HorizontalAlignment.Right;
            tabs.Children.Add(clear);
        }
        DockPanel.SetDock(tabs, Dock.Top);
        stack.Children.Add(tabs);

        stack.Children.Add(tab == "clipboard" ? ClipboardList() : FileList());

        if (fileDragActive || dropTargeted) root.Children.Add(DropZone(dropTargeted));
        shelfBody.Child = root;
    }

    private UIElement TabButton(string title, string value, int count)
    {
        bool on = tab == value;
        var content = Ui.Stack(Orientation.Horizontal, 5, Ui.Text(title, 12, on ? Brushes.Black : Theme.Secondary, on ? FontWeights.SemiBold : FontWeights.Medium));
        if (count > 0) content.Children.Add(new TextBlock { Text = count.ToString(), FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = on ? new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)) : Theme.Tertiary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0) });
        var pill = new CapsuleBorder
        {
            Child = content,
            Background = on ? Brushes.White : Brushes.Transparent,
            Padding = new Thickness(11, 4, 11, 5),
            Cursor = Cursors.Hand,
        };
        pill.MouseLeftButtonUp += (_, _) => { tab = value; Render(); };
        return pill;
    }

    private UIElement ClipboardList()
    {
        if (Clipboard.Items.Count == 0)
            return Empty("", "Text, screenshots and files you copy show up here.\nKept in memory only.");
        var list = new StackPanel();
        foreach (var item in Clipboard.Items) list.Children.Add(ClipboardRow(item));
        return Ui.Scroll(list);
    }

    private UIElement ClipboardRow(ClipboardHistory.Item item)
    {
        bool copied = copiedId == item.Id;
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        UIElement preview = item.Content switch
        {
            ClipboardHistory.Content.Text t => new TextBlock
            {
                Text = t.Value.Trim().Replace("\r\n", " ").Replace('\n', ' '),
                FontFamily = Theme.Font, FontSize = 12, Foreground = Theme.Text,
                TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.Wrap, MaxHeight = 34,
            },
            ClipboardHistory.Content.Image i => Ui.Stack(Orientation.Horizontal, 10,
                new Border { CornerRadius = new CornerRadius(4), ClipToBounds = true, Child = new Image { Source = i.Thumbnail, Height = 34, MaxWidth = 70, Stretch = Stretch.Uniform } },
                Ui.Text($"Image · {i.Width}×{i.Height}", 12, Theme.Secondary)),
            ClipboardHistory.Content.Files f => Ui.Stack(Orientation.Horizontal, 8,
                Ui.Icon("", 13, Theme.Secondary),
                Ui.Text(f.Paths.Length == 1 ? System.IO.Path.GetFileName(f.Paths[0]) : $"{f.Paths.Length} files · {string.Join(", ", f.Paths.Take(3).Select(p => System.IO.Path.GetFileName(p)))}", 12)),
            _ => Ui.Text("?"),
        };
        if (preview is FrameworkElement pe) pe.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(preview);

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var status = copied ? Ui.Stack(Orientation.Horizontal, 4, Ui.Icon("", 10, Theme.Good), Ui.Text("Copied", 11, Theme.Good)) : (UIElement)Ui.Text(Ago(item.Date), 10.5, Theme.Tertiary);
        ((FrameworkElement)status).VerticalAlignment = VerticalAlignment.Center;
        right.Children.Add(status);
        var delete = Ui.IconButton("", () => { Clipboard.Remove(item); Render(); }, "Remove", 9);
        delete.Visibility = Visibility.Hidden;
        right.Children.Add(delete);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);

        var row = new Border
        {
            Child = grid,
            Padding = new Thickness(10, 7, 4, 7),
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Color.FromArgb(0x0F, 0xFF, 0xFF, 0xFF)),
            Cursor = Cursors.Hand,
            ToolTip = item.AppName == null ? "Click to copy" : $"From {item.AppName} · click to copy",
        };
        row.MouseEnter += (_, _) => { row.Background = new SolidColorBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF)); delete.Visibility = Visibility.Visible; };
        row.MouseLeave += (_, _) => { row.Background = new SolidColorBrush(Color.FromArgb(0x0F, 0xFF, 0xFF, 0xFF)); delete.Visibility = Visibility.Hidden; };
        row.MouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && IsInside(d, delete)) return;
            Clipboard.Copy(item);
            copiedId = item.Id;
            Render();
            Later(1.2, () => { if (copiedId == item.Id) { copiedId = null; if (shelfShown) Render(); } });
        };
        return row;
    }

    private static bool IsInside(DependencyObject d, DependencyObject ancestor)
    {
        for (var x = d; x != null; x = VisualTreeHelper.GetParent(x) ?? LogicalTreeHelper.GetParent(x))
            if (x == ancestor) return true;
        return false;
    }

    private UIElement FileList()
    {
        var files = Settings.Data.FileShelfPaths.ToList();
        if (files.Count == 0) return Empty("", "Drag files onto the island to park them here,\nthen drag them out anywhere.");
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
        foreach (var path in files) panel.Children.Add(FileTile(path));
        return new ScrollViewer { Content = panel, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    private UIElement FileTile(string path)
    {
        bool exists = File.Exists(path) || Directory.Exists(path);
        var icon = FileIcon(path);
        var name = Ui.Text(System.IO.Path.GetFileName(path.TrimEnd('\\')), 11, exists ? Theme.Text : Theme.Tertiary);
        name.HorizontalAlignment = HorizontalAlignment.Center;
        name.MaxWidth = 84;
        var stack = Ui.Stack(Orientation.Vertical, 6, icon, name);
        var remove = Ui.IconButton("", () => { Settings.Update(s => s.FileShelfPaths.Remove(path)); Render(); }, "Remove from shelf", 8);
        remove.HorizontalAlignment = HorizontalAlignment.Right;
        remove.VerticalAlignment = VerticalAlignment.Top;
        remove.Visibility = Visibility.Hidden;
        var tile = new Border
        {
            Width = 96, Height = 104, Margin = new Thickness(0, 0, 10, 0),
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Color.FromArgb(0x0F, 0xFF, 0xFF, 0xFF)),
            Child = new Grid { Children = { new Border { Child = stack, VerticalAlignment = VerticalAlignment.Center }, remove } },
            Cursor = Cursors.Hand,
            ToolTip = path + "\nDrag out anywhere · double-click to open",
        };
        tile.MouseEnter += (_, _) => remove.Visibility = Visibility.Visible;
        tile.MouseLeave += (_, _) => remove.Visibility = Visibility.Hidden;
        Point? downAt = null;
        tile.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2 && exists) { try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch { } return; }
            downAt = e.GetPosition(tile);
        };
        tile.PreviewMouseMove += (_, e) =>
        {
            if (downAt is not { } start || e.LeftButton != MouseButtonState.Pressed || !exists) return;
            var p = e.GetPosition(tile);
            if (Math.Abs(p.X - start.X) + Math.Abs(p.Y - start.Y) < 6) return;
            downAt = null;
            stayOpenUntil = DateTime.Now.AddSeconds(30);
            var data = new DataObject(DataFormats.FileDrop, new[] { path });
            DragDrop.DoDragDrop(tile, data, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
            stayOpenUntil = null;
            if (!File.Exists(path) && !Directory.Exists(path)) { Settings.Update(s => s.FileShelfPaths.Remove(path)); Render(); }
        };
        tile.PreviewMouseLeftButtonUp += (_, _) => downAt = null;
        return tile;
    }

    private static FrameworkElement FileIcon(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
                if (icon != null)
                {
                    var source = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    return new Image { Source = source, Width = 40, Height = 40, HorizontalAlignment = HorizontalAlignment.Center };
                }
            }
        }
        catch { }
        var glyph = Ui.Icon(Directory.Exists(path) ? "" : "", 30, Theme.Secondary);
        glyph.HorizontalAlignment = HorizontalAlignment.Center;
        return glyph;
    }

    private static UIElement Empty(string glyph, string text)
    {
        var icon = Ui.Icon(glyph, 20, Theme.Tertiary);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        var label = Ui.Text(text, 11.5, Theme.Tertiary, wrap: true);
        label.TextAlignment = TextAlignment.Center;
        var stack = Ui.Stack(Orientation.Vertical, 8, icon, label);
        stack.VerticalAlignment = VerticalAlignment.Center;
        stack.HorizontalAlignment = HorizontalAlignment.Center;
        return stack;
    }

    private static UIElement DropZone(bool targeted)
    {
        var dash = new Rectangle
        {
            RadiusX = 14, RadiusY = 14, StrokeThickness = 1.5, StrokeDashArray = [4, 3.3],
            Stroke = new SolidColorBrush(Color.FromArgb(targeted ? (byte)0xE6 : (byte)0x59, 0xFF, 0xFF, 0xFF)),
            Fill = new SolidColorBrush(Color.FromArgb(targeted ? (byte)0x14 : (byte)0, 0xFF, 0xFF, 0xFF)),
            Margin = new Thickness(-4),
        };
        var icon = Ui.Icon("", 22, targeted ? Brushes.White : Theme.Secondary);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        var label = Ui.Text(targeted ? "Drop to park it" : "Drop files here", 13, targeted ? Brushes.White : Theme.Secondary, FontWeights.SemiBold);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        var center = Ui.Stack(Orientation.Vertical, 6, icon, label);
        center.VerticalAlignment = VerticalAlignment.Center;
        return new Grid
        {
            Background = new SolidColorBrush(Color.FromArgb(0xEB, 0, 0, 0)),
            Margin = new Thickness(-14, -10, -14, -14),
            Children = { new Border { Margin = new Thickness(10), Child = dash }, center },
            IsHitTestVisible = false,
        };
    }

    private UIElement QuickLinksRow()
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var link in Settings.Data.QuickLinks.ToList())
        {
            bool copied = copiedLinkId == link.Id;
            var chip = new CapsuleBorder
            {
                Padding = new Thickness(9, 3, 9, 4),
                Margin = new Thickness(0, 0, 6, 0),
                Background = new SolidColorBrush(Color.FromArgb(0x0F, 0xFF, 0xFF, 0xFF)),
                Cursor = Cursors.Hand,
                ToolTip = link.Url,
                Child = Ui.Stack(Orientation.Horizontal, 4,
                    Ui.Icon(copied ? "" : "", 9, copied ? Theme.Good : Theme.Secondary),
                    Ui.Text(copied ? "Copied" : link.Title, 11, copied ? Theme.Good : Theme.Secondary, FontWeights.Medium)),
            };
            chip.MouseEnter += (_, _) => chip.Background = new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));
            chip.MouseLeave += (_, _) => chip.Background = new SolidColorBrush(Color.FromArgb(0x0F, 0xFF, 0xFF, 0xFF));
            chip.MouseLeftButtonUp += (_, _) =>
            {
                // Puts the link on the clipboard without adding it to clipboard history.
                ClipboardTools.SetText(link.Url);
                ClipboardTools.IgnoreThroughSequence = GetClipboardSequenceNumber();
                copiedLinkId = link.Id;
                Render();
                Later(1.2, () => { if (copiedLinkId == link.Id) { copiedLinkId = null; if (shelfShown) Render(); } });
            };
            panel.Children.Add(chip);
        }
        return new ScrollViewer { Content = panel, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new Thickness(0, 0, 0, 10) };
    }

    private UIElement ClaudeRow(ClaudeCodeMonitor.Session session)
    {
        var title = session.State switch
        {
            ClaudeCodeMonitor.State.Running => session.Activity ?? $"Claude is working in {session.Project}",
            ClaudeCodeMonitor.State.NeedsYou => $"Needs your permission in {session.Project}",
            ClaudeCodeMonitor.State.Done => $"Finished in {session.Project}",
            _ => $"Stopped with an error in {session.Project}",
        };
        var elapsed = ClaudeCodeMonitor.Clock((session.FinishedAt ?? DateTime.Now) - session.StartedAt);
        var subtitle = $"{session.Project} · {elapsed} · today {ClaudeCodeMonitor.Clock(TimeSpan.FromSeconds(monitor.TodaySeconds))}";
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var critter = new ClaudeCritter(session.State == ClaudeCodeMonitor.State.Running) { VerticalAlignment = VerticalAlignment.Center };
        grid.Children.Add(critter);
        var text = Ui.Stack(Orientation.Vertical, 2, Ui.Text(title, 12, weight: FontWeights.SemiBold), Ui.Text(subtitle, 11, Theme.Tertiary));
        text.Margin = new Thickness(10, 0, 8, 0);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        var open = Ui.Button("Open", () => { monitor.OpenPrimary(); CloseShelf(); }, fontSize: 11.5);
        open.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(open, 2);
        grid.Children.Add(open);
        return grid;
    }

    // ── Permission prompt ─────────────────────────────────────────────────

    private TextBlock? countdown;

    private void RenderPrompt()
    {
        var session = monitor.SessionNeedingApproval;
        if (session?.PendingRequest is not { } prompt) return;
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new ClaudeCritter(false) { VerticalAlignment = VerticalAlignment.Center });
        var titles = Ui.Stack(Orientation.Vertical, 2, Ui.Text($"Claude wants to use {prompt.Tool}", 12, weight: FontWeights.SemiBold), Ui.Text(session.Project, 11, Theme.Tertiary));
        titles.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(titles, 1);
        header.Children.Add(titles);
        countdown = new TextBlock { FontFamily = Theme.Mono, FontSize = 10, Foreground = Theme.Tertiary, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(countdown, 2);
        header.Children.Add(countdown);
        UpdateCountdown();

        var summary = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x0F, 0xFF, 0xFF, 0xFF)),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 12, 0, 12),
            Child = new TextBlock { Text = prompt.Summary, FontFamily = Theme.Mono, FontSize = 12, Foreground = new SolidColorBrush(Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF)), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.Wrap, MaxHeight = 36 },
        };

        var buttons = new Grid();
        var openClaude = Ui.Button("Open Claude", () => monitor.Respond(session.Id, ClaudeCodeMonitor.Decision.Defer), fontSize: 11.5);
        openClaude.HorizontalAlignment = HorizontalAlignment.Left;
        buttons.Children.Add(openClaude);
        var right = Ui.Stack(Orientation.Horizontal, 8,
            Ui.Button("Deny", () => monitor.Respond(session.Id, ClaudeCodeMonitor.Decision.Deny), fontSize: 11.5),
            Ui.Button("Allow", () => monitor.Respond(session.Id, ClaudeCodeMonitor.Decision.Allow), primary: true, fontSize: 11.5));
        right.HorizontalAlignment = HorizontalAlignment.Right;
        buttons.Children.Add(right);

        promptBody.Child = new StackPanel { Margin = new Thickness(14), Children = { header, summary, buttons } };
    }

    private void UpdateCountdown()
    {
        if (countdown == null || monitor.SessionNeedingApproval?.PendingRequest is not { } prompt) return;
        countdown.Text = $"{Math.Max(0, (int)(prompt.ExpiresAt - DateTime.Now).TotalSeconds)}s";
    }

    // ── Helpers ───────────────────────────────────────────────────────────

    private static string Ago(DateTime date)
    {
        var span = DateTime.Now - date;
        if (span.TotalSeconds < 60) return "now";
        if (span.TotalMinutes < 60) return $"{(int)span.TotalMinutes}m";
        if (span.TotalHours < 24) return $"{(int)span.TotalHours}h";
        return $"{(int)span.TotalDays}d";
    }

    private static void Later(double seconds, Action action)
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        t.Tick += (_, _) => { t.Stop(); action(); };
        t.Start();
    }

    /// <summary>"https://www.linkedin.com/in/…" → "Linkedin", "cal.com/…" → "Cal".</summary>
    public static string DefaultLinkTitle(string url)
    {
        var withScheme = url.Contains("://") ? url : "https://" + url;
        if (!Uri.TryCreate(withScheme, UriKind.Absolute, out var uri)) return url;
        var host = uri.Host.StartsWith("www.") ? uri.Host[4..] : uri.Host;
        var name = host.Split('.')[0];
        return name.Length == 0 ? url : char.ToUpperInvariant(name[0]) + name[1..];
    }
}
