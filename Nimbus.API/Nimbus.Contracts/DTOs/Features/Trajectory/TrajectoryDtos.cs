namespace Nimbus.Contracts.DTOs.Features.Trajectory;

/// <summary>
///     What to simulate: launch position and UTC time, ascent and descent rates (m/s), one to five cruise altitudes (ft above
///     launch; duplicates are merged and the list is sorted), the total flight duration (min) and the step (s, default 60).
///     <paramref name="Model" /> defaults to the configured forecast model.
/// </summary>
public record SimulateTrajectoryRequestDto(
    double LaunchLatitude,
    double LaunchLongitude,
    DateTime LaunchUtc,
    double AscentRateMps,
    IReadOnlyList<int> CruiseAltitudesFt,
    double DescentRateMps,
    int DurationMinutes,
    int StepSeconds = 60,
    string? Model = null);

/// <summary>One point of a predicted path. <paramref name="Phase" /> is <c>ascent</c>, <c>cruise</c> or <c>descent</c>.</summary>
public record TrajectoryPointDto(double Latitude, double Longitude, int AltitudeFt, double ElapsedMinutes, DateTime TimeUtc, string Phase);

/// <summary>
///     The predicted path for one cruise altitude, with everything it was computed from. <paramref name="Color" /> is its fixed
///     palette colour (hex, e.g. <c>#2ecc71</c>), the same on every re-run with the same altitudes. <paramref name="Error" /> is
///     null unless this altitude's simulation failed: it then has no points, and the other altitudes are unaffected.
///     <paramref name="PeakAltitudeFt" /> is the highest altitude reached: lower than <paramref name="CruiseAltitudeFt" /> when the
///     duration was too short to climb there and come back down (<paramref name="CruiseReached" /> false, cruise zero).
///     <paramref name="Points" /> is ordered from launch and is empty, never null, when there was no wind data or the simulation failed.
/// </summary>
public record TrajectoryDto(
    int CruiseAltitudeFt,
    string Color,
    string? Error,
    int PeakAltitudeFt,
    bool CruiseReached,
    DateTime LaunchUtc,
    int DurationMinutes,
    int StepSeconds,
    double AscentRateMps,
    double DescentRateMps,
    double AscentMinutes,
    double CruiseMinutes,
    double DescentMinutes,
    string DataSource,
    DateTime GeneratedAtUtc,
    IReadOnlyList<TrajectoryPointDto> Points);

/// <summary>One line of the map legend: the colour drawn for a cruise altitude.</summary>
public record TrajectoryLegendEntryDto(int AltitudeFt, string Color);

/// <summary>
///     One trajectory per distinct cruise altitude, lowest first. <paramref name="WindHours" /> is how many complete hourly wind
///     snapshots were available: zero means no wind data (provider down, or the launch is outside the model's range), and every
///     trajectory then has no points. <paramref name="Legend" /> maps colour to altitude for every trajectory drawn (those with
///     points), in the same order, for the map and the exported image alike. Nothing is stored.
/// </summary>
public record TrajectorySimulationDto(
    string Model,
    string DataSource,
    DateTime GeneratedAtUtc,
    bool ProviderAvailable,
    int WindHours,
    IReadOnlyList<TrajectoryDto> Trajectories,
    IReadOnlyList<TrajectoryLegendEntryDto> Legend);
