# Dynamic Edge

A native Windows 10 desktop overlay — an edge-docked HUD that idles as a hairline
strip and springs open into real widgets on hover: now-playing media with live
transport control, a timer/stopwatch, and a privacy-aware clipboard shelf.

Built as a clean-room implementation from a handful of reference screenshots and a
GIF, targeting **Windows 10 22H2 (build 19045) specifically** — not backported from
Windows 11. Every claim below was verified by actually running the app and driving
it with real input, not asserted from reading the code.

<p align="center">
  <img src="docs/screenshots/media_live_playback.png" width="640" alt="Media widget showing live YouTube playback via GSMTC"/>
</p>

## What it does

| | |
|---|---|
| **Idle** | A 5px hairline flush to the top edge, fully click-through — the desktop underneath is 100% usable | 
| **Hover** | Spring-animated expand: hairline → peek → full card, all via `Windows.UI.Composition` natural-motion springs |
| **Media** | Real now-playing from any app via `GlobalSystemMediaTransportControlsSessionManager` — title, artist, album art, scrub bar with 60fps interpolated position, working play/pause/skip that actually controls the source app |
| **Timer / Stopwatch** | Wall-clock-timebased countdown and count-up with lap tracking, correct across sleep/resume by construction |
| **Clipboard** | Privacy-filtered history (skips anything a password manager marks private), pin, delete, click-to-restore, persisted to disk |

<table>
<tr>
<td><img src="docs/screenshots/island_collapsed.png" width="320" alt="Collapsed hairline state"/><br><sub>Idle: a 5px hairline, fully click-through</sub></td>
<td><img src="docs/screenshots/timer_running.png" width="320" alt="Timer counting down"/><br><sub>Countdown timer, real wall-clock timing</sub></td>
</tr>
<tr>
<td><img src="docs/screenshots/stopwatch_lap.png" width="320" alt="Stopwatch with a recorded lap"/><br><sub>Stopwatch with a real recorded lap</sub></td>
<td><img src="docs/screenshots/clipboard_shelf.png" width="320" alt="Clipboard shelf with entries"/><br><sub>Clipboard history, pin / delete / restore</sub></td>
</tr>
</table>

## Why this is harder than it looks on Windows 10

The reference look — a rounded, floating black card over the desktop — is one line
of XAML on Windows 11 (Mica + `DWMWA_WINDOW_CORNER_PREFERENCE`). Neither API exists
on Windows 10. Getting there required:

- **A genuinely transparent, rounded, spring-animated window with no OS help.**
  `WS_EX_NOREDIRECTIONBITMAP` + a raw `Windows.UI.Composition` visual tree hosted via
  `ICompositorDesktopInterop`, with the square-top/rounded-bottom silhouette produced
  by pushing the rounded rect above the window's own top edge rather than a custom
  path geometry.
- **Click-through that actually works.** `WM_NCHITTEST` returning `HTTRANSPARENT`
  looks correct when probed synthetically but is *not* reliably honored by the real
  OS hit-test chain for routing clicks to a different process's window underneath a
  topmost popup — confirmed by injecting an actual click through the collapsed
  island into Notepad and reading back typed text. `WS_EX_TRANSPARENT`, toggled
  dynamically between interactive and idle states, is what real click-through relies
  on; it just costs you `WM_MOUSEMOVE`, replaced here with a lightweight
  `GetCursorPos` poll while idle.
- **A hard escape hatch.** `Alt+H` was already claimed by another installed app on
  the test machine — `RegisterHotKey` failed silently. A fallback chain
  (`Alt+H` → `Ctrl+Alt+H` → `Win+Alt+H` → `Ctrl+Shift+Alt+H`) exists because a single
  hardcoded combo is not a real safety net.
- **Content that outlives the animation.** `Windows.UI.Composition`'s spring
  animations don't expose their in-flight value synchronously, so rich content
  (text, images, buttons) lives in a second, ordinary transparent WPF window shown
  once the shape settles — not inside the composition tree, which has no
  text/image primitive rich enough for this on its own.

## Bugs found by actually running it

Several real bugs only surfaced once the app was driven with real input instead of
just read — the kind of thing "should work" code review misses:

- An uninitialized `TimeSpan` field made a fresh 5-minute countdown render with a
  **full** progress bar (100% "elapsed" on a timer that never started).
- The clipboard's echo-suppression was a single-use flag; `Clipboard.SetText`'s
  internal retry against transient lock contention could fire a second
  `WM_CLIPBOARDUPDATE`, duplicating a restored entry. Replaced with a
  content-plus-recency signature that isn't consumed by the first echo.
- The island's own retract-on-mouse-leave silently stopped working the moment any
  widget's content window appeared on top of it — the content window, not the
  island, was receiving the real mouse-leave event. Every widget got stuck open
  indefinitely the first time this was exercised with the cursor actually moved
  away rather than just clicked through with synthetic messages.

Full narrative — what was tried, what broke, what actually fixed it — is in the
commit history, one phase per commit.

## Stack

- **.NET 7** (targets `net7.0-windows10.0.19041.0`; a one-line bump to `net8.0` once
  a matching SDK is installed — everything used works identically on both)
- **Win32 + `Windows.UI.Composition`** for the island shell — transparency, rounding,
  spring physics
- **WPF** for widget content and (soon) the settings window — proven separately
  rather than fighting raw composition for text/image rendering it was never meant
  to do standalone
- **CsWinRT** projections for `GlobalSystemMediaTransportControlsSessionManager`

No XAML files — every window is built in C# code, matching the rest of the
codebase's density and making the layout logic (widget-to-widget resize, chevron
paging, settle-then-show content) traceable in one place per widget.

## Status

Phases 1–4 (island shell, media, timer/stopwatch, clipboard) are built and verified
against real system state — real media sessions, the real Windows clipboard, real
mouse input. Settings window and final polish (tray icon, multi-monitor/DPI
hardening, fullscreen detection, run-at-login) are next.

## Building

```bash
cd DynamicEdge/src/DynamicEdge
dotnet build
dotnet run
```

Requires Windows 10 19045+ (or Windows 11) and the .NET 7 SDK.
