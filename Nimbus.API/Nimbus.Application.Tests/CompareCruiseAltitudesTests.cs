using MediatR;
using Microsoft.Extensions.Logging.Abstractions;
using Nimbus.Application.Features.Trajectory;
using Nimbus.Application.Features.Trajectory.Queries.SimulateTrajectory;
using Nimbus.Application.Features.Weather.Queries.GetWindSeries;
using Nimbus.Contracts.DTOs.Features.Trajectory;
using Nimbus.Contracts.DTOs.Features.Weather;
using Nimbus.Domain.Services;
namespace Nimbus.Application.Tests;

/// <summary>Issue #54: up to five altitudes, de-duplicated and sorted, simulated in parallel, each with a stable distinct colour and a legend; one failure does not sink the rest.</summary>
public class CompareCruiseAltitudesTests
{
    private static readonly DateTime Launch = new(2026, 8, 8, 6, 0, 0, DateTimeKind.Utc);

    private sealed class FakeSender(bool withWind = true) : ISender
    {
        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken ct = default)
        {
            var q = (GetWindSeriesQuery)(object)request;
            WindSnapshotDto[] snapshots = withWind ? [Westerly(Launch), Westerly(Launch.AddHours(1))] : [];
            return Task.FromResult((TResponse)(object)new WindSeriesDto("icon_seamless", q.FromUtc, q.ToUtc, q.FromUtc, q.ToUtc, 0, [], withWind, snapshots));
        }

        public Task Send<TRequest>(TRequest request, CancellationToken ct = default) where TRequest : IRequest => throw new NotSupportedException();
        public Task<object?> Send(object request, CancellationToken ct = default) => throw new NotSupportedException();
        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken ct = default) => throw new NotSupportedException();
        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private static WindSnapshotDto Westerly(DateTime hour) =>
        new(hour, [new WindProfileLevelDto(10, 270, 15m, 15, "agl"), new WindProfileLevelDto(1500, 270, 25m, 5, "geopotential")]);

    private static SimulateTrajectoryQuery Query(params int[] altitudesFt) =>
        new(new SimulateTrajectoryRequestDto(51.4, 4.95, Launch, 2, altitudesFt, 1.5, 30));

    private static SimulateTrajectoryQueryHandler Handler(
        Func<TrajectoryInput, IReadOnlyList<WindSnapshot>, TrajectoryResult>? simulate = null, bool withWind = true) =>
        new(new FakeSender(withWind), TimeProvider.System, NullLogger<SimulateTrajectoryQueryHandler>.Instance, simulate ?? TrajectorySimulator.Simulate);

    private static int Ft(TrajectoryInput input) => (int)Math.Round(input.CruiseAltitudeM / SimulateTrajectoryQueryHandler.MetresPerFoot);

    [Test]
    public async Task DuplicateAltitudesAreMerged_AndTheTrajectoriesComeBackLowestFirst()
    {
        var dto = await Handler().Handle(Query(3500, 1500, 2500, 1500, 3500), default);

        Assert.That(dto.Trajectories.Select(t => t.CruiseAltitudeFt), Is.EqualTo(new[] { 1500, 2500, 3500 }));
    }

    [Test]
    public async Task ColoursFollowTheMockup_GreenBlueYellowFromTheLowestAltitude()
    {
        var dto = await Handler().Handle(Query(1500, 2500, 3500), default);

        Assert.That(dto.Trajectories.Select(t => t.Color), Is.EqualTo(new[] { "#2ecc71", "#3498db", "#f1c40f" }));
    }

    [Test]
    public async Task FiveAltitudes_GetFiveDistinctColours_NoneOfThemThePowerLineRed()
    {
        var dto = await Handler().Handle(Query(1000, 2000, 3000, 4000, 5000), default);
        var colours = dto.Trajectories.Select(t => t.Color).ToList();

        Assert.That(colours, Is.Unique);
        Assert.That(colours, Has.Count.EqualTo(5));
        Assert.That(colours, Has.None.EqualTo("#e74c3c"));
        Assert.That(colours, Is.SubsetOf(TrajectoryPalette.Colors));
    }

    [Test]
    public async Task ColoursAreStableAcrossReRuns_WhateverOrderTheAltitudesWereGivenIn()
    {
        var first = await Handler().Handle(Query(2500, 1500, 3500), default);
        var second = await Handler().Handle(Query(3500, 2500, 1500, 2500), default);

        Assert.That(second.Trajectories.Select(t => (t.CruiseAltitudeFt, t.Color)), Is.EqualTo(first.Trajectories.Select(t => (t.CruiseAltitudeFt, t.Color))));
    }

    [Test]
    public async Task TheLegendMapsEachDrawnColourToItsAltitude_InTheSameOrder()
    {
        var dto = await Handler().Handle(Query(3500, 1500), default);

        Assert.That(dto.Legend, Is.EqualTo(new[] { new TrajectoryLegendEntryDto(1500, "#2ecc71"), new TrajectoryLegendEntryDto(3500, "#3498db") }));
    }

    [Test]
    public async Task WithNoWindData_TheLegendIsEmpty_ButEveryTrajectoryKeepsItsColour()
    {
        var dto = await Handler(withWind: false).Handle(Query(1500, 2500), default);

        Assert.That(dto.Legend, Is.Empty);
        Assert.That(dto.Trajectories.Select(t => t.Color), Is.EqualTo(new[] { "#2ecc71", "#3498db" }));
        Assert.That(dto.Trajectories.All(t => t.Points.Count == 0 && t.Error is null), Is.True);
    }

    [Test]
    public async Task SimulationsRunInParallel_AndTheCallReturnsWhenAllAreDone()
    {
        // Each simulation waits until all three have started. Run one after another, the first would wait in vain and fail.
        using var allStarted = new Barrier(3);
        var dto = await Handler((input, wind) =>
        {
            if (!allStarted.SignalAndWait(TimeSpan.FromSeconds(10))) throw new TimeoutException("The simulations did not run in parallel.");
            return TrajectorySimulator.Simulate(input, wind);
        }).Handle(Query(1500, 2500, 3500), default);

        Assert.That(dto.Trajectories.All(t => t.Error is null && t.Points.Count > 0), Is.True);
    }

    [Test]
    public async Task OneFailingSimulation_DoesNotDiscardTheOthers()
    {
        var dto = await Handler((input, wind) =>
            Ft(input) == 2500 ? throw new InvalidOperationException("boom") : TrajectorySimulator.Simulate(input, wind)).Handle(Query(1500, 2500, 3500), default);

        var failed = dto.Trajectories.Single(t => t.CruiseAltitudeFt == 2500);
        Assert.That(failed.Error, Is.EqualTo(SimulateTrajectoryQueryHandler.FailedMessage));
        Assert.That(failed.Error, Does.Not.Contain("boom"), "the exception detail is logged, not returned");
        Assert.That(failed.Points, Is.Empty);
        Assert.That(failed.Color, Is.EqualTo("#3498db"), "a failure keeps its slot, so the others keep their colours");

        var others = dto.Trajectories.Where(t => t.CruiseAltitudeFt != 2500).ToList();
        Assert.That(others, Has.Count.EqualTo(2));
        Assert.That(others.All(t => t.Error is null && t.Points.Count > 0), Is.True);
        Assert.That(dto.Legend.Select(l => l.AltitudeFt), Is.EqualTo(new[] { 1500, 3500 }));
    }

    [Test]
    public void Cancellation_IsNotReportedAsAFailedAltitude()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.CatchAsync<OperationCanceledException>(() => Handler().Handle(Query(1500, 2500), cts.Token));
    }

    // ---- Validation ----

    private static FluentValidation.Results.ValidationResult Validate(params int[] altitudesFt) =>
        new SimulateTrajectoryQueryValidator().Validate(Query(altitudesFt));

    [Test]
    public void SixDistinctAltitudes_AreRejectedWithAClearMessage_NotTruncated()
    {
        var result = Validate(500, 1000, 1500, 2000, 2500, 3000);

        Assert.That(result.IsValid, Is.False);
        Assert.That(result.Errors.Single().ErrorMessage,
            Is.EqualTo("At most 5 cruise altitudes can be compared at once; you gave 6. Remove some and run again."));
    }

    [Test]
    public void DuplicatesDoNotCountTowardsTheLimit()
    {
        Assert.That(Validate(1000, 1000, 2000, 3000, 4000, 5000, 5000).IsValid, Is.True);
    }
}
