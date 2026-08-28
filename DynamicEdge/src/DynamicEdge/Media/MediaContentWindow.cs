using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using DynamicEdge.Interop;
using DynamicEdge.Island;
using DynamicEdge.Theme;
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

    private readonly Button _btnPrev = TransportButton("", 30, Tokens.SurfaceRaised, Tokens.TextPrimary);
    private readonly Button _btnPlayPause = TransportButton("", 40, Tokens.AccentMint, Tokens.TextOnAccent);
    private readonly Button _btnNext = TransportButton("", 30, Tokens.SurfaceRaised, Tokens.TextPrimary);
    private readonly Button _btnStop = TransportButton("", 26, Tokens.SurfaceRaised, Tokens.TextPrimary);
    private readonly Button _btnPin = TransportButton("", 26, Tokens.SurfaceRaised, Tokens.TextSecondary);

    private readonly Rectangle _scrubTrack = new() { Fill = Brush(Tokens.Track), RadiusX = 2, RadiusY = 2 };
    private readonly Rectangle _scrubFill = new() { Fill = Brush(Tokens.AccentPurple), RadiusX = 2, RadiusY = 2 };
    private readonly Ellipse _scrubThumb = new() { Fill = Brush(Tokens.AccentPurple), Width = 12, Height = 12 };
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

    public MediaContentWindow(MediaSessionService media, IslandWindow island)
    {
        _media = media;
        _island = island;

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

        SourceInitialized += (_, _) => ConfigureNativeStyles();

        _media.Changed += OnMediaChanged;
        _island.SettledChanged += OnIslandSettled;

        _tick = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        _tick.Tick += OnTick;

        _btnPrev.Click += async (_, _) => await _media.SkipPreviousAsync();
        _btnNext.Click += async (_, _) => await _media.SkipNextAsync();
        _btnStop.Click += async (_, _) => await _media.StopAsync();
        _btnPlayPause.Click += async (_, _) => await _media.TogglePlayPauseAsync();

        _scrubCanvas.MouseLeftButtonDown += ScrubDown;
        _scrubCanvas.MouseMove += ScrubDrag;
        _scrubCanvas.MouseLeftButtonUp += ScrubUp;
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

        var grid = new Grid { Margin = new Thickness(16, 12, 16, 12) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Row 0: source chip + session switcher, right-aligned
        var topRow = new DockPanel();
        _sourceChip.Child = _sourceChipText;
        _sessionButtons.Margin = new Thickness(6, 0, 0, 0);
        var topRight = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        topRight.Children.Add(_sourceChip);
        topRight.Children.Add(_sessionButtons);
        DockPanel.SetDock(topRight, Dock.Right);
        topRow.Children.Add(topRight);
        Grid.SetRow(topRow, 0);
        grid.Children.Add(topRow);

        // Row 1: art + title/artist
        var contentRow = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        contentRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        contentRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var artHost = new Grid { Width = 36, Height = 36, ClipToBounds = true };
        var artBg = new Ellipse { Width = 36, Height = 36, Fill = Brush(Tokens.SurfaceRaised) };
        artHost.Children.Add(artBg);
        artHost.Children.Add(_art);
        Grid.SetColumn(artHost, 0);
        contentRow.Children.Add(artHost);

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        textStack.Children.Add(_title);
        textStack.Children.Add(_artist);
        Grid.SetColumn(textStack, 1);
        contentRow.Children.Add(textStack);

        Grid.SetRow(contentRow, 1);
        grid.Children.Add(contentRow);

        // Row 2: scrub bar
        _scrubCanvas.Height = 16;
        _scrubCanvas.Margin = new Thickness(0, 10, 0, 0);
        _scrubCanvas.Background = System.Windows.Media.Brushes.Transparent; // hit-test area
        _scrubTrack.Height = 4;
        _scrubFill.Height = 4;
        Canvas.SetTop(_scrubTrack, 6);
        Canvas.SetTop(_scrubFill, 6);
        Canvas.SetTop(_scrubThumb, 2);
        _scrubCanvas.Children.Add(_scrubTrack);
        _scrubCanvas.Children.Add(_scrubFill);
        _scrubCanvas.Children.Add(_scrubThumb);
        _scrubCanvas.SizeChanged += (_, _) => _scrubTrack.Width = _scrubCanvas.ActualWidth;
        Grid.SetRow(_scrubCanvas, 2);
        grid.Children.Add(_scrubCanvas);

        var timeRow = new Grid { Margin = new Thickness(0, 2, 0, 0) };
        timeRow.Children.Add(_elapsedText);
        _remainingText.HorizontalAlignment = HorizontalAlignment.Right;
        timeRow.Children.Add(_remainingText);
        Grid.SetRow(timeRow, 2);
        // time row shares row 2's space visually below the scrub canvas via margin instead
        // of a dedicated row, to keep the row count simple; give it its own row instead:
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(timeRow, 3);
        grid.Children.Add(timeRow);

        // Row 3 (was declared 4th): transport controls, centered
        var transport = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
        transport.Children.Add(_btnPin);
        transport.Children.Add(Spacer());
        transport.Children.Add(_btnPrev);
        transport.Children.Add(Spacer());
        transport.Children.Add(_btnPlayPause);
        transport.Children.Add(Spacer());
        transport.Children.Add(_btnNext);
        transport.Children.Add(Spacer());
        transport.Children.Add(_btnStop);
        Grid.SetRow(transport, 4);
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.Children.Add(transport);

        card.Child = grid;
        _root.Children.Add(card);
    }

    private static FrameworkElement Spacer() => new Border { Width = 10 };

    private static Button TransportButton(string glyph, double diameter, Windows.UI.Color bg, Windows.UI.Color fg)
    {
        var btn = new Button
        {
            Width = diameter,
            Height = diameter,
            Background = Brush(bg),
            BorderThickness = new Thickness(0),
            Content = new TextBlock
            {
                Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"),
                Foreground = Brush(fg), FontSize = diameter * 0.42,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            },
            Focusable = false
        };
        btn.Resources.Add(typeof(Button), CircularButtonStyle());
        btn.Template = CircularButtonTemplate();
        return btn;
    }

    // Minimal circular chrome without pulling in a full custom-control library: a
    // ControlTemplate that draws an Ellipse background instead of the default rectangular
    // button chrome, so these read as the filled circular icon buttons in the reference.
    private static ControlTemplate CircularButtonTemplate()
    {
        var template = new ControlTemplate(typeof(Button));
        var factory = new System.Windows.FrameworkElementFactory(typeof(Ellipse));
        factory.SetBinding(Ellipse.WidthProperty, new System.Windows.Data.Binding("ActualWidth")
        { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        factory.SetBinding(Ellipse.HeightProperty, new System.Windows.Data.Binding("ActualHeight")
        { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        factory.SetBinding(Ellipse.FillProperty, new System.Windows.Data.Binding("Background")
        { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });

        var grid = new System.Windows.FrameworkElementFactory(typeof(Grid));
        grid.AppendChild(factory);
        var content = new System.Windows.FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        grid.AppendChild(content);

        template.VisualTree = grid;
        return template;
    }

    private static Style CircularButtonStyle() => new(typeof(Button));

    // Windows.UI.Color (WinRT, used by Tokens since Windows.UI.Composition needs that
    // type too) and System.Windows.Media.Color (WPF) have identical shape but no
    // implicit conversion between them. Every brush in this window is built through this
    // one conversion point rather than converting ad hoc at each call site.
    private static SolidColorBrush Brush(Windows.UI.Color c) =>
        new(System.Windows.Media.Color.FromArgb(c.A, c.R, c.G, c.B));

    // ------------------------------------------------------------ native styles

    private IntPtr _hwnd;

    private void ConfigureNativeStyles()
    {
        _hwnd = new WindowInteropHelper(this).Handle;

        long ex = Win32.GetWindowLongPtrW(_hwnd, Win32.GWL_EXSTYLE).ToInt64();
        ex |= Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW;
        Win32.SetWindowLongPtrW(_hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex));

        var source = HwndSource.FromHwnd(_hwnd);
        source?.AddHook(WndProcHook);
    }

    private IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if ((uint)msg == Win32.WM_MOUSEACTIVATE)
        {
            handled = true;
            return new IntPtr(Win32.MA_NOACTIVATE);
        }
        return IntPtr.Zero;
    }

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

        Visibility = Visibility.Visible;
        _tick.Start();
        _ = RefreshAsync();
    }

    private async void OnMediaChanged() => await RefreshAsync();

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
            return;
        }

        _title.Text = snap.DisplayTitle;
        _artist.Text = string.IsNullOrWhiteSpace(snap.DisplayArtist) ? " " : snap.DisplayArtist;
        _sourceChipText.Text = $"{_media.ActiveIndex + 1}/{Math.Max(1, _media.Count)} • {MediaSessionService.ResolveFriendlyName(snap.SourceAppId)}";

        _btnPlayPause.IsEnabled = snap.CanPlay || snap.CanPause;
        ((TextBlock)_btnPlayPause.Content).Text = snap.PlaybackStatus == GsmtcStatus.Playing ? "" : ""; // pause : play glyphs
        _btnPrev.IsEnabled = snap.CanSkipPrevious;
        _btnNext.IsEnabled = snap.CanSkipNext;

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
