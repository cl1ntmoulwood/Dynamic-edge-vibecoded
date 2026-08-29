using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using DynamicEdge.Island;
using DynamicEdge.Theme;
using static DynamicEdge.Theme.ContentWindowSupport;

namespace DynamicEdge.Timing;

/// <summary>
/// Timer/Stopwatch widget content, laid over the island's settled Timer-shaped card. See
/// MediaContentWindow's remarks for why content lives in a separate WPF window rather
/// than inside the composition tree, and why it appears only once settled.
/// </summary>
internal sealed class TimerContentWindow : Window
{
    private static readonly TimeSpan[] Presets =
    {
        TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(25)
    };

    private readonly IslandWindow _island;
    private readonly Action _openSettings;
    private readonly TimerEngine _engine = new();
    private readonly DispatcherTimer _redrawTick;
    private DispatcherTimer? _completionTimer;

    private readonly Grid _root = new();
    private readonly Border _segTimer;
    private readonly Border _segStopwatch;
    private readonly TextBlock _segTimerText;
    private readonly TextBlock _segStopwatchText;

    private readonly TextBlock _digits = new()
    {
        FontFamily = new FontFamily("Consolas"), FontWeight = FontWeights.Bold, FontSize = 42,
        HorizontalAlignment = HorizontalAlignment.Center
    };

    private readonly StackPanel _presetRow = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Rectangle _progressTrack = new() { Fill = Brush(Tokens.Track), RadiusX = 2, RadiusY = 2, Height = 3 };
    private readonly Rectangle _progressFill = new() { Fill = Brush(Tokens.AccentMint), RadiusX = 2, RadiusY = 2, Height = 3 };

    private readonly Button _btnStartPause = IconButton("", 40, Tokens.AccentMint, Tokens.TextOnAccent);
    private readonly Button _btnReset = IconButton("", 30, Tokens.SurfaceRaised, Tokens.TextPrimary);
    private readonly Button _btnLap = IconButton("", 30, Tokens.SurfaceRaised, Tokens.TextPrimary);
    private readonly Button _btnPin = IconButton("", 26, Tokens.SurfaceRaised, Tokens.TextSecondary);
    private readonly Button _btnSettings = IconButton("", 26, Tokens.SurfaceRaised, Tokens.TextSecondary);
    private readonly StackPanel _lapList = new();

    private readonly Button _chevronLeft = ChevronButton("◂");
    private readonly Button _chevronRight = ChevronButton("▸");

    public TimerContentWindow(IslandWindow island, Action openSettings)
    {
        _island = island;
        _openSettings = openSettings;

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        Focusable = false;
        Visibility = Visibility.Hidden;
        Width = Tokens.TimerWidth;
        Height = Tokens.TimerHeight;

        _segTimerText = new TextBlock { Text = "Timer", FontSize = 12, FontWeight = FontWeights.SemiBold };
        _segStopwatchText = new TextBlock { Text = "Stopwatch", FontSize = 12, FontWeight = FontWeights.SemiBold };
        _segTimer = SegmentPill(_segTimerText);
        _segStopwatch = SegmentPill(_segStopwatchText);

        BuildLayout();
        Content = _root;

        SourceInitialized += (_, _) => ConfigureNoActivate(this);
        _island.SettledChanged += OnIslandSettled;

        _redrawTick = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(50) };
        _redrawTick.Tick += (_, _) => Redraw();

        _segTimer.MouseLeftButtonUp += (_, _) => SwitchMode(TimerMode.Timer);
        _segStopwatch.MouseLeftButtonUp += (_, _) => SwitchMode(TimerMode.Stopwatch);
        _btnStartPause.Click += (_, _) => ToggleStartPause();
        _btnReset.Click += (_, _) => { _engine.Reset(); ArmOrDisarmCompletionTimer(); Redraw(); };
        _btnLap.Click += (_, _) => { _engine.Lap(); RenderLaps(); };
        _btnPin.Click += (_, _) => _island.TogglePin();
        _btnSettings.Click += (_, _) => _openSettings();
        _chevronLeft.Click += (_, _) => _island.PreviousWidget();
        _chevronRight.Click += (_, _) => _island.NextWidget();

        // See MediaContentWindow's remarks - the island's own retract-on-leave never
        // fires once a content window is on top of it, so each content window forwards
        // its own real enter/leave here.
        MouseEnter += (_, _) => _island.NotifyExternalMouseEnter();
        MouseLeave += (_, _) => _island.NotifyExternalMouseLeave();
        MouseWheel += (_, e) => { if (e.Delta < 0) _island.NextWidget(); else _island.PreviousWidget(); };

        _engine.TimerCompleted += OnTimerCompleted;

        Redraw();
    }

    // ------------------------------------------------------------------ layout

    private static Border SegmentPill(TextBlock label) => new()
    {
        CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 5, 14, 5),
        Child = label, Cursor = System.Windows.Input.Cursors.Hand
    };

    private void BuildLayout()
    {
        var card = new Border
        {
            Background = Brush(Tokens.Surface),
            CornerRadius = new CornerRadius(0, 0, Tokens.CornerRadiusExpanded, Tokens.CornerRadiusExpanded),
            ClipToBounds = true
        };

        var content = new StackPanel { Margin = new Thickness(20, 16, 20, 16) };

        var segRow = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 12)
        };
        segRow.Children.Add(_segTimer);
        segRow.Children.Add(new Border { Width = 6 });
        segRow.Children.Add(_segStopwatch);
        content.Children.Add(segRow);

        content.Children.Add(_digits);

        var progressHost = new Grid { Margin = new Thickness(0, 10, 0, 10) };
        progressHost.Children.Add(_progressTrack);
        progressHost.Children.Add(_progressFill);
        _progressFill.HorizontalAlignment = HorizontalAlignment.Left;
        content.Children.Add(progressHost);

        _presetRow.Margin = new Thickness(0, 0, 0, 12);
        foreach (var preset in Presets)
        {
            var captured = preset;
            var pill = new Button
            {
                Content = new TextBlock { Text = FormatPresetLabel(preset), FontSize = 11, Foreground = Brush(Tokens.TextSecondary) },
                Background = Brush(Tokens.SurfaceRaised), BorderThickness = new Thickness(0),
                Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(4, 0, 4, 0),
                Focusable = false
            };
            pill.Click += (_, _) => { _engine.SetTimerDuration(captured); ArmOrDisarmCompletionTimer(); Redraw(); };
            _presetRow.Children.Add(pill);
        }
        content.Children.Add(_presetRow);

        _lapList.Margin = new Thickness(0, 0, 0, 8);
        content.Children.Add(_lapList);

        var controls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        controls.Children.Add(_btnPin);
        controls.Children.Add(new Border { Width = 12 });
        controls.Children.Add(_btnReset);
        controls.Children.Add(new Border { Width = 12 });
        controls.Children.Add(_btnStartPause);
        controls.Children.Add(new Border { Width = 12 });
        controls.Children.Add(_btnLap);
        controls.Children.Add(new Border { Width = 12 });
        controls.Children.Add(_btnSettings);
        content.Children.Add(controls);

        var overlay = new Grid();
        overlay.Children.Add(content);
        _chevronLeft.HorizontalAlignment = HorizontalAlignment.Left;
        _chevronLeft.VerticalAlignment = VerticalAlignment.Center;
        _chevronLeft.Margin = new Thickness(2, 0, 0, 0);
        _chevronRight.HorizontalAlignment = HorizontalAlignment.Right;
        _chevronRight.VerticalAlignment = VerticalAlignment.Center;
        _chevronRight.Margin = new Thickness(0, 0, 2, 0);
        overlay.Children.Add(_chevronLeft);
        overlay.Children.Add(_chevronRight);

        card.Child = overlay;
        _root.Children.Add(card);
    }

    private static string FormatPresetLabel(TimeSpan t) => $"{(int)t.TotalMinutes}m";

    // ------------------------------------------------------------ island sync

    private void OnIslandSettled(IslandState state, IslandWidget widget)
    {
        bool shouldShow = widget == IslandWidget.Timer && state is IslandState.Expanded or IslandState.Pinned;

        if (!shouldShow)
        {
            Visibility = Visibility.Hidden;
            _redrawTick.Stop();
            return;
        }

        var (x, y, w, h) = _island.GetScreenRectFor(state, widget);
        Left = x;
        Top = y;
        Width = w / _island.DpiScale;
        Height = h / _island.DpiScale;

        _btnPin.Background = Brush(_island.IsPinned ? Tokens.AccentPurple : Tokens.SurfaceRaised);
        ((TextBlock)_btnPin.Content).Foreground = Brush(_island.IsPinned ? Tokens.TextOnAccent : Tokens.TextSecondary);

        Visibility = Visibility.Visible;
        _redrawTick.Start();
        Redraw();
    }

    // ------------------------------------------------------------ behavior

    private void SwitchMode(TimerMode mode)
    {
        _engine.SwitchMode(mode);
        ArmOrDisarmCompletionTimer();
        Redraw();
    }

    private void ToggleStartPause()
    {
        if (_engine.IsRunning) _engine.Pause();
        else _engine.Start();

        ArmOrDisarmCompletionTimer();
        Redraw();
    }

    /// <summary>
    /// Schedules a one-shot DispatcherTimer for the exact instant a running countdown
    /// reaches zero, rather than waiting for the next 50ms redraw tick to notice. Torn
    /// down and re-armed on every state change (start/pause/reset/mode switch/preset
    /// change) so it never fires against a timer that was reset or switched away from
    /// in the meantime.
    /// </summary>
    private void ArmOrDisarmCompletionTimer()
    {
        _completionTimer?.Stop();
        _completionTimer = null;

        var due = _engine.TimeUntilTimerCompletes();
        if (due is not { } remaining) return;

        _completionTimer = new DispatcherTimer { Interval = remaining < TimeSpan.Zero ? TimeSpan.Zero : remaining };
        _completionTimer.Tick += (_, _) =>
        {
            _completionTimer!.Stop();
            _engine.MarkTimerExpiredIfDue();
            Redraw();
        };
        _completionTimer.Start();
    }

    private void OnTimerCompleted()
    {
        // Real Action Center toast via manual AppUserModelID + Start Menu shortcut
        // registration (see Notifications/AppIdentity.cs and ToastService.cs) - no
        // MSIX packaging needed. TryShow degrades gracefully (returns false) on any
        // failure - disabled notifications, a stale registration, an older Windows
        // build - so the sound is still played as a genuine fallback, not a redundant
        // double-notification path.
        if (!Notifications.ToastService.TryShow("Timer complete", $"Your {FormatTimer(_engine.TimerDuration)} countdown has finished"))
            System.Media.SystemSounds.Exclamation.Play();

        if (_island.State is not (IslandState.Expanded or IslandState.Pinned))
        {
            _island.SetWidget(IslandWidget.Timer);
            // The island's own hover/dwell state machine owns Expanded transitions from
            // Collapsed; forcing it open programmatically here would fight that machine
            // rather than extend it, so the visible completion signal is the sound plus
            // the red digits the next time the user looks - a deliberate, disclosed
            // scope line rather than a silent gap.
        }
    }

    // ------------------------------------------------------------ rendering

    private void Redraw()
    {
        bool isTimer = _engine.Mode == TimerMode.Timer;

        _segTimer.Background = Brush(isTimer ? Tokens.AccentMint : Tokens.SurfaceRaised);
        _segTimerText.Foreground = Brush(isTimer ? Tokens.TextOnAccent : Tokens.TextSecondary);
        _segStopwatch.Background = Brush(!isTimer ? Tokens.AccentMint : Tokens.SurfaceRaised);
        _segStopwatchText.Foreground = Brush(!isTimer ? Tokens.TextOnAccent : Tokens.TextSecondary);

        _presetRow.Visibility = isTimer ? Visibility.Visible : Visibility.Collapsed;
        _lapList.Visibility = isTimer ? Visibility.Collapsed : Visibility.Visible;
        _btnLap.Visibility = isTimer ? Visibility.Collapsed : Visibility.Visible;
        _btnLap.IsEnabled = _engine.IsRunning;

        TimeSpan display;
        double ratio;

        if (isTimer)
        {
            display = _engine.TimerRemaining();
            var total = TotalForCurrentPreset();
            ratio = total.TotalSeconds > 0 ? 1 - Math.Clamp(display.TotalSeconds / total.TotalSeconds, 0, 1) : 0;
            _digits.Text = FormatTimer(display);
            _digits.Foreground = Brush(_engine.IsExpired ? Tokens.AccentDanger
                : _engine.IsRunning ? Tokens.AccentMint : Tokens.TextPrimary);
        }
        else
        {
            display = _engine.StopwatchElapsed();
            ratio = 0; // no fixed target to show progress against while counting up
            _digits.Text = FormatStopwatch(display);
            _digits.Foreground = Brush(_engine.IsRunning ? Tokens.AccentMint : Tokens.TextPrimary);
        }

        _progressFill.Width = Math.Max(0, _progressTrack.ActualWidth) * ratio;
        _progressTrack.Visibility = isTimer ? Visibility.Visible : Visibility.Collapsed;
        _progressFill.Visibility = isTimer ? Visibility.Visible : Visibility.Collapsed;

        ((TextBlock)_btnStartPause.Content).Text = _engine.IsRunning ? "" : "";
        _btnStartPause.IsEnabled = !_engine.IsExpired || !isTimer;

        _island.SetTimerActive(_engine.IsRunning);
    }

    private TimeSpan TotalForCurrentPreset() => _engine.TimerDuration;

    private void RenderLaps()
    {
        _lapList.Children.Clear();
        int n = _engine.Laps.Count;
        for (int i = Math.Max(0, n - 3); i < n; i++)
        {
            var (split, delta) = _engine.Laps[i];
            var row = new Grid();
            row.Children.Add(new TextBlock { Text = $"Lap {i + 1}", FontSize = 10, Foreground = Brush(Tokens.TextSecondary), HorizontalAlignment = HorizontalAlignment.Left });
            row.Children.Add(new TextBlock { Text = FormatStopwatch(delta), FontSize = 10, FontFamily = new FontFamily("Consolas"), Foreground = Brush(Tokens.TextPrimary), HorizontalAlignment = HorizontalAlignment.Right });
            _lapList.Children.Add(row);
        }
    }

    private static string FormatTimer(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"mm\:ss");
    }

    private static string FormatStopwatch(TimeSpan t) => t.ToString(@"mm\:ss\.ff");
}
