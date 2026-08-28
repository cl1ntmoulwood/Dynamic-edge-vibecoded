# Project: DynamicEdge

A Windows 10 desktop overlay app — a "dynamic island" / edge-dock HUD that idles as a hairline strip and expands with spring physics on hover into an interactive widget surface.

## Hard Constraints

- Target OS: **Windows 10 Pro 22H2, build 19045. NOT Windows 11.**
- Stack: **.NET 8, C#, WPF** with `WindowStyle=None`, `AllowsTransparency=True`, `Background=Transparent`
- No Mica, no `DWMWA_WINDOW_CORNER_PREFERENCE`, no WinUI 3 transparency
- Rounded corners drawn as a `Border` in XAML with `CornerRadius`
- Minimal third-party dependencies — justify each one
- TFM: `net8.0-windows10.0.19041.0`

## Build Commands

```
dotnet build
dotnet run
dotnet publish -c Release -r win-x64 --self-contained
```

## Working Rules

- **Do not stop until the current phase is fully working and verified.** If a build fails, fix it. If a feature is incomplete, finish it. Do not ask for permission to continue.
- **Build in phases.** Complete each phase fully before moving to the next. Each phase must compile and run independently.
- **Test after every phase.** Run the app, verify the feature works visually, fix any issues before moving on.
- **When you hit a Windows 10 compatibility issue, solve it.** Do not suggest "try on Windows 11 instead." Find the Win10-compatible API or workaround.
- **Use real API names.** Exact namespaces, exact method names, exact P/Invoke signatures. If unsure an API exists on Win10 build 19045, mark it `[VERIFY]` and provide a fallback.
- **Commit after each completed phase** with a descriptive message.
- **Read GEMINI_PLAN_PROMPT.md** for the full detailed specification. That file is the complete implementation plan — use it as the source of truth for architecture decisions, API choices, and feature details.
- **Reference the PNG/GIF screenshots** in this folder for visual targets. Match the UI layout, colors, and spacing as closely as possible.

## Architecture

### Widgets
1. **Media player** — now-playing from any app via `GlobalSystemMediaTransportControlsSessionManager`, multi-session switching
2. **Timer / Stopwatch** — segmented toggle, presets, lap, accurate across sleep/resume using `System.Diagnostics.Stopwatch`
3. **Clipboard shelf** — `AddClipboardFormatListener` + `WM_CLIPBOARDUPDATE`, text/image entries, privacy-aware (honor `ExcludeClipboardContentFromMonitorProcessing`)
4. **Settings window** — separate window, dark theme, sidebar nav

### Animation Engine
- Spring physics using `Windows.UI.Composition` APIs (`SpringScalarNaturalMotionAnimation`, available Win10 1809+)
- If WPF can't reach composition APIs, fallback: hand-rolled damped harmonic oscillator on `CompositionTarget.Rendering`
- State machine: Collapsed → Peeking → Expanded → Pinned → Hidden
- Target: locked 60fps
- Presets: Gentle (stiffness=80, damping=12), Standard (200, 18), Snappy (400, 22), Instant (no animation)

### Window Behavior
- `WS_EX_NOACTIVATE` — never steal focus
- `WS_EX_TOOLWINDOW` — hide from taskbar and Alt+Tab
- `WS_EX_TRANSPARENT` click-through while collapsed
- Fullscreen detection via `SHQueryUserNotificationState` — hide for games/video
- Per-monitor DPI awareness v2, handle `WM_DPICHANGED`
- Always-on-top via `HWND_TOPMOST`
- Single-instance mutex, system tray icon, `Alt+H` global hotkey

### Design Tokens
- Background: `#000000` (pure black)
- Surface: `#1C1C1E` (dark gray pills/chips)
- Settings BG: `#1A1A1A`, Settings cards: `#202020`
- Text primary: `#FFFFFF`
- Text secondary: `#8E8E93`
- AccentPrimary (mint): `#4EE8B0` — play/pause buttons, timer digits, active segments, waveform bars
- AccentSecondary (purple): `#C04CE8` — scrub bar fill, toggle switches, slider tracks
- Corner radius: 16px (bottom corners when top-docked), 16px all corners (side-docked blade mode)
- Font: Segoe UI Variable or Segoe UI, semibold 14px titles, regular 12px subtitles
- Timer digits: tabular/monospaced figures

## Build Phases

### Phase 1: Transparent Spring Window (PROVE THE RISK)
Create a WPF window with `AllowsTransparency=True`, black rounded rectangle, that docks flush to top-center of screen. On hover it morphs from a 5px hairline to a 300x80px card with spring animation (overshoot + settle). Verify 60fps, rounded corners, no focus steal. Must have `WS_EX_NOACTIVATE`, `WS_EX_TOOLWINDOW`, and click-through when collapsed.

### Phase 2: Media Widget
Add `GlobalSystemMediaTransportControlsSessionManager` integration. Show album art, title, artist, transport controls (play/pause/next/prev/stop), session switcher, scrub bar with interpolated position. Handle apps that don't support seek gracefully.

### Phase 3: Timer & Stopwatch Widget
Segmented control to switch between Timer and Stopwatch. Timer with preset pills (1m, 5m, 15m, 25m), countdown, completion notification. Stopwatch with sub-second precision, lap tracking. Widget paging with left/right chevrons.

### Phase 4: Clipboard Shelf Widget
Clipboard monitoring, text/image history, pin, click-to-restore, clear. Privacy: skip password manager entries. Local-only storage, capped at 50 entries, persists across restarts via JSON file.

### Phase 5: Settings Window
Separate dark window with sidebar nav. Sections: Position & Docking, Interaction & Physics, Appearance & Themes, Widgets & Apps, About & Shortcuts. Expose: dock location, idle appearance, animation preset dropdown, hover sensitivity, dwell delay, retract grace period, quiet feed mode toggle, silent mode toggle.

### Phase 6: Polish & Edge Cases
Multi-monitor support, DPI handling, fullscreen detection (hide for games/video), run-at-login (Registry Run key), tray icon with context menu, idle RAM and CPU optimization. Target idle: <30MB RAM, <0.5% CPU.

## File Structure

```
DynamicEdge/
  src/
    DynamicEdge/
      DynamicEdge.csproj
      app.manifest
      App.xaml / App.xaml.cs
      MainWindow.xaml / MainWindow.xaml.cs
      Views/
        MediaWidget.xaml / .cs
        TimerWidget.xaml / .cs
        ClipboardWidget.xaml / .cs
        SettingsWindow.xaml / .cs
      ViewModels/
        IslandViewModel.cs
        MediaViewModel.cs
        TimerViewModel.cs
        ClipboardViewModel.cs
        SettingsViewModel.cs
      Services/
        MediaSessionService.cs
        ClipboardService.cs
        HotkeyService.cs
        FullscreenDetector.cs
        SingleInstanceGuard.cs
        TrayIconService.cs
      Animation/
        SpringAnimator.cs
        IslandStateMachine.cs
      Interop/
        CompositionInterop.cs
        Win32.cs
      Theme/
        DesignTokens.cs
        Styles.xaml
      Assets/
        Icons/
```

## Don'ts

- Don't use `DispatcherTimer` as timebase for stopwatch/timer accuracy
- Don't use `SetWindowRgn` for rounded corners (aliased edges)
- Don't assume Windows 11 APIs exist
- Don't add NuGet packages without justifying why
- Don't leave TODOs — implement it or note it as a known limitation
- Don't ask "should I continue?" — just continue
- Don't skip phases or leave placeholder code
- Don't ignore the reference screenshots — match the visual design
