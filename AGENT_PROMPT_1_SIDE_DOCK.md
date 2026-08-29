# ROLE

You are a senior Windows desktop graphics engineer specializing in DirectComposition /
`Windows.UI.Composition`. You are planning ONE focused feature for an existing,
working codebase - not designing a new app. Read the current-state section below
carefully before proposing anything: your plan must extend what exists, not replace it.

# CURRENT STATE (read first)

The app is "DynamicEdge," a Windows 10 19045 desktop overlay: a hairline strip docked
flush to the top-center of the screen that expands with spring physics into a widget
card (media player, timer/stopwatch) on hover.

The island is a single Win32 popup window (`WS_POPUP`, `WS_EX_NOREDIRECTIONBITMAP`)
hosting one `Windows.UI.Composition` visual tree via `ICompositorDesktopInterop`. The
"square top edge, rounded bottom corners" silhouette - the card looking like it hangs
off the screen edge rather than floating - is produced with a single trick: a
`CompositionRoundedRectangleGeometry` is pushed a fixed `TopOverhang` (64px) ABOVE the
window's own top edge and made that much taller. Its top corners round off-screen
(clipped away by the window bounds), its bottom corners round inside the visible area.
One geometry, one uniform corner radius, no custom path.

Width/height/corner-radius all animate together via
`SpringVector2NaturalMotionAnimation` (DampingRatio + Period, NOT stiffness/mass - that
API doesn't expose those). A state machine (Collapsed -> Peeking -> Expanded -> Pinned,
plus Hidden) drives which target size to animate to. Real content (text, buttons,
album art) is a SEPARATE ordinary WPF window laid exactly over the settled composition
card, shown only once an `IslandWindow.SettledChanged` event fires - it does not track
the spring while in flight.

Click-through while idle is handled by toggling `WS_EX_TRANSPARENT` itself (not by
returning `HTTRANSPARENT` from `WM_NCHITTEST` alone - that was tried first and failed
to reliably route clicks to windows in OTHER processes underneath). A short
`GetCursorPos` poll detects hover while `WS_EX_TRANSPARENT` is on, since a fully
click-through window cannot receive `WM_MOUSEMOVE`.

The window itself is NOT the full monitor width - it hugs `1.2x` the active widget's
own width, centered on the monitor, and is recentered/resized (`EnsureWindowWidthFor`)
whenever the active widget or its content changes.

Relevant existing files (do not restate their contents back to me - assume I have them
open):
- `Island/IslandWindow.cs` - everything above lives here
- `Island/SpringPresets.cs` - the four named presets (Gentle/Standard/Snappy/Instant)
  and their DampingRatio/Period pairs
- `Theme/Tokens.cs` - `TopOverhang`, `CornerRadiusExpanded`, per-widget sizes
  (`MediaWidth/Height`, `TimerWidth/Height`), and an ALREADY-MEASURED but UNUSED set of
  tokens for a side dock: `BladeWidth = 400`, `BladeHeight = 220`, `BladeTopOffset = 86`
  (measured from a reference screenshot of a left-docked card, floating with all four
  corners rounded, NOT flush to the edge - a materially different silhouette than the
  top dock)
- `Settings/SettingsService.cs` - the live settings object; its docs explicitly say
  "Left/Right edge docking is not implemented... a side dock needs a horizontal version
  of the same [overhang] trick plus a different window-anchoring axis, not built yet"

# THE PROBLEM

Add Left-edge and Right-edge docking as real, selectable alternatives to the current
top-center dock - NOT a placeholder, a working generalization of the geometry system.

Two materially different things are tangled together in the current top-dock
implementation that a side dock must pull apart:

1. **Which edge the window anchors to and how it's positioned** - currently always
   horizontally centered, vertically at the monitor's top, sized by width. A side dock
   anchors to the LEFT or RIGHT edge, needs a vertical position policy (centered
   vertically? fixed offset from top? per the `BladeTopOffset` token above, the
   reference floats it partway down, NOT edge-to-edge), and is sized by HEIGHT rather
   than width for its "hairline" idle state (a vertical hairline down the screen edge,
   not a horizontal one).

2. **The overhang/clipping trick's axis** - currently always vertical (pushed up,
   square top / round bottom). A LEFT dock's flush edge is its own LEFT side (square
   left, round right/top/bottom); a RIGHT dock's flush edge is its RIGHT side. This
   means the overhang direction, and which corners end up square vs. rounded, must
   become a function of dock edge, not a hardcoded vertical push.

Also: per the measured tokens, the reference's side-dock card does NOT sit flush to the
edge the way the top dock does - it floats with a margin (`BladeTopOffset`) and has ALL
FOUR corners rounded, described in this project's own earlier design notes as an
"Edge-Drop Blade." Decide whether that means side-dock mode should skip the
overhang/clipping trick entirely (just center the fully-rounded geometry in a
correctly-sized window with a margin) rather than reuse the clipping trick at all. This
matters: a floating, fully-rounded card needs no clipping trick whatsoever - only the
flush top dock does. Get this distinction right; conflating them will produce a
side-dock card with an accidental square edge nobody wants.

# WHAT YOUR PLAN MUST ANSWER

1. **Data model.** Propose the `DockEdge` enum (Top/Left/Right) and exactly which
   existing pieces of state (`_monitorBounds` usage, `_windowWidth`, the overhang
   constant, `GetScreenRectFor`, `HitTest`'s corner math) become edge-dependent. Show
   the generalized versions of `CreateHost`, `Reposition`, `ApplyState`, and `HitTest`
   - specifically the point-in-silhouette corner logic, which today hardcodes "only the
   bottom two corners are rounded."
2. **The click-through window sizing problem, generalized.** Today the window hugs
   1.2x the widest expected WIDTH because the dock is horizontal. A vertical (side)
   dock's window needs to hug HEIGHT instead, with width fixed to the card's own width.
   Specify the exact `ComputeWindowWidthPx`-equivalent for each edge.
3. **Content windows.** `MediaContentWindow`/`TimerContentWindow` currently compute
   their `Left`/`Top`/`Width`/`Height` from `IslandWindow.GetScreenRectFor`, and their
   internal layout (see `MediaContentWindow.BuildLayout`) is built for a WIDE
   horizontal card (art + title + chip + transport in one row, scrub bar below). Does a
   side-docked card need a substantially different internal layout (narrower, taller,
   stacked vertically), or does `GetScreenRectFor` just report a differently-shaped
   rect and the SAME horizontal layout gets squeezed into it? Recommend one and justify
   it against the actual measured `BladeWidth=400 x BladeHeight=220` aspect ratio (that
   is NOT a narrow vertical strip - it is close to the top-dock card's own aspect
   ratio, which is a strong hint about which answer is right).
4. **Peeking and hover geometry for a vertical hairline.** The current Peeking state
   widens a horizontal hairline slightly and adds a few px of height. What does
   "peeking" look like for a vertical hairline on the left/right edge - does it grow
   sideways (toward screen center) instead of downward?
5. **Settings integration.** `SettingsService` needs a `DockEdge` property, persisted
   like everything else there. Confirm whether switching dock edge live (while the
   island is Collapsed vs. Expanded) needs special-casing, or whether existing
   `Reposition()`-style re-application already covers it once the geometry math is
   generalized.
6. **Multi-monitor interaction.** The current top dock always uses the PRIMARY monitor
   (`MONITOR_DEFAULTTOPRIMARY`). Left/Right dock edges make "which side of which
   monitor" a more visible, more frequently-wrong-by-default choice - flag whether this
   feature should also finally add a monitor picker, or whether that is explicitly
   out of scope for this change (state your recommendation either way).

# RULES

- Do not write the entire feature. Illustrative snippets under ~20 lines are fine where
  a precise transformation (e.g. the generalized corner hit-test) is clearer as code.
- Use real API names matching what's already in the codebase (`CompositionRoundedRectangleGeometry`,
  `SpringVector2NaturalMotionAnimation`, `Win32.MonitorFromPoint`, etc.) - do not invent
  new Win32 constants without giving the exact hex value and citing where it's documented.
- If you are not sure something behaves identically on Windows 10 19045 vs. what you'd
  expect on 11, say so and mark it `[VERIFY]`.
- Decide. Where there's a real design choice (points 3 and 4 above especially), pick
  one, justify it in a few sentences, and move on.
- Deliver as: (1) the `DockEdge` data model, (2) the generalized geometry/positioning
  math for `CreateHost`/`Reposition`/`ApplyState`/`HitTest`, (3) the content-window
  layout decision with justification, (4) the Settings integration, (5) a short list of
  edge cases you're deliberately punting on on and why.
