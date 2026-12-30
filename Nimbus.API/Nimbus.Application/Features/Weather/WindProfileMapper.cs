using Nimbus.Contracts.DTOs.Features.Weather;
namespace Nimbus.Application.Features.Weather;

/// <summary>
///     Result of mapping raw provider values: the ordered levels; <see cref="Missing" />, what a usable profile needs but the model
///     did not return (the profile is then incomplete); and <see cref="Unavailable" />, the optional low levels the model does not
///     offer, simply left out.
/// </summary>
public sealed record WindProfileMapping(IReadOnlyList<WindProfileLevelDto> Levels, IReadOnlyList<string> Missing, IReadOnlyList<string> Unavailable);

/// <summary>
///     Turns Open-Meteo pressure-level and low-altitude values into ordered wind levels (issue #46). Nothing is ever filled with zero.
///     <list type="bullet">
///         <item>The four pressure levels are required: one that is missing is reported in <see cref="WindProfileMapping.Missing" />.</item>
///         <item>
///             The 10-200 m levels are optional, because the models do not all offer the same heights: the ICON models have no 20, 50
///             or 150 m wind at all, <c>best_match</c> no 20 or 150 m (checked 2026-12-30). Each one the model lacks is left out and listed
///             in <see cref="WindProfileMapping.Unavailable" />. At least one is required, so something still covers the gap below 950 hPa:
///             with none, <see cref="BelowPressureLevels" /> is reported missing.
///         </item>
///         <item>
///             The upper levels, 800 to 300 hPa (about 1.9 to 9 km), only for the trajectory simulator (<c>includeUpperLevels</c>): a
///             cruise altitude can be up to 30,000 ft, and above its highest level the simulator keeps using that level's wind, so with
///             850 hPa (about 1.5 km) on top every cruise above ~4,500 ft flew the very same track. Every supported model offers them
///             (checked 2026-12-30), so they are required when asked for. The wind-profile table keeps only the levels up to 850 hPa.
///         </item>
///     </list>
/// </summary>
public static class WindProfileMapper
{
    public const string DefaultModel = "icon_seamless";

    /// <summary>Models verified (issue #46) to return every pressure level and the low-altitude winds. Anything else is rejected.</summary>
    public static readonly IReadOnlyList<string> SupportedModels =
    [
        "icon_seamless", "icon_d2", "icon_eu", "icon_global",
        "meteofrance_seamless", "meteofrance_arome_france", "meteofrance_arpege_europe", "meteofrance_arpege_world",
        "cma_grapes_global", "ukmo_uk_deterministic_2km", "best_match"
    ];

    /// <summary>What <see cref="WindProfileMapping.Missing" /> says when the model returns no low level at all.</summary>
    public const string BelowPressureLevels = "10-200 m";

    /// <summary>Metres above ground.</summary>
    public static readonly IReadOnlyList<int> LowLevelsAglM = [10, 20, 50, 100, 150, 200];

    /// <summary>Standard-atmosphere altitudes (m) used when the model returns no geopotential height.</summary>
    public static readonly IReadOnlyDictionary<int, int> StandardAltitudeM = new Dictionary<int, int>
    {
        [950] = 500, [925] = 800, [900] = 1000, [850] = 1500,
        [800] = 1950, [700] = 3010, [600] = 4210, [500] = 5570, [400] = 7190, [300] = 9160
    };

    /// <summary>The pressure levels (hPa), lowest altitude first.</summary>
    public static IReadOnlyList<int> PressureLevelsHpa => [950, 925, 900, 850];

    /// <summary>The upper pressure levels (hPa) the trajectory simulator also needs, lowest altitude first.</summary>
    public static IReadOnlyList<int> UpperPressureLevelsHpa => [800, 700, 600, 500, 400, 300];

    /// <summary>Every hourly variable the mapper reads: the request asks for exactly these.</summary>
    public static IReadOnlyList<string> RequestedVariables { get; } =
        [.. LowLevelsAglM.Select(h => $"wind_speed_{h}m"),
         .. LowLevelsAglM.Select(h => $"wind_direction_{h}m"),
         "temperature_2m",
         .. PressureLevelsHpa.Concat(UpperPressureLevelsHpa).SelectMany(p => new[] { $"wind_speed_{p}hPa", $"wind_direction_{p}hPa", $"geopotential_height_{p}hPa", $"temperature_{p}hPa" })];

    /// <summary>Altitude (m) of a pressure level: the model's geopotential height when present, else the standard-atmosphere value.</summary>
    public static (int AltitudeM, string Source) PressureLevelAltitude(int hpa, double? geopotentialHeightM)
    {
        if (geopotentialHeightM is { } h && double.IsFinite(h) && h > 0)
            return ((int)Math.Round(h, MidpointRounding.AwayFromZero), "geopotential");
        return (StandardAltitudeM[hpa], "standard");
    }

    /// <summary>
    ///     The levels in the raw values. <paramref name="includeUpperLevels" /> adds 800 to 300 hPa, as required levels, for the
    ///     trajectory simulator; the wind-profile table leaves them out.
    /// </summary>
    public static WindProfileMapping Map(IReadOnlyDictionary<string, double?> values, bool includeUpperLevels = false)
    {
        double? Get(string key) => values.TryGetValue(key, out var v) && v is { } d && double.IsFinite(d) ? d : null;

        var levels = new List<WindProfileLevelDto>();
        var missing = new List<string>();
        var unavailable = new List<string>();
        var t2m = Get("temperature_2m");

        foreach (var h in LowLevelsAglM)
        {
            var speed = Get($"wind_speed_{h}m");
            var dir = Get($"wind_direction_{h}m");
            if (speed is null || dir is null || t2m is null)
            {
                unavailable.Add($"{h} m");
                continue;
            }

            // The provider has no temperature at these heights: standard lapse rate (6.5 K/km) from the 2 m value.
            var temp = t2m.Value - 0.0065 * (h - 2);
            levels.Add(Build(h, dir.Value, speed.Value, temp, "agl"));
        }

        if (unavailable.Count == LowLevelsAglM.Count)
            missing.Add(BelowPressureLevels);

        foreach (var p in includeUpperLevels ? [.. PressureLevelsHpa, .. UpperPressureLevelsHpa] : PressureLevelsHpa)
        {
            var speed = Get($"wind_speed_{p}hPa");
            var dir = Get($"wind_direction_{p}hPa");
            var temp = Get($"temperature_{p}hPa");
            if (speed is null || dir is null || temp is null)
            {
                missing.Add($"{p} hPa");
                continue;
            }

            var (alt, source) = PressureLevelAltitude(p, Get($"geopotential_height_{p}hPa"));
            levels.Add(Build(alt, dir.Value, speed.Value, temp.Value, source));
        }

        return new WindProfileMapping([.. levels.OrderBy(l => l.AltitudeM)], missing, unavailable);
    }

    private static WindProfileLevelDto Build(int altitudeM, double dir, double speedKt, double tempC, string source)
    {
        var deg = ((int)Math.Round(dir, MidpointRounding.AwayFromZero) % 360 + 360) % 360;
        return new WindProfileLevelDto(altitudeM, deg, (decimal)Math.Round(speedKt, 1), (decimal)Math.Round(tempC, 1), source);
    }
}
