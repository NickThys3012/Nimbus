using System.Buffers.Binary;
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

/// <summary>
///     Issues #57 and #58: the stored simulation is rendered once and reused from the owner's part of the map cache; any rendering
///     failure is "no map", never an error, and a storage failure falls back to an in-memory map.
/// </summary>
public class TrajectoryMapImageServiceTests
{
    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly Guid Flight = Guid.NewGuid();
    private static readonly DateTime Generated = new(2026, 8, 8, 5, 0, 0, DateTimeKind.Utc);

    private static TrajectoryDto Track(int ft, string color, string? error = null, int points = 3, double drift = 0) =>
        new(ft, color, error, ft, true, new DateTime(2026, 8, 8, 6, 0, 0, DateTimeKind.Utc), 60, 60, 2, 1.5, 5, 45, 10,
            "Open-Meteo icon_seamless", Generated,
            [.. Enumerable.Range(0, points).Select(i => new TrajectoryPointDto(51.24 + i * 0.01, 4.97 + i * (0.02 + drift), ft, i * 10, new DateTime(2026, 8, 8, 6, i, 0, DateTimeKind.Utc), "cruise"))]);

    private static TrajectorySimulationDto Simulation(params TrajectoryDto[] tracks) => SimulationAt(Generated, tracks);

    private static TrajectorySimulationDto SimulationAt(DateTime generated, params TrajectoryDto[] tracks) =>
        new("icon_seamless", "Open-Meteo icon_seamless", generated, true, 12, tracks,
            [.. tracks.Select(t => new TrajectoryLegendEntryDto(t.CruiseAltitudeFt, t.Color))]);

    /// <summary>The first 24 bytes of a PNG of this size (signature and IHDR), and a little more.</summary>
    private static byte[] Png(int width, int height)
    {
        var bytes = new byte[40];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' }.CopyTo(bytes, 0);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16), width);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20), height);
        return bytes;
    }

    private static readonly byte[] RenderedPng = Png(1400, 990);

    private sealed class Repo(FlightPreparation? flight) : IFlightPreparationRepository
    {
        public Task<FlightPreparation?> GetByIdAsync(Guid ownerId, Guid id, CancellationToken ct = default) =>
            Task.FromResult(flight is not null && ownerId == Owner && id == Flight ? flight : null);

        public Task AddAsync(FlightPreparation flight, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> UpdateAsync(Guid ownerId, FlightPreparation flight, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<FlightDeletion?> DeleteAsync(Guid ownerId, Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> SetTrajectoryJsonAsync(Guid ownerId, Guid id, string? trajectoryJson, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> SetKmlTrackAsync(Guid ownerId, Guid id, string? objectKey, string? contentType, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class Renderer(Func<IReadOnlyList<MapTrack>, CancellationToken, Task<RenderedMap>>? render = null) : ITrajectoryMapRenderer
    {
        public IReadOnlyList<MapTrack>? Drawn;
        public int Renders;

        public string CacheFingerprint { get; set; } = "test-v1";

        public Task<RenderedMap> RenderAsync(IReadOnlyList<MapTrack> tracks, CancellationToken ct = default)
        {
            Drawn = tracks;
            Renders++;
            return render?.Invoke(tracks, ct) ?? Task.FromResult(new RenderedMap(RenderedPng, 1400, 990));
        }
    }

    /// <summary>An in-memory object store that can be told to fail reads or writes.</summary>
    private sealed class Storage : IObjectStorageService
    {
        public readonly Dictionary<(StorageBucket Bucket, string Key), (string ContentType, byte[] Bytes)> Objects = [];
        public readonly List<(StorageBucket Bucket, string Key, string ContentType, byte[] Bytes)> Uploaded = [];
        public readonly List<(StorageBucket Bucket, string Key)> Read = [];
        public bool FailUploads;
        public bool FailDownloads;

        public async Task UploadAsync(StorageBucket bucket, ObjectKey key, ObjectUpload upload, CancellationToken cancellationToken = default)
        {
            if (FailUploads) throw new ObjectStorageException("storage down");
            using var copy = new MemoryStream();
            await upload.Content.CopyToAsync(copy, cancellationToken);
            Assert.That(upload.ContentLength, Is.EqualTo(copy.Length));
            Uploaded.Add((bucket, key.Value, upload.ContentType, copy.ToArray()));
            Objects[(bucket, key.Value)] = (upload.ContentType, copy.ToArray());
        }

        public Task<ObjectDownload?> DownloadAsync(StorageBucket bucket, ObjectKey key, CancellationToken cancellationToken = default)
        {
            Read.Add((bucket, key.Value));
            cancellationToken.ThrowIfCancellationRequested();
            if (FailDownloads) throw new ObjectStorageException("storage down");
            return Task.FromResult(Objects.TryGetValue((bucket, key.Value), out var o)
                ? new ObjectDownload(new MemoryStream(o.Bytes, writable: false), o.ContentType, o.Bytes.LongLength)
                : null);
        }

        public Task DeleteAsync(StorageBucket bucket, ObjectKey key, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> ExistsAsync(StorageBucket bucket, ObjectKey key, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<Uri> GetPresignedDownloadUrlAsync(StorageBucket bucket, ObjectKey key) => throw new NotSupportedException();
    }

    private sealed class Metrics : IBusinessMetrics
    {
        public readonly List<MapCacheOutcome> Lookups = [];
        public void UserFetchedByEmail() {}
        public void UsersRegistered() {}
        public void TrajectoryMapCacheLookup(MapCacheOutcome outcome) => Lookups.Add(outcome);
    }

    private static FlightPreparation FlightWith(string? trajectoryJson) => new() { TrajectoryJson = trajectoryJson };

    private sealed record Sut(TrajectoryMapImageService Service, Renderer Renderer, Storage Storage, Metrics Metrics);

    private static Sut Create(FlightPreparation? flight, Renderer? renderer = null, Storage? storage = null)
    {
        var r = renderer ?? new Renderer();
        var s = storage ?? new Storage();
        var m = new Metrics();
        return new Sut(new TrajectoryMapImageService(new Repo(flight), r, s, m, NullLogger<TrajectoryMapImageService>.Instance), r, s, m);
    }

    private static string CacheKeyPattern(Guid owner) => $"^{owner:D}/trajectory-map-[0-9a-f]{{64}}\\.png$";

    // ---- Rendering and caching ----

    [Test]
    public async Task ACacheMiss_RendersTheStoredSimulation_AndStoresItInTheOwnersPartOfTheMapCache()
    {
        var json = TrajectoryJsonFormat.Serialize(Simulation(Track(1500, "#2ecc71"), Track(3000, "#3498db")));
        var sut = Create(FlightWith(json));

        var image = await sut.Service.RenderForFlightAsync(Owner, Flight);

        Assert.That(image, Is.Not.Null);
        Assert.That(image!.IsStored, Is.True);
        Assert.That(image.Png, Is.Null);
        Assert.That(image.Bucket, Is.EqualTo(StorageBucket.MapCache));
        Assert.That(image.ObjectKey, Does.Match(CacheKeyPattern(Owner)));
        Assert.That((image.ContentType, image.Width, image.Height, image.SizeBytes), Is.EqualTo(("image/png", 1400, 990, (long)RenderedPng.Length)));

        var upload = sut.Storage.Uploaded.Single();
        Assert.That((upload.Bucket, upload.Key, upload.ContentType), Is.EqualTo((StorageBucket.MapCache, image.ObjectKey, "image/png")));
        Assert.That(upload.Bytes, Is.EqualTo(RenderedPng));
        Assert.That(sut.Metrics.Lookups, Is.EqualTo(new[] { MapCacheOutcome.Miss }));

        Assert.That(sut.Renderer.Drawn!.Select(t => (t.AltitudeFt, t.Color)), Is.EqualTo(new[] { (1500, "#2ecc71"), (3000, "#3498db") }));
        Assert.That(sut.Renderer.Drawn![0].Points[0], Is.EqualTo((51.24, 4.97)));
    }

    [Test]
    public async Task TheSameSimulationAgain_IsAHit_ReusingTheImageWithoutRendering()
    {
        var json = TrajectoryJsonFormat.Serialize(Simulation(Track(1500, "#2ecc71")));
        var sut = Create(FlightWith(json));

        var first = await sut.Service.RenderForFlightAsync(Owner, Flight);
        var second = await sut.Service.RenderForFlightAsync(Owner, Flight);

        Assert.That(sut.Renderer.Renders, Is.EqualTo(1));
        Assert.That(sut.Storage.Uploaded, Has.Count.EqualTo(1));
        Assert.That(second, Is.EqualTo(first), "same bucket, key, size and dimensions (read from the PNG header)");
        Assert.That(sut.Metrics.Lookups, Is.EqualTo(new[] { MapCacheOutcome.Miss, MapCacheOutcome.Hit }));
    }

    [Test]
    public async Task ARerunSimulation_GetsANewKey_AndIsRenderedAgain()
    {
        var sut = Create(null);

        var before = await sut.Service.RenderAsync(Owner, Flight, Simulation(Track(1500, "#2ecc71")));
        var rerun = await sut.Service.RenderAsync(Owner, Flight, SimulationAt(Generated.AddMinutes(30), Track(1500, "#2ecc71")));

        Assert.That(rerun!.ObjectKey, Is.Not.EqualTo(before!.ObjectKey));
        Assert.That(sut.Renderer.Renders, Is.EqualTo(2));
        Assert.That(sut.Metrics.Lookups, Is.EqualTo(new[] { MapCacheOutcome.Miss, MapCacheOutcome.Miss }));
    }

    [Test]
    public async Task ADifferentTrack_ColourOrAltitude_GetsANewKey()
    {
        var sut = Create(null);
        var keys = new List<string?>();

        foreach (var simulation in new[]
                 {
                     Simulation(Track(1500, "#2ecc71")),
                     Simulation(Track(1500, "#2ecc71", drift: 0.001)),
                     Simulation(Track(1500, "#e74c3c")),
                     Simulation(Track(3000, "#2ecc71")),
                     Simulation(Track(1500, "#2ecc71"), Track(3000, "#3498db"))
                 })
            keys.Add((await sut.Service.RenderAsync(Owner, Flight, simulation))!.ObjectKey);

        Assert.That(keys, Is.Unique);
    }

    [Test]
    public async Task ANewRendererOrNewSettings_GetANewKey_SoAnImageDrawnTheOldWayIsNotServed()
    {
        var renderer = new Renderer();
        var sut = Create(null, renderer);

        var old = await sut.Service.RenderAsync(Owner, Flight, Simulation(Track(1500, "#2ecc71")));
        renderer.CacheFingerprint = "test-v2";
        var redrawn = await sut.Service.RenderAsync(Owner, Flight, Simulation(Track(1500, "#2ecc71")));

        Assert.That(redrawn!.ObjectKey, Is.Not.EqualTo(old!.ObjectKey));
        Assert.That(renderer.Renders, Is.EqualTo(2));
    }

    [Test]
    public async Task OwnersNeverShareACacheEntry_EvenForTheSameSimulation()
    {
        var other = Guid.NewGuid();
        var sut = Create(null);

        var mine = await sut.Service.RenderAsync(Owner, Flight, Simulation(Track(1500, "#2ecc71")));
        var theirs = await sut.Service.RenderAsync(other, Flight, Simulation(Track(1500, "#2ecc71")));

        Assert.That(mine!.ObjectKey, Does.Match(CacheKeyPattern(Owner)));
        Assert.That(theirs!.ObjectKey, Does.Match(CacheKeyPattern(other)));
        Assert.That(sut.Storage.Read.Count(r => r.Key.StartsWith($"{Owner:D}/", StringComparison.Ordinal)), Is.EqualTo(1), "the other owner never looks in my part of the cache");
        Assert.That(sut.Renderer.Renders, Is.EqualTo(2), "the other owner's map is drawn for them, not taken from mine");
        Assert.That(sut.Metrics.Lookups, Is.EqualTo(new[] { MapCacheOutcome.Miss, MapCacheOutcome.Miss }));
    }

    [Test]
    public async Task AnUnreadableCachedImage_IsAMiss_AndIsRenderedAndReplaced()
    {
        var sut = Create(null);
        var key = (await sut.Service.RenderAsync(Owner, Flight, Simulation(Track(1500, "#2ecc71"))))!.ObjectKey!;
        sut.Storage.Objects[(StorageBucket.MapCache, key)] = ("image/png", [1, 2, 3]);

        var image = await sut.Service.RenderAsync(Owner, Flight, Simulation(Track(1500, "#2ecc71")));

        Assert.That(image!.ObjectKey, Is.EqualTo(key));
        Assert.That(sut.Storage.Objects[(StorageBucket.MapCache, key)].Bytes, Is.EqualTo(RenderedPng));
        Assert.That(sut.Metrics.Lookups, Is.EqualTo(new[] { MapCacheOutcome.Miss, MapCacheOutcome.Miss }));
    }

    [Test]
    public async Task FailedAltitudesAndTracksWithoutALine_AreLeftOut()
    {
        var sut = Create(null);

        await sut.Service.RenderAsync(Owner, Flight, Simulation(Track(1500, "#2ecc71"), Track(3000, "#3498db", "No wind data"), Track(4500, "#f1c40f", points: 1)));

        Assert.That(sut.Renderer.Drawn!.Select(t => t.AltitudeFt), Is.EqualTo(new[] { 1500 }));
    }

    // ---- Storage failures: the map comes from memory ----

    [Test]
    public async Task AnUnreachableCache_RendersInMemory_WithoutTryingToWrite()
    {
        var sut = Create(null, storage: new Storage { FailDownloads = true });

        var image = await sut.Service.RenderAsync(Owner, Flight, Simulation(Track(1500, "#2ecc71")));

        Assert.That(image, Is.Not.Null);
        Assert.That(image!.IsStored, Is.False);
        Assert.That((image.Bucket, image.ObjectKey), Is.EqualTo(((StorageBucket?)null, (string?)null)));
        Assert.That(image.Png, Is.EqualTo(RenderedPng));
        Assert.That((image.Width, image.Height, image.SizeBytes), Is.EqualTo((1400, 990, (long)RenderedPng.Length)));
        Assert.That(sut.Storage.Uploaded, Is.Empty);
        Assert.That(sut.Metrics.Lookups, Is.EqualTo(new[] { MapCacheOutcome.Unavailable }));
    }

    [Test]
    public async Task AFailedCacheWrite_StillReturnsTheMap_FromMemory()
    {
        var sut = Create(null, storage: new Storage { FailUploads = true });

        var image = await sut.Service.RenderAsync(Owner, Flight, Simulation(Track(1500, "#2ecc71")));

        Assert.That(image!.IsStored, Is.False);
        Assert.That(image.Png, Is.EqualTo(RenderedPng));
        Assert.That(sut.Metrics.Lookups, Is.EqualTo(new[] { MapCacheOutcome.Miss }));
    }

    // ---- No map, no error ----

    [Test]
    public async Task AnotherOwnersOrAMissingFlight_HasNoMap()
    {
        var json = TrajectoryJsonFormat.Serialize(Simulation(Track(1500, "#2ecc71")));
        var sut = Create(FlightWith(json));

        Assert.That(await sut.Service.RenderForFlightAsync(Guid.NewGuid(), Flight), Is.Null);
        Assert.That(await sut.Service.RenderForFlightAsync(Owner, Guid.NewGuid()), Is.Null);
        Assert.That(sut.Renderer.Drawn, Is.Null);
        Assert.That(sut.Storage.Read, Is.Empty);
        Assert.That(sut.Storage.Uploaded, Is.Empty);
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("{not json")]
    [TestCase("{\"model\":\"icon_seamless\"}")]
    public async Task NoOrAnUnreadableSimulation_HasNoMap(string? json)
    {
        var sut = Create(FlightWith(json));

        Assert.That(await sut.Service.RenderForFlightAsync(Owner, Flight), Is.Null);
        Assert.That(sut.Renderer.Drawn, Is.Null);
    }

    [Test]
    public async Task ASimulationWithoutAnyDrawableTrack_HasNoMap()
    {
        var sut = Create(null);

        Assert.That(await sut.Service.RenderAsync(Owner, Flight, Simulation(Track(1500, "#2ecc71", "No wind data"))), Is.Null);
        Assert.That(sut.Renderer.Drawn, Is.Null);
        Assert.That(sut.Metrics.Lookups, Is.Empty);
    }

    [Test]
    public async Task ARenderingFailure_IsNoMap_NotAnError()
    {
        var sut = Create(null, new Renderer((_, _) => throw new InvalidOperationException("no tiles")));

        Assert.That(await sut.Service.RenderAsync(Owner, Flight, Simulation(Track(1500, "#2ecc71"))), Is.Null);
        Assert.That(sut.Storage.Uploaded, Is.Empty);
    }

    [Test]
    public async Task ARenderTimeout_IsNoMap_NotAnError()
    {
        var sut = Create(null, new Renderer((_, _) => throw new TaskCanceledException("render timed out")));

        Assert.That(await sut.Service.RenderAsync(Owner, Flight, Simulation(Track(1500, "#2ecc71"))), Is.Null);
    }

    [Test]
    public void TheCallersOwnCancellation_IsNotSwallowed()
    {
        using var cts = new CancellationTokenSource();
        var sut = Create(null, new Renderer((_, ct) =>
        {
            cts.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new RenderedMap([], 1, 1));
        }));

        Assert.CatchAsync<OperationCanceledException>(() => sut.Service.RenderAsync(Owner, Flight, Simulation(Track(1500, "#2ecc71")), cts.Token));
    }

    [Test]
    public void ACancellationWhileLookingInTheCache_IsNotSwallowed()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var sut = Create(null);

        Assert.CatchAsync<OperationCanceledException>(() => sut.Service.RenderAsync(Owner, Flight, Simulation(Track(1500, "#2ecc71")), cts.Token));
        Assert.That(sut.Renderer.Renders, Is.Zero);
    }

    // ---- The cache key and the PNG header ----

    [Test]
    public void TheCacheKey_IsTheSameForTheSameInput_WhateverTheDateTimeKindItWasReadBackWith()
    {
        var tracks = TrajectoryMapImageService.Drawable(Simulation(Track(1500, "#2ecc71")));
        var utc = TrajectoryMapCacheKey.FileName("v1", Simulation(Track(1500, "#2ecc71")), tracks);
        var unspecified = TrajectoryMapCacheKey.FileName("v1", SimulationAt(DateTime.SpecifyKind(Generated, DateTimeKind.Unspecified), Track(1500, "#2ecc71")), tracks);

        Assert.That(utc, Does.Match("^trajectory-map-[0-9a-f]{64}\\.png$"));
        Assert.That(unspecified, Is.EqualTo(utc));
    }

    [Test]
    public async Task ThePngHeader_GivesTheSize_OrNullForAnythingElse()
    {
        Assert.That(await PngHeader.TryReadSizeAsync(new MemoryStream(Png(1200, 848))), Is.EqualTo((1200, 848)));
        Assert.That(await PngHeader.TryReadSizeAsync(new MemoryStream(Png(1200, 848)[..23])), Is.Null, "too short");
        Assert.That(await PngHeader.TryReadSizeAsync(new MemoryStream("GIF89a not a png at all!!"u8.ToArray())), Is.Null);
        Assert.That(await PngHeader.TryReadSizeAsync(new MemoryStream(Png(0, 848))), Is.Null, "no width");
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
