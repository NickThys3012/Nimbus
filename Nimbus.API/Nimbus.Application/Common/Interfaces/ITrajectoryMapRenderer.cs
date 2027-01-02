namespace Nimbus.Application.Common.Interfaces;

/// <summary>One track to draw: its cruise altitude (for the legend), its palette colour (<c>#rrggbb</c>) and its points.</summary>
public sealed record MapTrack(int AltitudeFt, string Color, IReadOnlyList<(double Latitude, double Longitude)> Points);

/// <summary>A rendered map: PNG bytes and the image size in pixels.</summary>
public sealed record RenderedMap(byte[] Png, int Width, int Height);

/// <summary>
///     Draws trajectories on a raster map server side, with no browser involved (issue #57): base tiles from
///     <see cref="IMapTileSource" />, then the tracks with a shadow, the colour legend, and the launch and landing markers.
/// </summary>
public interface ITrajectoryMapRenderer
{
    /// <summary>
    ///     Everything besides the tracks that changes the picture: the drawing version and the settings that shape the image (zoom
    ///     range, tile cap, attribution). Part of the map cache key (issue #58), so a new renderer or new settings never serve an
    ///     image drawn the old way.
    /// </summary>
    string CacheFingerprint { get; }

    /// <summary>
    ///     The map as a PNG. Throws when it cannot be drawn: no tracks, an area too large for the tile cap, no base tiles at all,
    ///     or the render taking too long. Callers that must not fail (the PDF export) catch that and go on without a map.
    /// </summary>
    Task<RenderedMap> RenderAsync(IReadOnlyList<MapTrack> tracks, CancellationToken ct = default);
}
