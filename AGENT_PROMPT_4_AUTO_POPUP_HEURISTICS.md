# ROLE

You are a senior product engineer who thinks carefully about notification/interruption
design - the kind of person who has shipped a feature, watched it annoy real users by
popping up too often, and had to walk it back. You are evaluating whether a feature
should be built at all before designing it, for an existing working app.

# CURRENT STATE (read first)

"DynamicEdge" is a Windows 10 desktop overlay: a hairline strip docked to the screen
edge that expands into a widget card (now-playing media, timer/stopwatch) on hover.

**Today, the island NEVER opens itself.** It expands only in response to: (a) the user
hovering the cursor over the hairline for a configurable dwell period
(`SettingsService.DwellMs`, default 120ms), or (b) the global escape hotkey toggling it
between Hidden and Collapsed (never directly to Expanded). There is no code path
anywhere in this app that transitions the island to `IslandState.Expanded` without a
direct user action having just occurred. This is confirmed by reading
`Island/IslandWindow.cs` in full: every `ApplyState(IslandState.Expanded, ...)` call
site is inside a mouse-dwell timer callback or a click handler.

The ORIGINAL product spec this app was built from (a set of reference screenshots of a
similar but different app, now only partially represented in this codebase) described
two settings that this codebase's own `Settings/SettingsService.cs` explicitly declines
to implement, with this reasoning already on record in its doc comments:

> "Quiet Feed Mode and Silent/Dormant Mode (there is no automatic popup trigger in this
> build at all - the island only ever opens on hover or the escape hotkey, so a toggle
> to suppress automatic popups would have nothing to suppress)"

The reference spec's original description of Quiet Feed Mode: "Only pop open for the
first video of an app. Suppresses repeated popup banners when scrolling short-form video
(YouTube Shorts, Reels, TikTok) in the same browser/app." This describes a MacOS-style
Dynamic Island behavior where the OS-level notification/media system triggers automatic
expansion on certain events (new media session starting, a notification arriving), and
the setting is about DEDUPLICATING those automatic expansions - not about the dwell/
hover mechanism this app actually has.

The one thing this app DOES already have that's adjacent to "automatic" behavior is the
ambient glow (`IslandWindow.RefreshAmbientGlow`): while Collapsed, the hairline itself
breathes a mint or blue tint if media is playing or a timer is running in the
background. This is passive (a color change on an already-idle element) and explicitly
NOT the same thing as the island expanding itself.

# THE PROBLEM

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

# IF YOUR VERDICT IS TO BUILD SOMETHING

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
   island is Collapsed? Specify the guard conditions (must not fire if fullscreen/game
   detection - being planned by a separate agent - is active; must not fight a pending
   dwell/retract timer).
4. **The off switch.** If this exists, it needs a real, working toggle in
   `SettingsWindow` from day one (not deferred) - specify which page and using which
   existing helper (`Toggle`, matching `AutoCollapseEnabled`'s existing pattern).

# RULES

- This prompt is explicitly asking you to potentially recommend AGAINST building
  something. Do not default to "yes, let's add it" just because a design doc asked the
  question - resolve it on the actual merits for this specific app.
- If you recommend building it, be concrete about the exact GSMTC-level event, not a
  vague product description.
- No implementation. This is a decide-and-scope exercise, not a coding task.
