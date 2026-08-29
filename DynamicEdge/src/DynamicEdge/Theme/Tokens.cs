using Windows.UI;

namespace DynamicEdge.Theme;

/// <summary>
/// Design tokens measured directly from the reference screenshots rather than guessed.
/// Every value here has a provenance note. Sizes are in logical pixels at 96 DPI
/// (measurements were taken from a 1920x1080 capture at 100% scale).
/// </summary>
internal static class Tokens
{
    // ---- Surfaces ------------------------------------------------------------
    // Sampled at three interior points of the timer card in screenshot _3: (7,8,10).
    // Note it is NOT pure black - there is a slight blue lift.
    public static readonly Color Surface = Color.FromArgb(255, 0x07, 0x08, 0x0A);

    /// <summary>Chip / secondary pill fill (the "1/2 - Chrome" pill, icon button circles).</summary>
    public static readonly Color SurfaceRaised = Color.FromArgb(255, 0x1C, 0x1D, 0x21);

    /// <summary>Inactive slider / progress track.</summary>
    public static readonly Color Track = Color.FromArgb(255, 0x2A, 0x2C, 0x32);

    /// <summary>Top-of-card sheen: a barely-lighter Surface used as the upper stop of a
    /// vertical gradient fill, so the card reads as a lit glass surface rather than a flat
    /// cutout - subtle enough not to fight the reference's near-black base.</summary>
    public static readonly Color SurfaceHighlight = Color.FromArgb(255, 0x1C, 0x1F, 0x26);

    /// <summary>Rim-light stroke, quiescent state: a faint white edge that catches light
    /// along the card's border without being a visible "outline".</summary>
    public static readonly Color RimLightBase = Color.FromArgb(28, 0xFF, 0xFF, 0xFF);

    // ---- Settings window -------------------------------------------------------
    // A separate, ordinary titled WPF window rather than the borderless island overlay,
    // so it gets its own slightly lighter dark palette rather than reusing the island's
    // near-black Surface - distinguishing "the floating HUD" from "a normal settings
    // dialog" the way the reference screenshots do.
    public static readonly Color SettingsBg = Color.FromArgb(255, 0x1A, 0x1A, 0x1A);
    public static readonly Color SettingsCard = Color.FromArgb(255, 0x20, 0x20, 0x20);
    public static readonly Color SettingsSidebar = Color.FromArgb(255, 0x16, 0x16, 0x16);

    // ---- Text ----------------------------------------------------------------
    public static readonly Color TextPrimary = Color.FromArgb(255, 0xF2, 0xF3, 0xF5);
    public static readonly Color TextSecondary = Color.FromArgb(255, 0x8E, 0x8E, 0x93);
    public static readonly Color TextOnAccent = Color.FromArgb(255, 0x07, 0x08, 0x0A);

    // ---- Accents -------------------------------------------------------------
    // The reference uses a PER-WIDGET accent, not one global accent:
    //   media + timer  -> mint      (dominant saturated colour in _2 and _3)
    //   stopwatch      -> periwinkle (visible in GIF frame 50, the stopwatch play button)
    //   settings       -> purple    (dominant saturated colour in _7, the toggles)
    //   scrub bar      -> purple    (sampled #A24EBA in GIF frame 225)

    /// <summary>Mint. Play/pause fill, waveform bars, running timer digits, active segment.</summary>
    public static readonly Color AccentMint = Color.FromArgb(255, 0x6C, 0xDE, 0xC0);

    /// <summary>Periwinkle. Stopwatch mode accent.</summary>
    public static readonly Color AccentBlue = Color.FromArgb(255, 0x8A, 0xB4, 0xFC);

    /// <summary>Purple. Scrub-bar fill and thumb, settings toggles, sidebar selection.</summary>
    public static readonly Color AccentPurple = Color.FromArgb(255, 0xA8, 0x48, 0xC0);

    /// <summary>Rose. "Support &amp; Sponsor" heart glyph only.</summary>
    public static readonly Color AccentRose = Color.FromArgb(255, 0xFC, 0x5A, 0x7E);

    /// <summary>Not in any reference screenshot (none show an expired timer) - chosen to
    /// read clearly as "done/overdue" against the near-black surface without clashing
    /// with the rose/mint/purple already in use.</summary>
    public static readonly Color AccentDanger = Color.FromArgb(255, 0xFF, 0x6B, 0x5E);

    /// <summary>Dark red-tinted button surface for Stop - the GIF shows Stop as a
    /// visually distinct maroon-tinted circle rather than the same neutral gray as
    /// Prev/Next, matching AccentDanger's hue at low intensity against Surface.</summary>
    public static readonly Color SurfaceDanger = Color.FromArgb(255, 0x2E, 0x16, 0x15);

    // ---- Island geometry -----------------------------------------------------
    // Fitted from the bottom-left corner arc of the timer card in _3: the leftmost dark
    // pixel per row matches a circular arc of radius ~34px to within a pixel
    // (dy=2 -> inset 23 vs 22.5 predicted; dy=10 -> 10 vs 9.9; dy=20 -> 4 vs 3.0).
    public const float CornerRadiusExpanded = 32f;

    /// <summary>Collapsed hairline keeps a barely-there radius so it reads as a line, not a pill.</summary>
    public const float CornerRadiusCollapsed = 2.5f;

    /// <summary>
    /// How far above the window top the rounded rect is pushed. Anything >= the largest
    /// corner radius guarantees the top corners are clipped away by the window edge,
    /// which is what produces "square top, rounded bottom" without a custom path geometry.
    /// </summary>
    public const float TopOverhang = 64f;

    // Measured expanded sizes, scaled from the 800x450 GIF to 1920x1080 (x2.4).
    // Media and timer cards are genuinely different widths - the island resizes per widget.

    /// <summary>Media player, expanded. GIF frames 25/75/200: 422x64 native -> 1013x154.</summary>
    public const float MediaWidth = 1013f;
    public const float MediaHeight = 154f;

    /// <summary>Timer/stopwatch, expanded. Screenshot _3: 725x213, flush top, centred.</summary>
    public const float TimerWidth = 725f;
    public const float TimerHeight = 213f;

    /// <summary>Left/right "edge-drop blade" dock. Screenshot _2: 400x220 at x=0, y=86.</summary>
    public const float BladeWidth = 400f;
    public const float BladeHeight = 220f;
    public const float BladeTopOffset = 86f;

    /// <summary>
    /// Clipboard shelf, expanded. UNMEASURED - no screenshot of this widget ever
    /// downloaded from the reference post (only frames 1/2/3/6/7 came through; the
    /// clipboard shelf would have been in a frame that never arrived). Sized to match
    /// the established scale of the other widgets rather than guessed independently:
    /// same width as the timer card, taller to hold a short scrollable list plus a
    /// footer action row. Disclosed as a judgment call, not a measurement.
    /// </summary>
    public const float ClipboardWidth = 400f;
    public const float ClipboardHeight = 320f;

    /// <summary>Quick-launch slots and Battery telemetry, added from the reference
    /// app's own feature description rather than any screenshot - sized to match the
    /// established "wide card" aspect ratio of Timer/Media rather than guessed
    /// independently.</summary>
    public const float QuickLaunchWidth = 500f;
    public const float QuickLaunchHeight = 160f;
    public const float BatteryWidth = 450f;
    public const float BatteryHeight = 140f;

    /// <summary>Quick Controls: Wi-Fi/Bluetooth/Airplane toggles, Power Plan switch,
    /// brightness/volume sliders, Magnifier/Screen Recording shortcuts - a PC-relevant
    /// subset of iOS's Control Center, requested directly rather than inferred from any
    /// reference screenshot.</summary>
    public const float QuickControlsWidth = 650f;
    public const float QuickControlsHeight = 260f;

    // ---- Idle strip ----------------------------------------------------------
    /// <summary>Default hairline thickness. Exposed as a slider (reference default is 5px).</summary>
    public const float HairlineThickness = 5f;

    /// <summary>Hairline width - wide enough to be an easy hover target, narrow enough to vanish.</summary>
    public const float HairlineWidth = 240f;

    // ---- Interaction ---------------------------------------------------------
    /// <summary>Extra pixels around the collapsed strip that still count as a hover target.</summary>
    public const int HoverGrace = 6;
}
