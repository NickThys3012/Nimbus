using MediatR;
using Microsoft.Extensions.Logging;
using Nimbus.Application.Features.Weather.Queries.GetWindSeries;
using Nimbus.Contracts.DTOs.Features.Trajectory;
using Nimbus.Contracts.DTOs.Features.Weather;
using Nimbus.Domain.Services;
namespace Nimbus.Application.Features.Trajectory.Queries.SimulateTrajectory;

/// <summary>
///     Issues #53 and #54. Fetches the hourly wind series once (issue #47: clamped to the model's range, cached, never throws for a
///     provider problem) for the flight's window plus the hour after, so the last step still has a snapshot on each side. The cruise
///     altitudes are de-duplicated and sorted, then simulated in parallel; the call returns when all are done. Each trajectory gets
///     its colour from <see cref="TrajectoryPalette" /> by its place in that order, so re-runs keep their colours.
///     <para>
///         One simulation that fails is reported on its own trajectory (<see cref="TrajectoryDto.Error" />, no points) and logged;
///         the others are still returned. With no wind data every trajectory has no points, never an error, so the UI can show an
///         empty state.
///     </para>
/// </summary>
public sealed class SimulateTrajectoryQueryHandler : IRequestHandler<SimulateTrajectoryQuery, TrajectorySimulationDto>
{
    public const double MetresPerFoot = 0.3048;
    public const double MetresPerSecondPerKnot = 1852.0 / 3600.0;

    /// <summary>What a failed altitude reports. The exception itself is only logged.</summary>
    public const string FailedMessage = "The simulation for this altitude failed. The other altitudes are unaffected.";

    private readonly ISender _sender;
    private readonly TimeProvider _time;
    private readonly ILogger<SimulateTrajectoryQueryHandler> _logger;
    private readonly Func<TrajectoryInput, IReadOnlyList<WindSnapshot>, TrajectoryResult> _simulate;

    public SimulateTrajectoryQueryHandler(ISender sender, TimeProvider time, ILogger<SimulateTrajectoryQueryHandler> logger)
        : this(sender, time, logger, TrajectorySimulator.Simulate)
    {
    }

    /// <summary>For tests: lets a simulation be made to fail.</summary>
    internal SimulateTrajectoryQueryHandler(
        ISender sender, TimeProvider time, ILogger<SimulateTrajectoryQueryHandler> logger,
        Func<TrajectoryInput, IReadOnlyList<WindSnapshot>, TrajectoryResult> simulate)
    {
        _sender = sender;
        _time = time;
        _logger = logger;
        _simulate = simulate;
    }

    public async Task<TrajectorySimulationDto> Handle(SimulateTrajectoryQuery query, CancellationToken ct)
    {
        var r = query.Request;
        // The launch time is UTC by contract: a value without a zone is taken as UTC, never as the server's local time.
        var launchUtc = r.LaunchUtc.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(r.LaunchUtc, DateTimeKind.Utc) : r.LaunchUtc.ToUniversalTime();
        var series = await _sender.Send(
            new GetWindSeriesQuery(r.LaunchLatitude, r.LaunchLongitude, launchUtc, launchUtc.AddMinutes(r.DurationMinutes).AddHours(1), r.Model), ct);

        var wind = series.Snapshots.Select(ToDomain).ToList();
        var dataSource = $"Open-Meteo {series.Model}";
        var generatedAt = _time.GetUtcNow().UtcDateTime;
        var altitudes = DistinctSorted(r.CruiseAltitudesFt);

        var trajectories = await Task.WhenAll(altitudes.Select((ft, i) => Task.Run(() =>
        {
            var input = new TrajectoryInput(
                new GeoPoint(r.LaunchLatitude, r.LaunchLongitude), launchUtc, r.AscentRateMps, ft * MetresPerFoot, r.DescentRateMps, r.DurationMinutes, r.StepSeconds);
            var color = TrajectoryPalette.ColorFor(i);
            try
            {
                return Succeeded(_simulate(input, wind), ft, color);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _logger.LogError(e, "Trajectory simulation failed for cruise altitude {CruiseAltitudeFt} ft", ft);
                return Failed(ft, color);
            }
        }, ct)));

        var legend = trajectories.Where(t => t.Points.Count > 0).Select(t => new TrajectoryLegendEntryDto(t.CruiseAltitudeFt, t.Color)).ToList();
        return new TrajectorySimulationDto(series.Model, dataSource, generatedAt, series.ProviderAvailable, wind.Count, trajectories, legend);

        TrajectoryDto Succeeded(TrajectoryResult result, int ft, string color)
        {
            var plan = result.Plan;
            return new TrajectoryDto(
                ft, color, null, Feet(plan.PeakAltitudeM), plan.CruiseReached, launchUtc, r.DurationMinutes, r.StepSeconds, r.AscentRateMps, r.DescentRateMps,
                Math.Round(plan.AscentSeconds / 60, 2), Math.Round(plan.CruiseSeconds / 60, 2), Math.Round(plan.DescentSeconds / 60, 2),
                dataSource, generatedAt,
                [.. result.Points.Select(p => new TrajectoryPointDto(
                    Math.Round(p.Position.Latitude, 6), Math.Round(p.Position.Longitude, 6), Feet(p.AltitudeM), Math.Round(p.ElapsedMinutes, 4), p.TimeUtc,
                    p.Phase.ToString().ToLowerInvariant()))]);
        }

        TrajectoryDto Failed(int ft, string color) =>
            new(ft, color, FailedMessage, 0, false, launchUtc, r.DurationMinutes, r.StepSeconds, r.AscentRateMps, r.DescentRateMps,
                0, 0, 0, dataSource, generatedAt, []);
    }

    /// <summary>The cruise altitudes without duplicates, lowest first: the order trajectories, colours and the legend follow.</summary>
    public static IReadOnlyList<int> DistinctSorted(IEnumerable<int> altitudesFt) => [.. altitudesFt.Distinct().Order()];

    private static WindSnapshot ToDomain(WindSnapshotDto s) =>
        new(s.HourUtc, [.. s.Levels.Select(l => new WindAtAltitude(l.AltitudeM, l.DirectionDeg, (double)l.SpeedKt * MetresPerSecondPerKnot))]);

    private static int Feet(double metres) => (int)Math.Round(metres / MetresPerFoot, MidpointRounding.AwayFromZero);
}
