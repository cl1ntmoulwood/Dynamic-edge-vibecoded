# How to use this file

Two independent prompts for two separate planning-agent runs. Copy everything under
one `## PROMPT` heading (down to, but not including, the next `## PROMPT` heading) and
paste it as the entire input to one agent. Do not run them in the same conversation -
each should start fresh with no memory of the other.

Both are redos: the first attempt at each came back unusable (mixed C++/C# code with a
literal syntax error for the side-dock one; a near-total hallucination of a different
product - Swift and web/DOM code for a desktop overlay - for the auto-popup one). Both
prompts below have the specific failure called out explicitly so the same mistake
isn't repeated.

---

## PROMPT 1: Left/Right Edge Docking

### ROLE

You are a senior Windows desktop graphics engineer specializing in DirectComposition /
`Windows.UI.Composition`. You are planning ONE focused feature for an existing,
working codebase - not designing a new app. Read the current-state section below
carefully before proposing anything: your plan must extend what exists, not replace it.

This is a REDO of an earlier attempt at this same prompt. The first attempt failed for
two concrete reasons, both called out explicitly below so you don't repeat them:
mixing C++/DirectComposition code into what is a 100% C# `Windows.UI.Composition`
codebase, and inventing a parallel `SettingsService`/`AppSettings` class instead of
extending the real one that already exists and is already wired up throughout the app.

### CURRENT STATE (read first - this has grown substantially; do not rely on an older
### summary of this app if you have seen one)

The app is "DynamicEdge," a Windows 10 19045 .NET 7 (`net7.0-windows10.0.19041.0` - no
.NET 8 SDK is installed on the dev machine, do not assume it is) desktop overlay: a
hairline strip docked flush to the top-center of the screen that expands with spring
physics into a widget card on hover. It now pages through SIX widgets, not three:
Media, Timer, Clipboard, QuickLaunch, Battery, QuickControls (Wi-Fi/Bluetooth/Airplane
Mode toggles, Power Plan switch, brightness/volume sliders, Magnifier/Screen Recording
shortcuts). The full rotation order lives in `Island/IslandWindow.cs`:

```csharp
private static readonly IslandWidget[] WidgetOrder =
{
    IslandWidget.Media, IslandWidget.Timer, IslandWidget.Clipboard,
    IslandWidget.QuickLaunch, IslandWidget.Battery, IslandWidget.QuickControls
};
```

The island is a single Win32 popup window (`WS_POPUP`, `WS_EX_NOREDIRECTIONBITMAP`)
hosting one `Windows.UI.Composition` visual tree via `ICompositorDesktopInterop`. The
"square top edge, rounded bottom corners" silhouette is produced with one trick: a
`CompositionRoundedRectangleGeometry` is pushed a fixed `Tokens.TopOverhang` (64px)
ABOVE the window's own top edge and made that much taller. Its top corners round
off-screen (clipped by the window bounds), its bottom corners round inside the visible
area. One geometry, one uniform corner radius, no custom path.

Width/height/corner-radius animate together via `SpringVector2NaturalMotionAnimation`
(`DampingRatio` + `Period` - that API has NO `Stiffness`/`Mass` properties, a mistake
the first draft of this whole project made and had to fix). The active spring feel is
NOT a hardcoded per-transition choice anymore - it is user-selectable, read live:

```csharp
private SpringPreset ActivePreset =>
    _settings?.ReduceMotionEnabled == true ? SpringPreset.Instant : (_settings?.ActivePreset ?? SpringPreset.Gentle);
```

`_settings` is a real `SettingsService` (`Settings/SettingsService.cs`), attached via
`IslandWindow.AttachSettings()` and called from `Program.cs` BEFORE `Show()`. It is a
plain C# class with `get`/`set` properties that call a private `RaiseChanged()` on
write (fires a `Changed` event, persists to JSON at
`%LOCALAPPDATA%\DynamicEdge\settings.json`). Existing properties: `AnimationPresetName`,
`DwellMs`, `RetractGraceMs`, `HairlineThicknessPx`, `AutoCollapseEnabled`,
`ReduceMotionEnabled`, `SuppressInFullscreen`. **Any new dock-related setting (e.g. a
`DockEdge` property) belongs on THIS class, following THIS exact pattern - get/set
with a dirty-check, call `RaiseChanged()`, add a JSON round-trip in the private `Dto`
class inside the same file. Do not invent a new settings class.**

The `IslandWindow` also now owns: `ToggleVisibility()` (Hidden<->Collapsed, shared by
the escape hotkey and the tray icon), `TogglePin()` (Expanded<->Pinned), and a
fullscreen-suppression poll (`_fullscreenSuppressed`, `IsFullscreenState`) that
physically hides the HWND via `Win32.ShowWindow(_hwnd, SW_HIDE)` - not just an
animated zero-size - during exclusive fullscreen/presentation, gated by
`_settings.SuppressInFullscreen`. Your plan must not break any of this.

Click-through while idle is handled by toggling `WS_EX_TRANSPARENT` itself (not by
returning `HTTRANSPARENT` from `WM_NCHITTEST` alone - that was tried first and failed
to reliably route clicks to windows in OTHER processes underneath). A short
`GetCursorPos` poll detects hover while `WS_EX_TRANSPARENT` is on.

The window itself is NOT the full monitor width - it hugs `1.2x` the active widget's
own width, centered on the monitor, and is recentered/resized
(`EnsureWindowWidthFor`) whenever the active widget or its content changes.

Real content (text, buttons, sliders) for every widget is a SEPARATE ordinary WPF
window laid exactly over the settled composition card (`MediaContentWindow.cs`,
`TimerContentWindow.cs`, `ClipboardContentWindow.cs`, `QuickLaunchContentWindow.cs`,
`BatteryContentWindow.cs`, `QuickControlsContentWindow.cs` - all in their own feature
folders next to `Island/`), shown only once `IslandWindow.SettledChanged` fires. Every
one of these computes its own screen position from `IslandWindow.GetScreenRectFor`.

Relevant files (do not restate their contents back to me - assume I have them open):
- `Island/IslandWindow.cs` - everything above lives here
- `Island/SpringPresets.cs` - the four named presets and their DampingRatio/Period pairs
- `Theme/Tokens.cs` - `TopOverhang`, `CornerRadiusExpanded`, and per-widget sizes for
  ALL SIX widgets now (`MediaWidth/Height`, `TimerWidth/Height`, `ClipboardWidth/
  Height`, `QuickLaunchWidth/Height`, `BatteryWidth/Height`, `QuickControlsWidth/
  Height`), plus an ALREADY-MEASURED but UNUSED set of tokens for a side dock:
  `BladeWidth = 400`, `BladeHeight = 220`, `BladeTopOffset = 86` (measured from a
  reference screenshot of a left-docked card, floating with all four corners rounded,
  NOT flush to the edge - a materially different silhouette than the top dock)
- `Settings/SettingsService.cs` - the live settings object, described above in full
- `Settings/SettingsWindow.cs` - four real pages (Position & Docking, Interaction &
  Physics, System & Startup, About & Shortcuts), each built from a shared
  `Card(title, description, control)` helper plus hand-drawn `Toggle`/`NumericSlider`/
  `SegmentedChoice` controls (also promoted to `Theme/ContentWindowSupport.cs` for
  reuse by content windows) - NOT WPF's stock `Slider`/`CheckBox`. Any new Settings UI
  you specify must use these same helpers.

### WHAT WENT WRONG LAST TIME (do not repeat this)

1. The previous attempt delivered a `.h`/`.cpp` pair using `IDCompositionDevice`,
   `IDCompositionRectangleClip`, `winrt::com_ptr` - raw C++ DirectComposition. This
   project is 100% C# over the WinRT-projected `Windows.UI.Composition` API family
   (`CompositionRoundedRectangleGeometry`, `SpriteVisual`, etc.) accessed through
   `ICompositorDesktopInterop`. There is no C++ anywhere in this codebase and no build
   step that could compile a `.cpp` file. Every code sample you give must be C# using
   the exact same WinRT projection types already used in `IslandWindow.cs`.
2. It also had a literal syntax error - `case DockEdge::Top:` (C++ scope resolution
   syntax) sitting inside what was supposed to be a C# `switch` statement.
3. It invented a parallel `AppSettings`/`SettingsService` from scratch (`UpdateSettings
   (Action<AppSettings> updateAction)`, a `RequiresReposition` event-args flag, etc.)
   instead of extending the real `SettingsService` described above. Any settings
   integration in your plan MUST read/write actual properties on the real class.

### THE PROBLEM

Add Left-edge and Right-edge docking as real, selectable alternatives to the current
top-center dock - NOT a placeholder, a working generalization of the geometry system.

Two materially different things are tangled together in the current top-dock
implementation that a side dock must pull apart:

1. **Which edge the window anchors to and how it's positioned** - currently always
   horizontally centered, vertically at the monitor's top, sized by width. A side dock
   anchors to the LEFT or RIGHT edge, needs a vertical position policy (per the
   `BladeTopOffset` token above, the reference floats it partway down, NOT edge-to-edge
   - the measured value is 86px from the top), and is sized by HEIGHT rather than
   width for its "hairline" idle state (a vertical hairline down the screen edge, not
   a horizontal one).

2. **The overhang/clipping trick's axis** - currently always vertical (pushed up,
   square top / round bottom). Per the measured tokens, the reference's side-dock card
   does NOT sit flush to the edge the way the top dock does - it floats with a margin
   (`BladeTopOffset`) and has ALL FOUR corners rounded. This strongly suggests side-dock
   mode should skip the overhang/clipping trick entirely (just center the fully-rounded
   geometry in a correctly-sized window with a margin from the edge) rather than reuse
   the clipping trick at all - a floating, fully-rounded card needs no clipping trick
   whatsoever; only the flush top dock does. Get this distinction right; conflating
   them will produce a side-dock card with an accidental square edge nobody wants.

### WHAT YOUR PLAN MUST ANSWER

1. **Data model.** Propose the `DockEdge` enum (Top/Left/Right) and exactly which
   existing pieces of state (`_monitorBounds` usage, `_windowWidth`, the overhang
   constant, `GetScreenRectFor`, `HitTest`'s corner math, `ComputeWindowWidthPx`,
   `EnsureWindowWidthFor`) become edge-dependent. Show the generalized versions of
   `CreateHost`, `Reposition`, `ApplyState`, and `HitTest` - specifically the
   point-in-silhouette corner logic, which today hardcodes "only the bottom two
   corners are rounded." Add `DockEdge` as a real property on `SettingsService`
   following its established pattern (private field + get/set + `RaiseChanged()` +
   `Dto` round-trip), persisted like everything else there.
2. **The click-through window sizing problem, generalized.** Today the window hugs
   1.2x the widest expected WIDTH because the dock is horizontal. A vertical (side)
   dock's window needs to hug HEIGHT instead, with width fixed to the card's own
   width. Specify the exact `ComputeWindowWidthPx`-equivalent for each edge.
3. **Content windows.** All six content windows currently compute their `Left`/`Top`/
   `Width`/`Height` from `IslandWindow.GetScreenRectFor`, and their internal layouts
   (see any of them, e.g. `MediaContentWindow.BuildLayout`) are built for WIDE
   horizontal cards (info row, then a full-width row below). Does a side-docked card
   need a substantially different internal layout for EVERY widget, or does
   `GetScreenRectFor` just report a differently-shaped rect and the SAME horizontal
   layouts get reused as-is? Recommend one and justify it against the measured
   `BladeWidth=400 x BladeHeight=220` aspect ratio (~1.8:1 - not a narrow vertical
   strip, a strong hint about which answer is right). If you recommend reuse, confirm
   it works across all six widgets, not just Media - `QuickControlsContentWindow` in
   particular is the widest and most row-dense (radio toggles, a segmented Power Plan
   picker, two sliders, two shortcut pills) and is the hardest case to fit into a
   narrower card.
4. **Peeking and hover geometry for a vertical hairline.** The current Peeking state
   widens a horizontal hairline slightly and adds a few px of height. What does
   "peeking" look like for a vertical hairline on the left/right edge - does it grow
   sideways (toward screen center) instead of downward?
5. **Fullscreen suppression and the ambient glow, generalized.** `_fullscreenSuppressed`
   physically hides the HWND regardless of dock edge - confirm this needs no changes.
   The "Live Activity" ambient glow (`RefreshAmbientGlow`, a pulsing rim-light stroke
   on the collapsed hairline when media plays or a timer runs) currently pulses a
   stroke on the same geometry used for the hairline - confirm this generalizes
   automatically once the geometry itself is edge-aware, or flag if it needs
   edge-specific handling.
6. **Multi-monitor interaction.** The current top dock always uses the PRIMARY
   monitor (`MONITOR_DEFAULTTOPRIMARY`). Left/Right dock edges make "which side of
   which monitor" a more visible, more frequently-wrong-by-default choice - flag
   whether this feature should also finally add a monitor picker, or whether that is
   explicitly out of scope for this change (state your recommendation either way).
7. **Settings UI.** Add the dock-edge picker to `Settings/SettingsWindow.cs`'s
   existing "Position & Docking" page, using the SAME `Card`/`SegmentedChoice` pattern
   already used there (see e.g. the Animation Preset picker in "Interaction &
   Physics") - not a new UI paradigm.

### RULES

- Do not write the entire feature. Illustrative snippets under ~20 lines are fine where
  a precise transformation (e.g. the generalized corner hit-test) is clearer as code.
- **Every code sample must be C#.** No C++, no other language. Use real API names
  matching what's already in the codebase (`CompositionRoundedRectangleGeometry`,
  `SpringVector2NaturalMotionAnimation`, `Win32.MonitorFromPoint`, etc.) - do not
  invent new Win32 constants without giving the exact hex value and citing where it's
  documented.
- If you are not sure something behaves identically on Windows 10 19045 vs. what you'd
  expect on 11, say so and mark it `[VERIFY]`.
- Decide. Where there's a real design choice (points 3 and 4 above especially), pick
  one, justify it in a few sentences, and move on.
- Deliver as: (1) the `DockEdge` data model and its `SettingsService` integration,
  (2) the generalized geometry/positioning math for `CreateHost`/`Reposition`/
  `ApplyState`/`HitTest`, (3) the content-window layout decision with justification
  across all six widgets, (4) the Settings UI addition, (5) a short list of edge cases
  you're deliberately punting on and why.

---

## PROMPT 2: Automatic Popup Heuristics (Auto-Expand on Media Events)

### ROLE

You are a senior product engineer who thinks carefully about notification/interruption
design - the kind of person who has shipped a feature, watched it annoy real users by
popping up too often, and had to walk it back. You are evaluating whether a feature
should be built at all before designing it, for an existing working app.

This is a REDO of an earlier attempt at this same prompt. The first attempt failed
badly: roughly two-thirds of it hallucinated an entirely different product - it
described this app as "an interactive, collapsible side-rail" and spent pages on DOM
reflows, `aria-expanded`, screen readers, and CSS `prefers-reduced-motion` (web/mobile
UI concepts - this app has no DOM), and its "reference implementation" was written
**in Swift** (`import Foundation`, `@MainActor`, `CGSize`) - iOS/macOS code, for a
.NET/WPF Windows desktop app. Only its middle section, about GSMTC event handling, was
actually grounded in the real codebase. Do not repeat any of this: every code sample
you write must be C# targeting the exact APIs named below, and the interaction model
you reason about is mouse hover on a Win32 overlay, not touch gestures or web layout.

### CURRENT STATE (read first)

"DynamicEdge" is a Windows 10 desktop overlay: a hairline strip docked to the top-
center screen edge that expands into one of six widgets on hover - Media,
Timer/Stopwatch, Clipboard shelf, Quick Launch (app shortcuts), Battery telemetry, and
Quick Controls (Wi-Fi/Bluetooth/Airplane Mode/Power Plan/brightness/volume/Magnifier/
Screen Recording - a PC-relevant analog of iOS Control Center added on direct request,
not from any reference design). You now have the FULL current feature set, not the
narrower one from an earlier description - if you have seen an older summary of this
app, disregard it.

**Today, the island NEVER opens itself.** It expands only in response to: (a) the user
hovering the cursor over the hairline for a configurable dwell period
(`SettingsService.DwellMs`, default 120ms), or (b) the global escape hotkey toggling it
between Hidden and Collapsed (never directly to Expanded), or (c) the system tray
icon's left-click / "Show Island" menu item, which calls the same `ToggleVisibility()`
as the hotkey. There is no code path anywhere in this app that transitions the island
to `IslandState.Expanded` without a direct user action having just occurred. Confirmed
by reading `Island/IslandWindow.cs` in full: every `ApplyState(IslandState.Expanded,
...)` call site is inside a mouse-dwell timer callback or a click/wheel handler.

`SettingsService` (`Settings/SettingsService.cs`) is the real, live settings object -
plain C# properties with a `Changed` event and JSON persistence, no `INotifyPropertyChanged`,
no dependency injection framework, no `ISettingsService` interface. Its own doc comment
already declines to implement "Quiet Feed Mode" and "Silent/Dormant Mode" from the
original product spec this app was cloned from, with this reasoning on record:

> "Quiet Feed Mode and Silent/Dormant Mode (there is no automatic popup trigger in this
> build at all - the island only ever opens on hover or the escape hotkey, so a toggle
> to suppress automatic popups would have nothing to suppress)"

The reference spec's original description of Quiet Feed Mode: "Only pop open for the
first video of an app. Suppresses repeated popup banners when scrolling short-form video
(YouTube Shorts, Reels, TikTok) in the same browser/app." This describes a macOS-style
Dynamic Island behavior where the OS-level notification/media system triggers automatic
expansion on certain events, and the setting is about DEDUPLICATING those automatic
expansions - not about the dwell/hover mechanism this app actually has.

The one thing this app DOES already have that's adjacent to "automatic" behavior is the
ambient glow (`IslandWindow.RefreshAmbientGlow`, driven by `SetMediaActive`/
`SetTimerActive`): while Collapsed, the hairline itself breathes a mint or blue tint if
media is playing or a timer is running in the background. This is passive (a color
pulse on an already-idle element, implemented as a looping `ColorKeyFrameAnimation` on
the stroke brush) and explicitly NOT the same thing as the island expanding itself.

`Media/MediaSessionService.cs` wraps `GlobalSystemMediaTransportControlsSessionManager`
(GSMTC) and already exposes a `Changed` event fired on `SessionsChanged` and each
session's `PlaybackInfoChanged`/`MediaPropertiesChanged`/`TimelinePropertiesChanged`.
`MediaContentWindow` currently uses this only to refresh its own already-visible UI
and to update the ambient glow (`_island.SetMediaActive(snap.PlaybackStatus ==
GsmtcStatus.Playing)`) - that specific call already runs regardless of whether the
widget is visible (a real bug was found and fixed earlier where it only ran while
visible; don't reintroduce that mistake if your design touches this code path).

### THE PROBLEM

**Before designing anything: should DynamicEdge ever auto-expand itself at all?**

Make the actual case, both directions, specific to what this app is:

**Against building it:** This app already has zero unwanted-interruption complaints
baked into its design, by construction - a user-triggered-only expansion is a genuinely
defensible design point, not a missing feature. Auto-expanding on "a new track started
playing" would fire constantly for anyone who skips tracks frequently, browses YouTube,
or has background music running - exactly the failure mode "Quiet Feed Mode" was
invented to paper over in the reference app, suggesting the reference app's own design
created a problem this app's simpler hover-only model doesn't have. Is building the
trigger system just to then need a suppression system on top of it a net negative?

**For building it:** A genuinely useful, narrow version might exist - e.g., only the
FIRST play event after a period of no media activity (not every track change), or only
when a NEW application starts a session that wasn't previously active (matching a
narrower reading of "first video of an app"). Consider whether there's a minimal,
low-annoyance version worth having, distinct from the broad "auto-pop for everything"
version the original spec implies.

**Your job is to reach and justify a verdict**, not present both sides unresolved. If
your verdict is "build a narrow version," proceed to the design questions below. If
your verdict is "don't build this, the current hover-only model is correct and better,"
say that plainly, explain what if anything should be documented in
`SettingsService`'s existing "known limitations" doc comment to close this out
decisively, and stop there - a well-justified "no" is a complete answer to this prompt.

### IF YOUR VERDICT IS TO BUILD SOMETHING

Answer these, grounded in the actual codebase:

1. **Trigger source.** `Media/MediaSessionService.cs` already surfaces a `Changed`
   event fired on GSMTC session/playback changes (see `SessionsChanged`,
   `PlaybackInfoChanged`). What is the EXACT signal that should count as "worth
   auto-expanding for" - a new `GlobalSystemMediaTransportControlsSession` appearing
   that wasn't in the previous session list, transitioning to `Playing` from a fully
   stopped/absent state, or something else? Be precise; "a new video" is not a
   real API-level event.
2. **Dedupe window.** If built, specify the exact key (source app? track identity?) and
   time window for "don't re-trigger for this again," and how it resets.
3. **Where it plugs in.** `IslandWindow` has no concept of "expand without a user
   gesture" today - every `ApplyState(Expanded, ...)` is reached from an input handler.
   Would this be a new public method like `IslandWindow.AutoExpand(IslandWidget)` that
   `MediaContentWindow` calls when it sees a qualifying `Changed` event while the
   island is Collapsed? Specify the guard conditions: must not fire if
   `_fullscreenSuppressed` is currently true (see `IslandWindow`'s fullscreen-poll
   timer - a real, already-implemented mechanism, not hypothetical); must not fight a
   pending dwell/retract timer; must respect `_settings.AutoCollapseEnabled` somehow if
   the island auto-expands and then would need to auto-retract.
4. **The off switch.** If this exists, it needs a real, working toggle in
   `Settings/SettingsWindow.cs` from day one (not deferred) - specify which page and
   using which existing helper (`Toggle`, matching `AutoCollapseEnabled`'s existing
   pattern in "Interaction & Physics").

### RULES

- This prompt is explicitly asking you to potentially recommend AGAINST building
  something. Do not default to "yes, let's add it" just because a design doc asked the
  question - resolve it on the actual merits for this specific app.
- If you recommend building it, be concrete about the exact GSMTC-level event, not a
  vague product description.
- **Every code sample must be C#** targeting `Windows.Media.Control` and the other
  APIs already named above. No Swift, no web/DOM terms (`aria-*`, `prefers-reduced-
  motion`, DOM reflow) - none of those exist in a WPF/Win32 desktop app.
- No implementation. This is a decide-and-scope exercise, not a coding task.
