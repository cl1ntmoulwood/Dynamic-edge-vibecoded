using Windows.Media.Control;
using Windows.Storage.Streams;
using Windows.System;

namespace DynamicEdge.Media;

/// <summary>Snapshot of one GSMTC session, re-read on every relevant change event.</summary>
internal sealed record MediaSnapshot(
    string SourceAppId,
    string DisplayTitle,
    string DisplayArtist,
    GlobalSystemMediaTransportControlsSessionPlaybackStatus PlaybackStatus,
    bool CanPlay,
    bool CanPause,
    bool CanSkipNext,
    bool CanSkipPrevious,
    bool CanSeek,
    TimeSpan Position,
    TimeSpan EndTime,
    TimeSpan StartTime,
    long PositionSampledAtTicks,   // Stopwatch.GetTimestamp() at the moment Position was read
    double PlaybackRate,
    IRandomAccessStreamReference? Thumbnail);

/// <summary>
/// Wraps <see cref="GlobalSystemMediaTransportControlsSessionManager"/>: enumerates every
/// app currently exposing transport controls, tracks which one the island shows, and lets
/// the UI switch between them with the numbered buttons from the reference screenshots.
///
/// GSMTC callbacks (CurrentSessionChanged, SessionsChanged, and each per-session
/// PlaybackInfoChanged/MediaPropertiesChanged/TimelinePropertiesChanged) fire on a
/// background COM thread, never the UI thread. Every callback here does the minimum work
/// off-thread (just re-request the changed property) and marshals the result back via
/// DispatcherQueue.TryEnqueue before raising SessionsChanged/ActiveChanged - callers must
/// never touch composition or WPF objects except from inside those events.
/// </summary>
internal sealed class MediaSessionService : IAsyncDisposable
{
    private readonly DispatcherQueue _dispatcher;
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private readonly List<GlobalSystemMediaTransportControlsSession> _sessions = new();
    private int _activeIndex;

    /// <summary>Raised on the UI thread whenever the session list or the active session's
    /// data changes. No payload - handlers re-read <see cref="Active"/> / <see cref="Count"/>.</summary>
    public event Action? Changed;

    public MediaSessionService(DispatcherQueue dispatcher) => _dispatcher = dispatcher;

    public int Count => _sessions.Count;
    public int ActiveIndex => _activeIndex;

    public async Task InitializeAsync()
    {
        _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        _manager.SessionsChanged += (_, _) => _dispatcher.TryEnqueue(RefreshSessionList);
        RefreshSessionList();
    }

    private void RefreshSessionList()
    {
        if (_manager is null) return;

        string? previousActiveId = _activeIndex >= 0 && _activeIndex < _sessions.Count
            ? _sessions[_activeIndex].SourceAppUserModelId
            : null;

        DetachAll();
        _sessions.Clear();
        _sessions.AddRange(_manager.GetSessions());

        foreach (var s in _sessions)
        {
            s.MediaPropertiesChanged += OnSessionPropertyChanged;
            s.PlaybackInfoChanged += OnSessionPropertyChanged;
            s.TimelinePropertiesChanged += OnSessionPropertyChanged;
        }

        // Prefer to keep showing the same app across a session-list refresh (e.g. a
        // second tab starts playing audio) rather than silently jumping to session 0.
        _activeIndex = previousActiveId is null
            ? 0
            : Math.Max(0, _sessions.FindIndex(s => s.SourceAppUserModelId == previousActiveId));

        if (_activeIndex >= _sessions.Count) _activeIndex = 0;

        Changed?.Invoke();
    }

    private void OnSessionPropertyChanged(GlobalSystemMediaTransportControlsSession sender, object args)
        => _dispatcher.TryEnqueue(() => Changed?.Invoke());

    private void DetachAll()
    {
        foreach (var s in _sessions)
        {
            s.MediaPropertiesChanged -= OnSessionPropertyChanged;
            s.PlaybackInfoChanged -= OnSessionPropertyChanged;
            s.TimelinePropertiesChanged -= OnSessionPropertyChanged;
        }
    }

    public void SelectIndex(int index)
    {
        if (index < 0 || index >= _sessions.Count || index == _activeIndex) return;
        _activeIndex = index;
        Changed?.Invoke();
    }

    public void SelectNext()
    {
        if (_sessions.Count == 0) return;
        _activeIndex = (_activeIndex + 1) % _sessions.Count;
        Changed?.Invoke();
    }

    private GlobalSystemMediaTransportControlsSession? Active =>
        _activeIndex >= 0 && _activeIndex < _sessions.Count ? _sessions[_activeIndex] : null;

    /// <summary>Resolves a human name for the AUMID. Full shell property-store / package
    /// display-name resolution is a later refinement; this covers the common cases
    /// (browsers, well-known music apps) that the reference screenshots show, and falls
    /// back to a readable guess rather than the raw AUMID string.</summary>
    public static string ResolveFriendlyName(string aumid)
    {
        foreach (var (needle, name) in KnownApps)
            if (aumid.Contains(needle, StringComparison.OrdinalIgnoreCase))
                return name;

        // AUMID commonly looks like "Publisher.App_hash!Entry" (UWP) or "path\app.exe" (Win32).
        int bang = aumid.IndexOf('!');
        string head = bang > 0 ? aumid[..bang] : aumid;
        int slash = head.LastIndexOfAny(new[] { '\\', '/' });
        if (slash >= 0) head = head[(slash + 1)..];
        return head.Replace(".exe", "", StringComparison.OrdinalIgnoreCase);
    }

    private static readonly (string Needle, string Name)[] KnownApps =
    {
        ("chrome", "Chrome"),
        ("msedge", "Edge"),
        ("firefox", "Firefox"),
        ("spotify", "Spotify"),
        ("telegram", "Telegram"),
        ("zunemusic", "Groove Music"),
        ("wmplayer", "Windows Media Player"),
        ("foobar2000", "foobar2000"),
        ("vlc", "VLC"),
    };

    /// <summary>
    /// Async by necessity, not preference: this is called from the UI thread (inside the
    /// Changed handler), and TryGetMediaPropertiesAsync is a WinRT async operation whose
    /// continuation can be scheduled back onto the calling thread's DispatcherQueue. A
    /// synchronous .GetAwaiter().GetResult() here would block that thread waiting for a
    /// continuation that cannot run until the thread is unblocked - a deadlock, not just
    /// a slow path. Awaiting properly is the only correct option.
    /// </summary>
    public async Task<MediaSnapshot?> SnapshotAsync()
    {
        var s = Active;
        if (s is null) return null;

        var props = await s.TryGetMediaPropertiesAsync();
        var playback = s.GetPlaybackInfo();
        var timeline = s.GetTimelineProperties();
        var caps = playback.Controls;

        return new MediaSnapshot(
            SourceAppId: s.SourceAppUserModelId,
            DisplayTitle: string.IsNullOrWhiteSpace(props.Title) ? "(unknown title)" : props.Title,
            DisplayArtist: props.Artist,
            PlaybackStatus: playback.PlaybackStatus,
            CanPlay: caps.IsPlayEnabled,
            CanPause: caps.IsPauseEnabled,
            CanSkipNext: caps.IsNextEnabled,
            CanSkipPrevious: caps.IsPreviousEnabled,
            CanSeek: caps.IsPlaybackPositionEnabled,
            Position: timeline.Position,
            EndTime: timeline.EndTime,
            StartTime: timeline.StartTime,
            PositionSampledAtTicks: System.Diagnostics.Stopwatch.GetTimestamp(),
            PlaybackRate: playback.PlaybackStatus ==
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing ? 1.0 : 0.0,
            Thumbnail: props.Thumbnail);
    }

    public async Task TogglePlayPauseAsync()
    {
        if (Active is not { } s) return;
        var info = s.GetPlaybackInfo();
        if (info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
            await s.TryPauseAsync();
        else
            await s.TryPlayAsync();
    }

    public async Task SkipNextAsync() { if (Active is { } s) await s.TrySkipNextAsync(); }
    public async Task SkipPreviousAsync() { if (Active is { } s) await s.TrySkipPreviousAsync(); }
    public async Task StopAsync() { if (Active is { } s) await s.TryStopAsync(); }

    /// <summary>Seeks if the session claims to support it. Returns false without throwing
    /// if it doesn't - many apps (Chrome tabs especially) report IsPlaybackPositionEnabled
    /// = false, and the UI is expected to render its scrub bar read-only in that case.</summary>
    public async Task<bool> TrySeekAsync(TimeSpan position)
    {
        if (Active is not { } s) return false;
        if (!s.GetPlaybackInfo().Controls.IsPlaybackPositionEnabled) return false;
        return await s.TryChangePlaybackPositionAsync(position.Ticks);
    }

    public ValueTask DisposeAsync()
    {
        DetachAll();
        if (_manager is not null)
            _manager.SessionsChanged -= (_, _) => { };
        return ValueTask.CompletedTask;
    }
}
