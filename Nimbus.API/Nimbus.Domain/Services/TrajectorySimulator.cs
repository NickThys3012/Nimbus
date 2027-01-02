namespace Nimbus.Domain.Services;

/// <summary>
///     The wind at one altitude. <see cref="DirectionFromDeg" /> is where the wind blows <i>from</i> (see
///     <see cref="Geodesy.TravelBearingFromWindDirection" />); <see cref="SpeedMps" /> is in metres per second.
/// </summary>
public readonly record struct WindAtAltitude(double AltitudeM, double DirectionFromDeg, double SpeedMps);

/// <summary>The wind by altitude for one forecast hour (UTC).</summary>
public sealed record WindSnapshot(DateTime HourUtc, IReadOnlyList<WindAtAltitude> Levels);

/// <summary>
///     One simulation: launch position and UTC time, ascent and descent rates (m/s, both positive), the cruise altitude (m above
///     launch, on the same altitude axis as the wind levels), the total duration (min) and the step (s).
/// </summary>
public sealed record TrajectoryInput(
    GeoPoint Launch,
    DateTime LaunchUtc,
    double AscentRateMps,
    double CruiseAltitudeM,
    double DescentRateMps,
    int DurationMinutes,
    int StepSeconds = TrajectorySimulator.DefaultStepSeconds);

public enum FlightPhase
{
    Ascent,
    Cruise,
    Descent
}

/// <summary>
///     How long each phase lasts (s) and the highest altitude reached (m). When there is not enough time to climb to the cruise
///     altitude and come back down, <see cref="CruiseReached" /> is false: ascent and descent are shortened by the same factor,
///     the peak is lower than asked and <see cref="CruiseSeconds" /> is zero.
/// </summary>
public readonly record struct FlightPlan(double AscentSeconds, double CruiseSeconds, double DescentSeconds, double PeakAltitudeM, bool CruiseReached);

/// <summary>A position on the path. <see cref="ElapsedMinutes" /> counts from launch; the phase is the one the balloon is in at that moment.</summary>
public readonly record struct TrajectoryPoint(GeoPoint Position, double AltitudeM, double ElapsedMinutes, DateTime TimeUtc, FlightPhase Phase);

/// <summary>The flight plan and the ordered points, launch first. <see cref="Points" /> is empty when there was no wind data, never null.</summary>
public sealed record TrajectoryResult(FlightPlan Plan, IReadOnlyList<TrajectoryPoint> Points)
{
    public bool HasPoints => Points.Count > 0;
}

/// <summary>
///     Predicts a balloon's path from a wind field that changes with height and over time (issue #53). Pure and stateless.
///     <list type="number">
///         <item>
///             The flight is split into ascent, cruise and descent by simple kinematics (constant rates). It always lasts exactly the
///             requested duration: when climbing to the cruise altitude and descending again would take longer, both are scaled
///             down by the same factor and the cruise collapses to zero (<see cref="Plan" />).
///         </item>
///         <item>
///             The time is walked in fixed steps (the last one shortened to land on the duration). For each step the wind is taken
///             at the step's midpoint in time and altitude: interpolated linearly between the two hourly snapshots either side, and
///             within each snapshot between the two levels either side. Outside the data the nearest snapshot or level is used.
///         </item>
///         <item>Wind speed is interpolated linearly; direction along the shortest arc, so 350 and 10 degrees meet at 0, never at 180.</item>
///         <item>The balloon moves with the air: on the wind direction + 180 degrees, for speed x step metres, along a great circle (<see cref="Geodesy" />).</item>
///     </list>
/// </summary>
public static class TrajectorySimulator
{
    public const int DefaultStepSeconds = 60;

    public static TrajectoryResult Simulate(TrajectoryInput input, IReadOnlyList<WindSnapshot> wind)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(wind);
        if (input.StepSeconds <= 0)
            throw new ArgumentOutOfRangeException(nameof(input), "The step must be at least one second.");

        var durationSeconds = input.DurationMinutes * 60;
        var plan = Plan(input.CruiseAltitudeM, input.AscentRateMps, input.DescentRateMps, durationSeconds);

        var snapshots = wind.Where(s => s.Levels.Count > 0)
            .Select(s => s with { Levels = [.. s.Levels.OrderBy(l => l.AltitudeM)] })
            .OrderBy(s => s.HourUtc)
            .ToList();
        if (snapshots.Count == 0) return new TrajectoryResult(plan, []);

        var points = new List<TrajectoryPoint> { Point(input, plan, input.Launch, 0) };
        var position = input.Launch;

        // Integer seconds, so the last point is exactly the duration: the simulation never overruns it.
        for (var t = 0; t < durationSeconds;)
        {
            var dt = Math.Min(input.StepSeconds, durationSeconds - t);
            var mid = t + dt / 2.0;
            var w = WindAt(snapshots, input.LaunchUtc.AddSeconds(mid), AltitudeAt(plan, mid));

            position = Geodesy.Destination(position, Geodesy.TravelBearingFromWindDirection(w.DirectionFromDeg), w.SpeedMps * dt);
            t += dt;
            points.Add(Point(input, plan, position, t));
        }

        return new TrajectoryResult(plan, points);
    }

    /// <summary>
    ///     The phases of a flight of <paramref name="durationSeconds" />. Climb at <paramref name="ascentRateMps" /> to
    ///     <paramref name="cruiseAltitudeM" />, cruise, and descend at <paramref name="descentRateMps" /> to land at the end.
    /// </summary>
    public static FlightPlan Plan(double cruiseAltitudeM, double ascentRateMps, double descentRateMps, double durationSeconds)
    {
        if (!double.IsFinite(cruiseAltitudeM) || cruiseAltitudeM <= 0)
            throw new ArgumentOutOfRangeException(nameof(cruiseAltitudeM), "The cruise altitude must be above the launch.");
        if (!double.IsFinite(ascentRateMps) || ascentRateMps <= 0)
            throw new ArgumentOutOfRangeException(nameof(ascentRateMps), "The ascent rate must be more than zero.");
        if (!double.IsFinite(descentRateMps) || descentRateMps <= 0)
            throw new ArgumentOutOfRangeException(nameof(descentRateMps), "The descent rate must be more than zero.");
        if (!double.IsFinite(durationSeconds) || durationSeconds <= 0)
            throw new ArgumentOutOfRangeException(nameof(durationSeconds), "The duration must be more than zero.");

        var ascent = cruiseAltitudeM / ascentRateMps;
        var descent = cruiseAltitudeM / descentRateMps;
        if (ascent + descent <= durationSeconds)
            return new FlightPlan(ascent, durationSeconds - ascent - descent, descent, cruiseAltitudeM, CruiseReached: true);

        // Not enough time: shorten both by the same factor so they fill the duration exactly; the peak drops with them.
        var k = durationSeconds / (ascent + descent);
        var shortAscent = ascent * k;
        return new FlightPlan(shortAscent, 0, durationSeconds - shortAscent, ascentRateMps * shortAscent, CruiseReached: false);
    }

    /// <summary>Altitude (m above launch) <paramref name="elapsedSeconds" /> after launch. Never below zero.</summary>
    public static double AltitudeAt(FlightPlan plan, double elapsedSeconds)
    {
        if (elapsedSeconds <= 0) return 0;
        if (elapsedSeconds < plan.AscentSeconds) return plan.PeakAltitudeM * elapsedSeconds / plan.AscentSeconds;

        var descentStart = plan.AscentSeconds + plan.CruiseSeconds;
        if (elapsedSeconds <= descentStart) return plan.PeakAltitudeM;

        var intoDescent = elapsedSeconds - descentStart;
        return intoDescent >= plan.DescentSeconds ? 0 : plan.PeakAltitudeM * (1 - intoDescent / plan.DescentSeconds);
    }

    /// <summary>The phase at <paramref name="elapsedSeconds" />. The boundary instant belongs to the phase that is ending; launch is ascent.</summary>
    public static FlightPhase PhaseAt(FlightPlan plan, double elapsedSeconds)
    {
        if (elapsedSeconds <= plan.AscentSeconds) return FlightPhase.Ascent;
        return elapsedSeconds <= plan.AscentSeconds + plan.CruiseSeconds ? FlightPhase.Cruise : FlightPhase.Descent;
    }

    /// <summary>
    ///     The wind at a moment and altitude: linear between the two snapshots around <paramref name="timeUtc" /> and, inside each,
    ///     between the two levels around <paramref name="altitudeM" />. Before the first snapshot, after the last, below the lowest
    ///     level and above the highest, the nearest one is used. <paramref name="snapshots" /> must be non-empty, ordered by hour,
    ///     each with its levels ordered by altitude.
    /// </summary>
    public static WindAtAltitude WindAt(IReadOnlyList<WindSnapshot> snapshots, DateTime timeUtc, double altitudeM)
    {
        if (snapshots.Count == 0) throw new ArgumentException("At least one wind snapshot is needed.", nameof(snapshots));

        if (timeUtc <= snapshots[0].HourUtc) return AtAltitude(snapshots[0].Levels, altitudeM);
        if (timeUtc >= snapshots[^1].HourUtc) return AtAltitude(snapshots[^1].Levels, altitudeM);

        var i = 0;
        while (snapshots[i + 1].HourUtc <= timeUtc) i++;
        var before = snapshots[i];
        var after = snapshots[i + 1];
        var f = (timeUtc - before.HourUtc).TotalSeconds / (after.HourUtc - before.HourUtc).TotalSeconds;

        return Blend(AtAltitude(before.Levels, altitudeM), AtAltitude(after.Levels, altitudeM), f, altitudeM);
    }

    /// <summary>
    ///     Interpolates from <paramref name="fromDeg" /> towards <paramref name="toDeg" /> by <paramref name="fraction" /> (0..1) along
    ///     the shorter way round the compass, the result in [0, 360). 350 to 10 by a half is 0, not 180. Two directions exactly
    ///     opposite have no shorter way: the turn is then clockwise.
    /// </summary>
    public static double InterpolateDirection(double fromDeg, double toDeg, double fraction)
    {
        var diff = Geodesy.NormalizeBearing(toDeg - fromDeg); // 0..360 clockwise
        if (diff > 180) diff -= 360;                            // -180..180, the shorter way
        return Geodesy.NormalizeBearing(fromDeg + diff * fraction);
    }

    private static WindAtAltitude AtAltitude(IReadOnlyList<WindAtAltitude> levels, double altitudeM)
    {
        if (altitudeM <= levels[0].AltitudeM) return levels[0] with { AltitudeM = altitudeM };
        if (altitudeM >= levels[^1].AltitudeM) return levels[^1] with { AltitudeM = altitudeM };

        var i = 0;
        while (levels[i + 1].AltitudeM <= altitudeM) i++;
        var below = levels[i];
        var above = levels[i + 1];
        var f = (altitudeM - below.AltitudeM) / (above.AltitudeM - below.AltitudeM);
        return Blend(below, above, f, altitudeM);
    }

    private static WindAtAltitude Blend(WindAtAltitude a, WindAtAltitude b, double f, double altitudeM) =>
        new(altitudeM, InterpolateDirection(a.DirectionFromDeg, b.DirectionFromDeg, f), a.SpeedMps + (b.SpeedMps - a.SpeedMps) * f);

    private static TrajectoryPoint Point(TrajectoryInput input, FlightPlan plan, GeoPoint position, int elapsedSeconds) =>
        new(position, AltitudeAt(plan, elapsedSeconds), elapsedSeconds / 60.0, input.LaunchUtc.AddSeconds(elapsedSeconds), PhaseAt(plan, elapsedSeconds));
}
