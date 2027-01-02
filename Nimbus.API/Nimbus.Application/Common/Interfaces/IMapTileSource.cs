namespace Nimbus.Application.Common.Interfaces;

/// <summary>One raster map tile: the image bytes, their content type and how long the tile may still be cached.</summary>
public sealed record MapTile(byte[] Content, string ContentType, TimeSpan MaxAge);

/// <summary>
///     Slippy-map tiles (z/x/y, Web Mercator) from the configured tile server (issue #55), cached and fetched under the provider's
///     usage policy: an identifying user agent, the provider's caching headers honoured, one upstream fetch per tile however
///     many callers want it at once, and no prefetching. Shared map imagery, not user data. Used by the map tile proxy endpoint
///     and, later, the server-side map renderer.
/// </summary>
public interface IMapTileSource
{
    /// <summary>The tile, or a failed result when the provider cannot deliver it. Only the caller's own cancellation throws.</summary>
    Task<ProviderResult<MapTile>> GetTileAsync(int z, int x, int y, CancellationToken ct = default);
}
