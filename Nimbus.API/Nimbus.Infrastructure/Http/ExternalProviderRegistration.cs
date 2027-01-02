using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Nimbus.Application.Common.Interfaces;
using Nimbus.Application.Features.Weather;
using Nimbus.Infrastructure.Maps;
using Nimbus.Infrastructure.Weather;
namespace Nimbus.Infrastructure.Http;

/// <summary>Names of the providers' HTTP clients. A provider has one circuit, shared by all its clients.</summary>
public static class ProviderClients
{
    public const string AviationWeather = "aviation-weather";
    public const string OpenMeteo = "open-meteo";
    public const string Overpass = "overpass";
    public const string StaticMapTiles = "static-map-tiles";
}

/// <summary>
///     Registers every external provider behind its own named HTTP client: its own base address, timeout, user agent and failure
///     policy (retry with backoff and jitter, circuit breaker), all from configuration, so one slow or failing provider cannot hold
///     up another or the form. Provider calls return a <c>ProviderResult</c>; the clients turn a failure into one instead of throwing.
/// </summary>
public static class ExternalProviderRegistration
{
    public static IServiceCollection AddExternalProviders(this IServiceCollection services, IConfiguration config)
    {
        services.AddSingleton<ProviderPipelines>();
        services.AddMemoryCache();

        AddAviationWeather(services, config);
        AddOpenMeteo(services, config);
        AddNamed(services, config, ProviderClients.Overpass, OverpassOptions.SectionName,
            (OverpassOptions o) => new ProviderHttpSettings(o.TimeoutSeconds, o.Resilience), o => o.BaseUrl, o => o.UserAgent);
        AddNamed(services, config, ProviderClients.StaticMapTiles, StaticMapTilesOptions.SectionName,
            (StaticMapTilesOptions o) => new ProviderHttpSettings(o.TimeoutSeconds, o.Resilience), o => o.BaseUrl, o => o.UserAgent);
        AddMapTiles(services);
        AddPowerLines(services);
        AddTrajectoryMaps(services, config);
        return services;
    }

    /// <summary>The power-line overlay's source (issue #56). One instance: its lock must be shared by every request.</summary>
    private static void AddPowerLines(IServiceCollection services)
    {
        const string s = OverpassOptions.SectionName;
        services.AddOptions<OverpassOptions>()
            .Validate(o => o.MinVoltageKv is >= 100 and <= 1200,
                $"{s}:MinVoltageKv must be between 100 and 1200 (the Overpass query already leaves out lines below 100 kV).")
            .Validate(o => o.CacheHours is >= 1 and <= 24 * 30, $"{s}:CacheHours must be between 1 and 720.")
            .Validate(o => o.MaxResponseBytes is >= 1024 * 1024 and <= 256 * 1024 * 1024, $"{s}:MaxResponseBytes must be between 1 MB and 256 MB.")
            .ValidateOnStart();
        services.AddSingleton<IPowerLineSource, OverpassPowerLineSource>();
    }

    /// <summary>The cached tile source behind the map tile proxy (issue #55). One instance: its cache and in-flight requests are shared.</summary>
    private static void AddMapTiles(IServiceCollection services)
    {
        const string s = StaticMapTilesOptions.SectionName;
        services.AddOptions<StaticMapTilesOptions>()
            .Validate(o => o.CacheSizeMegabytes is >= 1 and <= 4096, $"{s}:CacheSizeMegabytes must be between 1 and 4096.")
            .Validate(o => o.DefaultCacheHours is >= 1 and <= 24 * 90, $"{s}:DefaultCacheHours must be between 1 and 2160.")
            .Validate(o => o.MinCacheMinutes is >= 0 and <= 24 * 60, $"{s}:MinCacheMinutes must be between 0 and 1440.")
            .Validate(o => o.MaxTileBytes is >= 1024 and <= 10 * 1024 * 1024, $"{s}:MaxTileBytes must be between 1 KB and 10 MB.")
            .ValidateOnStart();
        services.AddSingleton<IMapTileSource, CachedMapTileSource>();
    }

    /// <summary>The server-side trajectory map for the PDF (issue #57), drawn on the cached tiles above.</summary>
    private static void AddTrajectoryMaps(IServiceCollection services, IConfiguration config)
    {
        const string s = TrajectoryMapOptions.SectionName;
        services.AddOptions<TrajectoryMapOptions>()
            .Bind(config.GetSection(s))
            .Validate(o => o.MinZoom is >= 0 and <= 19 && o.MaxZoom is >= 0 and <= 19 && o.MinZoom <= o.MaxZoom,
                $"{s}:MinZoom and {s}:MaxZoom must be between 0 and 19, MinZoom not above MaxZoom.")
            .Validate(o => o.MaxTiles is >= 4 and <= 64, $"{s}:MaxTiles must be between 4 and 64.")
            .Validate(o => o.MaxParallelTileFetches is >= 1 and <= 8, $"{s}:MaxParallelTileFetches must be between 1 and 8.")
            .Validate(o => o.RenderTimeoutSeconds is >= 1 and <= 120, $"{s}:RenderTimeoutSeconds must be between 1 and 120.")
            .Validate(o => !string.IsNullOrWhiteSpace(o.Attribution), $"{s}:Attribution is required by the tile licence.")
            .ValidateOnStart();
        services.AddSingleton<ITrajectoryMapRenderer, SkiaTrajectoryMapRenderer>();
    }

    private static void AddAviationWeather(IServiceCollection services, IConfiguration config)
    {
        AddOptions<AviationWeatherOptions>(services, config, AviationWeatherOptions.SectionName,
            o => o.BaseUrl, o => o.TimeoutSeconds, o => o.UserAgent, o => o.Resilience);

        services
            .AddHttpClient<IAviationWeatherClient, AviationWeatherClient>((sp, http) =>
            {
                var o = sp.GetRequiredService<IOptions<AviationWeatherOptions>>().Value;
                Configure(http, Address(o.BaseUrl), o.UserAgent);
            })
            .AddResilience(ProviderClients.AviationWeather, sp =>
            {
                var o = sp.GetRequiredService<IOptions<AviationWeatherOptions>>().Value;
                return new ProviderHttpSettings(o.TimeoutSeconds, o.Resilience);
            });
    }

    private static void AddOpenMeteo(IServiceCollection services, IConfiguration config)
    {
        AddOptions<OpenMeteoOptions>(services, config, OpenMeteoOptions.SectionName,
            o => o.BaseUrl, o => o.TimeoutSeconds, o => o.UserAgent, o => o.Resilience)
            // The model is shared by the forecast (#45), the wind profile (#46) and the simulation series (#47): it must be one all three accept.
            .Validate(o => WindProfileMapper.SupportedModels.Contains(o.ForecastModel),
                $"OpenMeteo:ForecastModel must be one of: {string.Join(", ", WindProfileMapper.SupportedModels)} (the models that offer every wind level).")
            .Validate(o => o.ForecastDays is >= 1 and <= 7, "OpenMeteo:ForecastDays must be between 1 and 7.")
            .Validate(o => o.SeriesCacheMinutes is >= 1 and <= 180, "OpenMeteo:SeriesCacheMinutes must be between 1 and 180.");

        services.AddSingleton<IForecastSettings>(sp => sp.GetRequiredService<IOptions<OpenMeteoOptions>>().Value);
        services.AddTransient<OpenMeteoApiKeyHandler>();

        // Three typed clients, one provider: they share the Open-Meteo circuit. Logging is off for them because the API key travels
        // in the query string and the default HttpClient logging writes the full address.
        void Add<TClient, TImpl>() where TClient : class where TImpl : class, TClient =>
            services
                .AddHttpClient<TClient, TImpl>((sp, http) =>
                {
                    var o = sp.GetRequiredService<IOptions<OpenMeteoOptions>>().Value;
                    Configure(http, o.ResolveBaseAddress(), o.UserAgent);
                })
                .RemoveAllLoggers()
                .AddHttpMessageHandler<OpenMeteoApiKeyHandler>()
                .AddResilience(ProviderClients.OpenMeteo, sp =>
                {
                    var o = sp.GetRequiredService<IOptions<OpenMeteoOptions>>().Value;
                    return new ProviderHttpSettings(o.TimeoutSeconds, o.Resilience);
                });

        Add<IWindProfileClient, OpenMeteoWindProfileClient>();
        Add<IWindSeriesClient, OpenMeteoWindProfileClient>();
        Add<IHourlyForecastClient, OpenMeteoHourlyForecastClient>();
    }

    /// <summary>A provider that has no client class yet: a named client for <see cref="IHttpClientFactory.CreateClient(string)" />.</summary>
    private static void AddNamed<TOptions>(IServiceCollection services, IConfiguration config, string name, string section,
        Func<TOptions, ProviderHttpSettings> settings, Func<TOptions, string> baseUrl, Func<TOptions, string> userAgent) where TOptions : class
    {
        services
            .AddOptions<TOptions>()
            .Bind(config.GetSection(section))
            .Validate(o => IsHttps(baseUrl(o)), $"{section}:BaseUrl must be an absolute https URL.")
            .Validate(o => settings(o).TimeoutSeconds is >= 1 and <= 60, $"{section}:TimeoutSeconds must be between 1 and 60.")
            .Validate(o => !string.IsNullOrWhiteSpace(userAgent(o)), $"{section}:UserAgent must be configured.")
            .Validate(o => settings(o).Resilience.Validate(section) is null, $"{section}:Resilience is out of range.");

        services
            .AddHttpClient(name, (sp, http) =>
            {
                var o = sp.GetRequiredService<IOptions<TOptions>>().Value;
                Configure(http, Address(baseUrl(o)), userAgent(o));
            })
            .AddResilience(name, sp => settings(sp.GetRequiredService<IOptions<TOptions>>().Value));
    }

    private static OptionsBuilder<TOptions> AddOptions<TOptions>(IServiceCollection services, IConfiguration config, string section,
        Func<TOptions, string> baseUrl, Func<TOptions, int> timeout, Func<TOptions, string> userAgent, Func<TOptions, ResilienceOptions> resilience)
        where TOptions : class =>
        services
            .AddOptions<TOptions>()
            .Bind(config.GetSection(section))
            .Validate(o => IsHttps(baseUrl(o)), $"{section}:BaseUrl must be an absolute https URL.")
            .Validate(o => timeout(o) is >= 1 and <= 60, $"{section}:TimeoutSeconds must be between 1 and 60.")
            .Validate(o => !string.IsNullOrWhiteSpace(userAgent(o)), $"{section}:UserAgent must be configured.")
            .Validate(o => resilience(o).Validate(section) is null, $"{section}:Resilience is out of range.");

    private static IHttpClientBuilder AddResilience(this IHttpClientBuilder builder, string provider, Func<IServiceProvider, ProviderHttpSettings> settings) =>
        builder.AddHttpMessageHandler(sp => new ResilienceHandler(sp.GetRequiredService<ProviderPipelines>().For(provider, settings(sp))));

    private static bool IsHttps(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps;

    private static Uri Address(string url) => new(url.EndsWith('/') ? url : url + "/");

    private static void Configure(HttpClient http, Uri address, string userAgent)
    {
        http.BaseAddress = address;
        // The per-attempt timeout is the pipeline's, so retries each get the full time; the client's own, whole-call timeout is off.
        http.Timeout = Timeout.InfiniteTimeSpan;
        http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
    }
}
