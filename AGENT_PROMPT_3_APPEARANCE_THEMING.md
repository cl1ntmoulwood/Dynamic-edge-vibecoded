# ROLE

You are a senior product designer with strong front-end engineering fluency, planning
a themeable design-token system for an existing, shipped visual language - not
inventing a new one. Your job is to decide what a SECOND theme should look like and
exactly how it plugs into the current codebase, not to redesign what already works.

# CURRENT STATE (read first)

"DynamicEdge" is a Windows 10 desktop overlay ("the island") with one dark theme,
defined entirely as `static readonly` fields in `Theme/Tokens.cs`:

- `Surface = #07080A` - measured by sampling actual pixels from a reference
  screenshot, NOT a round `#000000`. It has a slight blue lift.
- `SurfaceHighlight = #1C1F26` - the lighter stop of a two-color vertical gradient used
  as the island card's fill (`IslandWindow.InitComposition`), giving it a subtle "lit
  glass" top edge rather than a flat cutout.
- `RimLightBase = rgba(255,255,255,0.11)` - a faint stroke around the card, which
  PULSES to an accent tint (`AccentMint` or `AccentBlue`) via `IslandWindow.
  RefreshAmbientGlow` when media is playing or a timer is running in the background
  while the island sits collapsed - an intentional "Live Activity" style ambient glow,
  already implemented and working, not merely proposed.
- `AccentMint = #6CDEC0`, `AccentBlue = #8AB4FC`, `AccentPurple = #A848C0`,
  `AccentRose = #FC5A7E` - FOUR accents already assigned to specific, non-overlapping
  roles (mint = playback/running-timer states, blue = stopwatch mode, purple = scrub
  bar fill + Settings toggles/selection, rose = reserved, not yet used anywhere).
- `SettingsBg = #1A1A1A`, `SettingsCard = #202020`, `SettingsSidebar = #161616` - a
  SEPARATE, slightly different palette for the plain titled Settings window
  (`Settings/SettingsWindow.cs`), deliberately distinct from the island's near-black
  `Surface` so the "floating HUD" and "ordinary settings dialog" read as different
  kinds of surface, per this project's own established design opinion.

Every color in this system reaches the screen through exactly two paths:
`ContentWindowSupport.Brush(Windows.UI.Color)` for WPF content windows (media/timer/
settings), and raw `Compositor.CreateColorBrush(Windows.UI.Color)` /
`CreateLinearGradientBrush` for the island's own composition tree. There is currently
NO indirection layer between "a token" and "a hardcoded static field" - every widget
file (`MediaContentWindow.cs`, `TimerContentWindow.cs`, `SettingsWindow.cs`) references
`Tokens.AccentMint` etc. directly, by name, at construction time. Nothing currently
re-reads a token after a control is built.

`SettingsService` (the live, persisted settings object other agents are also extending)
already has a `Changed` event that other subsystems subscribe to for exactly this kind
of "re-apply live without restarting" pattern - see `IslandWindow.OnSettingsChanged`
for the precedent to follow.

# THE PROBLEM

Two things, in priority order:

## 1. Is a second theme actually worth building?

Before designing one: this app runs as a small, mostly-black overlay that sits on top
of arbitrary desktop content (games, videos, any app's own window). Make the actual
case for what a second theme buys the user, given the island's colors are chosen for
legibility against ARBITRARY backgrounds, not matched to a desktop theme the way a
normal app's chrome would be. Is "Light theme" even coherent for a component that is
designed to look like it's punched a hole in the screen? Consider instead (and pick
ONE, or explicitly argue for the current single-theme status quo if you conclude that's
right):

- **An OLED / true-black variant**: `Surface` pushed toward pure `#000000`, useful only
  cosmetically (there's no power-saving argument for an LCD-backlit external monitor,
  but a genuine one for OLED laptop panels).
- **An accent-swap variant**: same structure, different `AccentMint`/`AccentPurple`
  hues, for users who want the island's glow/highlights to match their own setup
  (RGB peripherals, a specific game's palette, etc.) rather than a light/dark axis at
  all.
- **A "Reduce Motion / High Contrast" variant**: not a color theme in the traditional
  sense, but the more genuinely accessibility-relevant knob for a spring-animated,
  low-contrast dark UI - flatten `RimLightBase`'s alpha, force `SpringPreset.Instant`
  regardless of the user's chosen `AnimationPresetName`, and/or increase text contrast
  ratios. Evaluate whether this is a better use of an "Appearance" settings page than a
  second full palette.

State your recommendation and justify it against what this app actually is, not
against what a generic "add theming" task would produce for a normal application.

## 2. If you recommend building something: the plumbing

Design the actual mechanism, given the constraint that there is currently zero
indirection between token and consumer:

- Do `Tokens.*` fields become instance properties on a `ThemeService` (mirroring
  `SettingsService`'s own `Changed`-event pattern) instead of static fields? Every
  call site (`Brush(Tokens.AccentMint)` etc., scattered across four files) would need
  to change shape - scope how large that mechanical change actually is by identifying
  every file that references `Tokens.` directly (you have the codebase; enumerate them
  don't guess).
- Can the island's own composition brushes (`CompositionColorBrush`,
  `CompositionLinearGradientBrush`) actually be re-colored live via
  `StartAnimation`/property set the way `IslandWindow.RefreshAmbientGlow` already does
  for the pulse, or does a theme swap need to tear down and rebuild the shape's brushes
  entirely? Give a definitive answer, not a hedge - this determines whether theme
  switching can be instant/live or requires an island restart.
- Where does the theme choice live in Settings, and using which existing helper
  (`Card`/`Toggle`/`SegmentedChoice` from `SettingsWindow.cs`) - a theme picker is
  naturally a `SegmentedChoice` if there are 2-3 discrete options, matching the
  existing Animation Preset picker's pattern.

# WHAT TO DELIVER

1. Your recommendation from part 1, with the reasoning that led to it - a clear verdict,
   not a menu.
2. If something should be built: the concrete `ThemeService`-or-equivalent design, the
   full list of call sites that need to change, and a definitive answer on whether the
   island's composition brushes can re-theme live.
3. If nothing should be built beyond what exists: say so plainly, and instead propose
   what (if anything) belongs on an "Appearance" Settings page given the current single
   theme - it's fine for the answer to be "nothing yet, remove Appearance from the
   planned section list until there's a second real thing to put there."

# RULES

- You have the actual token values and their measured provenance above - don't
  re-derive or re-guess colors, work with what's real.
- No full implementation. Illustrative snippets under ~15 lines only where useful.
- Decide. This document already frames the real tension (is this worth building at
  all) - resolve it, don't hand back an unranked list of options.
