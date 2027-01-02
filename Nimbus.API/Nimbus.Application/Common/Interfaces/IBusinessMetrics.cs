namespace Nimbus.Application.Common.Interfaces;

/// <summary>
///     Abstraction over the application's custom business metrics
///     Implemented in the API layer with prometheus-net so the Application layer stays
///     free of infrastructure concerns.
/// </summary>
public interface IBusinessMetrics
{
    /// <summary>
    ///     Increment the counter for the number of times users are fetched by email
    /// </summary>
    void UserFetchedByEmail();

    /// <summary>
    ///     Increment the counter for the number users are registered
    /// </summary>
    void UsersRegistered();

    /// <summary>
    ///     Count one look-up of a rendered trajectory map in the map cache (issue #58). The hit rate is
    ///     hits / (hits + misses + unavailable).
    /// </summary>
    void TrajectoryMapCacheLookup(MapCacheOutcome outcome);
}

/// <summary>How a look-up in the trajectory map cache went.</summary>
public enum MapCacheOutcome
{
    /// <summary>The image was in the cache and is reused.</summary>
    Hit,

    /// <summary>The image was not cached yet (or was unreadable): it is rendered and stored.</summary>
    Miss,

    /// <summary>The cache could not be reached: the map is rendered in memory instead.</summary>
    Unavailable
}
