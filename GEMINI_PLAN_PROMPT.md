# ROLE

You are a senior Windows desktop architect with deep, hands-on experience shipping .NET desktop shell utilities: always-on-top overlay windows, Win32 interop, DWM/composition, WinRT projections, and 60fps compositor-driven animation.

You are producing an IMPLEMENTATION PLAN that will be handed to an autonomous coding agent (Claude) which will write the entire codebase from your plan. Your plan is the only context that agent gets. If you are vague, it guesses wrong.

# THE PROJECT

Build a Windows desktop overlay app: a "dynamic island" / edge-dock HUD that lives flush against a screen edge, idles as an ultra-thin hairline strip, and expands with spring physics on hover into an interactive widget surface.

It is a clean-room reimplementation, built from screenshots of a reference app. There is no source code available and none will be obtained. You are specifying behavior and layout from visual observation, not porting anything.

Widgets in scope:

1. **Media player** — now-playing from any app, with multi-session switching
2. **Timer / Stopwatch** — segmented toggle, presets, lap
3. **Clipboard shelf** — recent clipboard entries (NOTE: I have not seen a screenshot of this one. Treat its UI as unspecified and design it to match the others.)
4. **Settings window** — separate normal window, dark, sidebar nav

# HARD CONSTRAINT — READ THIS TWICE

**Target OS is Windows 10 Pro 22H2, build 19045. NOT Windows 11.**

Every Windows 11 convenience you would normally reach for is unavailable:

- **Mica backdrop** — Windows 11 only (build 22000+). Unavailable.
- **`DWMWA_WINDOW_CORNER_PREFERENCE`** — Windows 11 only. The OS will NOT round your window corners for you.
- **WinUI 3 window transparency** — a WinUI 3 `Window` has no supported per-pixel alpha / `AllowsTransparency` equivalent.

The reference UI is a **rounded, black, floating panel over the desktop wallpaper**. That requires either a transparent window with the rounded shape drawn in-content, or a layered window, or a composition island. `SetWindowRgn` produces hard aliased corners and is not acceptable quality.

**Your plan MUST open with a section that resolves this.** Compare at minimum:

- **A. WPF (.NET 8)** — `WindowStyle=None`, `AllowsTransparency=True`, `Background=Transparent`; rounded corners drawn as a `Border` in XAML. Discuss the airspace / hardware-acceleration caveats and whether they actually bite here.
- **B. WinUI 3 / Windows App SDK** — with whatever transparency workaround genuinely exists on Win10 (be honest if there isn't a clean one).
- **C. Win32 layered window** (`WS_EX_LAYERED` + `UpdateLayeredWindow`) hosting `Windows.UI.Composition` via `ICompositorDesktopInterop` / `DesktopWindowTarget` (supported Win10 1803+).
- **D. Anything you consider better.**

Pick ONE. Justify it against these criteria, in this priority order: pixel-accurate rounded transparency on Win10 → smooth 60fps spring animation off the UI thread → click-through and hit-testing control → idle RAM and startup time → implementation risk for an AI agent writing it in one pass.

State your choice unambiguously. The rest of the plan assumes it.

# VISUAL SPECIFICATION (observed from screenshots)

Match this closely. Produce a design-token table in your plan.

**Island — expanded media card (docked top-center, flush to screen top edge):**

- Background pure black, no visible blur or transparency
- Top corners square (it hangs off the screen edge), bottom corners rounded ~16–20px
- Circular album-art thumbnail ~36px at left
- Track title: white, semibold, ~14px, truncates with ellipsis
- Artist/subtitle: gray (~#8E8E93), ~12px
- Animated waveform: 5–6 vertical mint bars
- Source chip: dark gray pill (~#1C1C1E), white text, e.g. `1/2 • Chrome`, `2/2 • Telegram`
- Session switcher: small circular numbered buttons `1` `2` `3`
- Transport: prev / play-pause / next. **Play-pause is a filled MINT circle** (~#4EE8B0), visually the primary action; others are dark gray circles
- Also: stop, volume, pin, settings-gear icon buttons
- Scrub bar: full width below, PURPLE/MAGENTA fill (~#C04CE8) with a purple pill thumb, elapsed time left (`2:52`), remaining right (`-1:52`)
- Left/right chevrons `‹ ›` at the card edges — these page between widgets

**Island — timer/stopwatch:**

- Segmented control `Timer | Stopwatch`, active segment = mint pill with black text
- Large mint digits, tabular/monospaced figures (`03:18`, `00:00.00`)
- Preset pills: `1m` `5m` `15m` `25m`
- Mint circular play/pause + gray circular reset

**Island — left/right dock mode ("edge-drop blade"):**

- Same card but floating with ALL FOUR corners rounded, offset from the edge

**Settings window (separate, normal titlebar):**

- Dark background (~#1A1A1A), left sidebar nav with colored glyph icons
- Sections: Position & Docking, Interaction & Physics, Appearance & Themes, Widgets & Apps, About & Shortcuts, Support & Sponsor
- Content = vertical stack of full-width cards (~#202020, ~8px radius), each with a bold title, gray description line, and a right-aligned control
- Toggles: PURPLE when on, gray when off, with a text label beside them
- Sliders: purple track, value readout in TEAL at the right (`0 px`, `5 px`)
- "App Theme" combo box pinned to the bottom of the sidebar

**Palette note:** the reference uses mint/teal for playback + timers and purple/magenta for scrub bars + toggles. That's two accent colors doing unrelated jobs. Call this out and propose a coherent two-token system (`AccentPrimary` / `AccentSecondary`) with explicit rules for which UI roles get which.

# ANIMATION SPECIFICATION

This is the soul of the app. A plan that treats it as "add some easing" is a failed plan.

- Idle → hover → expanded is a **shape morph**: a 4–6px hairline strip grows into a full card. Width, height, and corner radius all animate together, with content cross-fading in slightly scaled up.
- Motion must read as **spring physics** (overshoot + settle), not linear easing. Specify the actual model: damped harmonic oscillator with stiffness / damping ratio / mass, and give concrete numbers for each named preset.
- Settings expose an **"Animation Dynamics & Speed"** dropdown; one observed value is `Gentle (Soft Flow)`. Define a full preset set (e.g. Gentle / Standard / Snappy / Instant) with the exact spring constants for each.
- Also expose **hover sensitivity**, **dwell delay** (how long before it opens), and **retract grace period** (how long it forgives the cursor leaving).
- Animations must run on the **composition thread**, not the UI thread, so they never stutter while the app is doing work. Name the specific API you'll use — `SpringVector3NaturalMotionAnimation` / `SpringScalarNaturalMotionAnimation` from `Windows.UI.Composition` are available on Win10 1809+ and are the obvious candidate. If your chosen stack can't reach them, say so and specify your fallback (hand-rolled spring integrator on `CompositionTarget.Rendering`), with the math.
- Target a locked 60fps. State how you'll verify it.

# FEATURE INVENTORY

Every one of these appears in the reference. Map each to concrete APIs.

**Positioning & docking**

- Dock location: Top Edge / Left Edge / Right Edge
- Idle appearance: Thin Line (4–6px hairline, takes zero space) or Capsule (stays a pill)
- Top gap offset slider (default 0px, flush)
- Thin-line thickness slider (default 5px)
- Global hide/show hotkey, default `Alt+H`

**Interaction**

- Auto-collapse to thin line when idle
- Lock / Pin island open (never auto-retract)
- **Quiet Feed Mode** — only auto-expand for the FIRST video from a given app; suppresses repeated popups while scrolling YouTube Shorts / Reels / TikTok in the same browser. Specify the actual heuristic: dedupe key, time window, reset condition.
- **Silent / Dormant Mode** — zero automatic popups; expands only on explicit hover or hotkey

**Media**

- Enumerate ALL active sessions via `Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager`
- Render session count and source app as `n/N • AppName`; resolve a friendly display name from the AUMID
- Switch active session with the numbered buttons
- Title, artist, album art thumbnail (`IRandomAccessStreamReference` → decode)
- Timeline position + duration, updated smoothly (note: `TimelineProperties` updates are coarse and event-driven — specify how you interpolate between them so the scrub bar moves at 60fps instead of jumping once a second)
- Play / pause / next / previous / stop
- Seek via `TryChangePlaybackPositionAsync` — **many apps don't support it.** Specify how you detect that from `GetPlaybackInfo().Controls` and degrade the UI gracefully
- Volume: decide and justify system volume (`IAudioEndpointVolume`) vs per-app (`IAudioSessionManager2`)

**Timer / Stopwatch**

- Timer with presets, stopwatch with sub-second precision and lap
- Must stay accurate across sleep/resume — specify the timebase (`Stopwatch` ticks vs wall clock, and how you reconcile after resume). Do not use `DispatcherTimer` as the source of truth.
- Completion notification

**Clipboard shelf**

- Monitor via `AddClipboardFormatListener` + `WM_CLIPBOARDUPDATE` (justify this over the WinRT `Clipboard.ContentChanged` event)
- Text and image entries, pin, click-to-restore, clear
- **Privacy is mandatory:** honor the `ExcludeClipboardContentFromMonitorProcessing` and `CanIncludeInClipboardHistory` clipboard formats so password managers are never captured. Local-only storage. Specify where history lives, whether it persists across restarts, and the cap.

# WINDOWS 10 LANDMINES — ANSWER EACH ONE EXPLICITLY

A plan that skips these will fail in the first hour of implementation. Give each its own numbered subsection with a concrete mitigation.

1. **Rounded transparent window on Win10** — no `DWMWA_WINDOW_CORNER_PREFERENCE`, no Mica. (Resolved in your stack decision, but restate the mechanism.)
2. **Top-edge collision.** On Windows the top ~40px is the browser tab strip, title bar, and window controls — the busiest strip on screen. An overlay there steals clicks. Cover: `WS_EX_TRANSPARENT` click-through while collapsed, the `Alt+H` escape hatch, and why the side-dock "blade" mode is arguably the better default on Windows.
3. **Hover detection on a 5px strip.** A hairline window is a tiny hit target and the window must not steal focus. Cover `WS_EX_NOACTIVATE`, `WS_EX_TOOLWINDOW`, `TrackMouseEvent` / `WM_MOUSELEAVE`, and whether a low-level mouse hook or a polling timer is needed. Judge the tradeoff — a global hook has real cost and AV-flagging risk.
4. **Fullscreen apps.** The island must vanish for fullscreen games and video. Specify detection (`SHQueryUserNotificationState`, or comparing the foreground window rect to the monitor bounds) and the hide/restore policy.
5. **Multi-monitor + mixed DPI.** Per-monitor DPI awareness v2, which monitor it docks to, what happens when that monitor is unplugged or the resolution changes, and `WM_DPICHANGED` handling.
6. **Work area vs full monitor bounds.** Flush-to-top means full bounds, not work area. Get this wrong and it sits below an invisible offset.
7. **Always-on-top wars.** Other topmost windows, UAC secure desktop, and the taskbar fighting for z-order. How you keep position without a busy loop.
8. **WinRT from a desktop .NET app.** The exact TFM (`net8.0-windows10.0.19041.0`), CsWinRT, and which of these WinRT APIs actually work from an unpackaged Win32 process — GSMTC in particular has packaging gotchas. Be precise; this is a common source of wasted hours.
9. **Startup, tray, and single-instance.** Tray icon, run-at-login (registry Run key vs Task Scheduler — pick one and say why), and a single-instance mutex.
10. **Idle cost.** This thing runs 24/7. State a target idle RAM and CPU, and name the specific things that would blow it (timer frequency, thumbnail caching, hook overhead).

# WHAT TO DELIVER

Markdown. Structured exactly like this:

1. **Stack Decision** — the transparency/rounding resolution, with the comparison table and a clear verdict.
2. **Architecture** — layers, threading model, how the overlay window, widget host, animation engine, and data services relate. A diagram in text or mermaid.
3. **Project Structure** — an actual file/folder tree with a one-line purpose per file. Be concrete; the coding agent will create these paths verbatim.
4. **Design Tokens** — a table of every color, radius, size, font weight, and spacing value, with names. Include both accent tokens and their assignment rules.
5. **Animation Engine Spec** — the spring model, the numbers for every preset, the state machine (Collapsed → Peeking → Expanded → Pinned → Hidden) with every transition and its trigger.
6. **Feature Specs** — one subsection per widget: exact APIs, data flow, edge cases, failure modes.
7. **Windows 10 Landmines** — all 10 above, numbered, each with a mitigation.
8. **Build Phases** — ordered milestones, each independently runnable and verifiable. Phase 1 must be the smallest thing that proves the riskiest assumption (a rounded transparent spring-animated window on Win10) before any feature work happens.
9. **Testing & Verification** — how to confirm 60fps, how to test multi-monitor and DPI without a second monitor, what to smoke-test per phase.
10. **Open Questions & Risks** — anything you are genuinely unsure about, ranked by how badly it could derail the build.

# RULES

- **Do not write the application.** No full implementation. Short illustrative snippets (under ~15 lines) are welcome ONLY where a precise API call or interop signature is clearer as code than as prose.
- **Use real API names.** Exact namespaces, exact method names, exact P/Invoke signatures and constants. If you are not certain an API exists or behaves as described **on Windows 10 build 19045**, say so explicitly and mark it `[VERIFY]` rather than stating it confidently. A flagged uncertainty is useful; a confident hallucination costs hours.
- **Decide.** Where there is a choice, pick one and justify it in a sentence. Do not hand back a menu of options for someone else to choose from. The stack comparison in section 1 is the single exception, and even it ends in a verdict.
- **Be specific over complete.** Concrete numbers, real constants, named files. "Handle DPI appropriately" is worthless. "Set `PROCESS_PER_MONITOR_DPI_AWARE_V2` in the manifest, recalculate island position on `WM_DPICHANGED` using the suggested rect in `lParam`" is the standard.
- Target .NET 8, C#, Windows 10 19045. Prefer minimal third-party dependencies; name and justify each one you do pull in.
- Suggest a project name that is not "Dynamic Island" — that phrase is Apple's.
