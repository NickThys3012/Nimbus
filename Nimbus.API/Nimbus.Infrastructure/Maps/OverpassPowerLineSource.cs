using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Nimbus.Application.Common;
using Nimbus.Application.Common.Interfaces;
using Nimbus.Infrastructure.Http;
using Nimbus.Infrastructure.Weather;
namespace Nimbus.Infrastructure.Maps;

/// <summary>
///     High-voltage power lines from the Overpass API through the <see cref="ProviderClients.Overpass" /> client (issue #56).
///     <list type="bullet">
///         <item>
///             The query asks only for overhead lines (<c>power=line</c>) with a voltage of 100 kV or more (six or more digits in any
///             of its <c>;</c>-separated values), so the reply stays small; the exact threshold, <see cref="OverpassOptions.MinVoltageKv" />,
///             is then applied here.
///         </item>
///         <item>Each area is cached for <see cref="OverpassOptions.CacheHours" />; a failure is never cached.</item>
///         <item>
///             Only one Overpass request runs at a time, whoever asks: a page full of maps loading together cannot use up Overpass's
///             rate limit. After the lock the cache is checked again, so callers that waited for the same area are served by the request
///             that went before them.
///         </item>
///         <item>A 429 (or a server error, or a timeout) is retried once after a short delay by the client's resilience pipeline; then it is a failed result.</item>
///     </list>
///     Public map data shared by every user: the cache is not per user.
/// </summary>
public sealed class OverpassPowerLineSource : IPowerLineSource, IDisposable
{
    private readonly IHttpClientFactory _http;
    private readonly IMemoryCache _cache;
    private readonly OverpassOptions _options;
    private readonly ILogger<OverpassPowerLineSource> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _upstreamRequests;

    public OverpassPowerLineSource(IHttpClientFactory http, IMemoryCache cache, IOptions<OverpassOptions> options, ILogger<OverpassPowerLineSource> logger)
    {
        _http = http;
        _cache = cache;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>How many Overpass requests have been sent; for tests and diagnostics.</summary>
    public int UpstreamRequests => Volatile.Read(ref _upstreamRequests);

    public async Task<ProviderResult<IReadOnlyList<PowerLine>>> GetAsync(BoundingBox area, CancellationToken ct = default)
    {
        var key = string.Create(CultureInfo.InvariantCulture, $"power-lines|{_options.MinVoltageKv}|{area.South:F2}|{area.West:F2}|{area.North:F2}|{area.East:F2}");
        if (_cache.TryGetValue(key, out IReadOnlyList<PowerLine>? cached) && cached is not null)
            return ProviderResult.Ok(cached);

        await _gate.WaitAsync(ct);
        try
        {
            // Someone may have fetched this very area while we waited.
            if (_cache.TryGetValue(key, out cached) && cached is not null)
                return ProviderResult.Ok(cached);

            var result = await FetchAsync(area, ct);
            if (result is { IsSuccess: true, Value: { } lines })
                _cache.Set(key, lines, TimeSpan.FromHours(_options.CacheHours));
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The Overpass QL for an area: overhead lines of 100 kV or more, with their tags and geometry inline.</summary>
    public static string Query(BoundingBox a, int timeoutSeconds) => string.Create(CultureInfo.InvariantCulture,
        $"[out:json][timeout:{timeoutSeconds}];way[\"power\"=\"line\"][\"voltage\"~\"(^|;) *[0-9]{{6,}}\"]({a.South:F2},{a.West:F2},{a.North:F2},{a.East:F2});out tags geom;");

    private async Task<ProviderResult<IReadOnlyList<PowerLine>>> FetchAsync(BoundingBox area, CancellationToken ct)
    {
        try
        {
            Interlocked.Increment(ref _upstreamRequests);
            // Overpass's own limit a little under ours, so it answers with an error instead of us cutting it off.
            var query = Query(area, Math.Max(5, _options.TimeoutSeconds - 5));
            // GET, not POST: the query is short, and a GET is safe for the resilience pipeline to send again on a retry.
            using var response = await _http.CreateClient(ProviderClients.Overpass)
                .GetAsync($"interpreter?data={Uri.EscapeDataString(query)}", HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
                return Failed(area, $"Overpass answered {(int)response.StatusCode}", null);
            if (response.Content.Headers.ContentLength > _options.MaxResponseBytes)
                return Failed(area, "the reply was unreasonably large", null);

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var limited = new LimitedStream(stream, _options.MaxResponseBytes);
            using var json = await JsonDocument.ParseAsync(limited, cancellationToken: ct);
            return ProviderResult.Ok(Parse(json.RootElement, _options.MinVoltageKv));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw; // the caller gave up: not the provider's failure
        }
        catch (OperationCanceledException ex)
        {
            return Failed(area, "the request timed out", ex);
        }
        catch (HttpRequestException ex)
        {
            // Also an open circuit: ResilienceHandler reports one as an HttpRequestException.
            return Failed(area, "Overpass could not be reached", ex);
        }
        catch (Exception ex) when (ex is JsonException or LimitedStream.TooLargeException)
        {
            return Failed(area, ex is JsonException ? "the reply was not valid JSON" : "the reply was unreasonably large", ex);
        }
    }

    /// <summary>The lines in an Overpass JSON reply that have a geometry and a voltage at or above <paramref name="minVoltageKv" />.</summary>
    public static IReadOnlyList<PowerLine> Parse(JsonElement root, int minVoltageKv)
    {
        if (!root.TryGetProperty("elements", out var elements) || elements.ValueKind != JsonValueKind.Array) return [];

        var lines = new List<PowerLine>();
        foreach (var e in elements.EnumerateArray())
        {
            if (!e.TryGetProperty("type", out var type) || type.GetString() != "way") continue;
            if (!e.TryGetProperty("id", out var idEl) || !idEl.TryGetInt64(out var id)) continue;

            var tags = e.TryGetProperty("tags", out var t) && t.ValueKind == JsonValueKind.Object ? t : default;
            var voltages = VoltagesKv(Tag(tags, "voltage")).Where(v => v >= minVoltageKv).ToList();
            if (voltages.Count == 0) continue;

            if (!e.TryGetProperty("geometry", out var geometry) || geometry.ValueKind != JsonValueKind.Array) continue;
            var points = new List<(double, double)>();
            foreach (var p in geometry.EnumerateArray())
            {
                // Overpass writes null for a node outside the box when the way leaves it: that piece is simply not drawn.
                if (p.ValueKind == JsonValueKind.Object && p.TryGetProperty("lat", out var lat) && p.TryGetProperty("lon", out var lon)
                    && lat.TryGetDouble(out var la) && lon.TryGetDouble(out var lo))
                    points.Add((la, lo));
            }
            if (points.Count < 2) continue;

            lines.Add(new PowerLine(id, points, voltages, Tag(tags, "name"), Tag(tags, "operator")));
        }
        return lines;
    }

    /// <summary>The voltages of a <c>voltage</c> tag ("380000;150000") in kV, distinct and highest first. Anything unparseable is skipped.</summary>
    public static IReadOnlyList<int> VoltagesKv(string? tag) =>
        string.IsNullOrWhiteSpace(tag)
            ? []
            : [.. tag.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(v => long.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var volts) ? volts : -1)
                .Where(volts => volts >= 1000)
                .Select(volts => (int)(volts / 1000))
                .Distinct()
                .OrderDescending()];

    private static string? Tag(JsonElement tags, string name) =>
        tags.ValueKind == JsonValueKind.Object && tags.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private ProviderResult<IReadOnlyList<PowerLine>> Failed(BoundingBox area, string reason, Exception? ex)
    {
        _logger.LogWarning(ex, "Power-line fetch failed for {South},{West},{North},{East}: {Reason}", area.South, area.West, area.North, area.East, reason);
        return ProviderResult.Fail<IReadOnlyList<PowerLine>>($"Power lines: {reason}");
    }

    public void Dispose() => _gate.Dispose();

    /// <summary>Stops reading once more than the allowed number of bytes has come in, for a reply without (or lying about) its length.</summary>
    private sealed class LimitedStream(Stream inner, long max) : Stream
    {
        private long _read;

        public sealed class TooLargeException() : IOException("The reply is larger than allowed.");

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => Count(await inner.ReadAsync(buffer, ct));

        private int Count(int n)
        {
            _read += n;
            return _read > max ? throw new TooLargeException() : n;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _read; set => throw new NotSupportedException(); }
        public override void Flush() {}
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
