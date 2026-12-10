using System.Windows;
using System.Windows.Threading;

namespace Atlas;

/// <summary>Clipboard helpers: snapshot/restore and the clipboard-swap paste (UI thread only).</summary>
internal static class ClipboardTools
{
    /// <summary>Formats that tell clipboard histories (Windows' own, Atlas's shelf) "don't keep this".</summary>
    public const string ExcludeFormat = "ExcludeClipboardContentFromMonitorProcessing";
    public const string AtlasFormat = "local.atlas.transient";

    /// <summary>Clipboard changes up to this sequence number were made by Atlas itself — the shelf skips them.</summary>
    public static uint IgnoreThroughSequence;

    public sealed class Snapshot
    {
        public readonly List<(string Format, object Data)> Items = [];
        public bool IsEmpty => Items.Count == 0;
    }

    private static readonly string[] SnapshotFormats =
    [
        DataFormats.UnicodeText, DataFormats.Text, DataFormats.Rtf, DataFormats.Html, DataFormats.FileDrop,
        DataFormats.Bitmap, "PNG", DataFormats.CommaSeparatedValue,
    ];

    public static Snapshot Save()
    {
        var snap = new Snapshot();
        Retry(() =>
        {
            var data = Clipboard.GetDataObject();
            if (data == null) return;
            foreach (var format in SnapshotFormats)
            {
                try
                {
                    if (!data.GetDataPresent(format, false)) continue;
                    var value = data.GetData(format, false);
                    if (value != null) snap.Items.Add((format, value));
                }
                catch { /* some formats can't be read back; skip them */ }
            }
        });
        return snap;
    }

    public static void Restore(Snapshot snap)
    {
        Retry(() =>
        {
            if (snap.IsEmpty) { Clipboard.Clear(); return; }
            var data = new DataObject();
            foreach (var (format, value) in snap.Items) data.SetData(format, value);
            Clipboard.SetDataObject(data, true);
        });
    }

    /// <summary>Puts text on the clipboard marked as temporary, so clipboard histories ignore it.</summary>
    public static void SetTransientText(string text)
    {
        Retry(() =>
        {
            var data = new DataObject();
            data.SetData(DataFormats.UnicodeText, text);
            data.SetData(ExcludeFormat, new System.IO.MemoryStream([0, 0, 0, 0]));
            data.SetData(AtlasFormat, "1");
            Clipboard.SetDataObject(data, true);
        });
    }

    public static void SetText(string text) => Retry(() => Clipboard.SetText(text));

    /// <summary>Pastes text into whatever has focus (clipboard swap + Ctrl+V), then puts your clipboard back.</summary>
    public static void Paste(string text)
    {
        var saved = Save();
        SetTransientText(text);
        uint ours = Native.GetClipboardSequenceNumber();
        IgnoreThroughSequence = ours;
        Input.Paste();
        // Give the target app time to read the clipboard, then restore — unless something else
        // (the user copying) has touched it since.
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (Native.GetClipboardSequenceNumber() != ours) return;
            Restore(saved);
            IgnoreThroughSequence = Native.GetClipboardSequenceNumber();
        };
        timer.Start();
    }

    /// <summary>The clipboard is a shared resource other apps briefly lock; retry a few times.</summary>
    public static void Retry(Action action)
    {
        for (int attempt = 0; attempt < 8; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (System.Runtime.InteropServices.COMException) { Thread.Sleep(30); }
            catch (System.Runtime.InteropServices.ExternalException) { Thread.Sleep(30); }
        }
        Log.Error("Clipboard stayed busy");
    }
}
