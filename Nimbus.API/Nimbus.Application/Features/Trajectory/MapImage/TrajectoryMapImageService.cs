using Microsoft.Extensions.Logging;
using Nimbus.Application.Common.Interfaces;
using Nimbus.Contracts.DTOs.Features.Trajectory;
using Nimbus.Domain.Enums;
using Nimbus.Domain.Interfaces;
using Nimbus.Domain.ValueObjects;
namespace Nimbus.Application.Features.Trajectory.MapImage;

/// <summary>A trajectory map stored in object storage: where it is, and what it is.</summary>
public sealed record TrajectoryMapImage(StorageBucket Bucket, string ObjectKey, string ContentType, int Width, int Height, long SizeBytes);

/// <summary>Renders a flight's trajectory map and stores it, for the PDF dossier (issues #57, #62).</summary>
public interface ITrajectoryMapImageService
{
    /// <summary>
    ///     The map of the simulation stored on the flight (<c>TrajectoryJson</c>), or null: when the flight is not this owner's, has
    ///     no simulation or no drawable track, or when rendering or storing fails. Never throws, except for the caller's own
    ///     cancellation, so a PDF export simply goes on without a map.
    /// </summary>
    Task<TrajectoryMapImage?> RenderForFlightAsync(Guid ownerId, Guid flightId, CancellationToken ct = default);

    /// <summary>The same for a simulation the caller already has.</summary>
    Task<TrajectoryMapImage?> RenderAsync(Guid ownerId, Guid flightId, TrajectorySimulationDto simulation, CancellationToken ct = default);
}

/// <summary>
///     Issue #57. The image goes to the owner's <see cref="StorageBucket.FlightExports" /> under
///     <c>{ownerId}/{flightId}/trajectory-map.png</c>, so the PDF streams it from storage instead of holding it in memory, and a
///     new render replaces the previous one. (Reuse across identical simulations is issue #58.)
/// </summary>
public sealed class TrajectoryMapImageService : ITrajectoryMapImageService
{
    public const string FileName = "trajectory-map.png";
    public const string ContentType = "image/png";

    private readonly IFlightPreparationRepository _flights;
    private readonly ITrajectoryMapRenderer _renderer;
    private readonly IObjectStorageService _storage;
    private readonly ILogger<TrajectoryMapImageService> _logger;

    public TrajectoryMapImageService(
        IFlightPreparationRepository flights, ITrajectoryMapRenderer renderer, IObjectStorageService storage, ILogger<TrajectoryMapImageService> logger)
    {
        _flights = flights;
        _renderer = renderer;
        _storage = storage;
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

        try
        {
            var map = await _renderer.RenderAsync(tracks, ct);
            var key = ObjectKey.ForFlightAsset(ownerId, flightId, FileName);
            using var content = new MemoryStream(map.Png, writable: false);
            await _storage.UploadAsync(StorageBucket.FlightExports, key, new ObjectUpload(content, ContentType, map.Png.LongLength), ct);
            return new TrajectoryMapImage(StorageBucket.FlightExports, key.Value, ContentType, map.Width, map.Height, map.Png.LongLength);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // A missing map must never cost the pilot the whole dossier.
            _logger.LogWarning(ex, "The trajectory map of flight {FlightId} could not be rendered or stored; the dossier goes without it.", flightId);
            return null;
        }
    }

    /// <summary>The tracks worth drawing: no error and at least two points. Failed altitudes are left out, as on screen.</summary>
    public static IReadOnlyList<MapTrack> Drawable(TrajectorySimulationDto simulation) =>
        [.. (simulation.Trajectories ?? [])
            .Where(t => t.Error is null && t.Points is { Count: >= 2 })
            .Select(t => new MapTrack(t.CruiseAltitudeFt, t.Color, [.. t.Points.Select(p => (p.Latitude, p.Longitude))]))];
}
