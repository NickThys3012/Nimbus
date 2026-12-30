using MediatR;
using Nimbus.Application.Features.Weather.Queries.GetWindSeries;
using Nimbus.Contracts.DTOs.Features.Trajectory;
using Nimbus.Contracts.DTOs.Features.Weather;
using Nimbus.Domain.Services;
namespace Nimbus.Application.Features.Trajectory.Queries.SimulateTrajectory;

/// <summary>
///     Issue #53. Fetches the hourly wind series (issue #47: clamped to the model's range, cached, never throws for a provider
///     problem) for the flight's window plus the hour after, so the last step still has a snapshot on each side, and runs the
///     <see cref="TrajectorySimulator" /> once per cruise altitude. With no wind data every trajectory comes back with no points,
///     never an error, so the UI can show an empty state.
/// </summary>
public sealed class SimulateTrajectoryQueryHandler : IRequestHandler<SimulateTrajectoryQuery, TrajectorySimulationDto>
{
    public const double MetresPerFoot = 0.3048;
    public const double MetresPerSecondPerKnot = 1852.0 / 3600.0;

    private readonly ISender _sender;
    private readonly TimeProvider _time;

    public SimulateTrajectoryQueryHandler(ISender sender, TimeProvider time)
    {
        _sender = sender;
        _time = time;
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

        var trajectories = r.CruiseAltitudesFt.Select(ft =>
        {
            var input = new TrajectoryInput(
                new GeoPoint(r.LaunchLatitude, r.LaunchLongitude), launchUtc, r.AscentRateMps, ft * MetresPerFoot, r.DescentRateMps, r.DurationMinutes, r.StepSeconds);
            var result = TrajectorySimulator.Simulate(input, wind);
            var plan = result.Plan;

            return new TrajectoryDto(
                ft, Feet(plan.PeakAltitudeM), plan.CruiseReached, launchUtc, r.DurationMinutes, r.StepSeconds, r.AscentRateMps, r.DescentRateMps,
                Math.Round(plan.AscentSeconds / 60, 2), Math.Round(plan.CruiseSeconds / 60, 2), Math.Round(plan.DescentSeconds / 60, 2),
                dataSource, generatedAt,
                [.. result.Points.Select(p => new TrajectoryPointDto(
                    Math.Round(p.Position.Latitude, 6), Math.Round(p.Position.Longitude, 6), Feet(p.AltitudeM), Math.Round(p.ElapsedMinutes, 4), p.TimeUtc,
                    p.Phase.ToString().ToLowerInvariant()))]);
        }).ToList();

        return new TrajectorySimulationDto(series.Model, dataSource, generatedAt, series.ProviderAvailable, wind.Count, trajectories);
    }

    private static WindSnapshot ToDomain(WindSnapshotDto s) =>
        new(s.HourUtc, [.. s.Levels.Select(l => new WindAtAltitude(l.AltitudeM, l.DirectionDeg, (double)l.SpeedKt * MetresPerSecondPerKnot))]);

    private static int Feet(double metres) => (int)Math.Round(metres / MetresPerFoot, MidpointRounding.AwayFromZero);
}
