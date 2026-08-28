namespace DynamicEdge.Island;

/// <summary>
/// Spring presets for the island's shape morph, exposed in Settings as
/// "Animation Dynamics &amp; Speed".
///
/// IMPORTANT API NOTE: Windows.UI.Composition's Spring*NaturalMotionAnimation types do
/// NOT expose Stiffness/Mass. They expose <c>DampingRatio</c> and <c>Period</c>, where
/// Period is the undamped natural period of oscillation. So the familiar (k, m) pair is
/// converted here:
///
///     omega0  = sqrt(k / m)            natural frequency, rad/s
///     Period  = 2*pi / omega0          what the API actually wants
///     omega_d = omega0 * sqrt(1 - z^2) damped frequency
///     overshoot = exp(-pi*z / sqrt(1 - z^2))
///     settle(2%) ~= 4 / (z * omega0)
///
/// Every number in the table below is computed from those formulas, not estimated.
/// </summary>
internal readonly record struct SpringPreset(
    string Name,
    string DisplayName,
    float DampingRatio,
    TimeSpan Period,
    float OvershootPercent,
    int SettleMs)
{
    /// <summary>Soft, with a small visible settle. The reference app's default.</summary>
    /// <remarks>k=190, m=1.0, z=0.72 -> w0=13.784, wd=9.566.</remarks>
    public static readonly SpringPreset Gentle = new(
        "gentle", "Gentle (Soft Flow)",
        DampingRatio: 0.72f,
        Period: TimeSpan.FromMilliseconds(455.8),
        OvershootPercent: 3.8f,
        SettleMs: 403);

    /// <summary>Balanced default for anything that is not the primary open/close.</summary>
    /// <remarks>k=440, m=1.0, z=0.68 -> w0=20.976, wd=15.380.</remarks>
    public static readonly SpringPreset Standard = new(
        "standard", "Standard",
        DampingRatio: 0.68f,
        Period: TimeSpan.FromMilliseconds(299.5),
        OvershootPercent: 5.4f,
        SettleMs: 280);

    /// <summary>Quick, obvious bounce. Used for direct clicks and pin toggles.</summary>
    /// <remarks>k=1280, m=1.0, z=0.62 -> w0=35.777, wd=28.071.</remarks>
    public static readonly SpringPreset Snappy = new(
        "snappy", "Snappy",
        DampingRatio: 0.62f,
        Period: TimeSpan.FromMilliseconds(175.6),
        OvershootPercent: 8.3f,
        SettleMs: 180);

    /// <summary>Critically damped - no overshoot. For hide/show, where bounce reads as lag.</summary>
    /// <remarks>k=3600, m=0.2, z=1.0 -> w0=134.16.</remarks>
    public static readonly SpringPreset Instant = new(
        "instant", "Instant",
        DampingRatio: 1.0f,
        Period: TimeSpan.FromMilliseconds(46.8),
        OvershootPercent: 0f,
        SettleMs: 35);

    public static readonly SpringPreset[] All = { Gentle, Standard, Snappy, Instant };

    public static SpringPreset FromName(string? name) =>
        All.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase), Gentle);
}

/// <summary>Interaction timings, also exposed in Settings.</summary>
internal static class InteractionTiming
{
    /// <summary>How long the cursor must rest on the hairline before it peeks.</summary>
    public const int DwellMs = 120;

    /// <summary>Additional rest before peek becomes a full expand.</summary>
    public const int PeekToExpandMs = 220;

    /// <summary>How long a departure is forgiven before the island retracts.</summary>
    public const int RetractGraceMs = 300;

    /// <summary>Cursor moving faster than this is passing through, not hovering (px/s).</summary>
    public const float FlyThroughVelocity = 800f;
}
