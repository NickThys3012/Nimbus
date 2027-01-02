namespace Nimbus.Infrastructure.Maps;

/// <summary>The server-side trajectory map (issue #57), bound from the <c>TrajectoryMap</c> section.</summary>
public sealed class TrajectoryMapOptions
{
    public const string SectionName = "TrajectoryMap";

    /// <summary>The widest view: zoom 5 shows about 1000 km across, far more than any balloon flight.</summary>
    public int MinZoom { get; init; } = 5;

    /// <summary>The closest view, for a very short flight: zoom 14 still shows the roads and villages around the field.</summary>
    public int MaxZoom { get; init; } = 14;

    /// <summary>
    ///     The most tiles one render may fetch. The highest zoom whose tile grid fits is used, so this also sets the image size: with
    ///     24 tiles a map is about 800 to 1500 px wide. Across an A4 page that keeps the map's own labels about 2 mm high; a higher
    ///     cap gives more pixels but prints the town names too small to read.
    /// </summary>
    public int MaxTiles { get; init; } = 24;

    /// <summary>How many tiles are fetched at once. Kept low: the OpenStreetMap tile policy asks for few parallel downloads.</summary>
    public int MaxParallelTileFetches { get; init; } = 4;

    /// <summary>A render taking longer than this is given up, and the PDF goes on without a map.</summary>
    public int RenderTimeoutSeconds { get; init; } = 20;

    /// <summary>The attribution printed on the map, as the tile licence requires.</summary>
    public string Attribution { get; init; } = "© OpenStreetMap contributors";
}
