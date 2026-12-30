using Microsoft.Extensions.Logging.Abstractions;
using Nimbus.Application.Common.Interfaces;
using Nimbus.Application.Features.Trajectory.MapImage;
using Nimbus.Contracts.DTOs.Features.Trajectory;
using Nimbus.Domain.Entities;
using Nimbus.Domain.Enums;
using Nimbus.Domain.Exceptions;
using Nimbus.Domain.Interfaces;
using Nimbus.Domain.ValueObjects;
namespace Nimbus.Application.Tests;

/// <summary>Issue #57: the stored simulation is rendered, written to the owner's exports bucket, and any failure is "no map", never an error.</summary>
public class TrajectoryMapImageServiceTests
{
    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly Guid Flight = Guid.NewGuid();

    private static TrajectoryDto Track(int ft, string color, string? error = null, int points = 3) =>
        new(ft, color, error, ft, true, new DateTime(2026, 8, 8, 6, 0, 0, DateTimeKind.Utc), 60, 60, 2, 1.5, 5, 45, 10,
            "Open-Meteo icon_seamless", new DateTime(2026, 8, 8, 5, 0, 0, DateTimeKind.Utc),
            [.. Enumerable.Range(0, points).Select(i => new TrajectoryPointDto(51.24 + i * 0.01, 4.97 + i * 0.02, ft, i * 10, new DateTime(2026, 8, 8, 6, i, 0, DateTimeKind.Utc), "cruise"))]);

    private static TrajectorySimulationDto Simulation(params TrajectoryDto[] tracks) =>
        new("icon_seamless", "Open-Meteo icon_seamless", new DateTime(2026, 8, 8, 5, 0, 0, DateTimeKind.Utc), true, 12, tracks,
            [.. tracks.Select(t => new TrajectoryLegendEntryDto(t.CruiseAltitudeFt, t.Color))]);

    private sealed class Repo(FlightPreparation? flight) : IFlightPreparationRepository
    {
        public (Guid Owner, Guid Id)? Asked;

        public Task<FlightPreparation?> GetByIdAsync(Guid ownerId, Guid id, CancellationToken ct = default)
        {
            Asked = (ownerId, id);
            return Task.FromResult(flight is not null && ownerId == Owner && id == Flight ? flight : null);
        }

        public Task AddAsync(FlightPreparation flight, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> UpdateAsync(Guid ownerId, FlightPreparation flight, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<FlightDeletion?> DeleteAsync(Guid ownerId, Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> SetTrajectoryJsonAsync(Guid ownerId, Guid id, string? trajectoryJson, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> SetKmlTrackAsync(Guid ownerId, Guid id, string? objectKey, string? contentType, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class Renderer(Func<IReadOnlyList<MapTrack>, CancellationToken, Task<RenderedMap>>? render = null) : ITrajectoryMapRenderer
    {
        public IReadOnlyList<MapTrack>? Drawn;

        public Task<RenderedMap> RenderAsync(IReadOnlyList<MapTrack> tracks, CancellationToken ct = default)
        {
            Drawn = tracks;
            return render?.Invoke(tracks, ct) ?? Task.FromResult(new RenderedMap([0x89, 0x50, 0x4E, 0x47, 1, 2], 1400, 990));
        }
    }

    private sealed class Storage : IObjectStorageService
    {
        public readonly List<(StorageBucket Bucket, string Key, string ContentType, byte[] Bytes)> Uploaded = [];
        public bool Fail;

        public async Task UploadAsync(StorageBucket bucket, ObjectKey key, ObjectUpload upload, CancellationToken cancellationToken = default)
        {
            if (Fail) throw new ObjectStorageException("storage down");
            using var copy = new MemoryStream();
            await upload.Content.CopyToAsync(copy, cancellationToken);
            Assert.That(upload.ContentLength, Is.EqualTo(copy.Length));
            Uploaded.Add((bucket, key.Value, upload.ContentType, copy.ToArray()));
        }

        public Task<ObjectDownload?> DownloadAsync(StorageBucket bucket, ObjectKey key, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task DeleteAsync(StorageBucket bucket, ObjectKey key, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> ExistsAsync(StorageBucket bucket, ObjectKey key, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<Uri> GetPresignedDownloadUrlAsync(StorageBucket bucket, ObjectKey key) => throw new NotSupportedException();
    }

    private static FlightPreparation FlightWith(string? trajectoryJson) => new() { TrajectoryJson = trajectoryJson };

    private static (TrajectoryMapImageService Service, Renderer Renderer, Storage Storage) Create(FlightPreparation? flight, Renderer? renderer = null)
    {
        var r = renderer ?? new Renderer();
        var s = new Storage();
        return (new TrajectoryMapImageService(new Repo(flight), r, s, NullLogger<TrajectoryMapImageService>.Instance), r, s);
    }

    // ---- Rendering and storing ----

    [Test]
    public async Task TheStoredSimulation_IsRendered_AndWrittenToTheOwnersExportsBucket()
    {
        var json = TrajectoryJsonFormat.Serialize(Simulation(Track(1500, "#2ecc71"), Track(3000, "#3498db")));
        var (service, renderer, storage) = Create(FlightWith(json));

        var image = await service.RenderForFlightAsync(Owner, Flight);

        Assert.That(image, Is.Not.Null);
        Assert.That(image!.Bucket, Is.EqualTo(StorageBucket.FlightExports));
        Assert.That(image.ObjectKey, Is.EqualTo($"{Owner:D}/{Flight:D}/trajectory-map.png"));
        Assert.That((image.ContentType, image.Width, image.Height, image.SizeBytes), Is.EqualTo(("image/png", 1400, 990, 6L)));

        var upload = storage.Uploaded.Single();
        Assert.That((upload.Bucket, upload.Key, upload.ContentType), Is.EqualTo((StorageBucket.FlightExports, image.ObjectKey, "image/png")));
        Assert.That(upload.Bytes, Is.EqualTo(new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2 }));

        Assert.That(renderer.Drawn!.Select(t => (t.AltitudeFt, t.Color)), Is.EqualTo(new[] { (1500, "#2ecc71"), (3000, "#3498db") }));
        Assert.That(renderer.Drawn![0].Points[0], Is.EqualTo((51.24, 4.97)));
    }

    [Test]
    public async Task FailedAltitudesAndTracksWithoutALine_AreLeftOut()
    {
        var (service, renderer, _) = Create(null);

        await service.RenderAsync(Owner, Flight, Simulation(Track(1500, "#2ecc71"), Track(3000, "#3498db", "No wind data"), Track(4500, "#f1c40f", points: 1)));

        Assert.That(renderer.Drawn!.Select(t => t.AltitudeFt), Is.EqualTo(new[] { 1500 }));
    }

    // ---- No map, no error ----

    [Test]
    public async Task AnotherOwnersOrAMissingFlight_HasNoMap()
    {
        var json = TrajectoryJsonFormat.Serialize(Simulation(Track(1500, "#2ecc71")));
        var (service, renderer, storage) = Create(FlightWith(json));

        Assert.That(await service.RenderForFlightAsync(Guid.NewGuid(), Flight), Is.Null);
        Assert.That(await service.RenderForFlightAsync(Owner, Guid.NewGuid()), Is.Null);
        Assert.That(renderer.Drawn, Is.Null);
        Assert.That(storage.Uploaded, Is.Empty);
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("{not json")]
    [TestCase("{\"model\":\"icon_seamless\"}")]
    public async Task NoOrAnUnreadableSimulation_HasNoMap(string? json)
    {
        var (service, renderer, _) = Create(FlightWith(json));

        Assert.That(await service.RenderForFlightAsync(Owner, Flight), Is.Null);
        Assert.That(renderer.Drawn, Is.Null);
    }

    [Test]
    public async Task ASimulationWithoutAnyDrawableTrack_HasNoMap()
    {
        var (service, renderer, _) = Create(null);

        Assert.That(await service.RenderAsync(Owner, Flight, Simulation(Track(1500, "#2ecc71", "No wind data"))), Is.Null);
        Assert.That(renderer.Drawn, Is.Null);
    }

    [Test]
    public async Task ARenderingFailure_IsNoMap_NotAnError()
    {
        var (service, _, storage) = Create(null, new Renderer((_, _) => throw new InvalidOperationException("no tiles")));

        Assert.That(await service.RenderAsync(Owner, Flight, Simulation(Track(1500, "#2ecc71"))), Is.Null);
        Assert.That(storage.Uploaded, Is.Empty);
    }

    [Test]
    public async Task ARenderTimeout_IsNoMap_NotAnError()
    {
        var (service, _, _) = Create(null, new Renderer((_, _) => throw new TaskCanceledException("render timed out")));

        Assert.That(await service.RenderAsync(Owner, Flight, Simulation(Track(1500, "#2ecc71"))), Is.Null);
    }

    [Test]
    public async Task AStorageFailure_IsNoMap_NotAnError()
    {
        var (service, _, storage) = Create(null);
        storage.Fail = true;

        Assert.That(await service.RenderAsync(Owner, Flight, Simulation(Track(1500, "#2ecc71"))), Is.Null);
    }

    [Test]
    public void TheCallersOwnCancellation_IsNotSwallowed()
    {
        using var cts = new CancellationTokenSource();
        var (service, _, _) = Create(null, new Renderer((_, ct) =>
        {
            cts.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new RenderedMap([], 1, 1));
        }));

        Assert.CatchAsync<OperationCanceledException>(() => service.RenderAsync(Owner, Flight, Simulation(Track(1500, "#2ecc71")), cts.Token));
    }

    // ---- The stored format ----

    [Test]
    public void TheStoredFormat_RoundTrips_InTheApisCamelCaseShape()
    {
        var simulation = Simulation(Track(1500, "#2ecc71"));
        var json = TrajectoryJsonFormat.Serialize(simulation);

        Assert.That(json, Does.Contain("\"trajectories\":[").And.Contain("\"cruiseAltitudeFt\":1500"));
        var back = TrajectoryJsonFormat.TryParse(json)!;
        Assert.That(back.Trajectories.Single().Points, Is.EqualTo(simulation.Trajectories.Single().Points));
    }
}
