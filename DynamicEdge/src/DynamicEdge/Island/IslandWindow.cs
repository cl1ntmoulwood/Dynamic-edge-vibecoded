using System.Numerics;
using System.Runtime.InteropServices;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using DynamicEdge.Interop;
using DynamicEdge.Settings;
using DynamicEdge.Theme;

namespace DynamicEdge.Island;

internal enum IslandState
{
    Hidden,
    Collapsed,
    Peeking,
    Expanded,
    Pinned
}

/// <summary>Which widget the island is currently shaped for.</summary>
internal enum IslandWidget
{
    Media,
    Timer,
    Clipboard,
    QuickLaunch,
    Battery,
    QuickControls
}

/// <summary>
/// The overlay itself: a borderless, non-activating, topmost HWND hosting a composition
/// visual tree.
///
/// Three things are worth understanding before editing this file.
///
/// 1. SQUARE TOP, ROUNDED BOTTOM.
///    Composition only offers a uniform corner radius, so the "hangs off the top edge"
///    silhouette is produced geometrically: the rounded rect is pushed
///    <see cref="Tokens.TopOverhang"/> pixels ABOVE the window's top edge and made that
///    much taller. Its top corners round off-screen and get clipped, its bottom corners
///    round inside the window. No custom path geometry.
///
/// 2. CLICK-THROUGH REQUIRES WS_EX_TRANSPARENT, NOT JUST WM_NCHITTEST.
///    An earlier version of this file returned HTTRANSPARENT from WM_NCHITTEST for every
///    point outside the island's silhouette and relied on that alone for click-through.
///    In practice that is not reliably honored for routing real clicks to a DIFFERENT
///    process's window underneath a topmost popup - it is a documented gray area, and it
///    failed live (clicks into a browser's tab strip stopped working while the window
///    sat over them, even at points where WM_NCHITTEST correctly reported HTTRANSPARENT
///    when probed directly). The fix used here is what actually works: toggle
///    WS_EX_TRANSPARENT itself, on whenever the island is not the intended input target
///    (Collapsed, Hidden) and off only while it is (Peeking, Expanded, Pinned). A window
///    with WS_EX_TRANSPARENT set is skipped entirely by the OS hit-test chain, which is
///    the actual contract, not an emergent side effect of a WM_NCHITTEST return value.
///
///    The cost is that a fully click-through window cannot receive WM_MOUSEMOVE, so hover
///    detection while collapsed uses a short GetCursorPos poll (<see cref="TimerPoll"/>)
///    instead. The moment the poll sees the cursor over the hairline, WS_EX_TRANSPARENT
///    comes off and everything from then on runs on real mouse messages.
///
///    WM_NCHITTEST is still used, but now only to shape the clickable area WITHIN the
///    window while it is interactive (e.g. the rounded bottom corners of the expanded
///    card should not be clickable) - a much smaller, better-trodden use of it than
///    routing clicks to other applications.
///
/// 3. ALT+H IS NOT OPTIONAL.
///    Any bug in (2) - a stuck WS_EX_TRANSPARENT toggle, a state machine edge case -
///    would otherwise block input to whatever is underneath with no way to recover
///    short of Task Manager. RegisterHotKey(Alt+H) forces the island to Hidden
///    (fully click-through, hover-polling stopped) independent of whatever state the
///    machine thinks it's in.
/// </summary>
internal sealed class IslandWindow : IDisposable
{
    private const string WindowClassName = "DynamicEdge.IslandHost";
    private const int HostHeight = 320;
    private const int PollIntervalMs = 40;

    private static readonly IntPtr TimerDwell = new(1);
    private static readonly IntPtr TimerPeek = new(2);
    private static readonly IntPtr TimerGrace = new(3);
    private static readonly IntPtr TimerPoll = new(4);
    private static readonly IntPtr TimerFullscreenPoll = new(6);
    private const uint FullscreenPollIntervalMs = 1500;

    /// <summary>
    /// True while a Direct3D exclusive-fullscreen app or a presentation is active and
    /// SuppressInFullscreen is on. Deliberately physically hides the HWND
    /// (ShowWindow(SW_HIDE)) rather than reusing IslandState.Hidden's zero-size
    /// animation: a topmost window that still EXISTS and is WS_VISIBLE - even sized to
    /// nothing - can still force DWM out of Independent Flip / MPO into composited mode
    /// for whatever fullscreen D3D app is running underneath, costing it real frame
    /// latency regardless of how small its content is. True suppression means the HWND
    /// itself stops being visible, not just small.
    /// </summary>
    private bool _fullscreenSuppressed;

    /// <summary>Only the two states that unambiguously mean "an exclusive fullscreen
    /// surface or presentation is on screen." QUNS_BUSY is deliberately excluded - a
    /// user who has merely turned on Focus Assist should not have the island vanish out
    /// from under them with no visual cause.</summary>
    private static bool IsFullscreenState(Win32.QUERY_USER_NOTIFICATION_STATE state) =>
        state is Win32.QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN
              or Win32.QUERY_USER_NOTIFICATION_STATE.QUNS_PRESENTATION_MODE;

    private IntPtr _hwnd;
    private Win32.WndProcDelegate _wndProc = null!;  // must outlive the window: GC would dangle the thunk
    private bool _classRegistered;
    private bool _hotkeyRegistered;

    /// <summary>Which combo actually bound, for display in Settings/About once that
    /// exists. Null if every candidate in <see cref="HotkeyCandidates"/> was already
    /// taken by another application - confirmed to happen in practice (Alt+H alone is
    /// claimed by something else on at least one real test machine), which is exactly
    /// why this is a list and not a single hardcoded combo.</summary>
    public string? BoundHotkeyLabel { get; private set; }

    private static readonly (uint Mod, uint Vk, string Label)[] HotkeyCandidates =
    {
        (Win32.MOD_ALT, Win32.VK_H, "Alt+H"),
        (Win32.MOD_CONTROL | Win32.MOD_ALT, Win32.VK_H, "Ctrl+Alt+H"),
        (Win32.MOD_WIN | Win32.MOD_ALT, Win32.VK_H, "Win+Alt+H"),
        (Win32.MOD_CONTROL | Win32.MOD_SHIFT | Win32.MOD_ALT, Win32.VK_H, "Ctrl+Shift+Alt+H"),
    };

    private Compositor _compositor = null!;
    private DesktopWindowTarget _target = null!;
    private ContainerVisual _root = null!;
    private ShapeVisual _shapeHost = null!;
    private CompositionRoundedRectangleGeometry _geometry = null!;
    private CompositionColorBrush _rimBrush = null!;

    // "Live Activity" ambient glow: while Collapsed, the hairline itself breathes a soft
    // tint when something is running in the background (media playing, timer counting
    // down) instead of sitting visually inert - the same idea as iOS's Dynamic Island
    // glowing for an ongoing background activity even when nothing is being touched.
    // Deliberately implemented as the STROKE color pulsing, not the fill: the fill stays
    // the same dark glass surface in every state, so the card's base appearance never
    // changes just because something happens to be playing.
    private bool _mediaActive;
    private bool _timerActive;

    private float _dpiScale = 1f;
    private Win32.RECT _monitorBounds;

    /// <summary>Current physical width of the actual HWND - deliberately NOT the full
    /// monitor width. It hugs 1.2x the active widget's max size, so even if click-through
    /// has an edge case, the affected screen area is bounded to roughly the card itself
    /// rather than the entire top of the display.</summary>
    private int _windowWidth;

    private bool _clickThrough;
    private bool _mouseTracking;

    private IslandState _state = IslandState.Collapsed;
    private IslandWidget _widget = IslandWidget.Media;

    // Target silhouette in physical pixels, used by the in-window WM_NCHITTEST shaping
    // (rounded-corner exclusion) while the island is interactive.
    private float _targetWidth;
    private float _targetHeight;
    private float _targetRadius;

    private SettingsService? _settings;

    /// <summary>
    /// Wires a live SettingsService in. Called once from Program.cs after both this
    /// window and the settings service exist. Everything that reads settings below falls
    /// back to the compiled-in defaults if this is never called, so the island is fully
    /// functional even before Settings exists in the object graph - which matters because
    /// Show() runs (and needs a working Collapsed state) before Program.cs gets around to
    /// constructing SettingsService.
    /// </summary>
    public void AttachSettings(SettingsService settings)
    {
        _settings = settings;
        settings.Changed += OnSettingsChanged;
    }

    /// <summary>Re-applies live so a Settings change is visible immediately rather than
    /// waiting for the next natural state transition - e.g. dragging the hairline
    /// thickness slider should resize the actual hairline in real time.</summary>
    private void OnSettingsChanged()
    {
        if (_state == IslandState.Collapsed)
            ApplyState(IslandState.Collapsed, ActivePreset);
    }

    /// <summary>The single user-selected "feel" applied to every hover-driven transition
    /// (peek, expand, retract, widget-switch reflow). The emergency Alt+H hide/show and
    /// DPI/monitor re-layout jumps deliberately do NOT use this - see their call sites.</summary>
    /// <summary>Reduce Motion overrides AnimationPresetName entirely - it is a distinct
    /// accessibility/preference knob, not just "pick the Instant preset," since a user
    /// could still want Instant available as a selectable feel while ALSO wanting a
    /// hard, unconditional override switch.</summary>
    private SpringPreset ActivePreset =>
        _settings?.ReduceMotionEnabled == true ? SpringPreset.Instant : (_settings?.ActivePreset ?? SpringPreset.Gentle);

    /// <summary>Idle hairline thickness, read fresh every time the Collapsed target size
    /// is computed - so a Settings slider change takes effect on the very next geometry
    /// pass, not just at construction time.</summary>
    private float HairlineThicknessPx => _settings?.HairlineThicknessPx ?? Tokens.HairlineThickness;

    public IslandState State => _state;
    public IslandWidget Widget => _widget;
    public bool IsPinned => _state == IslandState.Pinned;

    /// <summary>
    /// Wired to each widget's pin button. Toggles between Pinned (never auto-retracts,
    /// even on mouse leave - see OnMouseLeave's Pinned check) and Expanded. The Pinned
    /// state and its auto-retract exemption already existed in the state machine from
    /// Phase 1; nothing ever called this until now, which meant every widget's pin
    /// button was a dead click with no wired handler behind it.
    /// </summary>
    /// <summary>Toggles between Hidden and Collapsed instantly - the escape hotkey's
    /// behavior, now also shared by the tray icon's left-click and "Show/Hide Island"
    /// menu item so both entry points do exactly the same thing.</summary>
    public void ToggleVisibility() =>
        ApplyState(_state == IslandState.Hidden ? IslandState.Collapsed : IslandState.Hidden, SpringPreset.Instant);

    public void TogglePin()
    {
        if (_state == IslandState.Pinned)
            ApplyState(IslandState.Expanded, ActivePreset);
        else if (_state is IslandState.Expanded or IslandState.Peeking)
            ApplyState(IslandState.Pinned, ActivePreset);
    }

    /// <summary>
    /// Fires once a transition's spring is expected to have settled at its final state,
    /// carrying that state and the widget it settled into. Guarded by
    /// <see cref="_transitionId"/> so a state change that interrupts an in-flight spring
    /// does not produce a stale, late "settled" callback for the transition it interrupted.
    ///
    /// Content (real text/images/buttons, rendered by a separate WPF window - see
    /// Media/MediaContentWindow.cs) is deliberately NOT kept in sync with the spring
    /// while it is in flight: Windows.UI.Composition's spring animations do not expose
    /// their in-flight value synchronously, so tracking the live animated geometry from
    /// a second window would mean re-deriving the spring's analytic solution independently
    /// on the UI thread, duplicating the compositor's own math and risking the two
    /// drifting apart by a frame or two. Instead content is hidden for the ~200-450ms the
    /// shape takes to move and fades in once this event says it has arrived - a disclosed
    /// simplification, not an attempt to fake continuous tracking.
    /// </summary>
    public event Action<IslandState, IslandWidget>? SettledChanged;

    private static readonly IntPtr TimerSettle = new(5);
    private int _transitionId;

    /// <summary>The on-screen rectangle (screen coordinates, physical pixels) the settled
    /// card occupies for <paramref name="widget"/> in <paramref name="state"/> - excludes
    /// the invisible TopOverhang, since that portion never appears on screen.</summary>
    public (int X, int Y, int Width, int Height) GetScreenRectFor(IslandState state, IslandWidget widget)
    {
        float w, h;
        switch (state)
        {
            case IslandState.Collapsed or IslandState.Hidden:
                w = Tokens.HairlineWidth; h = state == IslandState.Hidden ? 0f : HairlineThicknessPx;
                break;
            default:
                (w, h) = SizeForWidget(widget);
                break;
        }

        int wPx = (int)MathF.Round(w * _dpiScale);
        int hPx = (int)MathF.Round(h * _dpiScale);
        int x = _monitorBounds.Left + _monitorBounds.Width / 2 - wPx / 2;
        int y = _monitorBounds.Top;
        return (x, y, wPx, hPx);
    }

    /// <summary>DPI scale for the monitor the island currently lives on, so content
    /// windows can convert their own logical layout consistently.</summary>
    public float DpiScale => _dpiScale;

    public void Show()
    {
        RegisterClass();
        CreateHost();
        InitComposition();
        ApplyState(IslandState.Collapsed, SpringPreset.Instant);
        Win32.ShowWindow(_hwnd, Win32.SW_SHOWNOACTIVATE);
        Win32.SetTimer(_hwnd, TimerFullscreenPoll, FullscreenPollIntervalMs, IntPtr.Zero);
    }

    // ------------------------------------------------------------------ window

    private void RegisterClass()
    {
        if (_classRegistered) return;

        _wndProc = WndProc;

        var wc = new Win32.WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<Win32.WNDCLASSEXW>(),
            style = 0,
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = Win32.GetModuleHandleW(null),
            // NULL background brush: DWM must never paint anything behind the composition
            // tree, or the transparent regions come back as solid black.
            hbrBackground = IntPtr.Zero,
            hCursor = IntPtr.Zero,
            lpszClassName = Marshal.StringToHGlobalUni(WindowClassName)
        };

        if (Win32.RegisterClassExW(ref wc) == 0)
        {
            int err = Marshal.GetLastWin32Error();
            // 1410 = ERROR_CLASS_ALREADY_EXISTS, fine on a second Show().
            if (err != 1410)
                throw new InvalidOperationException($"RegisterClassEx failed: {err}");
        }

        _classRegistered = true;
    }

    private void CreateHost()
    {
        _monitorBounds = GetPrimaryMonitorBounds();

        // _dpiScale is refined right after the window exists (GetDpiForWindow needs an
        // hwnd); this first pass just needs *a* reasonable starting width.
        _windowWidth = Math.Min(ComputeWindowWidthPx(_widget), _monitorBounds.Width);
        int x = _monitorBounds.Left + (_monitorBounds.Width - _windowWidth) / 2;

        const uint exStyle =
            Win32.WS_EX_NOREDIRECTIONBITMAP |  // required for composition transparency
            Win32.WS_EX_TOPMOST |
            Win32.WS_EX_TOOLWINDOW |           // keep it out of the taskbar and Alt+Tab
            Win32.WS_EX_NOACTIVATE |           // never steal focus from the app underneath
            Win32.WS_EX_TRANSPARENT;           // start fully click-through; see class remarks

        _hwnd = Win32.CreateWindowExW(
            exStyle,
            WindowClassName,
            "Dynamic Edge",
            Win32.WS_POPUP,
            x, _monitorBounds.Top, _windowWidth, HostHeight,
            IntPtr.Zero, IntPtr.Zero, Win32.GetModuleHandleW(null), IntPtr.Zero);

        if (_hwnd == IntPtr.Zero)
            throw new InvalidOperationException($"CreateWindowEx failed: {Marshal.GetLastWin32Error()}");

        _clickThrough = true;

        uint dpi = Win32.GetDpiForWindow(_hwnd);
        _dpiScale = dpi <= 0 ? 1f : dpi / 96f;

        // Refine width now that real DPI is known, and recenter if it moved.
        int refined = Math.Min(ComputeWindowWidthPx(_widget), _monitorBounds.Width);
        if (refined != _windowWidth)
        {
            _windowWidth = refined;
            int nx = _monitorBounds.Left + (_monitorBounds.Width - _windowWidth) / 2;
            Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, nx, _monitorBounds.Top,
                _windowWidth, HostHeight, Win32.SWP_NOACTIVATE);
        }

        RegisterEscapeHotkey();
    }

    /// <summary>
    /// Escape hatch independent of the state machine. If click-through ever gets stuck
    /// wrong, this forces Hidden regardless of what the state machine thinks is going on.
    ///
    /// Alt+H alone is NOT reliable: on real hardware it is already claimed by other
    /// installed software often enough that RegisterHotKey simply returns false with no
    /// exception and no window message - a silent failure that would otherwise leave the
    /// escape hatch nonexistent without any indication. So this tries a short list of
    /// increasingly unusual combos and keeps the first one that binds.
    /// </summary>
    private void RegisterEscapeHotkey()
    {
        foreach (var (mod, vk, label) in HotkeyCandidates)
        {
            if (Win32.RegisterHotKey(_hwnd, Win32.HotkeyIdToggle, mod | Win32.MOD_NOREPEAT, vk))
            {
                _hotkeyRegistered = true;
                BoundHotkeyLabel = label;
                return;
            }
        }

        // Every candidate was already taken. Not fatal - click-through still defaults
        // to Collapsed being fully click-through with only a small hover-reactive
        // hairline - but there is now no keyboard override if that ever misbehaves.
        // Settings/About (a later phase) must surface this rather than stay silent.
        _hotkeyRegistered = false;
        BoundHotkeyLabel = null;
    }

    private static Win32.RECT GetPrimaryMonitorBounds()
    {
        var origin = new Win32.POINT { X = 0, Y = 0 };
        IntPtr mon = Win32.MonitorFromPoint(origin, Win32.MONITOR_DEFAULTTOPRIMARY);

        var mi = new Win32.MONITORINFO { cbSize = Marshal.SizeOf<Win32.MONITORINFO>() };
        Win32.GetMonitorInfoW(mon, ref mi);

        // Deliberately rcMonitor, not rcWork: a flush-to-edge dock must use full monitor
        // bounds. rcWork is inset by the taskbar and would leave a gap at the top.
        return mi.rcMonitor;
    }

    private int ComputeWindowWidthPx(IslandWidget widget)
    {
        (float w, _) = SizeForWidget(widget);
        float logicalMax = MathF.Max(Tokens.HairlineWidth, w) * 1.2f;
        return (int)MathF.Ceiling(logicalMax * _dpiScale);
    }

    /// <summary>Resizes and recenters the real HWND when the active widget's footprint
    /// changes. Called at widget switches and DPI/monitor changes, never per animation
    /// frame - the spring animates the geometry INSIDE this window, not the window itself.</summary>
    private void EnsureWindowWidthFor(IslandWidget widget)
    {
        int needed = Math.Min(ComputeWindowWidthPx(widget), _monitorBounds.Width);
        if (needed == _windowWidth) return;

        _windowWidth = needed;
        int nx = _monitorBounds.Left + (_monitorBounds.Width - _windowWidth) / 2;
        Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, nx, _monitorBounds.Top,
            _windowWidth, HostHeight, Win32.SWP_NOACTIVATE);

        SizeVisuals();
        StartOffsetExpression();
    }

    // ------------------------------------------------------------- composition

    private void InitComposition()
    {
        _compositor = new Compositor();
        _target = CompositionInterop.CreateDesktopWindowTarget(_compositor, _hwnd, isTopmost: true);

        _root = _compositor.CreateContainerVisual();
        _target.Root = _root;

        // Size is set EXPLICITLY rather than via RelativeSizeAdjustment: a
        // DesktopWindowTarget's root has no laid-out parent to be relative to, so the
        // adjustment resolves to zero. A ShapeVisual clips its shapes to its own Size,
        // so a zero size renders nothing at all - silently, with no error.
        _shapeHost = _compositor.CreateShapeVisual();
        _root.Children.InsertAtTop(_shapeHost);
        SizeVisuals();

        _geometry = _compositor.CreateRoundedRectangleGeometry();
        _geometry.CornerRadius = new Vector2(Tokens.CornerRadiusCollapsed * _dpiScale);
        _geometry.Size = new Vector2(
            Tokens.HairlineWidth * _dpiScale,
            (Tokens.HairlineThickness + Tokens.TopOverhang) * _dpiScale);

        var shape = _compositor.CreateSpriteShape(_geometry);

        // Vertical two-stop gradient rather than a flat fill: a barely-lighter top edge
        // reads as a lit glass surface instead of a flat cutout, at the two-color extreme
        // that stays legible even on a 5px hairline (a wider gradient band would just
        // look like banding at that thickness).
        var fillGradient = _compositor.CreateLinearGradientBrush();
        fillGradient.StartPoint = new Vector2(0, 0);
        fillGradient.EndPoint = new Vector2(0, 1);
        fillGradient.ColorStops.Add(_compositor.CreateColorGradientStop(0f, Tokens.SurfaceHighlight));
        fillGradient.ColorStops.Add(_compositor.CreateColorGradientStop(1f, Tokens.Surface));
        shape.FillBrush = fillGradient;

        // Rim light: a hairline stroke that pulses to an accent tint for the ambient
        // "something is running" glow (see SetMediaActive/SetTimerActive) and otherwise
        // sits at a faint, quiescent white.
        _rimBrush = _compositor.CreateColorBrush(Tokens.RimLightBase);
        shape.StrokeBrush = _rimBrush;
        shape.StrokeThickness = MathF.Max(1f, 1.25f * _dpiScale);

        _shapeHost.Shapes.Add(shape);

        StartOffsetExpression();
    }

    /// <summary>
    /// Horizontal centring and the upward overhang, expressed as a driven relationship
    /// rather than a second animation, so width and position can never drift apart
    /// mid-spring. windowW is a scalar parameter rather than a reference to the host
    /// visual's Size so this does not depend on RelativeSizeAdjustment resolving.
    /// </summary>
    private void StartOffsetExpression()
    {
        var offset = _compositor.CreateExpressionAnimation(
            "Vector2((windowW - geo.Size.X) / 2.0f, -overhang)");
        offset.SetReferenceParameter("geo", _geometry);
        offset.SetScalarParameter("windowW", _windowWidth);
        offset.SetScalarParameter("overhang", Tokens.TopOverhang * _dpiScale);
        _geometry.StartAnimation("Offset", offset);
    }

    /// <summary>Explicit sizes for the target root and shape host, in physical pixels.</summary>
    private void SizeVisuals()
    {
        var size = new Vector2(_windowWidth, HostHeight);
        _root.Size = size;
        _shapeHost.Size = size;
    }

    // ------------------------------------------------------------------- state

    private static (float w, float h) SizeForWidget(IslandWidget widget) => widget switch
    {
        IslandWidget.Timer => (Tokens.TimerWidth, Tokens.TimerHeight),
        IslandWidget.Clipboard => (Tokens.ClipboardWidth, Tokens.ClipboardHeight),
        IslandWidget.QuickLaunch => (Tokens.QuickLaunchWidth, Tokens.QuickLaunchHeight),
        IslandWidget.Battery => (Tokens.BatteryWidth, Tokens.BatteryHeight),
        IslandWidget.QuickControls => (Tokens.QuickControlsWidth, Tokens.QuickControlsHeight),
        _ => (Tokens.MediaWidth, Tokens.MediaHeight)
    };

    public void SetWidget(IslandWidget widget)
    {
        if (_widget == widget) return;
        _widget = widget;
        EnsureWindowWidthFor(widget);

        if (_state is IslandState.Expanded or IslandState.Pinned)
        {
            ApplyState(_state, ActivePreset);
            ReconcileCursorAfterResize();
        }
    }

    /// <summary>
    /// Switching to a narrower widget (e.g. Media's 1013px card to Battery's 450px one)
    /// can leave a stationary cursor outside the newly-resized card's bounds - the card
    /// shrank out from under it. Left alone, whichever content window used to be under
    /// the cursor reports a real MouseLeave for its old, wider bounds, which arms the
    /// normal retract-grace timer and the island collapses immediately after a switch
    /// the user just deliberately triggered (via chevron click or scroll) - caught by
    /// exercising exactly this: paging from a wide widget to a narrower one with the
    /// cursor sitting still near the old card's edge.
    ///
    /// The fix is not to unconditionally cancel the retract (that would leave the
    /// island stuck open forever if the cursor genuinely is outside and never moves
    /// again - no future real MouseLeave would fire for bounds the cursor was never
    /// inside). Instead: check the cursor against the NEW target silhouette right now.
    /// Inside -> cancel any pending retract, matching NotifyExternalMouseEnter. Outside
    /// -> arm a FRESH full grace window rather than trust whatever partially-elapsed
    /// (or already-fired) timer state existed before the resize.
    /// </summary>
    private void ReconcileCursorAfterResize()
    {
        if (!Win32.GetCursorPos(out var p)) return;

        var local = p;
        Win32.ScreenToClient(_hwnd, ref local);

        Win32.KillTimer(_hwnd, TimerGrace);

        if (HitTest(local.X, local.Y)) return;

        if (_state != IslandState.Pinned)
            Win32.SetTimer(_hwnd, TimerGrace, (uint)RetractGraceMs, IntPtr.Zero);
    }

    /// <summary>Paging order for the left/right chevrons. Append new widgets here as
    /// they're built (Clipboard shelf is next) rather than in each content window.</summary>
    private static readonly IslandWidget[] WidgetOrder =
    {
        IslandWidget.Media, IslandWidget.Timer, IslandWidget.Clipboard,
        IslandWidget.QuickLaunch, IslandWidget.Battery, IslandWidget.QuickControls
    };

    public void NextWidget() => SetWidget(WidgetOrder[(Array.IndexOf(WidgetOrder, _widget) + 1) % WidgetOrder.Length]);
    public void PreviousWidget() => SetWidget(WidgetOrder[(Array.IndexOf(WidgetOrder, _widget) - 1 + WidgetOrder.Length) % WidgetOrder.Length]);

    private void ApplyState(IslandState state, SpringPreset preset)
    {
        _state = state;
        RefreshAmbientGlow(); // stop pulsing the instant it leaves Collapsed, (re)start it the instant it returns

        float w, h, r;
        switch (state)
        {
            case IslandState.Hidden:
                w = Tokens.HairlineWidth;
                h = 0f;
                r = Tokens.CornerRadiusCollapsed;
                SetClickThrough(passthrough: true, enablePoll: false);
                break;

            case IslandState.Collapsed:
                w = Tokens.HairlineWidth;
                h = HairlineThicknessPx;
                r = Tokens.CornerRadiusCollapsed;
                SetClickThrough(passthrough: true, enablePoll: true);
                break;

            case IslandState.Peeking:
                // A small deliberate tease: slightly wider and a few px taller, enough to
                // read as "this is alive" without committing to the full card.
                (float pw, _) = SizeForWidget(_widget);
                w = Tokens.HairlineWidth + (pw - Tokens.HairlineWidth) * 0.18f;
                h = Tokens.HairlineThickness + 9f;
                r = 8f;
                SetClickThrough(passthrough: false, enablePoll: false);
                break;

            default: // Expanded / Pinned
                (w, h) = SizeForWidget(_widget);
                r = Tokens.CornerRadiusExpanded;
                SetClickThrough(passthrough: false, enablePoll: false);
                break;
        }

        _targetWidth = w * _dpiScale;
        _targetHeight = h * _dpiScale;
        _targetRadius = r * _dpiScale;

        AnimateTo(_targetWidth, _targetHeight, _targetRadius, preset);

        // Schedule the "settled" notification for whenever this spring should have
        // finished. _transitionId invalidates any settle timer left over from a
        // transition this one interrupted.
        int myTransition = ++_transitionId;
        Win32.KillTimer(_hwnd, TimerSettle);
        Win32.SetTimer(_hwnd, TimerSettle, (uint)Math.Max(1, preset.SettleMs), IntPtr.Zero);
        _pendingSettleTransition = myTransition;
        _pendingSettleState = state;
        _pendingSettleWidget = _widget;
    }

    private int _pendingSettleTransition;
    private IslandState _pendingSettleState;
    private IslandWidget _pendingSettleWidget;

    private void AnimateTo(float width, float height, float radius, SpringPreset preset)
    {
        var size = _compositor.CreateSpringVector2Animation();
        size.DampingRatio = preset.DampingRatio;
        size.Period = preset.Period;
        size.FinalValue = new Vector2(width, height + Tokens.TopOverhang * _dpiScale);
        _geometry.StartAnimation("Size", size);

        var corner = _compositor.CreateSpringVector2Animation();
        corner.DampingRatio = preset.DampingRatio;
        corner.Period = preset.Period;
        corner.FinalValue = new Vector2(radius);
        _geometry.StartAnimation("CornerRadius", corner);
    }

    /// <summary>Call whenever the media widget's playback status changes. Only the
    /// Playing/not-Playing edge matters here, not every snapshot refresh.</summary>
    public void SetMediaActive(bool isPlaying)
    {
        if (_mediaActive == isPlaying) return;
        _mediaActive = isPlaying;
        RefreshAmbientGlow();
    }

    /// <summary>Call whenever the timer/stopwatch engine's running state changes.</summary>
    public void SetTimerActive(bool isRunning)
    {
        if (_timerActive == isRunning) return;
        _timerActive = isRunning;
        RefreshAmbientGlow();
    }

    /// <summary>
    /// Starts or stops the hairline's breathing rim-light based on (state == Collapsed)
    /// AND at least one background activity flag. Media takes priority over the timer
    /// when both are true - there is nowhere for two simultaneous tints to go on a single
    /// 5px stroke, and playback is the more common of the two long-running activities.
    /// Pulses only while Collapsed: while Peeking/Expanded/Pinned the real widget content
    /// already shows this information directly, so a glowing rim behind it would be both
    /// redundant and, since a content window sits on top then, invisible anyway.
    /// </summary>
    private void RefreshAmbientGlow()
    {
        Windows.UI.Color? tint = _mediaActive ? Tokens.AccentMint
            : _timerActive ? Tokens.AccentBlue
            : null;

        if (tint is { } t && _state == IslandState.Collapsed)
        {
            var low = Windows.UI.Color.FromArgb(40, t.R, t.G, t.B);
            var high = Windows.UI.Color.FromArgb(190, t.R, t.G, t.B);

            var pulse = _compositor.CreateColorKeyFrameAnimation();
            pulse.InsertKeyFrame(0f, low);
            pulse.InsertKeyFrame(0.5f, high);
            pulse.InsertKeyFrame(1f, low);
            pulse.Duration = TimeSpan.FromMilliseconds(1800);
            pulse.IterationBehavior = AnimationIterationBehavior.Forever;
            _rimBrush.StartAnimation("Color", pulse);
        }
        else
        {
            _rimBrush.StopAnimation("Color");
            _rimBrush.Color = Tokens.RimLightBase;
        }
    }

    /// <summary>
    /// The one and only place WS_EX_TRANSPARENT is touched. See class remarks for why
    /// this - not WM_NCHITTEST - is what makes clicks reach the window underneath.
    /// </summary>
    /// <param name="enablePoll">Whether the hover-detection poll timer should run while
    /// click-through is on. True for Collapsed (idle, should react to hover). False for
    /// Hidden (inert; only the Alt+H hotkey brings it back) and for the non-click-through
    /// states (poll is meaningless once real mouse messages are already flowing).</param>
    private void SetClickThrough(bool passthrough, bool enablePoll)
    {
        _clickThrough = passthrough;

        long ex = Win32.GetWindowLongPtrW(_hwnd, Win32.GWL_EXSTYLE).ToInt64();
        ex = passthrough ? (ex | Win32.WS_EX_TRANSPARENT) : (ex & ~(long)Win32.WS_EX_TRANSPARENT);
        Win32.SetWindowLongPtrW(_hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex));

        // SWP_FRAMECHANGED flushes the extended-style change; without it Windows can
        // keep hit-testing against the stale style until some unrelated geometry change.
        Win32.SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0,
            Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_FRAMECHANGED);

        if (passthrough && enablePoll)
        {
            _mouseTracking = false; // real WM_MOUSEMOVE stops arriving; re-arm on the way back in
            Win32.SetTimer(_hwnd, TimerPoll, PollIntervalMs, IntPtr.Zero);
        }
        else
        {
            Win32.KillTimer(_hwnd, TimerPoll);
        }
    }

    // --------------------------------------------------------------- hit test

    /// <summary>
    /// Point-in-silhouette against the CURRENT target shape: square top corners, rounded
    /// bottom corners. Used only while the island is interactive (click-through is off),
    /// to keep the rounded corners themselves from swallowing clicks that land in the
    /// window's rectangular bounds but outside the visible card.
    /// </summary>
    private bool HitTest(int clientX, int clientY)
    {
        float grace = _state == IslandState.Collapsed ? Tokens.HoverGrace * _dpiScale : 0f;

        float halfW = _targetWidth / 2f + grace;
        float centerX = _windowWidth / 2f;
        float x0 = centerX - halfW;
        float x1 = centerX + halfW;
        float y0 = 0f;
        float y1 = _targetHeight + grace;

        if (clientX < x0 || clientX > x1 || clientY < y0 || clientY > y1)
            return false;

        float r = _targetRadius;
        if (r <= 0.5f) return true;

        // Only the bottom two corners are rounded; the top is flush with the screen edge.
        if (clientY > y1 - r)
        {
            if (clientX < x0 + r)
            {
                float dx = clientX - (x0 + r), dy = clientY - (y1 - r);
                return dx * dx + dy * dy <= r * r;
            }
            if (clientX > x1 - r)
            {
                float dx = clientX - (x1 - r), dy = clientY - (y1 - r);
                return dx * dx + dy * dy <= r * r;
            }
        }

        return true;
    }

    // --------------------------------------------------------------- wndproc

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case Win32.WM_NCHITTEST:
            {
                // Only relevant while click-through is off; shapes the rounded-corner
                // exclusion within an otherwise-interactive window. See class remarks -
                // this is deliberately NOT relied on to route clicks to other windows.
                var pt = new Win32.POINT { X = Win32.GetXLParam(lParam), Y = Win32.GetYLParam(lParam) };
                Win32.ScreenToClient(hWnd, ref pt);
                return HitTest(pt.X, pt.Y) ? new IntPtr(Win32.HTCLIENT) : new IntPtr(Win32.HTTRANSPARENT);
            }

            case Win32.WM_MOUSEACTIVATE:
                // Interact without ever taking focus from the app underneath.
                return new IntPtr(Win32.MA_NOACTIVATE);

            case Win32.WM_ERASEBKGND:
                // Composition owns every pixel; letting GDI erase causes black flashes.
                return new IntPtr(1);

            case Win32.WM_MOUSEMOVE:
                OnMouseMove();
                return IntPtr.Zero;

            case Win32.WM_MOUSELEAVE:
                _mouseTracking = false;
                OnMouseLeave();
                return IntPtr.Zero;

            case Win32.WM_MOUSEWHEEL:
            {
                // Only reachable while Peeking (before a content window covers the
                // island) - see MediaContentWindow/TimerContentWindow/etc. for the
                // equivalent forward once a widget is actually Expanded and its own
                // window sits on top and receives the real wheel messages instead.
                int delta = unchecked((short)((long)wParam >> 16));
                if (delta < 0) NextWidget();
                else if (delta > 0) PreviousWidget();
                return IntPtr.Zero;
            }

            case Win32.WM_LBUTTONDOWN:
                // Only reachable during Peeking: once a widget is Expanded/Pinned, its
                // content window (a separate, higher WPF window - see Media/Timer
                // ContentWindow) sits on top and consumes the click first. A click while
                // still peeking reads as "I want this open now" - skip the remaining
                // dwell and commit straight to Expanded rather than waiting it out.
                if (_state == IslandState.Peeking)
                {
                    Win32.KillTimer(_hwnd, TimerPeek);
                    ApplyState(IslandState.Expanded, ActivePreset);
                }
                return IntPtr.Zero;

            case Win32.WM_TIMER:
                OnTimer(wParam);
                return IntPtr.Zero;

            case Win32.WM_HOTKEY:
                if (wParam.ToInt32() == Win32.HotkeyIdToggle)
                    ToggleVisibility();
                return IntPtr.Zero;

            case Win32.WM_DPICHANGED:
            case Win32.WM_DISPLAYCHANGE:
                Reposition();
                return IntPtr.Zero;

            case Win32.WM_DESTROY:
                return IntPtr.Zero;
        }

        return Win32.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private void OnMouseMove()
    {
        if (!_mouseTracking)
        {
            var tme = new Win32.TRACKMOUSEEVENT
            {
                cbSize = (uint)Marshal.SizeOf<Win32.TRACKMOUSEEVENT>(),
                dwFlags = Win32.TME_LEAVE,
                hwndTrack = _hwnd,
                dwHoverTime = 0
            };
            Win32.TrackMouseEvent(ref tme);
            _mouseTracking = true;
        }

        // Any movement inside the island cancels a pending retract.
        Win32.KillTimer(_hwnd, TimerGrace);

        if (_state == IslandState.Collapsed)
            Win32.SetTimer(_hwnd, TimerDwell, (uint)DwellMs, IntPtr.Zero);
    }

    private void OnMouseLeave()
    {
        Win32.KillTimer(_hwnd, TimerDwell);
        Win32.KillTimer(_hwnd, TimerPeek);

        if (_state == IslandState.Pinned) return;

        // "Auto-Collapse to Thin Line Strip" OFF: never arm the retract timer at all, so
        // whatever is currently open (Peeking or Expanded) simply stays that way until the
        // user explicitly does something else - Pin's per-session hold generalized into a
        // standing default rather than a one-off.
        if (_settings?.AutoCollapseEnabled == false) return;

        Win32.SetTimer(_hwnd, TimerGrace, (uint)RetractGraceMs, IntPtr.Zero);
    }

    private int DwellMs => _settings?.DwellMs ?? InteractionTiming.DwellMs;
    private int RetractGraceMs => _settings?.RetractGraceMs ?? InteractionTiming.RetractGraceMs;

    /// <summary>
    /// Widgets are only content-window-covered while Expanded/Pinned - exactly the
    /// states where retract-on-leave matters. Content windows call these on their own
    /// WPF MouseEnter/MouseLeave.
    ///
    /// Found via actually taking a "collapsed" screenshot for the README and getting a
    /// fully expanded card back instead, with the cursor sitting motionless on the far
    /// side of the screen for several seconds: once a widget's content window (Media/
    /// Timer/Clipboard) is shown, it sits topmost, directly over the island's own HWND,
    /// and receives every subsequent mouse message for that screen region itself. The
    /// island's own WM_MOUSEMOVE/WM_MOUSELEAVE handlers - OnMouseMove/OnMouseLeave above -
    /// only ever ran during the brief Collapsed-to-Peeking-to-Expanded window, before any
    /// content window existed to cover it. Once expanded, the cursor's real enter/leave
    /// events belong to the content window; the island underneath is never told the
    /// cursor left and had no way to auto-retract again. Not a cosmetic gap - every
    /// widget got stuck open indefinitely the first time this was actually exercised.
    /// </summary>
    public void NotifyExternalMouseEnter() => Win32.KillTimer(_hwnd, TimerGrace);

    public void NotifyExternalMouseLeave() => OnMouseLeave();

    private void OnTimer(IntPtr id)
    {
        // All four timers are Win32 WM_TIMER, so callbacks arrive on the UI thread and
        // can touch composition directly. A System.Threading.Timer here would fire on a
        // threadpool thread and would need marshalling back to the DispatcherQueue.
        if (id == TimerFullscreenPoll)
        {
            bool shouldSuppress = _settings?.SuppressInFullscreen != false
                && Win32.SHQueryUserNotificationState(out var uns) == 0
                && IsFullscreenState(uns);

            if (shouldSuppress != _fullscreenSuppressed)
            {
                _fullscreenSuppressed = shouldSuppress;
                Win32.ShowWindow(_hwnd, shouldSuppress ? Win32.SW_HIDE : Win32.SW_SHOWNOACTIVATE);
            }
        }
        else if (id == TimerPoll)
        {
            if (_state != IslandState.Collapsed) { Win32.KillTimer(_hwnd, TimerPoll); return; }
            if (!Win32.GetCursorPos(out var p)) return;

            var local = p;
            Win32.ScreenToClient(_hwnd, ref local);
            if (HitTest(local.X, local.Y))
            {
                // Cursor is over the hairline. Turn off click-through so real mouse
                // messages start flowing, then proceed exactly as OnMouseMove would.
                SetClickThrough(passthrough: false, enablePoll: false);
                Win32.SetTimer(_hwnd, TimerDwell, (uint)DwellMs, IntPtr.Zero);
            }
        }
        else if (id == TimerDwell)
        {
            Win32.KillTimer(_hwnd, TimerDwell);
            if (_state == IslandState.Collapsed)
            {
                ApplyState(IslandState.Peeking, ActivePreset);
                Win32.SetTimer(_hwnd, TimerPeek, InteractionTiming.PeekToExpandMs, IntPtr.Zero);
            }
        }
        else if (id == TimerPeek)
        {
            Win32.KillTimer(_hwnd, TimerPeek);
            if (_state == IslandState.Peeking)
                ApplyState(IslandState.Expanded, ActivePreset);
        }
        else if (id == TimerSettle)
        {
            Win32.KillTimer(_hwnd, TimerSettle);
            // Only fire if nothing re-triggered ApplyState since this timer was armed -
            // otherwise this is a stale notification for a transition that no longer matters.
            if (_pendingSettleTransition == _transitionId)
                SettledChanged?.Invoke(_pendingSettleState, _pendingSettleWidget);
        }
        else if (id == TimerGrace)
        {
            Win32.KillTimer(_hwnd, TimerGrace);

            // Cheap hysteresis: if the cursor came back inside the silhouette during the
            // grace window, stay open. Click-through is off in every state that can reach
            // here, so ScreenToClient/HitTest against real coordinates is valid.
            if (Win32.GetCursorPos(out var p))
            {
                var local = p;
                Win32.ScreenToClient(_hwnd, ref local);
                if (HitTest(local.X, local.Y)) return;
            }

            if (_state != IslandState.Pinned)
                ApplyState(IslandState.Collapsed, ActivePreset);
        }
    }

    private void Reposition()
    {
        _monitorBounds = GetPrimaryMonitorBounds();

        uint dpi = Win32.GetDpiForWindow(_hwnd);
        _dpiScale = dpi <= 0 ? 1f : dpi / 96f;

        _windowWidth = Math.Min(ComputeWindowWidthPx(_widget), _monitorBounds.Width);
        int x = _monitorBounds.Left + (_monitorBounds.Width - _windowWidth) / 2;

        Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST,
            x, _monitorBounds.Top, _windowWidth, HostHeight,
            Win32.SWP_NOACTIVATE);

        SizeVisuals();
        StartOffsetExpression();
        ApplyState(_state, SpringPreset.Instant);
    }

    public void Dispose()
    {
        if (_hwnd != IntPtr.Zero)
        {
            if (_hotkeyRegistered)
                Win32.UnregisterHotKey(_hwnd, Win32.HotkeyIdToggle);

            Win32.KillTimer(_hwnd, TimerPoll);
            Win32.KillTimer(_hwnd, TimerDwell);
            Win32.KillTimer(_hwnd, TimerPeek);
            Win32.KillTimer(_hwnd, TimerGrace);
            Win32.KillTimer(_hwnd, TimerSettle);
            Win32.KillTimer(_hwnd, TimerFullscreenPoll);
            Win32.DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }
    }
}
