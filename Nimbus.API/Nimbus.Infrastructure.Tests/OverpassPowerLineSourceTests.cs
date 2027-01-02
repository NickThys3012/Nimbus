using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Nimbus.Application.Common.Interfaces;
using Nimbus.Infrastructure.Http;
using Nimbus.Infrastructure.Maps;
using Nimbus.Infrastructure.Weather;
namespace Nimbus.Infrastructure.Tests;

/// <summary>Issue #56: only high-voltage overhead lines, one Overpass request at a time, 24 h cache with a re-check after the lock, one retry on 429.</summary>
public class OverpassPowerLineSourceTests
{
    private static readonly BoundingBox Kempen = new(51.30, 4.80, 51.60, 5.20);

    // A 380/150 kV line, a 150 kV line, a 70 kV and a 36 kV line (below the threshold), a node and a way without geometry.
    private const string Reply = """
        {"elements":[
          {"type":"way","id":1,"tags":{"power":"line","voltage":"380000;150000","name":"Doel - Mercator","operator":"Elia"},
           "geometry":[{"lat":51.40,"lon":4.90},{"lat":51.45,"lon":5.00},null,{"lat":51.50,"lon":5.10}]},
          {"type":"way","id":2,"tags":{"power":"line","voltage":"150000;70000"},"geometry":[{"lat":51.35,"lon":4.85},{"lat":51.36,"lon":4.95}]},
          {"type":"way","id":3,"tags":{"power":"line","voltage":"70000"},"geometry":[{"lat":51.31,"lon":4.81},{"lat":51.32,"lon":4.82}]},
          {"type":"way","id":4,"tags":{"power":"line","voltage":"36000"},"geometry":[{"lat":51.31,"lon":4.81},{"lat":51.32,"lon":4.82}]},
          {"type":"node","id":5,"lat":51.4,"lon":4.9},
          {"type":"way","id":6,"tags":{"power":"line","voltage":"220000"}},
          {"type":"way","id":7,"tags":{"power":"line","voltage":"220000"},"geometry":[{"lat":51.4,"lon":4.9}]}
        ]}
        """;

    private sealed class Stub(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public readonly List<Uri> Requests = [];
        public int Concurrent;
        public int MaxConcurrent;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            lock (Requests)
            {
                Requests.Add(request.RequestUri!);
                MaxConcurrent = Math.Max(MaxConcurrent, ++Concurrent);
            }
            try
            {
                return await respond(request);
            }
            finally
            {
                lock (Requests) Concurrent--;
            }
        }
    }

    private static HttpResponseMessage Json(string body = Reply) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    /// <summary>The source with the real Overpass client, resilience pipeline included, in front of a stub.</summary>
    private static (OverpassPowerLineSource Source, Stub Http, ServiceProvider Services) Create(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond, Dictionary<string, string?>? settings = null)
    {
        var http = new Stub(respond);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Overpass:BaseUrl"] = "https://overpass.test/api/",
            ["Overpass:Resilience:RetryBaseDelayMs"] = "1"
        }.Concat(settings ?? []).ToDictionary()).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddExternalProviders(config);
        services.AddHttpClient(ProviderClients.Overpass).ConfigurePrimaryHttpMessageHandler(() => http);
        var sp = services.BuildServiceProvider();
        return ((OverpassPowerLineSource)sp.GetRequiredService<IPowerLineSource>(), http, sp);
    }

    // ---- The query ----

    [Test]
    public async Task AsksOverpassWithAGetForOverheadLinesOf100KvAndMore_InTheBox()
    {
        var (source, http, sp) = Create(_ => Task.FromResult(Json()));
        using var _ = sp;

        await source.GetAsync(Kempen);

        var uri = http.Requests.Single();
        Assert.That(uri.AbsolutePath, Is.EqualTo("/api/interpreter"));
        var query = Uri.UnescapeDataString(uri.Query["?data=".Length..]);
        Assert.That(query, Does.StartWith("[out:json][timeout:20];"));
        Assert.That(query, Does.Contain("way[\"power\"=\"line\"]"));
        Assert.That(query, Does.Contain("[\"voltage\"~\"(^|;) *[0-9]{6,}\"]"));
        Assert.That(query, Does.Contain("(51.30,4.80,51.60,5.20)"));
        Assert.That(query, Does.EndWith("out tags geom;"));
    }

    [TestCase("380000;150000", new[] { 380, 150 })]
    [TestCase("150000;380000;150000", new[] { 380, 150 })]
    [TestCase(" 110000 ", new[] { 110 })]
    [TestCase("70000", new[] { 70 })]
    [TestCase("medium", new int[0])]
    [TestCase("", new int[0])]
    [TestCase("380000;unknown", new[] { 380 })]
    public void VoltageTags_AreReadInKilovolts_HighestFirst(string tag, int[] expected)
    {
        Assert.That(OverpassPowerLineSource.VoltagesKv(tag), Is.EqualTo(expected));
    }

    [Test]
    public void OnlyWaysWithAGeometryAndAVoltageAtOrAboveTheThreshold_AreKept()
    {
        using var json = JsonDocument.Parse(Reply);

        var lines = OverpassPowerLineSource.Parse(json.RootElement, 110);

        Assert.That(lines.Select(l => l.WayId), Is.EqualTo(new long[] { 1, 2 }));
        Assert.That(lines[0].VoltagesKv, Is.EqualTo(new[] { 380, 150 }));
        Assert.That(lines[0].Name, Is.EqualTo("Doel - Mercator"));
        Assert.That(lines[0].Operator, Is.EqualTo("Elia"));
        Assert.That(lines[0].Points, Has.Count.EqualTo(3), "the null point (outside the box) is skipped");
        Assert.That(lines[1].VoltagesKv, Is.EqualTo(new[] { 150 }), "its 70 kV circuit is below the threshold");
    }

    [Test]
    public void TheThresholdIsConfigurable()
    {
        using var json = JsonDocument.Parse(Reply);

        Assert.That(OverpassPowerLineSource.Parse(json.RootElement, 200).Select(l => l.WayId), Is.EqualTo(new long[] { 1 }));
    }

    [Test]
    public void AReplyWithoutElements_IsNoLines()
    {
        using var json = JsonDocument.Parse("{\"remark\":\"runtime error\"}");

        Assert.That(OverpassPowerLineSource.Parse(json.RootElement, 110), Is.Empty);
    }

    // ---- Caching ----

    [Test]
    public async Task AnAreaIsCached_AnotherAreaIsFetched()
    {
        var (source, http, sp) = Create(_ => Task.FromResult(Json()));
        using var _ = sp;

        var first = await source.GetAsync(Kempen);
        var again = await source.GetAsync(Kempen);
        await source.GetAsync(Kempen with { East = 5.30 });

        Assert.That(again.Value, Is.SameAs(first.Value));
        Assert.That(http.Requests, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task ResultsAreKeptFor24Hours()
    {
        var clock = new Clock();
        var cache = new MemoryCache(new MemoryCacheOptions { Clock = clock });
        var http = new Stub(_ => Task.FromResult(Json()));
        var source = new OverpassPowerLineSource(new Factory(http), cache, Options.Create(new OverpassOptions()), NullLogger<OverpassPowerLineSource>.Instance);

        await source.GetAsync(Kempen);
        clock.UtcNow = clock.UtcNow.AddHours(23);
        await source.GetAsync(Kempen);
        clock.UtcNow = clock.UtcNow.AddHours(2);
        await source.GetAsync(Kempen);

        Assert.That(http.Requests, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task AFailure_IsNotCached()
    {
        var calls = 0;
        var (source, http, sp) = Create(_ => Task.FromResult(++calls <= 2 ? new HttpResponseMessage(HttpStatusCode.InternalServerError) : Json()));
        using var _ = sp;

        var failed = await source.GetAsync(Kempen);
        var later = await source.GetAsync(Kempen);

        Assert.That(failed.IsSuccess, Is.False);
        Assert.That(later.IsSuccess, Is.True);
    }

    // ---- One request at a time ----

    [Test]
    public async Task SimultaneousRequestsForDifferentAreas_ReachOverpassOneAtATime()
    {
        var (source, http, sp) = Create(async _ =>
        {
            await Task.Delay(30);
            return Json();
        });
        using var _ = sp;

        var areas = Enumerable.Range(0, 5).Select(i => Kempen with { East = 5.20 + i * 0.1 });
        var results = await Task.WhenAll(areas.Select(a => source.GetAsync(a)));

        Assert.That(results.All(r => r.IsSuccess), Is.True);
        Assert.That(http.Requests, Has.Count.EqualTo(5));
        Assert.That(http.MaxConcurrent, Is.EqualTo(1));
    }

    [Test]
    public async Task SimultaneousRequestsForTheSameArea_AreServedByOneFetch_ThanksToTheReCheckAfterTheLock()
    {
        var (source, http, sp) = Create(async _ =>
        {
            await Task.Delay(30);
            return Json();
        });
        using var _ = sp;

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => source.GetAsync(Kempen)));

        Assert.That(results.All(r => r.IsSuccess), Is.True);
        Assert.That(http.Requests, Has.Count.EqualTo(1));
    }

    // ---- Rate limiting ----

    [Test]
    public async Task A429_IsRetriedOnce_AndThenSucceeds()
    {
        var calls = 0;
        var (source, http, sp) = Create(_ => Task.FromResult(++calls == 1 ? new HttpResponseMessage(HttpStatusCode.TooManyRequests) : Json()));
        using var _ = sp;

        var result = await source.GetAsync(Kempen);

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(http.Requests, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task A429_TwiceInARow_IsAFailedResult_AfterExactlyOneRetry()
    {
        var (source, http, sp) = Create(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)));
        using var _ = sp;

        var result = await source.GetAsync(Kempen);

        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Error, Does.Contain("429"));
        Assert.That(http.Requests, Has.Count.EqualTo(2));
    }

    [Test]
    public void TheDefaultConfiguration_RetriesOnceAfterAShortDelay()
    {
        var o = new OverpassOptions();

        Assert.That(o.Resilience.MaxRetries, Is.EqualTo(1));
        Assert.That(o.Resilience.RetryBaseDelayMs, Is.InRange(1000, 5000));
    }

    // ---- Bad replies ----

    [Test]
    public async Task InvalidJson_IsAFailedResult()
    {
        var (source, _, sp) = Create(_ => Task.FromResult(Json("<html>busy</html>")));
        using var _ = sp;

        var result = await source.GetAsync(Kempen);

        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Error, Does.Contain("JSON"));
    }

    [Test]
    public async Task AnOversizedReply_IsRefused()
    {
        var big = "{\"elements\":[" + string.Join(",", Enumerable.Repeat("{\"type\":\"node\",\"id\":1}", 80_000)) + "]}";
        var (source, _, sp) = Create(_ => Task.FromResult(Json(big)), new() { ["Overpass:MaxResponseBytes"] = (1024 * 1024).ToString() });
        using var _ = sp;

        var result = await source.GetAsync(Kempen);

        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Error, Does.Contain("large"));
    }

    [Test]
    public void TheCallersCancellation_Propagates()
    {
        var (source, _, sp) = Create(async _ =>
        {
            await Task.Delay(5000);
            return Json();
        });
        using var _ = sp;
        using var cts = new CancellationTokenSource(50);

        Assert.CatchAsync<OperationCanceledException>(() => source.GetAsync(Kempen, cts.Token));
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false) { BaseAddress = new Uri("https://overpass.test/api/") };
    }

    private sealed class Clock : Microsoft.Extensions.Internal.ISystemClock
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 8, 8, 6, 0, 0, TimeSpan.Zero);
    }
}
