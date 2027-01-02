namespace Nimbus.API;

public static class AuthorizationPolicies
{
    /// <summary>Admin role AND an active (approved, not rejected) account.</summary>
    public const string AdminOnly = "AdminOnly";

    /// <summary>Any valid session, including pending/rejected accounts. Only for the minimal account endpoints (/me).</summary>
    public const string Authenticated = "Authenticated";

    public const string LoginRateLimit = "login";

    /// <summary>Per-IP cap on the map tile proxy (issue #55): generous for panning, but no bulk download through our user agent.</summary>
    public const string MapTilesRateLimit = "map-tiles";

    /// <summary>Per-IP cap on the power-line overlay (issue #56): a map asks once per simulation; Overpass is a shared volunteer service.</summary>
    public const string PowerLinesRateLimit = "power-lines";
}
