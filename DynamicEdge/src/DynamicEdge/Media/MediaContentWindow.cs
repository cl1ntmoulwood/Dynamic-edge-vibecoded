using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using DynamicEdge.Island;
using DynamicEdge.Theme;
using static DynamicEdge.Theme.ContentWindowSupport;
using GsmtcStatus = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace DynamicEdge.Media;

/// <summary>
/// Renders the media widget's actual content (art, text, transport, scrub bar, session
/// switcher) as an ordinary transparent WPF window laid directly over the composition
/// island's settled card. See <see cref="IslandWindow.SettledChanged"/> for why content
/// is shown only once the shape animation has settled rather than tracked mid-spring.
///
/// This window is only ever visible while the island is Expanded or Pinned AND the
/// active widget is Media. At every other time it is Hidden, which - unlike toggling
/// WS_EX_TRANSPARENT - guarantees it neither paints nor receives input.
/// </summary>
internal sealed class MediaContentWindow : Window
{
    private readonly MediaSessionService _media;
    private readonly IslandWindow _island;
    private readonly Action _openSettings;
    private readonly DispatcherTimer _tick;

    private readonly Image _art = new() { Width = 36, Height = 36, Stretch = Stretch.UniformToFill };
    private readonly Ellipse _artClip = new();
    private readonly TextBlock _title = new()
    {
        Foreground = Brush(Tokens.TextPrimary), FontSize = 14, FontWeight = FontWeights.SemiBold,
        TextTrimming = TextTrimming.CharacterEllipsis
    };
    private readonly TextBlock _artist = new()
    {
        Foreground = Brush(Tokens.TextSecondary), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis
    };
    private readonly Border _sourceChip = new()
    {
        Background = Brush(Tokens.SurfaceRaised), CornerRadius = new CornerRadius(10),
        Padding = new Thickness(8, 3, 8, 3)
    };
    private readonly TextBlock _sourceChipText = new() { Foreground = Brush(Tokens.TextPrimary), FontSize = 11 };
    private readonly StackPanel _sessionButtons = new() { Orientation = Orientation.Horizontal };

    private readonly Button _btnPrev = IconButton("", 30, Tokens.SurfaceRaised, Tokens.TextPrimary);
    private readonly Button _btnPlayPause = IconButton("", 40, Tokens.AccentMint, Tokens.TextOnAccent);
    private readonly Button _btnNext = IconButton("", 30, Tokens.SurfaceRaised, Tokens.TextPrimary);
    private readonly Button _btnStop = IconButton("", 26, Tokens.SurfaceDanger, Tokens.AccentDanger);
    private readonly Button _btnPin = IconButton("", 26, Tokens.SurfaceRaised, Tokens.TextSecondary);
    private readonly Button _btnSettings = IconButton("", 26, Tokens.SurfaceRaised, Tokens.TextSecondary);
    private readonly Button _btnVolume = IconButton("", 26, Tokens.SurfaceRaised, Tokens.TextSecondary);
    private readonly SystemVolumeControl _volume = new();

    // Decorative "now playing" indicator, not real audio-reactive data - GSMTC
    // exposes no waveform/spectrum, so these are a small looping height animation
    // shown only while Playing, matching the reference's equalizer-bar visual
    // without claiming to reflect the actual audio.
    private readonly Rectangle[] _waveformBars = new Rectangle[5];
    private readonly StackPanel _waveformHost = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _chevronLeft = ChevronButton("◂");
    private readonly Button _chevronRight = ChevronButton("▸");

    private readonly Rectangle _scrubTrack = new() { Fill = Brush(Tokens.Track), RadiusX = 2, RadiusY = 2 };
    private readonly Rectangle _scrubFill = new() { Fill = Brush(Tokens.AccentPurple), RadiusX = 2, RadiusY = 2 };
    private readonly Ellipse _scrubThumb = new() { Fill = Brush(Tokens.AccentPurple), Width = 10, Height = 10 };
    private readonly TextBlock _elapsedText = new() { Foreground = Brush(Tokens.TextSecondary), FontSize = 11, FontFamily = new FontFamily("Consolas") };
    private readonly TextBlock _remainingText = new() { Foreground = Brush(Tokens.TextSecondary), FontSize = 11, FontFamily = new FontFamily("Consolas") };
    private readonly Canvas _scrubCanvas = new();

    private readonly Grid _root = new();

    // Live playback extrapolation state - see the class remarks on ApplyStatic for the
    // guard conditions this implements (halt when not Playing; go stale after 10s with
    // no fresh GSMTC update).
    private TimeSpan _lastKnownPosition;
    private TimeSpan _lastKnownStart;
    private TimeSpan _lastKnownEnd;
    private long _lastSampleTicks;
    private double _rate;
    private bool _canSeek;
    private bool _isDraggingScrub;

    public MediaContentWindow(MediaSessionService media, IslandWindow island, Action openSettings)
    {
        _media = media;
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
        Width = Tokens.MediaWidth;
        Height = Tokens.MediaHeight;

        BuildLayout();
        Content = _root;

        SourceInitialized += (_, _) => ConfigureNoActivate(this);

        _media.Changed += OnMediaChanged;
        _island.SettledChanged += OnIslandSettled;

        _tick = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        _tick.Tick += OnTick;

        _btnPrev.Click += async (_, _) => await _media.SkipPreviousAsync();
        _btnNext.Click += async (_, _) => await _media.SkipNextAsync();
        _btnStop.Click += async (_, _) => await _media.StopAsync();
        _btnPlayPause.Click += async (_, _) => await _media.TogglePlayPauseAsync();
        _btnPin.Click += (_, _) => _island.TogglePin();
        _btnSettings.Click += (_, _) => _openSettings();

        _btnVolume.Click += (_, _) => { _volume.ToggleMute(); RenderVolumeGlyph(); };
        _btnVolume.MouseWheel += (_, e) =>
        {
            // Handled here, not left to bubble: the window-level MouseWheel handler
            // (see the constructor) pages between widgets, which must NOT also fire
            // while the user is scrolling to adjust volume over this specific button.
            e.Handled = true;
            if (!_volume.IsAvailable) return;
            float step = e.Delta > 0 ? 0.05f : -0.05f;
            _volume.SetVolumeScalar(_volume.GetVolumeScalar() + step);
            if (_volume.GetMute() && step > 0) _volume.SetMute(false);
            RenderVolumeGlyph();
        };
        RenderVolumeGlyph();
        BuildWaveformBars();

        _scrubCanvas.MouseLeftButtonDown += ScrubDown;
        _scrubCanvas.MouseMove += ScrubDrag;
        _scrubCanvas.MouseLeftButtonUp += ScrubUp;

        _chevronLeft.Click += (_, _) => _island.PreviousWidget();
        _chevronRight.Click += (_, _) => _island.NextWidget();

        // Retract-on-leave lives on the island, but once this window is visible it sits
        // on top and receives the real mouse enter/leave for this screen region - see
        // IslandWindow.NotifyExternalMouseEnter/Leave for why this hookup exists at all.
        MouseEnter += (_, _) => _island.NotifyExternalMouseEnter();
        MouseLeave += (_, _) => _island.NotifyExternalMouseLeave();

        // Scroll (mouse wheel or 2-finger touchpad swipe, which Windows already
        // reports as WM_MOUSEWHEEL) pages between widgets, matching the chevrons.
        MouseWheel += (_, e) => { if (e.Delta < 0) _island.NextWidget(); else _island.PreviousWidget(); };
    }

    // ------------------------------------------------------------------ layout

    private void BuildLayout()
    {
        var card = new Border
        {
            Background = Brush(Tokens.Surface),
            CornerRadius = new CornerRadius(0, 0, Tokens.CornerRadiusExpanded, Tokens.CornerRadiusExpanded),
            ClipToBounds = true
        };

        // Two rows only: [art | title/artist | chip+sessions | transport] then a
        // full-width scrub bar below. The original 5-row vertical stack (chip row, then
        // art+title in the one flexible Star row, then scrub, then time, then a
        // separately centered transport row) squeezed art+title into whatever pixels the
        // four fixed-height rows left over - at MediaHeight=154 that was ~18px for a
        // 36px-tall art circle plus two lines of text, which is exactly the overlap seen
        // in production. Putting title and transport on the SAME row also fixes the
        // dead space either side of a lone centered transport row in a 1013px-wide card:
        // the reference screenshots show one info+controls row, not a stack of five.
        var grid = new Grid { Margin = new Thickness(18, 0, 18, 0), VerticalAlignment = VerticalAlignment.Center };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Row 0: art | title/artist (fills remaining width) | chip+sessions | transport
        var mainRow = new Grid();
        mainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });   // art
        mainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // title/artist
        mainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });   // waveform
        mainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });   // chip + sessions
        mainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });   // transport

        var artHost = new Grid { Width = 36, Height = 36, ClipToBounds = true, VerticalAlignment = VerticalAlignment.Center };
        var artBg = new Ellipse { Width = 36, Height = 36, Fill = Brush(Tokens.SurfaceRaised) };
        artHost.Children.Add(artBg);
        artHost.Children.Add(_art);
        Grid.SetColumn(artHost, 0);
        mainRow.Children.Add(artHost);

        var textStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 12, 0),
            // Title/artist must not push the card wider than its fixed MediaWidth, and
            // must not shove the transport cluster off toward the far edge just because
            // a track name is long - clip to the Star column's own measured width.
            ClipToBounds = true
        };
        textStack.Children.Add(_title);
        textStack.Children.Add(_artist);
        Grid.SetColumn(textStack, 1);
        mainRow.Children.Add(textStack);

        var chipStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 16, 0)
        };
        _sourceChip.Child = _sourceChipText;
        _sessionButtons.Margin = new Thickness(6, 0, 0, 0);
        chipStack.Children.Add(_sourceChip);
        chipStack.Children.Add(_sessionButtons);
        Grid.SetColumn(chipStack, 3);
        mainRow.Children.Add(chipStack);

        _waveformHost.Margin = new Thickness(0, 0, 12, 0);
        Grid.SetColumn(_waveformHost, 2);
        mainRow.Children.Add(_waveformHost);

        var transport = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        transport.Children.Add(_btnPrev);
        transport.Children.Add(Spacer());
        transport.Children.Add(_btnPlayPause);
        transport.Children.Add(Spacer());
        transport.Children.Add(_btnNext);
        transport.Children.Add(Spacer());
        transport.Children.Add(_btnStop);
        transport.Children.Add(Spacer());
        transport.Children.Add(_btnVolume);
        transport.Children.Add(Spacer());
        transport.Children.Add(_btnPin);
        transport.Children.Add(Spacer());
        transport.Children.Add(_btnSettings);
        Grid.SetColumn(transport, 4);
        mainRow.Children.Add(transport);

        Grid.SetRow(mainRow, 0);
        grid.Children.Add(mainRow);

        // Row 1: scrub bar, full width
        _scrubCanvas.Height = 16;
        _scrubCanvas.Margin = new Thickness(0, 14, 0, 0);
        _scrubCanvas.Background = System.Windows.Media.Brushes.Transparent; // hit-test area
        _scrubTrack.Height = 4;
        _scrubFill.Height = 4;
        Canvas.SetTop(_scrubTrack, 6);
        Canvas.SetTop(_scrubFill, 6);
        Canvas.SetTop(_scrubThumb, 3);
        _scrubCanvas.Children.Add(_scrubTrack);
        _scrubCanvas.Children.Add(_scrubFill);
        _scrubCanvas.Children.Add(_scrubThumb);
        _scrubCanvas.SizeChanged += (_, _) => _scrubTrack.Width = _scrubCanvas.ActualWidth;
        Grid.SetRow(_scrubCanvas, 1);
        grid.Children.Add(_scrubCanvas);

        // Row 2: elapsed / remaining time, flanking the bar above
        var timeRow = new Grid { Margin = new Thickness(0, 2, 0, 0) };
        timeRow.Children.Add(_elapsedText);
        _remainingText.HorizontalAlignment = HorizontalAlignment.Right;
        timeRow.Children.Add(_remainingText);
        Grid.SetRow(timeRow, 2);
        grid.Children.Add(timeRow);

        // Chevrons overlay the card's outer edges, vertically centered, independent of
        // the padded content grid - matching the reference screenshots' outermost `‹ ›`.
        var overlay = new Grid();
        overlay.Children.Add(grid);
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

    private static FrameworkElement Spacer() => new Border { Width = 10 };


    // ------------------------------------------------------------ island sync

    private void OnIslandSettled(IslandState state, IslandWidget widget)
    {
        bool shouldShow = widget == IslandWidget.Media && state is IslandState.Expanded or IslandState.Pinned;

        if (!shouldShow)
        {
            Visibility = Visibility.Hidden;
            _tick.Stop();
            return;
        }

        var (x, y, w, h) = _island.GetScreenRectFor(state, widget);
        Left = x;
        Top = y;
        Width = w / _island.DpiScale;   // WPF Width/Height are DIPs; see class remarks in IslandWindow
        Height = h / _island.DpiScale;

        _btnPin.Background = Brush(_island.IsPinned ? Tokens.AccentPurple : Tokens.SurfaceRaised);
        ((TextBlock)_btnPin.Content).Foreground = Brush(_island.IsPinned ? Tokens.TextOnAccent : Tokens.TextSecondary);

        Visibility = Visibility.Visible;
        _tick.Start();
        _ = RefreshAsync();
    }

    /// <summary>
    /// Fires on every GSMTC change regardless of whether this window is currently shown -
    /// unlike RefreshAsync's full repaint, the island's ambient glow (see
    /// IslandWindow.SetMediaActive) needs to track Playing/Paused even while the widget
    /// sits Collapsed and this window is Hidden, which is true almost all the time. A
    /// version of this that only ran while Visible left the collapsed hairline unable to
    /// ever learn something was playing - caught by starting the app with Spotify already
    /// playing and watching the hairline never once acknowledge it.
    /// </summary>
    private async void OnMediaChanged()
    {
        var snap = await _media.SnapshotAsync();
        _island.SetMediaActive(snap?.PlaybackStatus == GsmtcStatus.Playing);

        if (Visibility == Visibility.Visible)
            ApplyStatic(snap);
    }

    private async Task RefreshAsync()
    {
        if (Visibility != Visibility.Visible) return;

        var snap = await _media.SnapshotAsync();
        ApplyStatic(snap);
    }

    // ------------------------------------------------------------ rendering

    private async void ApplyStatic(MediaSnapshot? snap)
    {
        if (snap is null)
        {
            // Full reset, not just the text: a session that disappears (app closed) must
            // not leave the scrub bar, source chip, or elapsed/remaining times showing a
            // stale position next to a "Nothing playing" title - that self-contradiction
            // is exactly what shipped here originally. _rate = 0 also stops OnTick
            // immediately rather than relying on its 10s staleness guard to notice.
            _title.Text = "Nothing playing";
            _artist.Text = "";
            _art.Source = null;
            _art.Clip = null;
            _btnPlayPause.IsEnabled = false;
            _btnPrev.IsEnabled = false;
            _btnNext.IsEnabled = false;
            _sessionButtons.Children.Clear();
            _sourceChipText.Text = "";
            _rate = 0;
            UpdateScrubVisual(0);
            _elapsedText.Text = "";
            _remainingText.Text = "";
            _island.SetMediaActive(false);
            SetWaveformActive(false);
            return;
        }

        _title.Text = snap.DisplayTitle;
        _artist.Text = string.IsNullOrWhiteSpace(snap.DisplayArtist) ? " " : snap.DisplayArtist;
        _sourceChipText.Text = $"{_media.ActiveIndex + 1}/{Math.Max(1, _media.Count)} • {MediaSessionService.ResolveFriendlyName(snap.SourceAppId)}";

        _btnPlayPause.IsEnabled = snap.CanPlay || snap.CanPause;
        ((TextBlock)_btnPlayPause.Content).Text = snap.PlaybackStatus == GsmtcStatus.Playing ? "" : ""; // pause : play glyphs
        _btnPrev.IsEnabled = snap.CanSkipPrevious;
        _btnNext.IsEnabled = snap.CanSkipNext;

        _island.SetMediaActive(snap.PlaybackStatus == GsmtcStatus.Playing);
        SetWaveformActive(snap.PlaybackStatus == GsmtcStatus.Playing);

        _canSeek = snap.CanSeek;
        _scrubFill.Fill = Brush(_canSeek ? Tokens.AccentPurple : Tokens.Track);
        _scrubThumb.Visibility = _canSeek ? Visibility.Visible : Visibility.Collapsed;

        _lastKnownPosition = snap.Position;
        _lastKnownStart = snap.StartTime;
        _lastKnownEnd = snap.EndTime;
        _lastSampleTicks = snap.PositionSampledAtTicks;
        _rate = snap.PlaybackRate;

        RenderSessionButtons();
        await LoadThumbnailAsync(snap.Thumbnail);
        RenderScrubStatic();
    }

    private void RenderVolumeGlyph()
    {
        if (!_volume.IsAvailable) { _btnVolume.IsEnabled = false; return; }
        bool muted = _volume.GetMute();
        ((TextBlock)_btnVolume.Content).Text = muted ? "\ue74f" : "\ue767";
    }

    private void BuildWaveformBars()
    {
        for (int i = 0; i < _waveformBars.Length; i++)
        {
            var bar = new Rectangle
            {
                Width = 3, Height = 6, Fill = Brush(Tokens.AccentMint), RadiusX = 1, RadiusY = 1,
                Margin = new Thickness(1, 0, 1, 0), VerticalAlignment = VerticalAlignment.Bottom
            };
            _waveformBars[i] = bar;
            _waveformHost.Children.Add(bar);
        }
        _waveformHost.Visibility = Visibility.Collapsed;
    }

    private void SetWaveformActive(bool active)
    {
        _waveformHost.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        foreach (var bar in _waveformBars)
        {
            bar.BeginAnimation(FrameworkElement.HeightProperty, null);
            if (!active) { bar.Height = 6; continue; }

            var anim = new System.Windows.Media.Animation.DoubleAnimation
            {
                From = 4, To = 4 + Random.Shared.Next(8, 16),
                Duration = TimeSpan.FromMilliseconds(Random.Shared.Next(280, 520)),
                AutoReverse = true, RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever,
                EasingFunction = new System.Windows.Media.Animation.SineEase()
            };
            bar.BeginAnimation(FrameworkElement.HeightProperty, anim);
        }
    }

    private void RenderSessionButtons()
    {
        _sessionButtons.Children.Clear();
        if (_media.Count <= 1) return;

        for (int i = 0; i < _media.Count; i++)
        {
            int captured = i;
            var b = new Button
            {
                Width = 20, Height = 20, Margin = new Thickness(2, 0, 0, 0),
                Background = Brush(i == _media.ActiveIndex ? Tokens.AccentMint : Tokens.SurfaceRaised),
                BorderThickness = new Thickness(0), Focusable = false,
                Content = new TextBlock
                {
                    Text = (i + 1).ToString(), FontSize = 10,
                    Foreground = Brush(i == _media.ActiveIndex ? Tokens.TextOnAccent : Tokens.TextSecondary),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                }
            };
            b.Template = CircularButtonTemplate();
            b.Click += (_, _) => _media.SelectIndex(captured);
            _sessionButtons.Children.Add(b);
        }
    }

    private async Task LoadThumbnailAsync(Windows.Storage.Streams.IRandomAccessStreamReference? thumbRef)
    {
        if (thumbRef is null) { _art.Source = null; return; }

        try
        {
            using var stream = await thumbRef.OpenReadAsync();

            // No AsStreamForRead() bridge is available through CsWinRT's generated
            // projections in this project (that extension lived in the older .NET
            // Native / System.Runtime.WindowsRuntime adapter) - read the WinRT stream
            // into a byte buffer via DataReader instead and hand WPF a plain MemoryStream.
            using var reader = new Windows.Storage.Streams.DataReader(stream);
            uint size = (uint)stream.Size;
            await reader.LoadAsync(size);
            byte[] bytes = new byte[size];
            reader.ReadBytes(bytes);

            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = new System.IO.MemoryStream(bytes);
            bmp.EndInit();
            bmp.Freeze();
            _art.Source = bmp;

            // Center-crop to a circle: an Ellipse-shaped OpacityMask over a UniformToFill
            // Image gives a true center-crop circular thumbnail without a manual crop pass.
            _art.Clip = new EllipseGeometry(new Rect(0, 0, 36, 36));
        }
        catch
        {
            // Thumbnail decode can fail for all sorts of app-specific reasons (unsupported
            // codec, session torn down mid-read); a missing thumbnail is not worth crashing
            // the content window over.
            _art.Source = null;
        }
    }

    private void RenderScrubStatic()
    {
        double total = (_lastKnownEnd - _lastKnownStart).TotalSeconds;
        double pos = (_lastKnownPosition - _lastKnownStart).TotalSeconds;
        UpdateScrubVisual(total > 0 ? Math.Clamp(pos / total, 0, 1) : 0);
        _elapsedText.Text = FormatTime(_lastKnownPosition - _lastKnownStart);
        _remainingText.Text = "-" + FormatTime(_lastKnownEnd - _lastKnownPosition);
    }

    private static string FormatTime(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }

    private void UpdateScrubVisual(double ratio)
    {
        double w = _scrubCanvas.ActualWidth;
        if (w <= 0) return;
        _scrubFill.Width = w * ratio;
        Canvas.SetLeft(_scrubThumb, Math.Clamp(w * ratio - _scrubThumb.Width / 2, 0, w - _scrubThumb.Width));
    }

    /// <summary>
    /// 60fps extrapolation between GSMTC's own coarse, event-driven timeline updates -
    /// see the class remarks in IslandWindow for why the position is *computed*, not
    /// re-queried, on every tick: P(t) = P_ref + (t_now - t_ref) * rate, clamped to
    /// [Start, End]. Halts when not Playing, and goes stale (freezes rather than
    /// extrapolating indefinitely) if no fresh GSMTC update has arrived in 10 seconds -
    /// otherwise a session that silently stopped updating would have its scrub bar run
    /// away past the real position forever.
    /// </summary>
    private void OnTick(object? sender, EventArgs e)
    {
        if (_isDraggingScrub || _rate <= 0) return;

        double secondsSinceSample = (double)(System.Diagnostics.Stopwatch.GetTimestamp() - _lastSampleTicks)
                                     / System.Diagnostics.Stopwatch.Frequency;
        if (secondsSinceSample > 10) return; // stale guard

        var extrapolated = _lastKnownPosition + TimeSpan.FromSeconds(secondsSinceSample * _rate);
        if (extrapolated > _lastKnownEnd) extrapolated = _lastKnownEnd;
        if (extrapolated < _lastKnownStart) extrapolated = _lastKnownStart;

        double total = (_lastKnownEnd - _lastKnownStart).TotalSeconds;
        double pos = (extrapolated - _lastKnownStart).TotalSeconds;
        UpdateScrubVisual(total > 0 ? Math.Clamp(pos / total, 0, 1) : 0);
        _elapsedText.Text = FormatTime(extrapolated - _lastKnownStart);
        _remainingText.Text = "-" + FormatTime(_lastKnownEnd - extrapolated);
    }

    // ------------------------------------------------------------ scrub drag

    private void ScrubDown(object sender, MouseButtonEventArgs e)
    {
        if (!_canSeek) return;
        _isDraggingScrub = true;
        _scrubCanvas.CaptureMouse();
        UpdateScrubVisual(RatioForPointer(e));
    }

    private void ScrubDrag(object sender, MouseEventArgs e)
    {
        if (!_isDraggingScrub) return;
        UpdateScrubVisual(RatioForPointer(e));
    }

    private async void ScrubUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingScrub) return;
        _isDraggingScrub = false;
        _scrubCanvas.ReleaseMouseCapture();

        double ratio = RatioForPointer(e);
        var total = _lastKnownEnd - _lastKnownStart;
        var target = _lastKnownStart + TimeSpan.FromSeconds(total.TotalSeconds * ratio);

        bool ok = await _media.TrySeekAsync(target);
        if (!ok)
        {
            // Session claimed IsPlaybackPositionEnabled but the seek itself was refused;
            // snap the thumb back rather than leave it showing a position that never
            // actually took effect.
            RenderScrubStatic();
        }
    }

    private double RatioForPointer(MouseEventArgs e)
    {
        double w = _scrubCanvas.ActualWidth;
        if (w <= 0) return 0;
        return Math.Clamp(e.GetPosition(_scrubCanvas).X / w, 0, 1);
    }
}
