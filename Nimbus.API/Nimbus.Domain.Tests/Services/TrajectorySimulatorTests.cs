using Nimbus.Domain.Services;

namespace Nimbus.Domain.Tests.Services;

/// <summary>Issue #53: phases from kinematics, never overrunning the duration, wind interpolated in time and altitude with shortest-arc direction, and an empty path without data.</summary>
public class TrajectorySimulatorTests
{
    private static readonly DateTime H0 = new(2026, 8, 8, 6, 0, 0, DateTimeKind.Utc);
    private static readonly GeoPoint Weelde = new(51.4, 4.95);

    private static WindSnapshot Uniform(DateTime hour, double fromDeg, double speedMps) =>
        new(hour, [new WindAtAltitude(0, fromDeg, speedMps), new WindAtAltitude(3000, fromDeg, speedMps)]);

    private static TrajectoryInput Input(double cruiseM = 1000, double ascent = 2, double descent = 2, int minutes = 60, int step = 60) =>
        new(Weelde, H0, ascent, cruiseM, descent, minutes, step);

    // ---- Phases ----

    [Test]
    public void Plan_WithEnoughTime_ClimbsCruisesAndDescends()
    {
        var plan = TrajectorySimulator.Plan(1000, 2, 1, 3600);

        Assert.That(plan.AscentSeconds, Is.EqualTo(500));
        Assert.That(plan.DescentSeconds, Is.EqualTo(1000));
        Assert.That(plan.CruiseSeconds, Is.EqualTo(2100));
        Assert.That(plan.PeakAltitudeM, Is.EqualTo(1000));
        Assert.That(plan.CruiseReached, Is.True);
    }

    [Test]
    public void Plan_WhenAscentPlusDescentExceedTheDuration_ScalesThemDownAndCollapsesTheCruise()
    {
        // 1000 s up + 1000 s down does not fit in 1200 s: both shrink by 0.6 and the peak drops to 600 m.
        var plan = TrajectorySimulator.Plan(1000, 1, 1, 1200);

        Assert.That(plan.CruiseReached, Is.False);
        Assert.That(plan.CruiseSeconds, Is.EqualTo(0));
        Assert.That(plan.AscentSeconds, Is.EqualTo(600).Within(1e-9));
        Assert.That(plan.DescentSeconds, Is.EqualTo(600).Within(1e-9));
        Assert.That(plan.PeakAltitudeM, Is.EqualTo(600).Within(1e-9));
        Assert.That(plan.AscentSeconds + plan.DescentSeconds, Is.EqualTo(1200).Within(1e-9));
    }

    [Test]
    public void Plan_WhenTooShort_KeepsTheRatioOfAscentToDescentTime()
    {
        // Climb at 3 m/s, descend at 1 m/s: descent takes three times as long, also after scaling.
        var plan = TrajectorySimulator.Plan(3000, 3, 1, 1000);

        Assert.That(plan.DescentSeconds / plan.AscentSeconds, Is.EqualTo(3).Within(1e-9));
        Assert.That(plan.AscentSeconds + plan.DescentSeconds, Is.EqualTo(1000).Within(1e-9));
        Assert.That(plan.PeakAltitudeM, Is.EqualTo(3 * plan.AscentSeconds).Within(1e-9));
    }

    [Test]
    public void Simulate_TooShortDuration_NeverOverrunsAndLandsAtTheEnd()
    {
        var result = TrajectorySimulator.Simulate(Input(cruiseM: 1000, ascent: 1, descent: 1, minutes: 20), [Uniform(H0, 270, 5)]);

        Assert.That(result.Plan.CruiseReached, Is.False);
        Assert.That(result.Points[^1].ElapsedMinutes, Is.EqualTo(20));
        Assert.That(result.Points.Max(p => p.ElapsedMinutes), Is.EqualTo(20));
        Assert.That(result.Points[^1].AltitudeM, Is.EqualTo(0).Within(1e-9));
        Assert.That(result.Points.Max(p => p.AltitudeM), Is.EqualTo(600).Within(1e-9));
        Assert.That(result.Points.Any(p => p.Phase == FlightPhase.Cruise), Is.False);
    }

    [Test]
    public void Simulate_DurationNotAMultipleOfTheStep_ShortensTheLastStep()
    {
        var result = TrajectorySimulator.Simulate(Input(minutes: 10, step: 70), [Uniform(H0, 270, 5)]);

        Assert.That(result.Points.Select(p => p.ElapsedMinutes * 60),
            Is.EqualTo(new[] { 0, 70, 140, 210, 280, 350, 420, 490, 560, 600 }).Within(1e-9));
    }

    [Test]
    public void Simulate_PointsAreOrderedWithPhasesAndAltitudesFollowingThePlan()
    {
        var result = TrajectorySimulator.Simulate(Input(cruiseM: 600, ascent: 2, descent: 1, minutes: 30), [Uniform(H0, 270, 5)]);
        var p = result.Points;

        Assert.That(p, Has.Count.EqualTo(31));
        Assert.That(p.Select(x => x.ElapsedMinutes), Is.Ordered.Ascending);
        Assert.That(p[0].Position, Is.EqualTo(Weelde));
        Assert.That(p[0].AltitudeM, Is.EqualTo(0));
        Assert.That(p[0].TimeUtc, Is.EqualTo(H0));
        Assert.That(p[^1].TimeUtc, Is.EqualTo(H0.AddMinutes(30)));
        // 300 s up (5 min), 600 s down (10 min), 15 min cruise.
        Assert.That(p[5].Phase, Is.EqualTo(FlightPhase.Ascent));
        Assert.That(p[5].AltitudeM, Is.EqualTo(600));
        Assert.That(p[6].Phase, Is.EqualTo(FlightPhase.Cruise));
        Assert.That(p[20].Phase, Is.EqualTo(FlightPhase.Cruise));
        Assert.That(p[21].Phase, Is.EqualTo(FlightPhase.Descent));
        Assert.That(p[25].AltitudeM, Is.EqualTo(300).Within(1e-9));
        Assert.That(p[^1].AltitudeM, Is.EqualTo(0));
    }

    // ---- Movement ----

    [Test]
    public void Simulate_NortherlyWind_DriftsDueSouthBySpeedTimesTime()
    {
        var result = TrajectorySimulator.Simulate(Input(minutes: 60), [Uniform(H0, 0, 10)]);
        var end = result.Points[^1].Position;

        Assert.That(end.Longitude, Is.EqualTo(Weelde.Longitude).Within(1e-9));
        Assert.That(end.Latitude, Is.LessThan(Weelde.Latitude));
        Assert.That(Geodesy.HaversineDistanceMeters(Weelde, end), Is.EqualTo(36_000).Within(1e-3));
    }

    [Test]
    public void Simulate_WesterlyWind_DriftsEast()
    {
        var result = TrajectorySimulator.Simulate(Input(minutes: 30), [Uniform(H0, 270, 8)]);

        Assert.That(result.Points.Select(p => p.Position.Longitude), Is.Ordered.Ascending);
        Assert.That(result.Points[^1].Position.Latitude, Is.EqualTo(Weelde.Latitude).Within(0.01));
    }

    // ---- Wind direction wraparound ----

    [TestCase(350, 10, 0.5, 0)]
    [TestCase(10, 350, 0.5, 0)]
    [TestCase(350, 10, 0.25, 355)]
    [TestCase(350, 10, 0.75, 5)]
    [TestCase(340, 20, 0.5, 0)]
    [TestCase(0, 360, 0.5, 0)]
    [TestCase(90, 180, 0.5, 135)]
    [TestCase(270, 90, 0.5, 0)] // exactly opposite: no shorter way, turn clockwise
    [TestCase(350, 10, 0, 350)]
    [TestCase(350, 10, 1, 10)]
    public void InterpolateDirection_TakesTheShortestArc(double from, double to, double f, double expected)
    {
        Assert.That(TrajectorySimulator.InterpolateDirection(from, to, f), Is.EqualTo(expected).Within(1e-9));
    }

    [Test]
    public void WindAt_BetweenSnapshotsEitherSideOfNorth_BlowsFromNorthNotSouth()
    {
        // A naive average of 350 and 10 is 180, a southerly: the balloon would go north instead of south.
        var snapshots = new[] { Uniform(H0, 350, 10), Uniform(H0.AddHours(1), 10, 10) };

        var w = TrajectorySimulator.WindAt(snapshots, H0.AddMinutes(30), 500);

        Assert.That(w.DirectionFromDeg, Is.EqualTo(0).Within(1e-9));
    }

    [Test]
    public void WindAt_BetweenLevelsEitherSideOfNorth_BlowsFromNorthNotSouth()
    {
        var snapshot = new WindSnapshot(H0, [new WindAtAltitude(0, 340, 10), new WindAtAltitude(1000, 20, 10)]);

        var w = TrajectorySimulator.WindAt([snapshot], H0, 500);

        Assert.That(w.DirectionFromDeg, Is.EqualTo(0).Within(1e-9));
    }

    [Test]
    public void Simulate_WindVeeringThroughNorth_KeepsTheBalloonGoingSouth()
    {
        var result = TrajectorySimulator.Simulate(Input(minutes: 60), [Uniform(H0, 350, 10), Uniform(H0.AddHours(1), 10, 10)]);

        Assert.That(result.Points.Select(p => p.Position.Latitude), Is.Ordered.Descending);
        // 350 veers to 10 symmetrically about north, so the eastward and westward drift cancel out: to within about 15 m over the
        // 36 km flight (the great-circle steps start from slightly different latitudes). A naive 180 would have flown 36 km north.
        Assert.That(result.Points[^1].Position.Longitude, Is.EqualTo(Weelde.Longitude).Within(2e-4));
        Assert.That(Geodesy.HaversineDistanceMeters(Weelde, result.Points[^1].Position), Is.GreaterThan(35_000));
    }

    // ---- Wind interpolation in time and altitude ----

    [Test]
    public void WindAt_InterpolatesLinearlyBetweenTheTwoBracketingHours()
    {
        var snapshots = new[] { Uniform(H0, 200, 4), Uniform(H0.AddHours(1), 260, 10) };

        var w = TrajectorySimulator.WindAt(snapshots, H0.AddMinutes(20), 500);

        Assert.That(w.SpeedMps, Is.EqualTo(6).Within(1e-9));
        Assert.That(w.DirectionFromDeg, Is.EqualTo(220).Within(1e-9));
    }

    [Test]
    public void WindAt_InterpolatesLinearlyBetweenTheTwoBracketingLevels()
    {
        var snapshot = new WindSnapshot(H0, [
            new WindAtAltitude(10, 180, 2), new WindAtAltitude(500, 200, 6), new WindAtAltitude(1500, 240, 16)
        ]);

        var w = TrajectorySimulator.WindAt([snapshot], H0, 1000);

        Assert.That(w.SpeedMps, Is.EqualTo(11).Within(1e-9));
        Assert.That(w.DirectionFromDeg, Is.EqualTo(220).Within(1e-9));
        Assert.That(w.AltitudeM, Is.EqualTo(1000));
    }

    [Test]
    public void WindAt_InterpolatesInTimeAndAltitudeTogether()
    {
        WindSnapshot At(DateTime h, double low, double high) =>
            new(h, [new WindAtAltitude(0, 270, low), new WindAtAltitude(1000, 270, high)]);
        var snapshots = new[] { At(H0, 2, 6), At(H0.AddHours(1), 10, 14) };

        // At 500 m: 4 m/s in the first hour, 12 m/s in the second; a quarter of the way through gives 6.
        var w = TrajectorySimulator.WindAt(snapshots, H0.AddMinutes(15), 500);

        Assert.That(w.SpeedMps, Is.EqualTo(6).Within(1e-9));
    }

    [Test]
    public void WindAt_OutsideTheData_UsesTheNearestSnapshotAndLevel()
    {
        var snapshot = new WindSnapshot(H0, [new WindAtAltitude(10, 180, 2), new WindAtAltitude(1500, 240, 16)]);
        var later = Uniform(H0.AddHours(1), 90, 7);

        Assert.That(TrajectorySimulator.WindAt([snapshot, later], H0.AddHours(-2), 0).SpeedMps, Is.EqualTo(2));
        Assert.That(TrajectorySimulator.WindAt([snapshot, later], H0.AddHours(-2), 9000).SpeedMps, Is.EqualTo(16));
        Assert.That(TrajectorySimulator.WindAt([snapshot, later], H0.AddHours(5), 500).SpeedMps, Is.EqualTo(7));
    }

    [Test]
    public void Simulate_UnorderedSnapshotsAndLevels_AreSortedFirst()
    {
        var a = new WindSnapshot(H0.AddHours(1), [new WindAtAltitude(1000, 90, 10), new WindAtAltitude(0, 90, 10)]);
        var b = Uniform(H0, 270, 10);

        var ordered = TrajectorySimulator.Simulate(Input(), [b, a]);
        var shuffled = TrajectorySimulator.Simulate(Input(), [a, b]);

        Assert.That(shuffled.Points, Is.EqualTo(ordered.Points));
    }

    // ---- No data ----

    [Test]
    public void Simulate_WithNoWindData_ReturnsAValidTrajectoryWithNoPoints()
    {
        var result = TrajectorySimulator.Simulate(Input(), []);

        Assert.That(result.Points, Is.Not.Null.And.Empty);
        Assert.That(result.HasPoints, Is.False);
        Assert.That(result.Plan.PeakAltitudeM, Is.EqualTo(1000));
    }

    [Test]
    public void Simulate_WithOnlySnapshotsWithoutLevels_ReturnsNoPoints()
    {
        var result = TrajectorySimulator.Simulate(Input(), [new WindSnapshot(H0, []), new WindSnapshot(H0.AddHours(1), [])]);

        Assert.That(result.Points, Is.Empty);
    }

    // ---- Input checks ----

    [Test]
    public void Simulate_RejectsImpossibleInput()
    {
        WindSnapshot[] wind = [Uniform(H0, 270, 5)];

        Assert.Throws<ArgumentOutOfRangeException>(() => TrajectorySimulator.Simulate(Input(ascent: 0), wind));
        Assert.Throws<ArgumentOutOfRangeException>(() => TrajectorySimulator.Simulate(Input(descent: -1), wind));
        Assert.Throws<ArgumentOutOfRangeException>(() => TrajectorySimulator.Simulate(Input(cruiseM: 0), wind));
        Assert.Throws<ArgumentOutOfRangeException>(() => TrajectorySimulator.Simulate(Input(minutes: 0), wind));
        Assert.Throws<ArgumentOutOfRangeException>(() => TrajectorySimulator.Simulate(Input(step: 0), wind));
    }
}
