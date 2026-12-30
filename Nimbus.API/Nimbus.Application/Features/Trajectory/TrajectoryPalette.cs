namespace Nimbus.Application.Features.Trajectory;

/// <summary>
///     The fixed colours of compared trajectories (issue #54), one per cruise altitude, lowest altitude first. The first three are
///     the mockups' (1500 ft green, 2500 ft blue, 3500 ft yellow); the last two extend the same flat palette. Red (#e74c3c) is left
///     out on purpose: the mockups keep it for the power-line hazard overlay (issue #56).
///     <para>
///         A colour follows the altitude's place in the sorted, de-duplicated list, so the same altitudes always get the same
///         colours on every re-run, and the map and the exported image agree. The palette has one colour per allowed altitude, so
///         colours are always distinct.
///     </para>
/// </summary>
public static class TrajectoryPalette
{
    public static readonly IReadOnlyList<string> Colors = ["#2ecc71", "#3498db", "#f1c40f", "#9b59b6", "#e67e22"];

    /// <summary>The colour of the altitude at <paramref name="index" /> in the sorted list.</summary>
    public static string ColorFor(int index) => Colors[index % Colors.Count];
}
