using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Nimbus.Application.Common;
using Nimbus.Application.Common.Interfaces;
using Nimbus.Infrastructure.Maps;
using SkiaSharp;
namespace Nimbus.Infrastructure.Tests;

/// <summary>Issue #57: a real PNG, drawn tiles first, then shadowed tracks, legend and markers; bounded tile fetching; failures throw.</summary>
public class SkiaTrajectoryMapRendererTests
{
    private static readonly SKColor TileColor = new(0xA8, 0xD8, 0xA8);
    private static readonly SKColor Ink = new(0x1F, 0x23, 0x28);

    private static readonly MapTrack Green = new(1500, "#2ecc71", [(51.241, 4.966), (51.29, 5.03), (51.34, 5.10)]);
    private static readonly MapTrack Blue = new(3000, "#3498db", [(51.241, 4.966), (51.27, 5.10), (51.30, 5.22)]);

    private static readonly byte[] TilePng = SolidPng(TileColor);

    private static byte[] SolidPng(SKColor color)
    {
        using var bitmap = new SKBitmap(256, 256);
        bitmap.Erase(color);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private sealed class Tiles(Func<int, int, int, Task<ProviderResult<MapTile>>>? respond = null) : IMapTileSource
    {
        public readonly List<(int Z, int X, int Y)> Asked = [];
        private int _concurrent;
        public int MaxConcurrent;

        public async Task<ProviderResult<MapTile>> GetTileAsync(int z, int x, int y, CancellationToken ct = default)
        {
            lock (Asked) Asked.Add((z, x, y));
            var now = Interlocked.Increment(ref _concurrent);
            lock (Asked) MaxConcurrent = Math.Max(MaxConcurrent, now);
            try
            {
                await Task.Delay(5, ct);
                return respond is null ? ProviderResult.Ok(new MapTile(TilePng, "image/png", TimeSpan.FromDays(1))) : await respond(z, x, y);
            }
            finally
            {
                Interlocked.Decrement(ref _concurrent);
            }
        }
    }

    private static SkiaTrajectoryMapRenderer Renderer(IMapTileSource tiles, TrajectoryMapOptions? options = null) =>
        new(tiles, Options.Create(options ?? new TrajectoryMapOptions()), NullLogger<SkiaTrajectoryMapRenderer>.Instance);

    private static SKBitmap Decode(RenderedMap map) => SKBitmap.Decode(map.Png);

    private static void AssertNear(SKColor actual, SKColor expected, int tolerance = 12, string? why = null)
    {
        Assert.That(Math.Abs(actual.Red - expected.Red) + Math.Abs(actual.Green - expected.Green) + Math.Abs(actual.Blue - expected.Blue),
            Is.LessThanOrEqualTo(tolerance * 3), $"{why}: got {actual}, expected about {expected}");
    }

    private static (int X, int Y) At(MapTrack[] tracks, double lat, double lon)
    {
        var o = new TrajectoryMapOptions();
        var layout = StaticMapLayout.Compute([.. tracks.SelectMany(t => t.Points)], o.MinZoom, o.MaxZoom, o.MaxTiles)!;
        var (x, y) = layout.ToImage(lat, lon);
        return ((int)Math.Round(x), (int)Math.Round(y));
    }

    // ---- The image ----

    [Test]
    public async Task RendersAPng_OfTheLayoutsSize()
    {
        var map = await Renderer(new Tiles()).RenderAsync([Green, Blue]);

        Assert.That(map.Png.Take(4), Is.EqualTo(new byte[] { 0x89, 0x50, 0x4E, 0x47 }), "PNG signature");
        using var bitmap = Decode(map);
        Assert.That((bitmap.Width, bitmap.Height), Is.EqualTo((map.Width, map.Height)));
        Assert.That((double)map.Width / map.Height, Is.GreaterThanOrEqualTo(StaticMapLayout.MinAspectRatio - 0.01));
    }

    [Test]
    public async Task TheBaseTilesAreDrawnUnderEverything()
    {
        var map = await Renderer(new Tiles()).RenderAsync([Green]);
        using var bitmap = Decode(map);

        AssertNear(bitmap.GetPixel(map.Width - 40, map.Height / 2), TileColor, why: "open map at the right-hand side");
    }

    [Test]
    public async Task EachTrackIsDrawnInItsColour_WithADarkShadowAlongsideIt()
    {
        var tracks = new[] { Green };
        var map = await Renderer(new Tiles()).RenderAsync(tracks);
        using var bitmap = Decode(map);

        // Halfway along the first leg.
        var (x, y) = At(tracks, (51.241 + 51.29) / 2, (4.966 + 5.03) / 2);
        AssertNear(bitmap.GetPixel(x, y), new SKColor(0x2E, 0xCC, 0x71), why: "on the track");

        // A few pixels beside it (the leg runs to the north-east, so straight down is off the line) the shadow darkens the map.
        var beside = bitmap.GetPixel(x, y + 4);
        Assert.That(beside.Red + beside.Green + beside.Blue, Is.LessThan(TileColor.Red + TileColor.Green + TileColor.Blue - 30), $"shadow: {beside}");
    }

    [Test]
    public async Task TheLegendShowsEachTracksColour_InTheTopLeftCorner()
    {
        var map = await Renderer(new Tiles()).RenderAsync([Green, Blue]);
        using var bitmap = Decode(map);

        // Swatches: from x 22 to 44, at y 29 and 49 (margin 12 + padding 10 + 7, rows 20 apart).
        AssertNear(bitmap.GetPixel(33, 29), new SKColor(0x2E, 0xCC, 0x71), why: "first swatch");
        AssertNear(bitmap.GetPixel(33, 49), new SKColor(0x34, 0x98, 0xDB), why: "second swatch");
        AssertNear(bitmap.GetPixel(16, 16), SKColors.White, 20, "legend box");
    }

    [Test]
    public async Task TheLaunchAndLandingMarkers_AreDrawnOnTopOfTheTracks()
    {
        var tracks = new[] { Green, Blue };
        var map = await Renderer(new Tiles()).RenderAsync(tracks);
        using var bitmap = Decode(map);

        var (lx, ly) = At(tracks, 51.241, 4.966);
        AssertNear(bitmap.GetPixel(lx, ly), Ink, why: "launch marker over the start of both tracks");

        var (gx, gy) = At(tracks, 51.34, 5.10);
        AssertNear(bitmap.GetPixel(gx, gy), new SKColor(0x2E, 0xCC, 0x71), why: "green landing");
        AssertNear(bitmap.GetPixel(gx + 7, gy), SKColors.White, 40, "white ring round the landing");

        var (bx, by) = At(tracks, 51.30, 5.22);
        AssertNear(bitmap.GetPixel(bx, by), new SKColor(0x34, 0x98, 0xDB), why: "blue landing");
    }

    [Test]
    public void AnInvalidColour_FallsBackToANeutralBlue()
    {
        Assert.That(SkiaTrajectoryMapRenderer.ColorOf("red"), Is.EqualTo(SkiaTrajectoryMapRenderer.ColorOf(null)));
        Assert.That(SkiaTrajectoryMapRenderer.ColorOf("#e67e22"), Is.EqualTo(new SKColor(0xE6, 0x7E, 0x22)));
    }

    // ---- Tile fetching ----

    [Test]
    public async Task TilesAreFetchedInParallel_WithBoundedConcurrency_AndNeverMoreThanTheCap()
    {
        var tiles = new Tiles();
        await Renderer(tiles, new TrajectoryMapOptions { MaxParallelTileFetches = 3, MaxTiles = 20 }).RenderAsync([Green, Blue]);

        Assert.That(tiles.Asked, Has.Count.InRange(2, 20));
        Assert.That(tiles.Asked.Distinct().Count(), Is.EqualTo(tiles.Asked.Count), "each tile once");
        Assert.That(tiles.MaxConcurrent, Is.InRange(2, 3));
    }

    [Test]
    public async Task OnlyRealTilesAreAsked()
    {
        var tiles = new Tiles();
        await Renderer(tiles).RenderAsync([Green]);

        Assert.That(tiles.Asked.All(t => t.X >= 0 && t.X < 1 << t.Z && t.Y >= 0 && t.Y < 1 << t.Z), Is.True);
    }

    [Test]
    public async Task AMissingTile_IsLeftBlank_AndTheMapIsStillDrawn()
    {
        var failFirst = 0;
        var tiles = new Tiles((_, _, _) => Task.FromResult(Interlocked.Increment(ref failFirst) == 1
            ? ProviderResult.Fail<MapTile>("tile server busy")
            : ProviderResult.Ok(new MapTile(TilePng, "image/png", TimeSpan.FromDays(1)))));

        var map = await Renderer(tiles).RenderAsync([Green]);

        Assert.That(map.Png, Is.Not.Empty);
    }

    [Test]
    public void NoTileAtAll_IsAFailure()
    {
        var tiles = new Tiles((_, _, _) => Task.FromResult(ProviderResult.Fail<MapTile>("down")));

        Assert.ThrowsAsync<MapRenderException>(() => Renderer(tiles).RenderAsync([Green]));
    }

    [Test]
    public void AnUndecodableTile_CountsAsMissing()
    {
        var tiles = new Tiles((_, _, _) => Task.FromResult(ProviderResult.Ok(new MapTile([1, 2, 3], "image/png", TimeSpan.FromDays(1)))));

        Assert.ThrowsAsync<MapRenderException>(() => Renderer(tiles).RenderAsync([Green]));
    }

    // ---- Failures ----

    [Test]
    public void NoTracks_OrAnAreaTooLarge_IsAFailure_WithoutFetchingAnything()
    {
        var tiles = new Tiles();

        Assert.ThrowsAsync<MapRenderException>(() => Renderer(tiles).RenderAsync([]));
        Assert.ThrowsAsync<MapRenderException>(() => Renderer(tiles).RenderAsync([new MapTrack(1500, "#2ecc71", [(51.2, 4.9), (51.2, 179.9)])]));
        Assert.That(tiles.Asked, Is.Empty);
    }

    [Test]
    public void ARenderTakingTooLong_IsGivenUp()
    {
        var tiles = new Tiles(async (_, _, _) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10));
            return ProviderResult.Ok(new MapTile(TilePng, "image/png", TimeSpan.FromDays(1)));
        });

        Assert.CatchAsync<OperationCanceledException>(() => Renderer(tiles, new TrajectoryMapOptions { RenderTimeoutSeconds = 1 }).RenderAsync([Green]));
    }

    // ---- Cache fingerprint (issue #58) ----

    [Test]
    public void TheCacheFingerprint_IsStable_AndChangesWithEverySettingThatShapesTheImage()
    {
        var tiles = new Tiles();
        var baseline = Renderer(tiles).CacheFingerprint;

        Assert.That(Renderer(tiles).CacheFingerprint, Is.EqualTo(baseline));
        Assert.That(baseline, Does.StartWith($"skia-v{SkiaTrajectoryMapRenderer.DrawingVersion};"));
        Assert.That(new[]
        {
            Renderer(tiles, new TrajectoryMapOptions { MinZoom = 6 }).CacheFingerprint,
            Renderer(tiles, new TrajectoryMapOptions { MaxZoom = 13 }).CacheFingerprint,
            Renderer(tiles, new TrajectoryMapOptions { MaxTiles = 30 }).CacheFingerprint,
            Renderer(tiles, new TrajectoryMapOptions { Attribution = "© someone else" }).CacheFingerprint
        }, Has.None.EqualTo(baseline).And.Unique);
        // How long a render may take or how many tiles are fetched at once does not change the picture.
        Assert.That(Renderer(tiles, new TrajectoryMapOptions { RenderTimeoutSeconds = 5, MaxParallelTileFetches = 2 }).CacheFingerprint, Is.EqualTo(baseline));
    }
}
