using System.IO;
using System.Text.Json;
using DynamicEdge.Island;
using DynamicEdge.Theme;

namespace DynamicEdge.Settings;

/// <summary>
/// Live, user-editable settings backing the Settings window. Every value here is
/// actually read by IslandWindow at the moment it matters (not just displayed) - see
/// each property's remarks for exactly where. Persisted as JSON, mirroring
/// ClipboardHistoryService's precedent: local-only storage, no cloud sync, no telemetry.
///
/// What this deliberately does NOT expose, and why: the reference app's original spec
/// listed a few settings that have no real implementation behind them in this build -
/// Left/Right edge docking (the island's "square top, rounded bottom" geometry trick in
/// IslandWindow is built around a top-anchored overhang; a side dock needs a horizontal
/// version of the same trick plus a different window-anchoring axis, not built yet),
/// a configurable top gap offset (interacts badly with the same flush-edge overhang -
/// a nonzero gap should also switch to fully-rounded corners, which the geometry system
/// doesn't support yet), Quiet Feed Mode and Silent/Dormant Mode (there is no automatic
/// popup trigger in this build at all - the island only ever opens on hover or the
/// escape hotkey, so a toggle to suppress automatic popups would have nothing to
/// suppress), and an Appearance/theme picker (one dark theme exists; there is no second
/// one to switch to). Exposing controls for any of these would be exactly the kind of
/// placeholder CLAUDE.md's "don't leave TODOs" rule prohibits - they are listed instead
/// in the Settings window's About section as disclosed known limitations.
/// </summary>
internal sealed class SettingsService
{
    private static readonly string StorePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DynamicEdge", "settings.json");

    public event Action? Changed;

    private string _animationPresetName = "gentle";
    /// <summary>Read by IslandWindow.ActivePreset, which every hover-driven transition
    /// (peek, expand, retract, widget-switch reflow) uses uniformly. The emergency
    /// Alt+H hide/show and DPI/monitor re-layout jumps deliberately stay Instant
    /// regardless of this setting - those are escape-hatch and jump-cut semantics, not
    /// a "feel" choice.</summary>
    public string AnimationPresetName
    {
        get => _animationPresetName;
        set { if (_animationPresetName == value) return; _animationPresetName = value; RaiseChanged(); }
    }

    public SpringPreset ActivePreset => SpringPreset.FromName(_animationPresetName);

    private int _dwellMs = InteractionTiming.DwellMs;
    /// <summary>How long the cursor must rest on the hairline before it peeks.</summary>
    public int DwellMs
    {
        get => _dwellMs;
        set { value = Math.Clamp(value, 40, 500); if (_dwellMs == value) return; _dwellMs = value; RaiseChanged(); }
    }

    private int _retractGraceMs = InteractionTiming.RetractGraceMs;
    /// <summary>How long a departure is forgiven before the island retracts.</summary>
    public int RetractGraceMs
    {
        get => _retractGraceMs;
        set { value = Math.Clamp(value, 80, 1200); if (_retractGraceMs == value) return; _retractGraceMs = value; RaiseChanged(); }
    }

    private float _hairlineThicknessPx = Tokens.HairlineThickness;
    /// <summary>Idle hairline thickness in logical pixels. Read by IslandWindow whenever
    /// it computes the Collapsed target size.</summary>
    public float HairlineThicknessPx
    {
        get => _hairlineThicknessPx;
        set { value = Math.Clamp(value, 2f, 10f); if (Math.Abs(_hairlineThicknessPx - value) < 0.01f) return; _hairlineThicknessPx = value; RaiseChanged(); }
    }

    private bool _reduceMotionEnabled;
    /// <summary>When true, every hover-driven transition snaps instantly (SpringPreset.
    /// Instant) regardless of AnimationPresetName - a real accessibility/preference
    /// knob distinct from picking a faster preset, since it also skips overshoot
    /// entirely. Read by IslandWindow.ActivePreset, which checks this BEFORE consulting
    /// AnimationPresetName.</summary>
    public bool ReduceMotionEnabled
    {
        get => _reduceMotionEnabled;
        set { if (_reduceMotionEnabled == value) return; _reduceMotionEnabled = value; RaiseChanged(); }
    }

    private bool _suppressInFullscreen = true;
    /// <summary>When true, the island's HWND is physically hidden (ShowWindow(SW_HIDE),
    /// not just animated to zero size) while a Direct3D exclusive-fullscreen app or
    /// presentation is active - see IslandWindow's fullscreen-poll timer. A merely
    /// zero-sized-but-still-visible topmost window is not enough: any visible topmost
    /// HWND overlapping a fullscreen D3D app's monitor can force DWM out of Independent
    /// Flip/MPO into composited mode, costing the game a frame or two of latency
    /// regardless of how small the window's content is.</summary>
    public bool SuppressInFullscreen
    {
        get => _suppressInFullscreen;
        set { if (_suppressInFullscreen == value) return; _suppressInFullscreen = value; RaiseChanged(); }
    }

    private bool _autoCollapseEnabled = true;
    /// <summary>When false, the island never auto-retracts on mouse leave (every widget
    /// stays open until the user explicitly does something else) - the "Auto-Collapse to
    /// Thin Line Strip" toggle from the reference Settings screenshot. Distinct from the
    /// per-session Pin: this is a standing default rather than a one-off hold.</summary>
    public bool AutoCollapseEnabled
    {
        get => _autoCollapseEnabled;
        set { if (_autoCollapseEnabled == value) return; _autoCollapseEnabled = value; RaiseChanged(); }
    }

    private void RaiseChanged()
    {
        Changed?.Invoke();
        Save();
    }

    // ---------------------------------------------------------------- persistence

    private sealed class Dto
    {
        public string AnimationPresetName { get; set; } = "gentle";
        public int DwellMs { get; set; } = InteractionTiming.DwellMs;
        public int RetractGraceMs { get; set; } = InteractionTiming.RetractGraceMs;
        public float HairlineThicknessPx { get; set; } = Tokens.HairlineThickness;
        public bool AutoCollapseEnabled { get; set; } = true;
        public bool ReduceMotionEnabled { get; set; }
        public bool SuppressInFullscreen { get; set; } = true;
    }

    public void Load()
    {
        try
        {
            if (!File.Exists(StorePath)) return;
            var json = File.ReadAllText(StorePath);
            var dto = JsonSerializer.Deserialize<Dto>(json);
            if (dto is null) return;

            _animationPresetName = dto.AnimationPresetName;
            _dwellMs = dto.DwellMs;
            _retractGraceMs = dto.RetractGraceMs;
            _hairlineThicknessPx = dto.HairlineThicknessPx;
            _autoCollapseEnabled = dto.AutoCollapseEnabled;
            _reduceMotionEnabled = dto.ReduceMotionEnabled;
            _suppressInFullscreen = dto.SuppressInFullscreen;
        }
        catch
        {
            // Missing/corrupt settings file is not fatal - the compiled-in defaults
            // above are a fully valid starting state.
        }
    }

    private void Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(StorePath)!;
            Directory.CreateDirectory(dir);

            var dto = new Dto
            {
                AnimationPresetName = _animationPresetName,
                DwellMs = _dwellMs,
                RetractGraceMs = _retractGraceMs,
                HairlineThicknessPx = _hairlineThicknessPx,
                AutoCollapseEnabled = _autoCollapseEnabled,
                ReduceMotionEnabled = _reduceMotionEnabled,
                SuppressInFullscreen = _suppressInFullscreen
            };
            File.WriteAllText(StorePath, JsonSerializer.Serialize(dto));
        }
        catch
        {
            // Best-effort persistence; a failed write (e.g. disk full, permissions)
            // should not crash a settings change that already took effect in memory.
        }
    }
}
