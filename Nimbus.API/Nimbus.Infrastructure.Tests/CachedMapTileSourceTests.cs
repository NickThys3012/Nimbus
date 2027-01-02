using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Nimbus.Infrastructure.Maps;
using Nimbus.Infrastructure.Weather;
namespace Nimbus.Infrastructure.Tests;

/// <summary>Issue #55: tiles are fetched once, cached as long as the provider allows, shared between simultaneous callers, and failures are never cached.</summary>
public class CachedMapTileSourceTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3];

    private sealed class Stub(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public readonly List<string> Paths = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            lock (Paths) Paths.Add(request.RequestUri!.AbsolutePath);
            return respond(request);
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false) { BaseAddress = new Uri("https://tiles.test/") };
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 8, 8, 6, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static HttpResponseMessage Tile(Action<HttpResponseMessage>? headers = null)
    {
        var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Png) };
        r.Content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        headers?.Invoke(r);
        return r;
    }

    private static (CachedMapTileSource Source, Stub Http, Clock Clock) Create(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond, StaticMapTilesOptions? options = null)
    {
        var http = new Stub(respond);
        var clock = new Clock();
        var source = new CachedMapTileSource(new Factory(http), Options.Create(options ?? new StaticMapTilesOptions()), clock, NullLogger<CachedMapTileSource>.Instance);
        return (source, http, clock);
    }

    [Test]
    public async Task FetchesTheTileByZoomXAndY_AndReturnsItsBytesAndType()
    {
        var (source, http, _) = Create(_ => Task.FromResult(Tile()));

        var result = await source.GetTileAsync(12, 2104, 1366);

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value!.Content, Is.EqualTo(Png));
        Assert.That(result.Value.ContentType, Is.EqualTo("image/png"));
        Assert.That(http.Paths, Is.EqualTo(new[] { "/12/2104/1366.png" }));
    }

    [Test]
    public async Task ASecondRequest_IsServedFromTheCache()
    {
        var (source, http, _) = Create(_ => Task.FromResult(Tile()));

        await source.GetTileAsync(12, 2104, 1366);
        var again = await source.GetTileAsync(12, 2104, 1366);
        await source.GetTileAsync(12, 2104, 1367);

        Assert.That(again.Value!.Content, Is.EqualTo(Png));
        Assert.That(http.Paths, Is.EqualTo(new[] { "/12/2104/1366.png", "/12/2104/1367.png" }));
    }

    [Test]
    public async Task SimultaneousRequestsForOneTile_ShareASingleUpstreamFetch()
    {
        var release = new TaskCompletionSource();
        var (source, http, _) = Create(async _ =>
        {
            await release.Task;
            return Tile();
        });

        var callers = Enumerable.Range(0, 10).Select(_ => source.GetTileAsync(10, 525, 341)).ToList();
        await Task.Delay(50);
        release.SetResult();
        var results = await Task.WhenAll(callers);

        Assert.That(results.All(r => r.IsSuccess), Is.True);
        Assert.That(http.Paths, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task OneCallerGivingUp_DoesNotFailTheTileForTheOthers()
    {
        var release = new TaskCompletionSource();
        var (source, http, _) = Create(async _ =>
        {
            await release.Task;
            return Tile();
        });
        using var cts = new CancellationTokenSource();

        var leaving = source.GetTileAsync(10, 525, 341, cts.Token);
        var staying = source.GetTileAsync(10, 525, 341);
        await cts.CancelAsync();
        release.SetResult();

        Assert.CatchAsync<OperationCanceledException>(() => leaving);
        Assert.That((await staying).IsSuccess, Is.True);
        Assert.That(http.Paths, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task TheProvidersMaxAge_DecidesHowLongATileIsKept()
    {
        var (source, http, clock) = Create(_ => Task.FromResult(Tile(r => r.Headers.CacheControl = new CacheControlHeaderValue { MaxAge = TimeSpan.FromHours(3) })));

        var first = await source.GetTileAsync(5, 16, 10);
        clock.Now = clock.Now.AddHours(2);
        var cached = await source.GetTileAsync(5, 16, 10);
        clock.Now = clock.Now.AddHours(2);
        await source.GetTileAsync(5, 16, 10);

        Assert.That(first.Value!.MaxAge, Is.EqualTo(TimeSpan.FromHours(3)));
        Assert.That(cached.Value!.MaxAge, Is.EqualTo(TimeSpan.FromHours(1)), "the browser gets what is left, not the full lifetime");
        Assert.That(http.Paths, Has.Count.EqualTo(2), "fetched again once the 3 h were up");
    }

    [Test]
    public async Task WithoutMaxAge_ExpiresIsUsed()
    {
        var date = new Clock().Now;
        var (source, _, _) = Create(_ => Task.FromResult(Tile(r =>
        {
            r.Headers.Date = date;
            r.Content.Headers.Expires = date.AddDays(2);
        })));

        var result = await source.GetTileAsync(5, 16, 10);

        Assert.That(result.Value!.MaxAge, Is.EqualTo(TimeSpan.FromDays(2)));
    }

    [Test]
    public async Task WithoutCachingHeaders_TheTileIsKeptSevenDays()
    {
        var (source, _, _) = Create(_ => Task.FromResult(Tile()));

        var result = await source.GetTileAsync(5, 16, 10);

        Assert.That(result.Value!.MaxAge, Is.EqualTo(TimeSpan.FromDays(7)));
    }

    [Test]
    public async Task AZeroMaxAge_IsRaisedToTheMinimum_SoATileIsNotFetchedForEveryMap()
    {
        var (source, http, _) = Create(_ => Task.FromResult(Tile(r => r.Headers.CacheControl = new CacheControlHeaderValue { MaxAge = TimeSpan.Zero })));

        var result = await source.GetTileAsync(5, 16, 10);
        await source.GetTileAsync(5, 16, 10);

        Assert.That(result.Value!.MaxAge, Is.EqualTo(TimeSpan.FromMinutes(60)));
        Assert.That(http.Paths, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task AnErrorStatus_IsAFailure_AndIsNotCached()
    {
        var calls = 0;
        var (source, http, _) = Create(_ => Task.FromResult(++calls == 1 ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : Tile()));

        var failed = await source.GetTileAsync(5, 16, 10);
        var retried = await source.GetTileAsync(5, 16, 10);

        Assert.That(failed.IsSuccess, Is.False);
        Assert.That(failed.Error, Does.Contain("503"));
        Assert.That(retried.IsSuccess, Is.True);
        Assert.That(http.Paths, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task AReplyThatIsNotAnImage_IsAFailure()
    {
        var (source, _, _) = Create(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>blocked</html>") }));

        var result = await source.GetTileAsync(5, 16, 10);

        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Error, Does.Contain("not an image"));
    }

    [Test]
    public async Task AnOversizedReply_IsRefused()
    {
        var (source, _, _) = Create(_ =>
        {
            var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[4096]) };
            r.Content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            return Task.FromResult(r);
        }, new StaticMapTilesOptions { MaxTileBytes = 2048 });

        var result = await source.GetTileAsync(5, 16, 10);

        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Error, Does.Contain("large"));
    }

    [Test]
    public async Task AnUnreachableProvider_IsAFailure_NotAnException()
    {
        var (source, _, _) = Create(_ => throw new HttpRequestException("no route"));

        var result = await source.GetTileAsync(5, 16, 10);

        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Error, Does.Contain("could not be reached"));
    }

    [Test]
    public async Task TheCache_StaysWithinItsSizeLimit_AndStillServesTilesWhenFull()
    {
        // 1 MB of cache and 300 KB tiles: no more than three fit at a time, however many are asked for.
        var (source, _, _) = Create(_ =>
        {
            var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[300 * 1024]) };
            r.Content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            return Task.FromResult(r);
        }, new StaticMapTilesOptions { CacheSizeMegabytes = 1 });

        var results = new List<bool>();
        for (var x = 0; x < 8; x++) results.Add((await source.GetTileAsync(3, x, 0)).IsSuccess);

        Assert.That(results, Is.All.True);
        Assert.That(source.CachedBytes, Is.GreaterThan(0).And.LessThanOrEqualTo(1024 * 1024));
    }
}
