using MediatR;
using Microsoft.Extensions.Logging.Abstractions;
using Nimbus.Application.Features.Trajectory;
using Nimbus.Application.Features.Trajectory.Queries.SimulateTrajectory;
using Nimbus.Application.Features.Weather.Queries.GetWindSeries;
using Nimbus.Contracts.DTOs.Features.Trajectory;
using Nimbus.Contracts.DTOs.Features.Weather;
using Nimbus.Domain.Services;
namespace Nimbus.Application.Tests;

/// <summary>Issue #53: the handler asks for the right wind window, converts units, runs one simulation per altitude and turns missing data into empty paths.</summary>
public class SimulateTrajectoryHandlerTests
{
    private static readonly DateTime Launch = new(2026, 8, 8, 6, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Now = new(2026, 8, 8, 5, 12, 0, DateTimeKind.Utc);

    // 19.4384 kt is 10 m/s.
    private const decimal TenMpsInKt = 19.4384m;

    private sealed class FakeSender(Func<GetWindSeriesQuery, WindSeriesDto> respond) : ISender
    {
        public GetWindSeriesQuery? Asked;

        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken ct = default)
        {
            Asked = (GetWindSeriesQuery)(object)request;
            return Task.FromResult((TResponse)(object)respond(Asked));
        }

        public Task Send<TRequest>(TRequest request, CancellationToken ct = default) where TRequest : IRequest => throw new NotSupportedException();
        public Task<object?> Send(object request, CancellationToken ct = default) => throw new NotSupportedException();
        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken ct = default) => throw new NotSupportedException();
        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class Clock(DateTime now) : TimeProvider { public override DateTimeOffset GetUtcNow() => new(now, TimeSpan.Zero); }

    private static WindSnapshotDto Westerly(DateTime hour, decimal kt = TenMpsInKt) =>
        new(hour, [new WindProfileLevelDto(10, 270, kt, 15, "agl"), new WindProfileLevelDto(1500, 270, kt, 5, "geopotential")]);

    private static WindSeriesDto Series(GetWindSeriesQuery q, params WindSnapshotDto[] snapshots) =>
        new(q.Model ?? "icon_seamless", q.FromUtc, q.ToUtc, q.FromUtc, q.ToUtc, 0, [], true, snapshots);

    private static SimulateTrajectoryRequestDto Request(int[]? altitudesFt = null, int minutes = 30, DateTime? launch = null, string? model = null) =>
        new(51.4, 4.95, launch ?? Launch, 2, altitudesFt ?? [1500], 1.5, minutes, 60, model);

    private static SimulateTrajectoryQueryHandler Handler(FakeSender s) => new(s, new Clock(Now), NullLogger<SimulateTrajectoryQueryHandler>.Instance);

    private static SimulateTrajectoryQueryHandler Handler(FakeSender s, Func<TrajectoryInput, IReadOnlyList<WindSnapshot>, TrajectoryResult> simulate) =>
        new(s, new Clock(Now), NullLogger<SimulateTrajectoryQueryHandler>.Instance, simulate);

    private static FakeSender WithWind() => new(q => Series(q, Westerly(Launch), Westerly(Launch.AddHours(1))));

    [Test]
    public async Task AsksForTheWindFromLaunchToAnHourAfterLanding_WithTheChosenModel()
    {
        var sender = new FakeSender(q => Series(q, Westerly(Launch)));

        await Handler(sender).Handle(new SimulateTrajectoryQuery(Request(minutes: 90, model: "icon_d2")), default);

        Assert.That(sender.Asked!.FromUtc, Is.EqualTo(Launch));
        Assert.That(sender.Asked.ToUtc, Is.EqualTo(Launch.AddMinutes(90).AddHours(1)));
        Assert.That(sender.Asked.Model, Is.EqualTo("icon_d2"));
        Assert.That(sender.Asked.Latitude, Is.EqualTo(51.4));
    }

    [Test]
    public async Task ConvertsKnotsToMetresPerSecond_SoATenMpsWesterlyCarriesTheBalloon18KmEastIn30Minutes()
    {
        var sender = new FakeSender(q => Series(q, Westerly(Launch), Westerly(Launch.AddHours(1))));

        var dto = await Handler(sender).Handle(new SimulateTrajectoryQuery(Request(minutes: 30)), default);
        var points = dto.Trajectories.Single().Points;

        var end = new GeoPoint(points[^1].Latitude, points[^1].Longitude);
        Assert.That(end.Longitude, Is.GreaterThan(4.95));
        Assert.That(Geodesy.HaversineDistanceMeters(new GeoPoint(51.4, 4.95), end), Is.EqualTo(18_000).Within(5));
    }

    [Test]
    public async Task RecordsAltitudeRatesDurationSourceAndTimestamp_OnEveryTrajectory()
    {
        var sender = new FakeSender(q => Series(q, Westerly(Launch), Westerly(Launch.AddHours(1))));

        var dto = await Handler(sender).Handle(new SimulateTrajectoryQuery(Request([1000, 3000], minutes: 45)), default);

        Assert.That(dto.Trajectories.Select(t => t.CruiseAltitudeFt), Is.EqualTo(new[] { 1000, 3000 }));
        Assert.That(dto.WindHours, Is.EqualTo(2));
        Assert.That(dto.ProviderAvailable, Is.True);
        foreach (var t in dto.Trajectories)
        {
            Assert.That(t.LaunchUtc, Is.EqualTo(Launch));
            Assert.That(t.DurationMinutes, Is.EqualTo(45));
            Assert.That(t.StepSeconds, Is.EqualTo(60));
            Assert.That(t.AscentRateMps, Is.EqualTo(2));
            Assert.That(t.DescentRateMps, Is.EqualTo(1.5));
            Assert.That(t.DataSource, Is.EqualTo("Open-Meteo icon_seamless"));
            Assert.That(t.GeneratedAtUtc, Is.EqualTo(Now));
            Assert.That(t.Points, Has.Count.EqualTo(46));
            Assert.That(t.Points.Select(p => p.ElapsedMinutes), Is.Ordered.Ascending);
            Assert.That(t.Points[0].Phase, Is.EqualTo("ascent"));
            Assert.That(t.Points[^1].Phase, Is.EqualTo("descent"));
            Assert.That(t.Points[^1].ElapsedMinutes, Is.EqualTo(45));
            Assert.That(t.AscentMinutes + t.CruiseMinutes + t.DescentMinutes, Is.EqualTo(45).Within(0.02));
        }
        Assert.That(dto.Trajectories[0].Points.Max(p => p.AltitudeFt), Is.EqualTo(1000));
    }

    [Test]
    public async Task ADurationTooShortForTheCruiseAltitude_ReportsTheLowerPeak_AndNoCruise()
    {
        var sender = new FakeSender(q => Series(q, Westerly(Launch)));

        // 3000 ft is 914.4 m: 457 s up at 2 m/s and 610 s down at 1.5 m/s do not fit in 10 minutes.
        var dto = await Handler(sender).Handle(new SimulateTrajectoryQuery(Request([3000], minutes: 10)), default);
        var t = dto.Trajectories.Single();

        Assert.That(t.CruiseReached, Is.False);
        Assert.That(t.CruiseMinutes, Is.EqualTo(0));
        Assert.That(t.PeakAltitudeFt, Is.LessThan(3000));
        Assert.That(t.Points[^1].ElapsedMinutes, Is.EqualTo(10));
        Assert.That(t.Points.Any(p => p.Phase == "cruise"), Is.False);
    }

    [Test]
    public async Task WithNoWindData_EveryTrajectoryIsValidButHasNoPoints()
    {
        var sender = new FakeSender(q => new WindSeriesDto("icon_seamless", q.FromUtc, q.ToUtc, null, null, 2, [], false, []));

        var dto = await Handler(sender).Handle(new SimulateTrajectoryQuery(Request([1000, 2000])), default);

        Assert.That(dto.ProviderAvailable, Is.False);
        Assert.That(dto.WindHours, Is.EqualTo(0));
        Assert.That(dto.Trajectories, Has.Count.EqualTo(2));
        Assert.That(dto.Trajectories.All(t => t.Points is { Count: 0 }), Is.True);
        Assert.That(dto.Trajectories[0].CruiseAltitudeFt, Is.EqualTo(1000));
    }

    [Test]
    public async Task ALaunchTimeWithoutAZone_IsTakenAsUtc()
    {
        var sender = new FakeSender(q => Series(q, Westerly(Launch)));
        var unspecified = DateTime.SpecifyKind(Launch, DateTimeKind.Unspecified);

        var dto = await Handler(sender).Handle(new SimulateTrajectoryQuery(Request(launch: unspecified)), default);

        Assert.That(sender.Asked!.FromUtc, Is.EqualTo(Launch));
        Assert.That(dto.Trajectories[0].LaunchUtc.Kind, Is.EqualTo(DateTimeKind.Utc));
        Assert.That(dto.Trajectories[0].Points[0].TimeUtc, Is.EqualTo(Launch));
    }

    // ---- Validation ----

    private static bool Valid(SimulateTrajectoryRequestDto r) => new SimulateTrajectoryQueryValidator().Validate(new SimulateTrajectoryQuery(r)).IsValid;

    [Test]
    public void Validator_AcceptsAnOrdinaryRequest() => Assert.That(Valid(Request([1000, 2000, 3000])), Is.True);

    [Test]
    public void Validator_RejectsMoreThanFiveAltitudes_WithAClearMessage()
    {
        var result = new SimulateTrajectoryQueryValidator().Validate(new SimulateTrajectoryQuery(Request([500, 1000, 1500, 2000, 2500, 3000])));

        Assert.That(result.IsValid, Is.False);
        Assert.That(result.Errors.Select(e => e.ErrorMessage), Has.Some.Contains("At most 5 cruise altitudes").And.Some.Contains("you gave 6"));
    }

    [Test]
    public void Validator_RejectsImpossibleValues()
    {
        Assert.That(Valid(Request([])), Is.False);
        Assert.That(Valid(Request([0])), Is.False);
        Assert.That(Valid(Request(minutes: 0)), Is.False);
        Assert.That(Valid(Request(minutes: 12 * 60 + 1)), Is.False);
        Assert.That(Valid(Request(model: "gfs_seamless")), Is.False);
        Assert.That(Valid(Request() with { AscentRateMps = 0 }), Is.False);
        Assert.That(Valid(Request() with { DescentRateMps = -1 }), Is.False);
        Assert.That(Valid(Request() with { StepSeconds = 0 }), Is.False);
        Assert.That(Valid(Request() with { LaunchLatitude = 91 }), Is.False);
    }
}
