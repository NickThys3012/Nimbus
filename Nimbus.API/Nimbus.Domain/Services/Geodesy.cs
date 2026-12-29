namespace Nimbus.Domain.Services;

/// <summary>A position on the Earth in decimal degrees: latitude -90..90 (north positive), longitude -180..180 (east positive).</summary>
public readonly record struct GeoPoint(double Latitude, double Longitude);

/// <summary>
///     The one shared implementation of the geodesic maths every trajectory feature uses (issue #52): the trajectory simulator and
///     the track analytics must call these functions rather than keep their own copy, so they always agree on where a point lands
///     and how far apart two points are.
///     <para>
///         The Earth is a sphere of radius <see cref="EarthRadiusMeters" /> (the mean radius). Compared with the WGS-84 ellipsoid this
///         is off by at most about 0.5 %, far less than the uncertainty of a wind forecast over a balloon flight.
///     </para>
///     <para>
///         Bearings are in degrees clockwise from true north, normalised to [0, 360). Distances are in metres.
///     </para>
/// </summary>
public static class Geodesy
{
    /// <summary>Mean radius of the spherical Earth, in metres.</summary>
    public const double EarthRadiusMeters = 6_371_000;

    /// <summary>
    ///     The point reached by travelling <paramref name="distanceMeters" /> along a great circle from <paramref name="start" />,
    ///     setting off on <paramref name="bearingDegrees" />. Any bearing is accepted (negative or above 360 wraps round). The longitude
    ///     returned is normalised to [-180, 180), so crossing the anti-meridian wraps rather than running past 180.
    /// </summary>
    public static GeoPoint Destination(GeoPoint start, double bearingDegrees, double distanceMeters)
    {
        ValidatePoint(start, nameof(start));
        if (!double.IsFinite(bearingDegrees))
            throw new ArgumentOutOfRangeException(nameof(bearingDegrees), "Bearing must be a finite number.");
        if (!double.IsFinite(distanceMeters) || distanceMeters < 0)
            throw new ArgumentOutOfRangeException(nameof(distanceMeters), "Distance must be zero or more metres.");

        if (distanceMeters == 0) return start;

        var lat1 = ToRadians(start.Latitude);
        var lon1 = ToRadians(start.Longitude);
        var theta = ToRadians(bearingDegrees);
        var delta = distanceMeters / EarthRadiusMeters; // angular distance

        var sinLat2 = Math.Sin(lat1) * Math.Cos(delta) + Math.Cos(lat1) * Math.Sin(delta) * Math.Cos(theta);
        var lat2 = Math.Asin(Math.Clamp(sinLat2, -1, 1));
        var lon2 = lon1 + Math.Atan2(
            Math.Sin(theta) * Math.Sin(delta) * Math.Cos(lat1),
            Math.Cos(delta) - Math.Sin(lat1) * Math.Sin(lat2));

        return new GeoPoint(ToDegrees(lat2), NormalizeLongitude(ToDegrees(lon2)));
    }

    /// <summary>
    ///     Great-circle distance in metres between two points, by the haversine formula (well conditioned for small distances too).
    ///     The single haversine in Nimbus: the simulator and the track analytics both use this one.
    /// </summary>
    public static double HaversineDistanceMeters(GeoPoint from, GeoPoint to)
    {
        ValidatePoint(from, nameof(from));
        ValidatePoint(to, nameof(to));

        var lat1 = ToRadians(from.Latitude);
        var lat2 = ToRadians(to.Latitude);
        var dLat = lat2 - lat1;
        var dLon = ToRadians(to.Longitude - from.Longitude);

        var a = Math.Pow(Math.Sin(dLat / 2), 2) + Math.Cos(lat1) * Math.Cos(lat2) * Math.Pow(Math.Sin(dLon / 2), 2);
        var c = 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(Math.Max(0, 1 - a)));
        return EarthRadiusMeters * c;
    }

    /// <summary>
    ///     The bearing a balloon drifts on in a given wind.
    ///     <para>
    ///         <b>Wind convention:</b> a wind direction is the direction the wind blows <i>from</i> (meteorological convention, as
    ///         METARs, TAFs and Open-Meteo report it). The air, and the balloon with it, therefore travels the opposite way:
    ///         travel bearing = wind direction + 180 degrees. A 270 degree (westerly) wind carries the balloon to 090, east.
    ///     </para>
    /// </summary>
    public static double TravelBearingFromWindDirection(double windFromDegrees)
    {
        if (!double.IsFinite(windFromDegrees))
            throw new ArgumentOutOfRangeException(nameof(windFromDegrees), "Wind direction must be a finite number.");
        return NormalizeBearing(windFromDegrees + 180);
    }

    /// <summary>Wraps any bearing into [0, 360).</summary>
    public static double NormalizeBearing(double degrees)
    {
        var b = degrees % 360;
        if (b < 0) b += 360;
        return b >= 360 ? 0 : b; // -1e-15 % 360 + 360 rounds to 360
    }

    /// <summary>Wraps any longitude into [-180, 180).</summary>
    public static double NormalizeLongitude(double degrees)
    {
        var l = (degrees + 180) % 360;
        if (l < 0) l += 360;
        var result = l - 180;
        return result >= 180 ? -180 : result;
    }

    private static void ValidatePoint(GeoPoint p, string name)
    {
        if (!double.IsFinite(p.Latitude) || p.Latitude is < -90 or > 90)
            throw new ArgumentOutOfRangeException(name, "Latitude must be between -90 and 90 degrees.");
        if (!double.IsFinite(p.Longitude) || p.Longitude is < -180 or > 180)
            throw new ArgumentOutOfRangeException(name, "Longitude must be between -180 and 180 degrees.");
    }

    private static double ToRadians(double degrees) => degrees * Math.PI / 180;

    private static double ToDegrees(double radians) => radians * 180 / Math.PI;
}
