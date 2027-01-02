using Nimbus.Infrastructure.Http;
namespace Nimbus.Infrastructure.Weather;

/// <summary>Configuration for the Overpass (OpenStreetMap) API (bound from the <c>Overpass</c> section): the power-line overlay (issue #56) queries it.</summary>
public sealed class OverpassOptions
{
    public const string SectionName = "Overpass";

    public string BaseUrl { get; init; } = "https://overpass-api.de/api/";

    /// <summary>Overpass queries can be slow, so this is longer than the weather providers'.</summary>
    public int TimeoutSeconds { get; init; } = 25;

    public string UserAgent { get; init; } = "Nimbus/1.0 (flight preparation)";

    /// <summary>
    ///     One retry, after a couple of seconds: Overpass answers 429 when its free slots are taken, and hammering it again
    ///     straight away only makes that worse (issue #56).
    /// </summary>
    public ResilienceOptions Resilience { get; init; } = new() { MaxRetries = 1, RetryBaseDelayMs = 2000 };

    /// <summary>
    ///     Lines below this voltage are left out, so local distribution lines do not clutter the map. 110 kV is the lowest transmission
    ///     voltage in the Netherlands and Germany; Belgium's 70 kV and 36 kV lines stay out.
    /// </summary>
    public int MinVoltageKv { get; init; } = 110;

    /// <summary>How long one area's lines are kept. Power lines hardly change; the issue asks for 24 h.</summary>
    public int CacheHours { get; init; } = 24;

    /// <summary>A larger reply is refused rather than read: a bounding box of at most 3 by 3 degrees never needs this much.</summary>
    public int MaxResponseBytes { get; init; } = 32 * 1024 * 1024;
}
