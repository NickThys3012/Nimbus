using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Headers;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Nimbus.Application.Common;
using Nimbus.Application.Common.Interfaces;
using Nimbus.Infrastructure.Http;
using Nimbus.Infrastructure.Weather;
namespace Nimbus.Infrastructure.Maps;

/// <summary>
///     Map tiles from the configured tile server through the <see cref="ProviderClients.StaticMapTiles" /> client (its user agent,
///     timeout, retries and circuit breaker), kept in a bounded in-memory cache of its own (issue #55).
///     <list type="bullet">
///         <item>A tile is kept as long as the provider's <c>Cache-Control: max-age</c> or <c>Expires</c> allows, else the configured default; never shorter than the configured minimum.</item>
///         <item>Callers who want the same tile at the same time share one upstream request, which runs to completion even if one of them gives up.</item>
///         <item>Failures are not cached, so the next request tries again (the circuit breaker stops a storm against a provider that is down).</item>
///         <item>Only what was asked for is fetched: no neighbours, no other zoom levels.</item>
///     </list>
///     Tiles are public imagery shared by every user, so the cache is not per user (see <c>ObjectKey</c>'s map-cache note).
/// </summary>
public sealed class CachedMapTileSource : IMapTileSource, IDisposable
{
    private readonly IHttpClientFactory _http;
    private readonly StaticMapTilesOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<CachedMapTileSource> _logger;
    private readonly MemoryCache _cache;
    private readonly ConcurrentDictionary<string, Lazy<Task<ProviderResult<MapTile>>>> _inFlight = new();

    public CachedMapTileSource(IHttpClientFactory http, IOptions<StaticMapTilesOptions> options, TimeProvider time, ILogger<CachedMapTileSource> logger)
    {
        _http = http;
        _options = options.Value;
        _time = time;
        _logger = logger;
        _cache = new MemoryCache(new MemoryCacheOptions { SizeLimit = (long)_options.CacheSizeMegabytes * 1024 * 1024, TrackStatistics = true, Clock = new SystemClockAdapter(time) });
    }

    /// <summary>How many upstream requests have been made; for tests and diagnostics.</summary>
    public int UpstreamRequests => Volatile.Read(ref _upstreamRequests);

    private int _upstreamRequests;

    /// <summary>Bytes of tile images held now; never more than the configured size. When full, new tiles are served but not kept until the cache has compacted.</summary>
    public long CachedBytes => _cache.GetCurrentStatistics()?.CurrentEstimatedSize ?? 0;

    public async Task<ProviderResult<MapTile>> GetTileAsync(int z, int x, int y, CancellationToken ct = default)
    {
        var key = string.Create(CultureInfo.InvariantCulture, $"{z}/{x}/{y}");
        if (_cache.TryGetValue(key, out CachedTile? cached) && cached is not null)
            return ProviderResult.Ok(cached.ToTile(_time.GetUtcNow()));

        // One fetch per tile at a time; it removes itself when done. It is not tied to this caller: one caller leaving must not
        // fail the tile for the others.
        var fetch = _inFlight.GetOrAdd(key, k => new Lazy<Task<ProviderResult<MapTile>>>(() => Task.Run(() => FetchAndCacheAsync(k))));
        return await fetch.Value.WaitAsync(ct);
    }

    private async Task<ProviderResult<MapTile>> FetchAndCacheAsync(string key)
    {
        try
        {
            Interlocked.Increment(ref _upstreamRequests);
            using var response = await _http.CreateClient(ProviderClients.StaticMapTiles)
                .GetAsync($"{key}.png", HttpCompletionOption.ResponseHeadersRead, CancellationToken.None);
            if (!response.IsSuccessStatusCode)
                return Failed(key, $"the provider answered {(int)response.StatusCode}", null);

            var contentType = response.Content.Headers.ContentType?.MediaType ?? "";
            if (!contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                return Failed(key, $"the reply was not an image ({contentType})", null);

            var bytes = await ReadLimitedAsync(response.Content, _options.MaxTileBytes);
            if (bytes is null)
                return Failed(key, "the reply was unreasonably large", null);

            var now = _time.GetUtcNow();
            var lifetime = Lifetime(response, now);
            _cache.Set(key, new CachedTile(bytes, contentType, now + lifetime), new MemoryCacheEntryOptions
            {
                Size = bytes.Length,
                AbsoluteExpirationRelativeToNow = lifetime
            });
            return ProviderResult.Ok(new MapTile(bytes, contentType, lifetime));
        }
        catch (OperationCanceledException ex)
        {
            return Failed(key, "the request timed out", ex);
        }
        catch (HttpRequestException ex)
        {
            // Also an open circuit: ResilienceHandler reports one as an HttpRequestException.
            return Failed(key, "the provider could not be reached", ex);
        }
        finally
        {
            // Done, one way or the other: the next request reads the cache or, after a failure, tries again.
            _inFlight.TryRemove(key, out _);
        }
    }

    /// <summary>The provider's max-age, else its Expires, else the default; never below the configured minimum.</summary>
    private TimeSpan Lifetime(HttpResponseMessage response, DateTimeOffset now)
    {
        var fromHeaders = response.Headers.CacheControl?.MaxAge
            ?? (response.Content.Headers.Expires is { } expires ? expires - (response.Headers.Date ?? now) : (TimeSpan?)null);
        var lifetime = fromHeaders ?? TimeSpan.FromHours(_options.DefaultCacheHours);
        var minimum = TimeSpan.FromMinutes(_options.MinCacheMinutes);
        return lifetime < minimum ? minimum : lifetime;
    }

    private ProviderResult<MapTile> Failed(string key, string reason, Exception? ex)
    {
        _logger.LogWarning(ex, "Map tile {Tile} fetch failed: {Reason}", key, reason);
        return ProviderResult.Fail<MapTile>($"Map tile: {reason}");
    }

    private static async Task<byte[]?> ReadLimitedAsync(HttpContent content, int maxBytes)
    {
        if (content.Headers.ContentLength > maxBytes) return null;
        await using var stream = await content.ReadAsStreamAsync();
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk)) > 0)
        {
            if (buffer.Length + read > maxBytes) return null;
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    public void Dispose() => _cache.Dispose();

    private sealed record CachedTile(byte[] Content, string ContentType, DateTimeOffset ExpiresAt)
    {
        public MapTile ToTile(DateTimeOffset now)
        {
            var left = ExpiresAt - now;
            return new MapTile(Content, ContentType, left > TimeSpan.Zero ? left : TimeSpan.Zero);
        }
    }

    /// <summary>Lets the cache's expiry follow the injected <see cref="TimeProvider" />, so tests can move time.</summary>
    private sealed class SystemClockAdapter(TimeProvider time) : Microsoft.Extensions.Internal.ISystemClock
    {
        public DateTimeOffset UtcNow => time.GetUtcNow();
    }
}
