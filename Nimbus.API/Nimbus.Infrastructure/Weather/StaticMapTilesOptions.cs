using Nimbus.Infrastructure.Http;
namespace Nimbus.Infrastructure.Weather;

/// <summary>
///     Configuration for the map tile server (bound from the <c>StaticMapTiles</c> section): the tile proxy (issue #55) and the
///     server-side map renderer fetch through it. The defaults follow the OpenStreetMap tile usage policy.
/// </summary>
public sealed class StaticMapTilesOptions
{
    public const string SectionName = "StaticMapTiles";

    public string BaseUrl { get; init; } = "https://tile.openstreetmap.org/";

    public int TimeoutSeconds { get; init; } = 10;

    /// <summary>The tile usage policy requires an identifying user agent.</summary>
    public string UserAgent { get; init; } = "Nimbus/1.0 (flight preparation)";

    public ResilienceOptions Resilience { get; init; } = new();

    /// <summary>Upper bound of the in-memory tile cache, in megabytes. The least recently used tiles go first when it is full.</summary>
    public int CacheSizeMegabytes { get; init; } = 256;

    /// <summary>How long a tile is kept when the provider sends no caching headers. The OSM policy asks for at least 7 days.</summary>
    public int DefaultCacheHours { get; init; } = 7 * 24;

    /// <summary>
    ///     The shortest time a tile is kept, whatever the provider's headers say: a tile that may not be cached at all would
    ///     otherwise be fetched again for every map that shows it.
    /// </summary>
    public int MinCacheMinutes { get; init; } = 60;

    /// <summary>A tile larger than this is not a tile: it is refused, not cached.</summary>
    public int MaxTileBytes { get; init; } = 1024 * 1024;
}
