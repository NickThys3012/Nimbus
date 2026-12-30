using Nimbus.Domain.Services;

namespace Nimbus.Domain.Tests.Services;

/// <summary>
///     Issue #52. Expected values are independent: exact arc lengths on the sphere (one degree of arc is R * pi / 180 metres) and the
///     worked examples published with the Movable Type "Calculate distance, bearing and more between latitude/longitude points"
///     reference (same spherical model, R = 6371 km).
/// </summary>
public class GeodesyTests
{
    private const double OneDegreeMeters = Geodesy.EarthRadiusMeters * Math.PI / 180; // 111 194.93 m
    private const double Tolerance = 1e-9;

    /// <summary>Degrees, minutes, seconds to decimal degrees (positive only: negate the result for south or west).</summary>
    private static double Dms(int d, int m, int s) => d + m / 60.0 + s / 3600.0;

    // ---- Destination: known bearings ----

    [TestCase(0, 1, 0)]
    [TestCase(90, 0, 1)]
    [TestCase(180, -1, 0)]
    [TestCase(270, 0, -1)]
    public void Destination_FromTheOrigin_OneDegreeOfArcOnTheCardinalBearings(double bearing, double expectedLat, double expectedLon)
    {
        var p = Geodesy.Destination(new GeoPoint(0, 0), bearing, OneDegreeMeters);

        Assert.That(p.Latitude, Is.EqualTo(expectedLat).Within(Tolerance));
        Assert.That(p.Longitude, Is.EqualTo(expectedLon).Within(Tolerance));
    }

    [Test]
    public void Destination_MatchesTheMovableTypeWorkedExample()
    {
        // 53°19′14″N 001°43′47″W, bearing 096°01′18″, 124.8 km -> 53°11′18″N 000°08′00″E (quoted to the arc-second).
        var start = new GeoPoint(Dms(53, 19, 14), -Dms(1, 43, 47));

        var p = Geodesy.Destination(start, Dms(96, 1, 18), 124_800);

        Assert.That(p.Latitude, Is.EqualTo(Dms(53, 11, 18)).Within(1 / 3600.0));
        Assert.That(p.Longitude, Is.EqualTo(Dms(0, 8, 0)).Within(1 / 3600.0));
    }

    [Test]
    public void Destination_DueNorthAlongAMeridian_AddsTheArcToTheLatitude()
    {
        var p = Geodesy.Destination(new GeoPoint(50.85, 4.35), 0, 10 * OneDegreeMeters);

        Assert.That(p.Latitude, Is.EqualTo(60.85).Within(Tolerance));
        Assert.That(p.Longitude, Is.EqualTo(4.35).Within(Tolerance));
    }

    // ---- Destination: the 0/360 boundary ----

    [TestCase(0, 360)]
    [TestCase(270, -90)]
    [TestCase(45, 405)]
    [TestCase(315, -45)]
    [TestCase(10, 730)]
    public void Destination_EquivalentBearingsLandOnTheSamePoint(double bearing, double equivalent)
    {
        var start = new GeoPoint(51.4, 4.95);

        var a = Geodesy.Destination(start, bearing, 25_000);
        var b = Geodesy.Destination(start, equivalent, 25_000);

        Assert.That(b.Latitude, Is.EqualTo(a.Latitude).Within(Tolerance));
        Assert.That(b.Longitude, Is.EqualTo(a.Longitude).Within(Tolerance));
    }

    [Test]
    public void Destination_BearingsEitherSideOfNorth_AreMirrorImages()
    {
        var start = new GeoPoint(51.4, 4.95);

        var east = Geodesy.Destination(start, 0.5, 20_000);
        var west = Geodesy.Destination(start, 359.5, 20_000);

        Assert.That(west.Latitude, Is.EqualTo(east.Latitude).Within(Tolerance));
        Assert.That(west.Longitude - start.Longitude, Is.EqualTo(-(east.Longitude - start.Longitude)).Within(Tolerance));
        Assert.That(east.Longitude, Is.GreaterThan(start.Longitude));
    }

    // ---- Destination: the anti-meridian ----

    [Test]
    public void Destination_EastwardAcrossTheAntiMeridian_WrapsToNegativeLongitude()
    {
        var p = Geodesy.Destination(new GeoPoint(0, 179.5), 90, OneDegreeMeters);

        Assert.That(p.Latitude, Is.EqualTo(0).Within(Tolerance));
        Assert.That(p.Longitude, Is.EqualTo(-179.5).Within(Tolerance));
    }

    [Test]
    public void Destination_WestwardAcrossTheAntiMeridian_WrapsToPositiveLongitude()
    {
        var p = Geodesy.Destination(new GeoPoint(0, -179.5), 270, OneDegreeMeters);

        Assert.That(p.Latitude, Is.EqualTo(0).Within(Tolerance));
        Assert.That(p.Longitude, Is.EqualTo(179.5).Within(Tolerance));
    }

    [Test]
    public void Destination_AcrossTheAntiMeridian_IsStillTheRequestedDistanceAway()
    {
        var start = new GeoPoint(-41.29, 179.9);

        var p = Geodesy.Destination(start, 100, 50_000);

        Assert.That(p.Longitude, Is.InRange(-180, 180).And.LessThan(0));
        Assert.That(Geodesy.HaversineDistanceMeters(start, p), Is.EqualTo(50_000).Within(1e-6));
    }

    // ---- Destination: zero distance ----

    [TestCase(0)]
    [TestCase(90)]
    [TestCase(359.99)]
    public void Destination_ZeroDistance_ReturnsTheStart(double bearing)
    {
        var start = new GeoPoint(51.4, 4.95);

        Assert.That(Geodesy.Destination(start, bearing, 0), Is.EqualTo(start));
    }

    [Test]
    public void Destination_RejectsNegativeOrNonFiniteInput()
    {
        var start = new GeoPoint(51.4, 4.95);

        Assert.Throws<ArgumentOutOfRangeException>(() => Geodesy.Destination(start, 90, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Geodesy.Destination(start, double.NaN, 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => Geodesy.Destination(start, 90, double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => Geodesy.Destination(new GeoPoint(91, 0), 90, 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => Geodesy.Destination(new GeoPoint(0, 181), 90, 100));
    }

    // ---- Haversine ----

    [Test]
    public void Haversine_MatchesTheMovableTypeWorkedExample()
    {
        // 50°03′59″N 005°42′53″W to 58°38′38″N 003°04′12″W: 968.9 km.
        var from = new GeoPoint(Dms(50, 3, 59), -Dms(5, 42, 53));
        var to = new GeoPoint(Dms(58, 38, 38), -Dms(3, 4, 12));

        Assert.That(Geodesy.HaversineDistanceMeters(from, to), Is.EqualTo(968_900).Within(50));
    }

    [Test]
    public void Haversine_AQuarterOfTheEquator_IsAQuarterOfTheCircumference()
    {
        var d = Geodesy.HaversineDistanceMeters(new GeoPoint(0, 0), new GeoPoint(0, 90));

        Assert.That(d, Is.EqualTo(Geodesy.EarthRadiusMeters * Math.PI / 2).Within(1e-6));
    }

    [Test]
    public void Haversine_AcrossTheAntiMeridian_TakesTheShortWay()
    {
        var d = Geodesy.HaversineDistanceMeters(new GeoPoint(0, 179.5), new GeoPoint(0, -179.5));

        Assert.That(d, Is.EqualTo(OneDegreeMeters).Within(1e-6));
    }

    [Test]
    public void Haversine_IsSymmetricAndZeroForTheSamePoint()
    {
        var a = new GeoPoint(51.4, 4.95);
        var b = new GeoPoint(50.85, 4.35);

        Assert.That(Geodesy.HaversineDistanceMeters(a, a), Is.EqualTo(0));
        Assert.That(Geodesy.HaversineDistanceMeters(a, b), Is.EqualTo(Geodesy.HaversineDistanceMeters(b, a)).Within(1e-9));
    }

    [Test]
    public void Haversine_AntipodalPoints_AreHalfTheCircumferenceApart()
    {
        var d = Geodesy.HaversineDistanceMeters(new GeoPoint(51.4, 4.95), new GeoPoint(-51.4, -175.05));

        Assert.That(d, Is.EqualTo(Geodesy.EarthRadiusMeters * Math.PI).Within(1e-3));
    }

    [TestCase(0)]
    [TestCase(45)]
    [TestCase(137)]
    [TestCase(270)]
    public void Haversine_RoundTripsWithDestination(double bearing)
    {
        var start = new GeoPoint(51.4, 4.95);

        var p = Geodesy.Destination(start, bearing, 37_500);

        Assert.That(Geodesy.HaversineDistanceMeters(start, p), Is.EqualTo(37_500).Within(1e-6));
    }

    // ---- Wind convention ----

    [TestCase(270, 90)]  // westerly carries the balloon east
    [TestCase(0, 180)]   // northerly carries it south
    [TestCase(360, 180)] // 360 is how a northerly is often reported
    [TestCase(90, 270)]
    [TestCase(180, 0)]   // 180 + 180 is 360, which wraps to 0
    [TestCase(225, 45)]
    [TestCase(-90, 90)]
    public void TravelBearing_IsWindDirectionPlus180(double windFrom, double expectedTravel)
    {
        Assert.That(Geodesy.TravelBearingFromWindDirection(windFrom), Is.EqualTo(expectedTravel).Within(Tolerance));
    }

    [Test]
    public void AWesterlyWind_MovesTheBalloonEast()
    {
        var start = new GeoPoint(51.4, 4.95);

        var p = Geodesy.Destination(start, Geodesy.TravelBearingFromWindDirection(270), 10_000);

        Assert.That(p.Longitude, Is.GreaterThan(start.Longitude));
    }

    // ---- Normalisation ----

    [TestCase(0, 0)]
    [TestCase(360, 0)]
    [TestCase(720, 0)]
    [TestCase(-1, 359)]
    [TestCase(-360, 0)]
    [TestCase(359.5, 359.5)]
    [TestCase(-1e-15, 0)]
    public void NormalizeBearing_WrapsInto0To360(double input, double expected)
    {
        var b = Geodesy.NormalizeBearing(input);

        Assert.That(b, Is.EqualTo(expected).Within(Tolerance));
        Assert.That(b, Is.GreaterThanOrEqualTo(0).And.LessThan(360));
    }

    [TestCase(180, -180)]
    [TestCase(-180, -180)]
    [TestCase(181, -179)]
    [TestCase(-181, 179)]
    [TestCase(540, -180)]
    [TestCase(4.95, 4.95)]
    public void NormalizeLongitude_WrapsIntoMinus180To180(double input, double expected)
    {
        Assert.That(Geodesy.NormalizeLongitude(input), Is.EqualTo(expected).Within(Tolerance));
    }
}
