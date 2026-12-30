namespace Nimbus.Application.Common.Interfaces;

/// <summary>An area in decimal degrees. Edges are inclusive; <see cref="South" /> is below <see cref="North" />, <see cref="West" /> left of <see cref="East" />.</summary>
public readonly record struct BoundingBox(double South, double West, double North, double East);

/// <summary>One high-voltage overhead line: its OSM way id, its points (latitude, longitude) in order, and its voltages in kV, highest first.</summary>
public sealed record PowerLine(long WayId, IReadOnlyList<(double Latitude, double Longitude)> Points, IReadOnlyList<int> VoltagesKv, string? Name, string? Operator);

/// <summary>
///     High-voltage power lines from OpenStreetMap through the Overpass API (issue #56), for the map's hazard overlay. Public map data,
///     shared by every user. The source caches per area, sends one Overpass request at a time, and only returns lines at or above the
///     configured voltage. Never throws for a provider problem: that is a failed result. Only the caller's cancellation throws.
/// </summary>
public interface IPowerLineSource
{
    Task<ProviderResult<IReadOnlyList<PowerLine>>> GetAsync(BoundingBox area, CancellationToken ct = default);
}
