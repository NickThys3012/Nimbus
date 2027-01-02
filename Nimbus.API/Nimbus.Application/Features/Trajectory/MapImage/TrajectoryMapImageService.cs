using Microsoft.Extensions.Logging;
using Nimbus.Application.Common.Interfaces;
using Nimbus.Contracts.DTOs.Features.Trajectory;
using Nimbus.Domain.Enums;
using Nimbus.Domain.Interfaces;
using Nimbus.Domain.ValueObjects;
namespace Nimbus.Application.Features.Trajectory.MapImage;

/// <summary>
///     A rendered trajectory map: normally an object in storage (<see cref="Bucket" /> and <see cref="ObjectKey" />, which the PDF
///     streams); when storage could not be used, the PNG itself in <see cref="Png" /> (issue #58's in-memory fallback).
/// </summary>
public sealed record TrajectoryMapImage(
    StorageBucket? Bucket, string? ObjectKey, string ContentType, int Width, int Height, long SizeBytes, byte[]? Png = null)
{
    /// <summary>Whether the image is in storage; if not, <see cref="Png" /> holds it.</summary>
    public bool IsStored => ObjectKey is not null;

    public static TrajectoryMapImage Stored(StorageBucket bucket, string objectKey, string contentType, int width, int height, long sizeBytes) =>
        new(bucket, objectKey, contentType, width, height, sizeBytes);

    public static TrajectoryMapImage InMemory(string contentType, RenderedMap map) =>
        new(null, null, contentType, map.Width, map.Height, map.Png.LongLength, map.Png);
}

/// <summary>Renders a flight's trajectory map, or reuses the one already rendered, for the PDF dossier (issues #57, #58, #62).</summary>
public interface ITrajectoryMapImageService
{
    /// <summary>
    ///     The map of the simulation stored on the flight (<c>TrajectoryJson</c>), or null: when the flight is not this owner's, has
    ///     no simulation or no drawable track, or when rendering fails. Never throws, except for the caller's own cancellation, so a
    ///     PDF export simply goes on without a map.
    /// </summary>
    Task<TrajectoryMapImage?> RenderForFlightAsync(Guid ownerId, Guid flightId, CancellationToken ct = default);

    /// <summary>The same for a simulation the caller already has.</summary>
    Task<TrajectoryMapImage?> RenderAsync(Guid ownerId, Guid flightId, TrajectorySimulationDto simulation, CancellationToken ct = default);
}

/// <summary>
///     Issues #57 and #58. Maps are cached in <see cref="StorageBucket.MapCache" /> under
///     <c>{ownerId}/trajectory-map-{sha256}.png</c> (<see cref="TrajectoryMapCacheKey" />):
///     <list type="bullet">
///         <item>the same simulation drawn the same way finds the image already there, and nothing is rendered;</item>
///         <item>a re-run simulation, or a new renderer or settings, gives a new key, so a stale image is never served;</item>
///         <item>a miss renders, stores and returns the stored image;</item>
///         <item>when the cache cannot be read or written the map is rendered and returned in memory, so the export still has it;</item>
///         <item>the entries are per owner: one owner's map is never served to another; a lifecycle rule on the bucket expires them.</item>
///     </list>
///     Every look-up is counted as a hit, miss or unavailable in <see cref="IBusinessMetrics" />.
/// </summary>
public sealed class TrajectoryMapImageService : ITrajectoryMapImageService
{
    public const string ContentType = "image/png";

    private readonly IFlightPreparationRepository _flights;
    private readonly ITrajectoryMapRenderer _renderer;
    private readonly IObjectStorageService _storage;
    private readonly IBusinessMetrics _metrics;
    private readonly ILogger<TrajectoryMapImageService> _logger;

    public TrajectoryMapImageService(
        IFlightPreparationRepository flights, ITrajectoryMapRenderer renderer, IObjectStorageService storage, IBusinessMetrics metrics,
        ILogger<TrajectoryMapImageService> logger)
    {
        _flights = flights;
        _renderer = renderer;
        _storage = storage;
        _metrics = metrics;
        _logger = logger;
    }

    public async Task<TrajectoryMapImage?> RenderForFlightAsync(Guid ownerId, Guid flightId, CancellationToken ct = default)
    {
        var flight = await _flights.GetByIdAsync(ownerId, flightId, ct);
        if (flight is null) return null;

        var simulation = TrajectoryJsonFormat.TryParse(flight.TrajectoryJson);
        if (simulation is null)
        {
            if (!string.IsNullOrWhiteSpace(flight.TrajectoryJson))
                _logger.LogWarning("The stored trajectory of flight {FlightId} could not be read; the dossier has no map.", flightId);
            return null;
        }
        return await RenderAsync(ownerId, flightId, simulation, ct);
    }

    public async Task<TrajectoryMapImage?> RenderAsync(Guid ownerId, Guid flightId, TrajectorySimulationDto simulation, CancellationToken ct = default)
    {
        var tracks = Drawable(simulation);
        if (tracks.Count == 0) return null;

        var key = ObjectKey.ForOwnerCacheEntry(ownerId, TrajectoryMapCacheKey.FileName(_renderer.CacheFingerprint, simulation, tracks));

        var (cached, cacheAvailable) = await LookUpAsync(key, flightId, ct);
        _metrics.TrajectoryMapCacheLookup(cached is not null ? MapCacheOutcome.Hit : cacheAvailable ? MapCacheOutcome.Miss : MapCacheOutcome.Unavailable);
        if (cached is not null) return cached;

        RenderedMap map;
        try
        {
            map = await _renderer.RenderAsync(tracks, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // A missing map must never cost the pilot the whole dossier.
            _logger.LogWarning(ex, "The trajectory map of flight {FlightId} could not be rendered; the dossier goes without it.", flightId);
            return null;
        }

        // The cache just failed to answer: don't make the export wait for a second failure (and its retries) on the write.
        if (!cacheAvailable) return TrajectoryMapImage.InMemory(ContentType, map);

        try
        {
            using var content = new MemoryStream(map.Png, writable: false);
            await _storage.UploadAsync(StorageBucket.MapCache, key, new ObjectUpload(content, ContentType, map.Png.LongLength), ct);
            return TrajectoryMapImage.Stored(StorageBucket.MapCache, key.Value, ContentType, map.Width, map.Height, map.Png.LongLength);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The trajectory map of flight {FlightId} could not be cached; it is used from memory.", flightId);
            return TrajectoryMapImage.InMemory(ContentType, map);
        }
    }

    /// <summary>
    ///     The cached image, if there is a readable one. <c>Available</c> is false when the cache could not be reached at all. Only the
    ///     PNG header is read, for the image size; the PDF streams the rest from storage.
    /// </summary>
    private async Task<(TrajectoryMapImage? Image, bool Available)> LookUpAsync(ObjectKey key, Guid flightId, CancellationToken ct)
    {
        try
        {
            await using var download = await _storage.DownloadAsync(StorageBucket.MapCache, key, ct);
            if (download is null) return (null, true);

            var size = await PngHeader.TryReadSizeAsync(download.Content, ct);
            if (size is null)
            {
                // Overwritten by the render that follows.
                _logger.LogWarning("The cached trajectory map {Key} is not a readable PNG; it is rendered again.", key.Value);
                return (null, true);
            }
            return (TrajectoryMapImage.Stored(StorageBucket.MapCache, key.Value, ContentType, size.Value.Width, size.Value.Height, download.ContentLength), true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The map cache could not be read for flight {FlightId}; the map is rendered in memory.", flightId);
            return (null, false);
        }
    }

    /// <summary>The tracks worth drawing: no error and at least two points. Failed altitudes are left out, as on screen.</summary>
    public static IReadOnlyList<MapTrack> Drawable(TrajectorySimulationDto simulation) =>
        [.. (simulation.Trajectories ?? [])
            .Where(t => t.Error is null && t.Points is { Count: >= 2 })
            .Select(t => new MapTrack(t.CruiseAltitudeFt, t.Color, [.. t.Points.Select(p => (p.Latitude, p.Longitude))]))];
}
