namespace DynamicEdge.Timing;

internal enum TimerMode { Timer, Stopwatch }

/// <summary>
/// Drives both the countdown Timer and the count-up Stopwatch off a single timebase:
/// <see cref="DateTime.UtcNow"/> deltas, never elapsed-tick accumulation.
///
/// This is a deliberate departure from the more common Stopwatch-class-based design (and
/// from what a naive reading of "don't use DispatcherTimer as the timebase" might suggest
/// reaching for instead): System.Diagnostics.Stopwatch is backed by QueryPerformanceCounter,
/// and while modern Windows corrects QPC across sleep/resume far better than it used to,
/// reasoning about "is my elapsed time still correct after S3 sleep" is exactly the kind
/// of question best avoided rather than answered. A wall-clock delta is correct across
/// sleep/resume/timezone-doesn't-matter/whatever by construction: DateTime.UtcNow after
/// waking simply reads the real elapsed wall time, no reconciliation needed. On .NET Core
/// 2.1+ running on Windows 8+, DateTime.UtcNow itself is backed by
/// GetSystemTimePreciseAsFileTime, giving sub-millisecond resolution - plenty for a
/// hundredths-place stopwatch display.
///
/// A DispatcherTimer elsewhere (TimerContentWindow) polls this engine to redraw the
/// digits. That timer controls only how often the UI repaints; every value this class
/// returns is computed fresh from UtcNow each time, so a slow, throttled, or briefly
/// stalled redraw timer never produces a wrong elapsed/remaining value - it just repaints
/// less often, which is the correct trade and the entire point of not using the redraw
/// timer as a counter.
/// </summary>
internal sealed class TimerEngine
{
    public TimerMode Mode { get; private set; } = TimerMode.Timer;
    public bool IsRunning { get; private set; }
    public bool IsExpired { get; private set; }

    // Timer (countdown) state
    private TimeSpan _timerDuration = TimeSpan.FromMinutes(5);
    public TimeSpan TimerDuration => _timerDuration;
    private DateTime _timerEndUtc;
    // Must start equal to _timerDuration, not the TimeSpan.Zero a bare field defaults to -
    // a fresh, never-started timer showing "00:00" with a FULL progress bar (100% elapsed
    // on a timer that never ran) is exactly the visible symptom this produced before it
    // was caught by actually running the widget rather than just reading the code.
    // C# forbids a field initializer from referencing another instance field (CS0236)
    // regardless of declaration order, so this is set in the constructor instead.
    private TimeSpan _timerRemainingWhenPaused;

    public TimerEngine() => _timerRemainingWhenPaused = _timerDuration;

    // Stopwatch (count-up) state
    private TimeSpan _stopwatchAccumulated = TimeSpan.Zero;
    private DateTime _stopwatchRunStartUtc;
    private readonly List<(TimeSpan Split, TimeSpan LapDelta)> _laps = new();

    public IReadOnlyList<(TimeSpan Split, TimeSpan LapDelta)> Laps => _laps;

    /// <summary>Fires the instant a running countdown reaches zero. The caller
    /// (TimerContentWindow) schedules a one-shot timer for exactly this moment rather
    /// than waiting for the next redraw tick, so completion feels immediate rather than
    /// "up to one tick interval late".</summary>
    public event Action? TimerCompleted;

    public void SwitchMode(TimerMode mode)
    {
        if (Mode == mode) return;
        Pause();
        Mode = mode;
    }

    // ---------------------------------------------------------------- timer

    public void SetTimerDuration(TimeSpan duration)
    {
        _timerDuration = duration;
        _timerRemainingWhenPaused = duration;
        IsExpired = false;
        if (IsRunning) _timerEndUtc = DateTime.UtcNow + duration;
    }

    public TimeSpan TimerRemaining()
    {
        if (!IsRunning) return _timerRemainingWhenPaused;
        var remaining = _timerEndUtc - DateTime.UtcNow;
        return remaining < TimeSpan.Zero ? TimeSpan.Zero : remaining;
    }

    /// <summary>Seconds until TimerCompleted should fire, for the caller to arm a
    /// one-shot completion timer. Null if not running or already expired.</summary>
    public TimeSpan? TimeUntilTimerCompletes() =>
        (Mode == TimerMode.Timer && IsRunning && !IsExpired) ? TimerRemaining() : null;

    /// <summary>Call once, when the arithmetic says time is actually up (from the one-shot
    /// completion timer). Idempotent - safe to call more than once.</summary>
    public void MarkTimerExpiredIfDue()
    {
        if (Mode != TimerMode.Timer || !IsRunning || IsExpired) return;
        if (TimerRemaining() > TimeSpan.Zero) return;

        IsExpired = true;
        IsRunning = false;
        _timerRemainingWhenPaused = TimeSpan.Zero;
        TimerCompleted?.Invoke();
    }

    // ------------------------------------------------------------- stopwatch

    public TimeSpan StopwatchElapsed() =>
        IsRunning ? _stopwatchAccumulated + (DateTime.UtcNow - _stopwatchRunStartUtc) : _stopwatchAccumulated;

    public void Lap()
    {
        if (Mode != TimerMode.Stopwatch || !IsRunning) return;
        var split = StopwatchElapsed();
        var previous = _laps.Count > 0 ? _laps[^1].Split : TimeSpan.Zero;
        _laps.Add((split, split - previous));
    }

    // --------------------------------------------------------------- shared

    public void Start()
    {
        if (IsRunning) return;
        IsRunning = true;

        if (Mode == TimerMode.Timer)
        {
            if (IsExpired) return; // must Reset before starting again
            _timerEndUtc = DateTime.UtcNow + _timerRemainingWhenPaused;
        }
        else
        {
            _stopwatchRunStartUtc = DateTime.UtcNow;
        }
    }

    public void Pause()
    {
        if (!IsRunning) return;

        if (Mode == TimerMode.Timer)
            _timerRemainingWhenPaused = TimerRemaining();
        else
            _stopwatchAccumulated = StopwatchElapsed();

        IsRunning = false;
    }

    public void Reset()
    {
        IsRunning = false;
        IsExpired = false;

        if (Mode == TimerMode.Timer)
        {
            _timerRemainingWhenPaused = _timerDuration;
        }
        else
        {
            _stopwatchAccumulated = TimeSpan.Zero;
            _laps.Clear();
        }
    }
}
