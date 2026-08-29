using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media.Imaging;
using WpfClipboard = System.Windows.Clipboard;

namespace DynamicEdge.Clipboard;

/// <summary>Storage kind - what was actually captured. Deliberately does NOT include a
/// separate Url value: a URL is just Text whose content happens to parse as an absolute
/// http/https/ftp URI, computed on demand via <see cref="ClipboardEntry.IsUrl"/> rather
/// than decided once at capture time - the same string should filter as a URL whether it
/// arrived a minute ago or a week ago, with no separate classification to keep in sync.</summary>
internal enum ClipboardEntryKind { Text, Image, File }

/// <summary>The shelf's filter chips (All/Text/Images/URLs/Pinned) - a view-level
/// concept distinct from ClipboardEntryKind, since "URLs" and "Pinned" both cut across
/// the underlying storage kind rather than naming one.</summary>
internal enum ClipboardFilter { All, Text, Images, Urls, Pinned }

internal sealed class ClipboardEntry
{
    public ClipboardEntryKind Kind { get; set; }
    public string? Text { get; set; }

    /// <summary>PNG bytes, base64-encoded for JSON persistence. Simplicity over storage
    /// efficiency: the history is capped at 50 entries total, so worst case is 50 small
    /// PNGs base64'd into one JSON file - not something that warrants a binary format or
    /// a separate blob store for this app's scale.</summary>
    public string? ImagePngBase64 { get; set; }

    /// <summary>Absolute paths from a Kind.File capture (DataFormats.FileDrop) - a
    /// single copy can carry multiple files (multi-select copy in Explorer).</summary>
    public List<string>? FilePaths { get; set; }

    public DateTimeOffset Timestamp { get; set; }
    public bool Pinned { get; set; }

    [JsonIgnore]
    public BitmapImage? ImagePreview { get; set; }

    [JsonIgnore]
    public bool IsUrl =>
        Kind == ClipboardEntryKind.Text && Text is not null &&
        Uri.TryCreate(Text.Trim(), UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeFtp);

    public bool MatchesFilter(ClipboardFilter filter) => filter switch
    {
        ClipboardFilter.All => true,
        ClipboardFilter.Text => Kind == ClipboardEntryKind.Text && !IsUrl,
        ClipboardFilter.Images => Kind == ClipboardEntryKind.Image,
        ClipboardFilter.Urls => IsUrl,
        ClipboardFilter.Pinned => Pinned,
        _ => true
    };

    public bool MatchesSearch(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        if (Text?.Contains(query, StringComparison.OrdinalIgnoreCase) == true) return true;
        if (FilePaths is not null)
            foreach (var p in FilePaths)
                if (p.Contains(query, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}

/// <summary>
/// Owns the clipboard history: what ClipboardWatcher's change events turn into stored
/// entries, privacy filtering (via ClipboardPrivacy, checked before anything else),
/// the 50-entry cap, and JSON persistence across restarts.
/// </summary>
internal sealed class ClipboardHistoryService
{
    private const int MaxEntries = 50;
    private static readonly string StorePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DynamicEdge", "clipboard-history.json");

    private readonly List<ClipboardEntry> _entries = new();
    public IReadOnlyList<ClipboardEntry> Entries => _entries;

    public event Action? Changed;

    /// <summary>
    /// Guards against reacting to our own Restore() calls as if they were new external
    /// clipboard content.
    ///
    /// This started as a single-use "suppress the next change" boolean and that was
    /// wrong: System.Windows.Clipboard.SetText/SetDataObject retries internally against
    /// transient clipboard-lock contention (another process briefly holding OpenClipboard),
    /// and a retry can produce a SECOND WM_CLIPBOARDUPDATE for the same logical write.
    /// A one-shot flag consumes itself on the first notification and is defenseless
    /// against the second, which then reads as a brand-new external copy and duplicates
    /// the entry - confirmed happening in testing (see the Phase 4 commit message).
    ///
    /// Content+recency is robust against that because it doesn't get "used up": any
    /// number of echo notifications within the window are recognized for as long as the
    /// signature matches, rather than only the first one.
    /// </summary>
    private (ClipboardEntryKind Kind, string? Text, string? ImageBase64, string? Files)? _lastRestoredSignature;
    private DateTime _lastRestoredAtUtc;
    private static readonly TimeSpan RestoreEchoWindow = TimeSpan.FromSeconds(1.5);

    public void Load()
    {
        try
        {
            if (!File.Exists(StorePath)) return;
            var json = File.ReadAllText(StorePath);
            var loaded = JsonSerializer.Deserialize<List<ClipboardEntry>>(json);
            if (loaded is null) return;

            _entries.Clear();
            _entries.AddRange(loaded);
            foreach (var e in _entries)
                if (e.Kind == ClipboardEntryKind.Image) e.ImagePreview = DecodeImage(e.ImagePngBase64);

            Changed?.Invoke();
        }
        catch
        {
            // A corrupt or unreadable history file should never block startup - clipboard
            // history is a convenience feature, not core functionality.
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            var json = JsonSerializer.Serialize(_entries);
            File.WriteAllText(StorePath, json);
        }
        catch
        {
            // Same reasoning as Load(): persistence failing (disk full, permissions)
            // should not crash a running session over its clipboard history.
        }
    }

    public void OnClipboardChanged()
    {
        System.Windows.IDataObject? data;
        try
        {
            data = WpfClipboard.GetDataObject();
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // The clipboard is a shared OS resource; another app can be mid-write when
            // WM_CLIPBOARDUPDATE arrives, making GetDataObject() throw transiently. Not
            // worth retrying - the next real change will fire its own notification.
            return;
        }

        if (data is null || !ClipboardPrivacy.IsAllowed(data)) return;

        ClipboardEntry? entry = null;

        // Checked before plain text: Explorer puts BOTH a CF_HDROP and a text
        // representation of the path(s) on the clipboard for a file copy, and the file
        // capture is the more useful/specific one of the two.
        if (data.GetDataPresent(System.Windows.DataFormats.FileDrop))
        {
            if (data.GetData(System.Windows.DataFormats.FileDrop) is string[] paths && paths.Length > 0)
                entry = new ClipboardEntry { Kind = ClipboardEntryKind.File, FilePaths = paths.ToList(), Timestamp = DateTimeOffset.Now };
        }
        else if (data.GetDataPresent(System.Windows.DataFormats.Text))
        {
            string text = (string)data.GetData(System.Windows.DataFormats.Text)!;
            if (!string.IsNullOrWhiteSpace(text))
                entry = new ClipboardEntry { Kind = ClipboardEntryKind.Text, Text = text, Timestamp = DateTimeOffset.Now };
        }
        else if (data.GetDataPresent(System.Windows.DataFormats.Bitmap))
        {
            if (data.GetData(System.Windows.DataFormats.Bitmap) is BitmapSource bmp)
            {
                byte[] png = EncodePng(bmp);
                entry = new ClipboardEntry
                {
                    Kind = ClipboardEntryKind.Image,
                    ImagePngBase64 = Convert.ToBase64String(png),
                    ImagePreview = DecodeImage(Convert.ToBase64String(png)),
                    Timestamp = DateTimeOffset.Now
                };
            }
        }

        if (entry is null) return;

        string? filesKey = entry.FilePaths is null ? null : string.Join('\n', entry.FilePaths);

        // Echo check: is this notification just our own Restore() bouncing back, possibly
        // for the second/third time via SetText's internal retry? Checked by content,
        // not a consumed flag - see the field's remarks for why that distinction matters.
        var signature = (entry.Kind, entry.Text, entry.ImagePngBase64, filesKey);
        if (_lastRestoredSignature == signature && DateTime.UtcNow - _lastRestoredAtUtc < RestoreEchoWindow)
            return;

        // De-dupe consecutive identical copies (common: pressing Ctrl+C twice) instead of
        // stacking the shelf with repeats.
        if (_entries.Count > 0 && _entries[0].Kind == entry.Kind &&
            _entries[0].Text == entry.Text && _entries[0].ImagePngBase64 == entry.ImagePngBase64 &&
            string.Join('\n', _entries[0].FilePaths ?? new()) == (filesKey ?? ""))
            return;

        _entries.Insert(0, entry);
        EvictOverflow();
        Save();
        Changed?.Invoke();
    }

    private void EvictOverflow()
    {
        if (_entries.Count <= MaxEntries) return;

        // Evict oldest UNPINNED entries first. If pinned entries alone exceed the cap,
        // the newest arrival still gets dropped rather than silently unpinning something
        // the user deliberately kept - an explicit user action (pinning) should never be
        // undone by a background eviction policy.
        for (int i = _entries.Count - 1; i >= 0 && _entries.Count > MaxEntries; i--)
            if (!_entries[i].Pinned) _entries.RemoveAt(i);

        while (_entries.Count > MaxEntries)
            _entries.RemoveAt(_entries.Count - 1);
    }

    public void TogglePin(ClipboardEntry entry)
    {
        entry.Pinned = !entry.Pinned;
        Save();
        Changed?.Invoke();
    }

    public void Delete(ClipboardEntry entry)
    {
        _entries.Remove(entry);
        Save();
        Changed?.Invoke();
    }

    public void ClearAll()
    {
        _entries.RemoveAll(e => !e.Pinned);
        Save();
        Changed?.Invoke();
    }

    /// <summary>Click-to-restore: pushes an entry back onto the system clipboard.</summary>
    public void Restore(ClipboardEntry entry)
    {
        _lastRestoredSignature = (entry.Kind, entry.Text, entry.ImagePngBase64,
            entry.FilePaths is null ? null : string.Join('\n', entry.FilePaths));
        _lastRestoredAtUtc = DateTime.UtcNow;
        try
        {
            if (entry.Kind == ClipboardEntryKind.Text && entry.Text is not null)
                WpfClipboard.SetText(entry.Text);
            else if (entry.Kind == ClipboardEntryKind.Image && entry.ImagePreview is not null)
                WpfClipboard.SetImage(entry.ImagePreview);
            else if (entry.Kind == ClipboardEntryKind.File && entry.FilePaths is { Count: > 0 })
            {
                var collection = new System.Collections.Specialized.StringCollection();
                collection.AddRange(entry.FilePaths.ToArray());
                WpfClipboard.SetFileDropList(collection);
            }
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // The write never happened; nothing will echo back, so there's no signature
            // to leave armed. Not strictly necessary to clear it (a stale signature just
            // expires after RestoreEchoWindow) but doing so avoids a coincidental match
            // if the same content happens to be copied again for real shortly after.
            _lastRestoredSignature = null;
        }
    }

    private static byte[] EncodePng(BitmapSource bmp)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private static BitmapImage? DecodeImage(string? base64)
    {
        if (string.IsNullOrEmpty(base64)) return null;
        try
        {
            var bytes = Convert.FromBase64String(base64);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = new MemoryStream(bytes);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }
}
